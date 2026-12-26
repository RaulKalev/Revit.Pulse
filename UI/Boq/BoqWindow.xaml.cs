using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Pulse.Helpers;

namespace Pulse.UI.Boq
{
    /// <summary>
    /// Modeless BOQ window code-behind.
    ///
    /// Responsibilities (beyond what MVVM handles):
    ///   • Build / rebuild DataGrid columns when ViewModel raises <see cref="BoqWindowViewModel.ColumnsChanged"/>.
    ///   • Save settings on window close.
    ///   • Apply GroupStyle so grouped rows render correctly.
    ///
    /// All business logic stays in <see cref="BoqWindowViewModel"/>.
    /// </summary>
    public partial class BoqWindow : Window
    {
        private readonly BoqWindowViewModel _vm;

        public BoqWindow(BoqWindowViewModel viewModel)
        {
            InitializeComponent();
            DialogFrame.Apply(this, canMinimize: true);

            _vm = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            DataContext = _vm;

            // Re-build DataGrid columns whenever the ViewModel says the layout changed.
            _vm.ColumnsChanged += (_, __) => RebuildColumns();

            // Wire parameter picker opener
            _vm.OpenParameterPickerRequested = OpenParameterPicker;

            Loaded  += OnLoaded;
            Closing += OnClosing;
        }

        // ── Window events ─────────────────────────────────────────────────────

        private const string PlacementFile = "boq_window_placement.json";

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            // Restore saved size/position, or centre near the screen centre at a sensible default.
            var p = WindowPlacementService.Load(PlacementFile);
            if (p != null)
            {
                Left   = p.Left;
                Top    = p.Top;
                Width  = Math.Max(p.Width,  MinWidth);
                Height = Math.Max(p.Height, MinHeight);
            }
            else
            {
                Width  = 1100;
                Height = 640;
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            // Build initial columns now that the ViewModel has been initialised.
            RebuildColumns();
        }

        private void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            // Persist position + size (of the normal window, also when it is closed maximized).
            Rect bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            WindowPlacementService.Save(bounds.Left, bounds.Top, bounds.Width, bounds.Height, PlacementFile);

            // Auto-save settings on window close.
            _vm.SaveSettingsCommand?.Execute(null);
        }

        // ── Parameter picker ──────────────────────────────────────────────────

        private void OpenParameterPicker()
        {
            _vm.FetchCategoryParameters(
                revitKeys =>
                {
                    var pickerVm = new BoqParameterPickerViewModel(revitKeys, _vm.AllColumns);
                    pickerVm.OnApplied += (_, __) =>
                    {
                        foreach (var newCol in pickerVm.NewColumns)
                            _vm.AllColumns.Add(newCol);
                        _vm.NotifyPickerApplied();
                    };
                    new BoqParameterPickerWindow(pickerVm) { Owner = this }.ShowDialog();
                },
                _ =>
                {
                    // Fetch failed — open picker with only already-known columns
                    var pickerVm = new BoqParameterPickerViewModel(Array.Empty<string>(), _vm.AllColumns);
                    pickerVm.OnApplied += (s2, e2) =>
                    {
                        foreach (var newCol in pickerVm.NewColumns)
                            _vm.AllColumns.Add(newCol);
                        _vm.NotifyPickerApplied();
                    };
                    new BoqParameterPickerWindow(pickerVm) { Owner = this }.ShowDialog();
                });
        }

        // ── DataGrid column builder ───────────────────────────────────────────

        /// <summary>
        /// Clears all existing DataGrid columns and adds one DataGridTextColumn per
        /// visible column returned by the ViewModel in display order.
        ///
        /// Binding uses the indexer path "[FieldKey]" which resolves against
        /// <see cref="BoqRowViewModel"/>'s string indexer.
        /// </summary>
        private void RebuildColumns()
        {
            if (TheDataGrid == null) return;

            TheDataGrid.Columns.Clear();

            var visible = _vm.GetVisibleColumnsOrdered();
            int displayIndex = 0;

            foreach (var col in visible)
            {
                var column = new DataGridTextColumn
                {
                    Header       = col.Header,
                    Binding      = new Binding($"[{col.FieldKey}]")
                    {
                        Mode = BindingMode.OneWay
                    },
                    IsReadOnly   = true,
                    DisplayIndex = displayIndex++,
                    MinWidth     = 60,
                    Width        = DataGridLength.Auto,
                };

                TheDataGrid.Columns.Add(column);
            }
        }

        // ── Rules ─────────────────────────────────────────────────────────────

        /// <summary>
        /// A rule's own field takes the click, so the list would not select the rule. Select it here, or "Remove" has
        /// nothing to work on.
        /// </summary>
        private void RuleList_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (e.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement((ListBox)sender, source) is ListBoxItem row)
                row.IsSelected = true;
        }
    }
}
