using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using Pulse.Core.Modules.Setup;
using Pulse.Core.Settings;

namespace Pulse.UI.ViewModels
{
    /// <summary>
    /// ViewModel for the parameters window: which Revit category the module reads and which parameter holds each value.
    /// The model is read once for what it has, so that everything is chosen from a list and not typed from memory.
    /// </summary>
    public class SettingsViewModel : ViewModelBase
    {
        private readonly ModuleSettings _defaults;
        private readonly Action<string, Action<ParameterScan>, Action<Exception>> _scan;
        private readonly bool _isLighting;
        private readonly string _noun;

        // ─── Display ──────────────────────────────────────────────────────────
        public string ModuleName { get; }
        public string Introduction { get; }

        /// <summary>The category the devices are in.</summary>
        public ParameterMappingViewModel Category { get; private set; }

        /// <summary>The rows in the order they are stored.</summary>
        public ObservableCollection<ParameterMappingViewModel> Mappings { get; }
            = new ObservableCollection<ParameterMappingViewModel>();

        private IReadOnlyList<ParameterGroupViewModel> _groups;
        /// <summary>The rows as the window shows them.</summary>
        public IReadOnlyList<ParameterGroupViewModel> Groups
        {
            get => _groups;
            private set => SetField(ref _groups, value);
        }

        private string _saveHint = string.Empty;
        /// <summary>What is left to choose before it can be saved.</summary>
        public string SaveHint
        {
            get => _saveHint;
            private set => SetField(ref _saveHint, value);
        }

        // ─── Commands ────────────────────────────────────────────────────────
        public ICommand SaveCommand { get; }
        public ICommand ResetDefaultsCommand { get; }
        public ICommand CancelCommand { get; }

        // ─── Events ──────────────────────────────────────────────────────────
        /// <summary>Raised with the validated new settings when the user clicks Save.</summary>
        public event Action<ModuleSettings> SettingsSaved;

        /// <summary>Raised when the user clicks Cancel (no changes committed).</summary>
        public event Action Cancelled;

        /// <param name="scan">Reads what the elements of a category have. Without it the names have to be typed.</param>
        public SettingsViewModel(
            ModuleSettings current,
            ModuleSettings defaults,
            string moduleName,
            string moduleDescription,
            Action<string, Action<ParameterScan>, Action<Exception>> scan = null)
        {
            _defaults   = defaults ?? throw new ArgumentNullException(nameof(defaults));
            _scan       = scan;
            ModuleName  = moduleName ?? string.Empty;
            _isLighting = ModuleName.IndexOf("Lighting", StringComparison.OrdinalIgnoreCase) >= 0;
            _noun       = _isLighting ? "luminaires" : "devices";
            Introduction = $"Show Pulse where your families keep each value. The lists hold the parameters of the {_noun} in this "
                         + "model, with an example of what is in them.";

            Load(current ?? defaults);

            SaveCommand = new RelayCommand(_ => SettingsSaved?.Invoke(BuildSettings()), _ => SaveHint.Length == 0);
            ResetDefaultsCommand = new RelayCommand(_ =>
            {
                Load(_defaults);
                ScanAll();
            });
            CancelCommand = new RelayCommand(_ => Cancelled?.Invoke());

            ScanAll();
        }

        private void Load(ModuleSettings source)
        {
            string category = source.Categories?.Count > 0 ? source.Categories[0] : string.Empty;
            Category = Row(
                new ParameterMapping("Category", category, isRequired: true),
                new ParameterText(ParameterGroup.Needed, "Category", $"The Revit category your {_noun} are in.", isCategory: true),
                _noun);

            Mappings.Clear();
            // Only load mappings whose LogicalName still exists in defaults.
            // This prunes stale keys (e.g. CurrentDraw removed in a newer build) automatically.
            var defaultKeys = new HashSet<string>(
                _defaults.ParameterMappings.Select(m => m.LogicalName),
                StringComparer.OrdinalIgnoreCase);
            foreach (var m in source.ParameterMappings ?? _defaults.ParameterMappings)
                if (defaultKeys.Contains(m.LogicalName))
                    Mappings.Add(Row(m));

            // Merge-in any keys that exist in defaults but are absent from the stored settings.
            // This ensures newly added parameter keys appear in the UI without requiring a reset.
            var existingKeys = new HashSet<string>(
                Mappings.Select(m => m.LogicalName),
                StringComparer.OrdinalIgnoreCase);
            foreach (var dm in _defaults.ParameterMappings)
                if (!existingKeys.Contains(dm.LogicalName))
                    Mappings.Add(Row(dm));

            Arrange();
            UpdateSaveHint();
        }

        private ParameterMappingViewModel Row(ParameterMapping mapping)
        {
            ParameterText text = ParameterGuide.For(mapping.LogicalName, _isLighting, mapping.IsRequired);
            string noun = text.Group != ParameterGroup.Panels ? _noun : _isLighting ? "controllers" : "panels";
            return Row(mapping, text, noun);
        }

        private ParameterMappingViewModel Row(ParameterMapping mapping, ParameterText text, string noun)
        {
            var row = new ParameterMappingViewModel(mapping, text, noun);
            row.Chosen += OnChosen;
            return row;
        }

        private void Arrange()
        {
            List<string> order = ParameterGuide.Order(_isLighting).ToList();
            int PlaceOf(string logicalName)
            {
                int place = order.FindIndex(key => string.Equals(key, logicalName, StringComparison.OrdinalIgnoreCase));
                return place >= 0 ? place : int.MaxValue;
            }
            IReadOnlyList<ParameterMappingViewModel> Of(ParameterGroup group) => Mappings
                .Where(row => row.Group == group)
                .OrderBy(row => PlaceOf(row.LogicalName))
                .ToList();

            string one = _isLighting ? "luminaire" : "device";
            Groups = new[]
            {
                new ParameterGroupViewModel($"Where the {_noun} are", string.Empty, new[] { Category }),
                new ParameterGroupViewModel($"What Pulse needs from every {one}", string.Empty, Of(ParameterGroup.Needed)),
                new ParameterGroupViewModel("Optional", "Pulse shows and works out more with these.", Of(ParameterGroup.Extra)),
                new ParameterGroupViewModel("Written by Pulse",
                    "What you choose in Pulse is also written into these text parameters, for schedules and tags.",
                    Of(ParameterGroup.Written)),
                new ParameterGroupViewModel(_isLighting ? "Controllers in the model" : "Panels in the model",
                    _isLighting ? "Lets Pulse find the controller itself." : "Lets Pulse find the panel itself, for example as the start of a cable route.",
                    Of(ParameterGroup.Panels)),
            }.Where(group => group.Rows.Count > 0).ToList();
        }

        private void OnChosen(ParameterMappingViewModel row)
        {
            UpdateSaveHint();
            if (row == Category) Scan(row, DeviceRows());
            else if (row.IsCategory) Scan(row, PanelRows());
        }

        private void UpdateSaveHint()
        {
            ParameterMappingViewModel open = new[] { Category }.Concat(Mappings.Where(row => row.IsRequired))
                .FirstOrDefault(row => !row.IsChosen);
            SaveHint = open == null ? string.Empty : $"Choose the {open.Title.ToLowerInvariant()} first";
        }

        /// <summary>Marks the rows the user was sent here for. The window brings the first one into view.</summary>
        public void Point(IReadOnlyList<string> logicalNames)
        {
            foreach (ParameterMappingViewModel row in Mappings)
                row.IsPointedAt = logicalNames != null
                    && logicalNames.Contains(row.LogicalName, StringComparer.OrdinalIgnoreCase);
        }

        // ─── What the model has ──────────────────────────────────────────────

        private sealed class ScanRequest
        {
            public ParameterMappingViewModel CategoryRow;
            public IReadOnlyList<ParameterMappingViewModel> Rows;
        }

        /// <summary>Revit answers one question at a time.</summary>
        private readonly List<ScanRequest> _waiting = new List<ScanRequest>();
        private bool _isScanning;

        private IReadOnlyList<ParameterMappingViewModel> DeviceRows()
            => Mappings.Where(row => row.Group != ParameterGroup.Panels).ToList();

        private IReadOnlyList<ParameterMappingViewModel> PanelRows()
            => Mappings.Where(row => row.Group == ParameterGroup.Panels && !row.IsCategory).ToList();

        private void ScanAll()
        {
            Scan(Category, DeviceRows());
            ParameterMappingViewModel panels = Mappings.FirstOrDefault(row => row.Group == ParameterGroup.Panels && row.IsCategory);
            if (panels != null) Scan(panels, PanelRows());
        }

        private void Scan(ParameterMappingViewModel categoryRow, IReadOnlyList<ParameterMappingViewModel> rows)
        {
            if (_scan == null) return;
            _waiting.RemoveAll(request => request.CategoryRow == categoryRow);
            _waiting.Add(new ScanRequest { CategoryRow = categoryRow, Rows = rows });
            ScanNext();
        }

        private void ScanNext()
        {
            if (_isScanning || _waiting.Count == 0) return;
            ScanRequest request = _waiting[0];
            _waiting.RemoveAt(0);
            _isScanning = true;
            _scan(request.CategoryRow.RevitParameterName?.Trim() ?? string.Empty,
                scan => Finish(request, scan, null),
                error => Finish(request, null, error));
        }

        private void Finish(ScanRequest request, ParameterScan scan, Exception error)
        {
            _isScanning = false;
            request.CategoryRow.ShowScan(scan, error);
            foreach (ParameterMappingViewModel row in request.Rows) row.ShowScan(scan, error);
            ScanNext();
        }

        // ─── Helpers ─────────────────────────────────────────────────────────

        private ModuleSettings BuildSettings()
        {
            var settings = new ModuleSettings
            {
                ModuleId = _defaults.ModuleId,
                SchemaVersion = _defaults.SchemaVersion,
                Categories = new List<string>(),
                ParameterMappings = new List<ParameterMapping>()
            };

            if (Category.IsChosen)
                settings.Categories.Add(Category.RevitParameterName.Trim());

            foreach (var vm in Mappings)
                settings.ParameterMappings.Add(vm.ToModel());

            return settings;
        }
    }
}
