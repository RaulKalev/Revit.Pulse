using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using Pulse.Core.Modules;
using Pulse.Core.Settings;
using Pulse.Modules.FireAlarm;

namespace Pulse.UI.ViewModels
{
    /// <summary>
    /// Represents one unique DeviceType row in the symbol-mapping grid.
    /// All devices of this type in the project share the same symbol assignment.
    /// </summary>
    public class SymbolMappingEntryViewModel : ViewModelBase
    {
        /// <summary>The device type string (e.g. "Smoke Detector").</summary>
        public string DeviceType { get; }

        /// <summary>How many devices of this type exist in the current document.</summary>
        public int Count { get; }

        private string _symbolName;
        /// <summary>Symbol key assigned to every device of this type. Empty = no assignment.</summary>
        public string SymbolName
        {
            get => _symbolName;
            set
            {
                if (_symbolName == value) return;
                _symbolName = value;
                OnPropertyChanged(nameof(SymbolName));
                OnPropertyChanged(nameof(HasSymbol));
                OnPropertyChanged(nameof(Symbol));
            }
        }

        /// <summary>The symbol with this name, for its picture. Null when the library has none.</summary>
        public CustomSymbolDefinition Symbol => _findSymbol?.Invoke(_symbolName);

        private readonly Func<string, CustomSymbolDefinition> _findSymbol;

        /// <summary>Shows the picture again after the symbol was edited.</summary>
        public void ShowSymbolAgain() => OnPropertyChanged(nameof(Symbol));

        /// <summary>True when a symbol has been mapped.</summary>
        public bool HasSymbol => !string.IsNullOrWhiteSpace(_symbolName);

        /// <summary>The family of the devices, for the symbol Pulse suggests.</summary>
        private readonly string _family;

        /// <summary>The symbol Pulse has for this type, or empty.</summary>
        public string SuggestedSymbol { get; private set; }

        /// <summary>Whether a choice of the user was stored when the window opened.</summary>
        public bool HadChoice { get; }

        private string _role;
        /// <summary>
        /// Display name of the <see cref="DeviceRole"/> assigned to this device type.
        /// Empty = no role. "(None)" selected from the dropdown also clears the role.
        /// </summary>
        public string Role
        {
            get => _role;
            set
            {
                string normalised = value == DeviceRoles.NoneDisplayName ? string.Empty : (value ?? string.Empty);
                if (_role == normalised) return;
                _role = normalised;
                OnPropertyChanged(nameof(Role));

                // The role says what the device is, so Pulse's own symbol follows it. A chosen symbol stays
                bool follows = string.Equals(_symbolName, SuggestedSymbol, StringComparison.OrdinalIgnoreCase);
                SuggestedSymbol = DeviceKinds.SymbolFor(DeviceType, _family, DeviceRoles.Parse(normalised)) ?? string.Empty;
                if (follows) SymbolName = SuggestedSymbol;
            }
        }

        public ICommand ClearSymbolCommand { get; }

        /// <param name="initialSymbol">The stored choice: empty when the user took the symbol away, null for none.</param>
        public SymbolMappingEntryViewModel(string deviceType, int count, string initialSymbol,
            DeviceRole initialRole = DeviceRole.None, string family = null,
            Func<string, CustomSymbolDefinition> findSymbol = null)
        {
            _findSymbol = findSymbol;
            DeviceType  = deviceType    ?? string.Empty;
            Count       = count;
            _family     = family;
            HadChoice   = initialSymbol != null;
            SuggestedSymbol = DeviceKinds.SymbolFor(DeviceType, family, initialRole) ?? string.Empty;
            _symbolName = initialSymbol ?? SuggestedSymbol;
            _role       = DeviceRoles.DisplayName(initialRole);

            ClearSymbolCommand = new RelayCommand(_ => SymbolName = string.Empty);
        }
    }

    /// <summary>
    /// ViewModel for the Symbol Mapping popup window.
    /// Shows one row per unique DeviceType found in the current document.
    /// Mappings are keyed by DeviceType and persisted to Extensible Storage.
    /// </summary>
    public class SymbolMappingViewModel : ViewModelBase
    {
        private readonly List<SymbolMappingEntryViewModel> _allEntries
            = new List<SymbolMappingEntryViewModel>();

        /// <summary>Full definitions from the custom symbol library (not just names).</summary>
        private readonly List<CustomSymbolDefinition> _symbolLibrary
            = new List<CustomSymbolDefinition>();

        /// <summary>Filtered rows shown in the grid.</summary>
        public ObservableCollection<SymbolMappingEntryViewModel> FilteredEntries { get; }
            = new ObservableCollection<SymbolMappingEntryViewModel>();

        /// <summary>
        /// Available symbol names for the ComboBox dropdown, sourced from the custom symbol library.
        /// Users can also type freely if no matching symbol exists.
        /// </summary>
        public ObservableCollection<string> AvailableSymbols { get; }
            = new ObservableCollection<string>();

        /// <summary>
        /// Role display names for the Role ComboBox dropdown (fixed list,
        /// starting with "(None)" to clear an assignment).
        /// </summary>
        public IReadOnlyList<string> AvailableRoles => DeviceRoles.AllDisplayNames;

        private string _searchText = string.Empty;
        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetField(ref _searchText, value))
                    ApplyFilter();
            }
        }

        private int _mappedCount;
        public int MappedCount
        {
            get => _mappedCount;
            set => SetField(ref _mappedCount, value);
        }

        public int TotalCount => _allEntries.Count;

        /// <summary>Every device type has a symbol.</summary>
        public bool IsAllMapped => TotalCount > 0 && MappedCount == TotalCount;

        // ─── Events ──────────────────────────────────────────────────────────

        /// <summary>Raised on Save. Carries deviceType → symbol dictionary.</summary>
        public event Action<Dictionary<string, string>> Saved;

        /// <summary>Raised on Cancel/Close.</summary>
        public event Action Cancelled;

        /// <summary>
        /// Raised when the user clicks the "+ New Symbol" button.
        /// The caller (Window code-behind or MainViewModel) should open the designer and,
        /// on success, call <see cref="AddSymbolToLibrary"/> with the new definition.
        /// </summary>
        public event Action NewSymbolRequested;

        /// <summary>
        /// Raised when the user clicks the edit (pencil) button on a symbol row.
        /// Carries the full definition so the caller can open the designer pre-populated.
        /// </summary>
        public event Action<CustomSymbolDefinition> EditSymbolRequested;

        // ─── Commands ────────────────────────────────────────────────────────
        public ICommand SaveCommand            { get; }
        public ICommand CancelCommand          { get; }
        public ICommand ClearAllCommand        { get; }
        public ICommand CreateNewSymbolCommand { get; }
        /// <summary>Parameterised by symbol name (string). Fires <see cref="EditSymbolRequested"/> with the matching definition.</summary>
        public ICommand EditSymbolCommand      { get; }

        // ─── Constructor ─────────────────────────────────────────────────────

        /// <param name="data">Current module data. May be null before first Refresh.</param>
        /// <param name="existingMappings">Previously saved mappings: deviceType → symbol.</param>
        /// <param name="symbolLibrary">Custom symbol definitions to populate the dropdown.</param>
        /// <param name="existingRoles">Previously saved role assignments: deviceType → role.</param>
        public SymbolMappingViewModel(
            ModuleData data,
            Dictionary<string, string> existingMappings,
            IEnumerable<CustomSymbolDefinition> symbolLibrary = null,
            IReadOnlyDictionary<string, DeviceRole> existingRoles = null)
        {
            if (existingMappings == null)
                existingMappings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (data != null)
            {
                var fa = data.GetPayload<FireAlarmPayload>();
                // Group devices by DeviceType, sorted alphabetically
                var groups = (fa?.Devices ?? new System.Collections.Generic.List<Pulse.Core.SystemModel.AddressableDevice>())
                    .GroupBy(
                        d => DeviceRoles.NormalizeType(d.DeviceType),
                        StringComparer.OrdinalIgnoreCase)
                    .OrderBy(g => g.Key);

                foreach (var group in groups)
                {
                    existingMappings.TryGetValue(group.Key, out var existingSymbol);
                    var role = DeviceRole.None;
                    existingRoles?.TryGetValue(group.Key, out role);
                    group.First().Properties.TryGetValue("_FamilyName", out string family);
                    _allEntries.Add(new SymbolMappingEntryViewModel(group.Key, group.Count(), existingSymbol, role, family, FindSymbol));
                }
            }

            // Populate symbol dropdown from library
            if (symbolLibrary != null)
            {
                foreach (var sym in symbolLibrary.OrderBy(s => s.Name))
                {
                    _symbolLibrary.Add(sym);
                    AvailableSymbols.Add(sym.Name);
                }
            }

            // The count follows every choice, not only what the search shows
            foreach (var entry in _allEntries)
                entry.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName == nameof(SymbolMappingEntryViewModel.HasSymbol)) RefreshMappedCount();
                };

            ApplyFilter();
            RefreshMappedCount();

            SaveCommand   = new RelayCommand(_ => Saved?.Invoke(GetMappings()));
            CancelCommand = new RelayCommand(_ => Cancelled?.Invoke());
            ClearAllCommand = new RelayCommand(_ =>
            {
                _cleared = _allEntries.Where(e => e.HasSymbol).ToDictionary(e => e, e => e.SymbolName);
                foreach (var e in _allEntries)
                    e.SymbolName = string.Empty;
                OnPropertyChanged(nameof(CanUndoClear));
            }, _ => MappedCount > 0);
            UndoClearCommand = new RelayCommand(_ =>
            {
                foreach (var pair in _cleared)
                    if (!pair.Key.HasSymbol) pair.Key.SymbolName = pair.Value;
                _cleared.Clear();
                OnPropertyChanged(nameof(CanUndoClear));
            });
            CreateNewSymbolCommand = new RelayCommand(_ => NewSymbolRequested?.Invoke());
            EditSymbolCommand = new RelayCommand(
                p =>
                {
                    var name = p as string;
                    if (string.IsNullOrEmpty(name)) return;
                    var def = FindSymbol(name);
                    if (def != null) EditSymbolRequested?.Invoke(def);
                },
                p => p is string s && !string.IsNullOrEmpty(s));
        }

        /// <summary>
        /// Called after the user successfully creates a symbol in the designer.
        /// Adds the name to the dropdown so they can immediately assign it.
        /// </summary>
        public void AddSymbolToLibrary(CustomSymbolDefinition definition)
        {
            if (definition == null || string.IsNullOrWhiteSpace(definition.Name)) return;
            _symbolLibrary.RemoveAll(s => s.Id == definition.Id);
            _symbolLibrary.Add(definition);
            if (!AvailableSymbols.Contains(definition.Name))
                AvailableSymbols.Add(definition.Name);
            foreach (var entry in _allEntries) entry.ShowSymbolAgain();
        }

        private CustomSymbolDefinition FindSymbol(string name)
            => string.IsNullOrWhiteSpace(name)
                ? null
                : _symbolLibrary.FirstOrDefault(s => string.Equals(s.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Replaces an existing symbol definition in the library (used after editing).
        /// Updates the dropdown and any row that was assigned the old name.
        /// </summary>
        public void ReplaceSymbolInLibrary(CustomSymbolDefinition oldDef, CustomSymbolDefinition newDef)
        {
            if (oldDef == null || newDef == null) return;

            // Update backing library list
            var idx = _symbolLibrary.FindIndex(s => s.Id == oldDef.Id);
            if (idx >= 0) _symbolLibrary[idx] = newDef;
            else          _symbolLibrary.Add(newDef);

            // Sync the dropdown: replace the old name with the new one
            bool nameChanged = !string.Equals(oldDef.Name, newDef.Name, StringComparison.OrdinalIgnoreCase);
            int nameIdx = AvailableSymbols.IndexOf(oldDef.Name);
            if (nameIdx >= 0)
            {
                if (nameChanged) AvailableSymbols[nameIdx] = newDef.Name;
            }
            else if (!AvailableSymbols.Contains(newDef.Name))
            {
                AvailableSymbols.Add(newDef.Name);
            }

            // Re-point any row that had the old name
            if (nameChanged)
            {
                foreach (var e in _allEntries)
                {
                    if (string.Equals(e.SymbolName, oldDef.Name, StringComparison.OrdinalIgnoreCase))
                        e.SymbolName = newDef.Name;
                }
            }
            foreach (var entry in _allEntries) entry.ShowSymbolAgain();
        }

        // ─── Clear all ───────────────────────────────────────────────────────

        private Dictionary<SymbolMappingEntryViewModel, string> _cleared =
            new Dictionary<SymbolMappingEntryViewModel, string>();

        public ICommand UndoClearCommand { get; }

        /// <summary>True after Clear all, until its Undo is used.</summary>
        public bool CanUndoClear => _cleared.Count > 0;

        // ─── Helpers ─────────────────────────────────────────────────────────

        private void ApplyFilter()
        {
            FilteredEntries.Clear();
            var query = (_searchText ?? "").Trim();
            foreach (var entry in _allEntries)
            {
                if (string.IsNullOrEmpty(query) || MatchesFilter(entry, query))
                    FilteredEntries.Add(entry);
            }
            RefreshMappedCount();
        }

        private static bool MatchesFilter(SymbolMappingEntryViewModel entry, string query)
        {
            return ContainsIgnoreCase(entry.DeviceType, query)
                || ContainsIgnoreCase(entry.SymbolName, query)
                || ContainsIgnoreCase(entry.Role, query);
        }

        private static bool ContainsIgnoreCase(string source, string value)
            => source != null && source.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;

        private void RefreshMappedCount()
        {
            MappedCount = _allEntries.Count(e => !string.IsNullOrWhiteSpace(e.SymbolName));
            OnPropertyChanged(nameof(TotalCount));
            OnPropertyChanged(nameof(IsAllMapped));
        }

        /// <summary>
        /// The choices to store. Pulse's own symbol is not one: it goes on following the role and the name of the type. A
        /// symbol of Pulse the user took away is stored as empty, so that it stays away.
        /// </summary>
        private Dictionary<string, string> GetMappings()
        {
            RefreshMappedCount();
            return _allEntries
                .Where(e => e.HadChoice && e.HasSymbol
                    || !string.Equals((e.SymbolName ?? string.Empty).Trim(), e.SuggestedSymbol, StringComparison.OrdinalIgnoreCase))
                .ToDictionary(
                    e => e.DeviceType,
                    e => (e.SymbolName ?? string.Empty).Trim(),
                    StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Device-type → role assignments as currently edited in the grid.
        /// Only entries with an assigned role are returned. The Saved handler
        /// queries this alongside the symbol mappings carried by the event.
        /// </summary>
        public Dictionary<string, DeviceRole> GetRoleMappings()
        {
            var result = new Dictionary<string, DeviceRole>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in _allEntries)
            {
                var role = DeviceRoles.Parse(e.Role);
                if (role != DeviceRole.None)
                    result[e.DeviceType] = role;
            }
            return result;
        }
    }
}
