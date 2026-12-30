using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using Pulse.Core.Modules.Metrics;
using Pulse.Core.Rules;

namespace Pulse.UI.ViewModels
{
    /// <summary>What a row of the checks can ask for. The main view model knows how to do it.</summary>
    internal sealed class HealthRowActions
    {
        public Action<IEnumerable<long>> Highlight { get; set; }
        public Action<IEnumerable<long>> SelectElements { get; set; }
        public Action<string> OpenEntity { get; set; }
        public Action<HealthFix> OpenFix { get; set; }
    }

    /// <summary>One device, loop, zone or circuit under a finding. A click opens it in the tree and selects it in Revit.</summary>
    public sealed class HealthSubjectRowViewModel
    {
        public string Label { get; }
        public string Detail { get; }
        public ICommand OpenCommand { get; }

        internal HealthSubjectRowViewModel(HealthSubject subject, HealthRowActions actions)
        {
            Label  = subject.Label;
            Detail = subject.Detail;
            OpenCommand = new RelayCommand(
                _ =>
                {
                    if (!string.IsNullOrEmpty(subject.EntityId)) actions.OpenEntity?.Invoke(subject.EntityId);
                    else if (subject.ElementId.HasValue) actions.SelectElements?.Invoke(new[] { subject.ElementId.Value });
                },
                _ => !string.IsNullOrEmpty(subject.EntityId) || subject.ElementId.HasValue);
        }
    }

    /// <summary>
    /// One check: what is wrong, what to do about it, and the things it is about. Nothing has to be opened to learn what to
    /// do; only the list of devices waits behind a button.
    /// </summary>
    public sealed class HealthIssueRowViewModel : ViewModelBase
    {
        /// <summary>More lines than this are not made at once: nobody reads them one by one.</summary>
        private const int MostSubjects = 100;

        private readonly HealthIssueItem _item;
        private readonly HealthRowActions _actions;
        private readonly Action<string, bool> _onExpanded;

        public string       Description { get; }
        public string       Advice      { get; }
        public int          Count       { get; }
        public HealthStatus Status      { get; }
        /// <summary>What the row's icon and colour tell: the status, or that it is only worth knowing.</summary>
        public object       Mark        { get; }
        public bool         HasCount    => Count > 0;

        /// <summary>How many problems the row stands for in the totals.</summary>
        public int          ProblemCount { get; }

        /// <summary>"Go to Parameters". Empty when the finding is put right in the model.</summary>
        public string       FixLabel    { get; }

        public bool         HasElements { get; }
        public bool         HasEntity   { get; }
        public bool         HasSubjects => _item.Subjects.Count > 0;
        public bool         HasActions  => FixLabel.Length > 0 || HasElements || HasEntity || HasSubjects;

        public ICommand     FixCommand        { get; }
        public ICommand     SelectCommand     { get; }
        public ICommand     HighlightCommand  { get; }
        public ICommand     OpenEntityCommand { get; }

        internal HealthIssueRowViewModel(
            HealthIssueItem item,
            HealthRowActions actions,
            bool isExpanded = false,
            Action<string, bool> onExpanded = null)
        {
            _item        = item;
            _actions     = actions;
            _onExpanded  = onExpanded;
            _isExpanded  = isExpanded && item.Subjects.Count > 0;

            Description  = item.Description;
            Advice       = item.Advice ?? string.Empty;
            Count        = item.Count;
            Status       = item.Status;
            ProblemCount = item.ProblemCount;
            Mark         = item.IsSkipped || item.IsNote ? (object)Severity.Info : item.Status;
            FixLabel     = LabelOf(item.Fix);
            HasElements  = item.AffectedElementIds.Count > 0;
            HasEntity    = !string.IsNullOrEmpty(item.EntityId) && item.Subjects.Count == 0;

            FixCommand        = new RelayCommand(_ => actions.OpenFix?.Invoke(item.Fix));
            SelectCommand     = new RelayCommand(_ => actions.SelectElements?.Invoke(item.AffectedElementIds), _ => HasElements);
            HighlightCommand  = new RelayCommand(_ => actions.Highlight?.Invoke(item.AffectedElementIds), _ => HasElements);
            OpenEntityCommand = new RelayCommand(_ => actions.OpenEntity?.Invoke(item.EntityId), _ => HasEntity);
        }

        private static string LabelOf(HealthFix fix)
        {
            switch (fix)
            {
                case HealthFix.Parameters:         return "Go to Parameters";
                case HealthFix.DeviceConfigurator: return "Go to Device configurator";
                case HealthFix.Symbols:            return "Go to Symbols";
                default:                           return string.Empty;
            }
        }

        // ── What it is about ─────────────────────────────────────────────────

        private bool _isExpanded;
        /// <summary>True when the list under the row is open. Kept when the checks are made again.</summary>
        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (!SetField(ref _isExpanded, value)) return;
                _onExpanded?.Invoke(_item.RuleName, value);
                OnPropertyChanged(nameof(Subjects));
                OnPropertyChanged(nameof(ShowLabel));
            }
        }

        public string ShowLabel
        {
            get
            {
                if (_isExpanded) return "Hide the list";
                return _item.Subjects.Count == 1 ? "Show which one" : $"Show all {_item.Subjects.Count}";
            }
        }

        private IReadOnlyList<HealthSubjectRowViewModel> _subjects;
        /// <summary>Made when the list is opened for the first time.</summary>
        public IReadOnlyList<HealthSubjectRowViewModel> Subjects
        {
            get
            {
                if (!_isExpanded) return Array.Empty<HealthSubjectRowViewModel>();
                return _subjects ?? (_subjects = _item.Subjects
                    .Take(MostSubjects)
                    .Select(subject => new HealthSubjectRowViewModel(subject, _actions))
                    .ToList());
            }
        }

        /// <summary>"and 342 more. Select them all in Revit, or put these right first."</summary>
        public string MoreSubjects => _item.Subjects.Count > MostSubjects
            ? $"and {_item.Subjects.Count - MostSubjects} more"
            : string.Empty;
    }

    /// <summary>A panel or loop on the overview of the Capacity page.</summary>
    public sealed class CapacityOverviewRowViewModel
    {
        public string Name { get; }
        /// <summary>True for a loop under its panel.</summary>
        public bool IsPart { get; }
        /// <summary>False when no type is chosen, so that nothing can be compared.</summary>
        public bool HasLimits { get; }
        public string Usage { get; }

        /// <summary>What is missing before anything can be compared.</summary>
        public string Ask { get; }

        public bool HasAddresses { get; }
        public string Addresses { get; }
        public double AddressFraction { get; }
        public CapacityStatus AddressStatus { get; }

        public bool HasCurrent { get; }
        public string Current { get; }
        public double CurrentFraction { get; }
        public CapacityStatus CurrentStatus { get; }

        public ICommand OpenCommand { get; }

        internal CapacityOverviewRowViewModel(
            string name,
            bool isPart,
            int deviceCount,
            CapacityMetrics capacity,
            bool isLibraryEmpty,
            Action open)
        {
            Name   = name;
            IsPart = isPart;
            Usage  = deviceCount == 1 ? "1 device" : $"{deviceCount} devices";
            Ask    = isLibraryEmpty ? "Add types" : "Choose a type";
            OpenCommand = new RelayCommand(_ => open());

            HasAddresses = capacity?.AddressesMax > 0;
            HasCurrent   = capacity?.MaMax > 0;
            HasLimits    = HasAddresses || HasCurrent;
            if (capacity == null) return;

            Addresses       = $"{capacity.AddressesUsed} of {capacity.AddressesMax}";
            AddressFraction = Math.Min(1, capacity.AddressFraction);
            AddressStatus   = capacity.AddressStatus;
            Current         = $"{Math.Round(capacity.MaUsed)} of {Math.Round(capacity.MaMax)} mA";
            CurrentFraction = Math.Min(1, capacity.MaFraction);
            CurrentStatus   = capacity.MaStatus;
        }
    }
}
