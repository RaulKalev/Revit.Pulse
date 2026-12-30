using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using Pulse.Core.Modules.Setup;
using Pulse.Core.Rules;
using Pulse.Core.Settings;

namespace Pulse.UI.ViewModels
{
    /// <summary>One parameter or category to choose from.</summary>
    public sealed class ParameterChoiceViewModel
    {
        public string Name { get; }

        /// <summary>What is in it: "020, filled on 445 of 445".</summary>
        public string Detail { get; }
        public bool IsCurrent { get; }
        public ICommand ChooseCommand { get; }

        internal ParameterChoiceViewModel(string name, string detail, bool isCurrent, Action choose)
        {
            Name = name;
            Detail = detail;
            IsCurrent = isCurrent;
            ChooseCommand = new RelayCommand(_ => choose());
        }
    }

    /// <summary>
    /// A row of the parameters window: what Pulse wants to know, which Revit parameter it reads for it, and what is in that
    /// parameter in the open model.
    /// </summary>
    public class ParameterMappingViewModel : ViewModelBase
    {
        private readonly ParameterText _text;
        private readonly string _noun;
        private ParameterScan _scan;
        private string _scanError;

        /// <summary>Logical key used internally by the module (e.g. "Panel", "Address"). Stored in the models.</summary>
        public string LogicalName { get; }

        /// <summary>Whether this mapping is essential for the module to function.</summary>
        public bool IsRequired { get; }

        /// <summary>The factory default Revit parameter name — used by Reset to Defaults.</summary>
        public string DefaultRevitParameterName { get; }

        public string Title => _text.Title;
        public string Hint  => _text.Hint;
        internal ParameterGroup Group => _text.Group;

        /// <summary>True when a Revit category is chosen and not a parameter.</summary>
        public bool IsCategory => _text.IsCategory;

        public ICommand ClearCommand { get; }
        public ICommand UseTypedCommand { get; }
        public ICommand UseSuggestionCommand { get; }

        internal ParameterMappingViewModel(ParameterMapping mapping, ParameterText text, string noun)
        {
            if (mapping == null) throw new ArgumentNullException(nameof(mapping));
            _text = text ?? throw new ArgumentNullException(nameof(text));
            _noun = noun;
            LogicalName = mapping.LogicalName;
            IsRequired = mapping.IsRequired;
            _revitParameterName = mapping.RevitParameterName;
            DefaultRevitParameterName = mapping.DefaultRevitParameterName ?? mapping.RevitParameterName;

            ClearCommand         = new RelayCommand(_ => Choose(string.Empty));
            UseTypedCommand      = new RelayCommand(_ => Choose(SearchText.Trim()));
            UseSuggestionCommand = new RelayCommand(_ => Choose(_suggestion?.Name ?? RevitParameterName));
            UpdateState();
        }

        /// <summary>Convert back to the model type for saving.</summary>
        public ParameterMapping ToModel() =>
            new ParameterMapping(LogicalName, RevitParameterName, IsRequired)
            {
                DefaultRevitParameterName = DefaultRevitParameterName
            };

        // ── The choice ───────────────────────────────────────────────────────

        private string _revitParameterName;
        /// <summary>The actual Revit parameter (or category) name in the user's model.</summary>
        public string RevitParameterName
        {
            get => _revitParameterName;
            set
            {
                if (!SetField(ref _revitParameterName, value)) return;
                OnPropertyChanged(nameof(IsChosen));
                UpdateState();
            }
        }

        public bool IsChosen => !string.IsNullOrWhiteSpace(_revitParameterName);

        /// <summary>Raised when the user chose something, not when the window filled the row.</summary>
        internal event Action<ParameterMappingViewModel> Chosen;

        private void Choose(string name)
        {
            IsChoosing = false;
            IsPointedAt = false;
            RevitParameterName = name;
            Chosen?.Invoke(this);
        }

        // ── The list ─────────────────────────────────────────────────────────

        private bool _isChoosing;
        /// <summary>True while the list is open.</summary>
        public bool IsChoosing
        {
            get => _isChoosing;
            set
            {
                if (value) _searchText = string.Empty;
                if (!SetField(ref _isChoosing, value)) return;
                OnPropertyChanged(nameof(SearchText));
                UpdateChoices();
            }
        }

        private string _searchText = string.Empty;
        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetField(ref _searchText, value ?? string.Empty)) UpdateChoices();
            }
        }

        private IReadOnlyList<ParameterChoiceViewModel> _choices = Array.Empty<ParameterChoiceViewModel>();
        public IReadOnlyList<ParameterChoiceViewModel> Choices
        {
            get => _choices;
            private set => SetField(ref _choices, value);
        }

        private string _listText = string.Empty;
        /// <summary>Why the list is empty, or how to go on when it is.</summary>
        public string ListText
        {
            get => _listText;
            private set => SetField(ref _listText, value);
        }

        private string _useTypedLabel = string.Empty;
        /// <summary>For a name the list does not have, such as a parameter that is added to the families later.</summary>
        public string UseTypedLabel
        {
            get => _useTypedLabel;
            private set => SetField(ref _useTypedLabel, value);
        }

        /// <summary>What Pulse needs cannot be left out.</summary>
        public bool CanClear => !IsRequired && !IsCategory && IsChosen;

        private void UpdateChoices()
        {
            OnPropertyChanged(nameof(CanClear));
            if (!_isChoosing)
            {
                Choices = Array.Empty<ParameterChoiceViewModel>();
                return;
            }

            string typed = _searchText.Trim();
            List<ParameterChoiceViewModel> all = AllChoices();
            Choices = typed.Length == 0
                ? all
                : all.Where(choice => Has(choice.Name, typed) || Has(choice.Detail, typed)).ToList();

            bool isInList = all.Any(choice => string.Equals(choice.Name, typed, StringComparison.OrdinalIgnoreCase));
            UseTypedLabel = typed.Length > 0 && !isInList ? $"Use a {(IsCategory ? "category" : "parameter")} named \u201c{typed}\u201d" : string.Empty;

            if (Choices.Count > 0) ListText = string.Empty;
            else if (_scanError != null) ListText = "The model could not be read. Type the name instead.";
            else if (_scan == null) ListText = "Reading the model\u2026";
            else if (all.Count == 0) ListText = $"There are no {_noun} in the category to read parameters from.";
            else ListText = "Nothing in the model matches.";
        }

        private static bool Has(string text, string typed)
            => text != null && text.IndexOf(typed, StringComparison.CurrentCultureIgnoreCase) >= 0;

        private List<ParameterChoiceViewModel> AllChoices()
        {
            if (_scan == null) return new List<ParameterChoiceViewModel>();
            if (IsCategory)
                return _scan.Categories
                    .Select(category => Choice(category.Name, category.Count == 1 ? "1 element" : $"{category.Count} elements"))
                    .ToList();

            IEnumerable<ScannedParameter> parameters = _scan.Parameters;
            // Pulse can only write into a text parameter of the element itself
            if (Group == ParameterGroup.Written) parameters = parameters.Where(parameter => parameter.IsWritable);
            // The panel, loop and address differ from device to device, so they are not in a parameter of the type
            else if (IsRequired) parameters = parameters.OrderBy(parameter => parameter.Filled > 0 && parameter.IsWritable ? 0 : 1);
            return parameters.Select(parameter => Choice(parameter.Name, DetailOf(parameter))).ToList();
        }

        private ParameterChoiceViewModel Choice(string name, string detail)
            => new ParameterChoiceViewModel(name, detail,
                string.Equals(name, RevitParameterName?.Trim(), StringComparison.OrdinalIgnoreCase),
                () => Choose(name));

        private string DetailOf(ScannedParameter parameter)
            => parameter.Filled == 0
                ? "Empty"
                : $"{parameter.Example}   \u00b7   on {parameter.Filled} of {_scan.ScannedCount}";

        // ── What is in it ────────────────────────────────────────────────────

        private ScannedParameter _suggestion;

        private string _stateText = string.Empty;
        /// <summary>What the chosen parameter holds in this model, or what is wrong with it.</summary>
        public string StateText
        {
            get => _stateText;
            private set => SetField(ref _stateText, value);
        }

        private object _stateMark = Severity.Info;
        public object StateMark
        {
            get => _stateMark;
            private set => SetField(ref _stateMark, value);
        }

        private string _suggestionLabel = string.Empty;
        /// <summary>"Use “Aadress” instead". Empty when nothing better was found.</summary>
        public string SuggestionLabel
        {
            get => _suggestionLabel;
            private set => SetField(ref _suggestionLabel, value);
        }

        private bool _isPointedAt;
        /// <summary>True for the rows the user was sent here for.</summary>
        public bool IsPointedAt
        {
            get => _isPointedAt;
            set => SetField(ref _isPointedAt, value);
        }

        internal void ShowScan(ParameterScan scan, Exception error)
        {
            _scan = scan;
            _scanError = error?.Message;
            UpdateState();
            UpdateChoices();
        }

        private void UpdateState()
        {
            _suggestion = null;
            if (!IsChosen)
                Say(IsRequired || IsCategory ? (object)Severity.Error : null, IsRequired || IsCategory ? "Choose one" : string.Empty);
            else if (_scan == null)
                Say(null, string.Empty);
            else if (IsCategory)
                SayCategory();
            else if (_scan.ScannedCount == 0)
                Say(null, string.Empty);
            else
                SayParameter(_scan.Find(RevitParameterName));

            if (!IsCategory && IsRequired && _scan != null && !(_scan.Find(RevitParameterName)?.Filled > 0))
                _suggestion = ParameterGuide.Suggest(LogicalName, DefaultRevitParameterName, _scan);
            SuggestionLabel = _suggestion != null
                ? $"Use \u201c{_suggestion.Name}\u201d ({_suggestion.Example})"
                : string.Empty;
        }

        private void SayCategory()
        {
            if (!_scan.CategoryExists)
                Say(Severity.Error, "Revit has no category with this name");
            else if (_scan.ElementCount == 0)
                Say(Severity.Warning, "Nothing in this category in the model");
            else
                Say(HealthOk, _scan.ElementCount == 1 ? "1 element in the model" : $"{_scan.ElementCount} elements in the model");
        }

        private void SayParameter(ScannedParameter parameter)
        {
            if (parameter == null)
            {
                Say(IsRequired ? Severity.Error : Severity.Info, $"The {_noun} have no parameter with this name");
                return;
            }
            if (Group == ParameterGroup.Written && !parameter.IsWritable)
            {
                Say(Severity.Warning, "Pulse cannot write into it. It has to be a text parameter of the element.");
                return;
            }
            if (parameter.Filled == 0)
            {
                Say(IsRequired ? Severity.Warning : Severity.Info,
                    Group == ParameterGroup.Written ? "Empty so far" : $"Empty on all {_scan.ScannedCount} {_noun}");
                return;
            }

            string where = parameter.Filled == _scan.ScannedCount
                ? $"all {_scan.ScannedCount}"
                : $"{parameter.Filled} of {_scan.ScannedCount}";
            Say(HealthOk, $"Filled on {where}, for example \u201c{parameter.Example}\u201d");
        }

        private static readonly object HealthOk = Pulse.Core.Modules.Metrics.HealthStatus.Ok;

        private void Say(object mark, string text)
        {
            StateMark = mark ?? Severity.Info;
            StateText = text;
        }
    }

    /// <summary>Rows of the parameters window that belong together.</summary>
    public sealed class ParameterGroupViewModel
    {
        public string Title { get; }
        public string Hint { get; }
        public IReadOnlyList<ParameterMappingViewModel> Rows { get; }

        internal ParameterGroupViewModel(string title, string hint, IReadOnlyList<ParameterMappingViewModel> rows)
        {
            Title = title;
            Hint = hint;
            Rows = rows;
        }
    }
}
