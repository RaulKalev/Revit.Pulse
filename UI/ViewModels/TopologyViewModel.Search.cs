using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace Pulse.UI.ViewModels
{
    /// <summary>Finding things in the tree: the search, the "problems only" filter and the jump to one item.</summary>
    public partial class TopologyViewModel
    {
        /// <summary>With more matches than this the branches stay closed, because opening them all takes long.</summary>
        private const int MostOpenedMatches = 100;

        private static readonly string[] SearchedProperties = { "Address", "Name", "Level", "Zone", "Role", "System" };

        /// <summary>What the "problems only" filter lets through. Null when it is off.</summary>
        private HashSet<string> _onlyEntities;

        /// <summary>The branches that were open when the search began, to go back to after it.</summary>
        private List<string> _expandedBeforeSearch;

        private ICommand _clearSearchCommand;
        public ICommand ClearSearchCommand
            => _clearSearchCommand ?? (_clearSearchCommand = new RelayCommand(_ => SearchText = string.Empty));

        private string _searchText = string.Empty;
        /// <summary>Words to look for in names, addresses, types and levels. All of them must be there.</summary>
        public string SearchText
        {
            get => _searchText;
            set
            {
                value = value ?? string.Empty;
                bool wasSearching = IsSearching;
                if (!wasSearching && value.Trim().Length > 0)
                    _expandedBeforeSearch = _allNodes.Where(node => node.IsExpanded).Select(node => node.GraphNode.Id).ToList();

                if (!SetField(ref _searchText, value)) return;
                OnPropertyChanged(nameof(IsSearching));

                if (wasSearching && !IsSearching) CloseSearch();
                ApplyVisibility();
            }
        }

        public bool IsSearching => _searchText.Trim().Length > 0;

        private int _matchCount;
        /// <summary>"12 found", or empty when nothing is searched for.</summary>
        public string SearchResult => !IsSearching ? string.Empty : _matchCount == 0 ? "None found" : $"{_matchCount} found";

        private string _nothingToShow;
        /// <summary>Why the tree is empty although there are devices. Null when it is not.</summary>
        public string NothingToShow
        {
            get => _nothingToShow;
            private set => SetField(ref _nothingToShow, value);
        }

        /// <summary>True when the tree has this item.</summary>
        public bool Contains(string entityId) => _allNodes.Any(node => node.GraphNode.Id == entityId);

        /// <summary>True when neither the search nor the filter hides the item.</summary>
        public bool IsShown(string entityId)
            => _allNodes.Any(node => node.GraphNode.Id == entityId && node.IsVisible);

        public void ExpandRoots()
        {
            foreach (TopologyNodeViewModel root in RootNodes)
                root.IsExpanded = true;
        }

        /// <summary>Opens the branches down to the item, selects it and brings it into view.</summary>
        public bool SelectById(string entityId)
        {
            foreach (TopologyNodeViewModel root in RootNodes)
            {
                var path = new List<TopologyNodeViewModel>();
                if (!FindPath(root, entityId, path)) continue;

                for (int i = 0; i < path.Count - 1; i++)
                    path[i].IsExpanded = true;
                TopologyNodeViewModel node = path[path.Count - 1];
                SelectedNode = node;
                node.IsRevealRequested = true;
                return true;
            }
            return false;
        }

        private static bool FindPath(TopologyNodeViewModel node, string entityId, List<TopologyNodeViewModel> path)
        {
            path.Add(node);
            if (node.GraphNode.Id == entityId) return true;
            foreach (TopologyNodeViewModel child in node.Children)
                if (FindPath(child, entityId, path)) return true;
            path.RemoveAt(path.Count - 1);
            return false;
        }

        /// <summary>Back to the branches that were open before, and to the item that was chosen meanwhile.</summary>
        private void CloseSearch()
        {
            List<string> before = _expandedBeforeSearch;
            _expandedBeforeSearch = null;
            if (before == null) return;

            var open = new HashSet<string>(before);
            _isApplyingProjection = true;
            try
            {
                foreach (TopologyNodeViewModel node in _allNodes)
                    node.IsExpanded = open.Contains(node.GraphNode.Id);
            }
            finally { _isApplyingProjection = false; }

            if (_selectedNode == null) return;
            string selectedId = _selectedNode.GraphNode.Id;
            foreach (TopologyNodeViewModel root in RootNodes)
            {
                var path = new List<TopologyNodeViewModel>();
                if (!FindPath(root, selectedId, path)) continue;
                for (int i = 0; i < path.Count - 1; i++) path[i].IsExpanded = true;
                _selectedNode.IsRevealRequested = true;
                return;
            }
        }

        // ── What is shown ────────────────────────────────────────────────────

        /// <summary>Shows the items that pass both the search and the filter, and everything above them.</summary>
        private void ApplyVisibility()
        {
            string[] words = _searchText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var matches = new HashSet<TopologyNodeViewModel>();

            _isApplyingProjection = true;
            try
            {
                foreach (TopologyNodeViewModel root in RootNodes)
                    ShowMatches(root, words, string.Empty, false, matches);

                _matchCount = matches.Count;
                if (words.Length > 0 && matches.Count <= MostOpenedMatches)
                    foreach (TopologyNodeViewModel root in RootNodes)
                        OpenDownTo(root, matches);
            }
            finally { _isApplyingProjection = false; }

            RebuildVisibleRows();
            OnPropertyChanged(nameof(SearchResult));
            NothingToShow = RootNodes.Count == 0 || RootNodes.Any(root => root.IsVisible)
                ? null
                : words.Length > 0
                    ? $"Nothing here matches \u201c{_searchText.Trim()}\u201d."
                    : "There are no problems.";
        }

        private bool ShowMatches(
            TopologyNodeViewModel node,
            string[] words,
            string textAbove,
            bool foundAbove,
            HashSet<TopologyNodeViewModel> matches)
        {
            bool passesFilter = _onlyEntities == null || _onlyEntities.Contains(node.GraphNode.Id);
            bool found = foundAbove;
            string text = textAbove;
            if (words.Length > 0 && !foundAbove)
            {
                string own = SearchedText(node);
                text  = textAbove + "\n" + own;
                found = words.Any(word => Has(own, word)) && words.All(word => Has(text, word));
                if (found && passesFilter) matches.Add(node);
            }

            bool shown = passesFilter && (words.Length == 0 || found);
            foreach (TopologyNodeViewModel child in node.Children)
                shown |= ShowMatches(child, words, text, found, matches);
            node.IsVisible = shown;
            return shown;
        }

        private static bool OpenDownTo(TopologyNodeViewModel node, HashSet<TopologyNodeViewModel> matches)
        {
            bool hasBelow = false;
            foreach (TopologyNodeViewModel child in node.Children)
                hasBelow |= OpenDownTo(child, matches);
            if (hasBelow) node.IsExpanded = true;
            return hasBelow || matches.Contains(node);
        }

        private static string SearchedText(TopologyNodeViewModel node)
        {
            string text = node.Label ?? string.Empty;
            foreach (string name in SearchedProperties)
                if (node.GraphNode.Properties.TryGetValue(name, out string value) && !string.IsNullOrEmpty(value))
                    text += "\n" + value;
            return text;
        }

        private static bool Has(string text, string word)
            => text.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) >= 0;
    }
}
