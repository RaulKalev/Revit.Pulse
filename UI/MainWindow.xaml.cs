using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Autodesk.Revit.UI;
using MaterialDesignThemes.Wpf;
using Pulse.Helpers;
using Pulse.UI.Controls;
using Pulse.UI.ViewModels;

namespace Pulse.UI
{
    /// <summary>The pages of the main window, in the order of the sidebar. Names are stored; never rename them.</summary>
    public enum PulsePage
    {
        Topology,
        Capacity,
        Checks,
    }

    /// <summary>
    /// Main Pulse window: sidebar, title area, a page on the left, the live diagram on the right and a status line.
    /// Content is bound to MainViewModel via MVVM; the code here only arranges the window.
    /// </summary>
    public partial class MainWindow : Window
    {
        private const double CompactWidth = 1240;
        private const double SubtitleWidth = 1100;
        /// <summary>From this page width on, details and metrics stand side by side.</summary>
        private const double SideBySideWidth = 700;
        private const double DetailsHeaderHeight = 40;
        private const double DetailsMinHeight = 180;

        /// <summary>True when only the icons of the sidebar are shown.</summary>
        public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(
            nameof(IsCompact), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

        private readonly MainViewModel _viewModel;
        private PulsePage _page = PulsePage.Topology;
        private bool _detailsExpanded = true;
        private double _detailsHeight = 300;

        public bool IsCompact
        {
            get => (bool)GetValue(IsCompactProperty);
            set => SetValue(IsCompactProperty, value);
        }

        /// <summary>Exposes the root ViewModel so the launch command can flush pending ES writes on close.</summary>
        public MainViewModel ViewModel => _viewModel;

        public MainWindow(UIApplication uiApp, string initialModuleId = null)
        {
            InitializeComponent();
            ThemeManager.Attach(this);
            UpdateAppearanceButton();

            _viewModel = new MainViewModel(uiApp, initialModuleId);
            DataContext = _viewModel;
            _viewModel.Initialize(this);
            _viewModel.PageRequested += ShowPage;
            NextStepBar.IsVisibleChanged += (s, e) => TheDiagramPanel.DrawForNewSize();

            SizeChanged  += (s, e) => UpdateLayoutMode();
            StateChanged += (s, e) => DialogFrame.UpdateMaximized(this, RootGrid, MaximizeButton, MaximizeIcon);
            TopologyPage.SizeChanged += (s, e) => UpdateDetailsLayout();
            PreviewKeyDown += OnPreviewKeyDown;
            Loaded  += OnLoaded;
            Closing += OnClosing;
        }

        /// <summary>
        /// The keys people know from other programs: F5 reads the model, Ctrl+F searches, Ctrl+1 to 3 change the page,
        /// Ctrl+Z takes a removal back while the status line offers it, Esc closes an open menu.
        /// </summary>
        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                switch (e.Key)
                {
                    case Key.F:
                        ShowPage(PulsePage.Topology);
                        TheTree.FocusSearch();
                        e.Handled = true;
                        return;
                    case Key.D1: case Key.NumPad1: ShowPage(PulsePage.Topology); e.Handled = true; return;
                    case Key.D2: case Key.NumPad2: ShowPage(PulsePage.Capacity); e.Handled = true; return;
                    case Key.D3: case Key.NumPad3: ShowPage(PulsePage.Checks);   e.Handled = true; return;
                    case Key.Z:
                        // In a text box Ctrl+Z belongs to the text
                        if (Keyboard.FocusedElement is TextBoxBase || !_viewModel.HasUndo) return;
                        _viewModel.UndoCommand.Execute(null);
                        e.Handled = true;
                        return;
                }
                return;
            }

            if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None)
            {
                if (!_viewModel.IsLoading) _viewModel.RefreshCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (e.Key != Key.Escape) return;
            if (SelectionPopup.IsOpen)
            {
                SelectionPopup.IsOpen = false;
                SelectionButton.Focus();
                e.Handled = true;
            }
            else if (TheDiagramPanel.CloseMenus())
            {
                e.Handled = true;
            }
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            var p = WindowPlacementService.Load();
            if (p != null)
            {
                Left   = p.Left;
                Top    = p.Top;
                Width  = Math.Max(p.Width,  MinWidth);
                Height = Math.Max(p.Height, MinHeight);
            }
            else
            {
                // First launch: as large as the design wants, never larger than the screen
                p = new WindowPlacementService.PlacementData();
                Width  = Math.Max(MinWidth,  Math.Min(Width,  SystemParameters.WorkArea.Width  - 40));
                Height = Math.Max(MinHeight, Math.Min(Height, SystemParameters.WorkArea.Height - 40));
            }

            UpdateLayoutMode();
            TheDiagramPanel.RestoreState(p.DiagramPanelWidth, p.DiagramPanelExpanded);
            TheDiagramPanel.PanelStateChanged += () =>
            {
                DiagramSplitter.IsEnabled = TheDiagramPanel.IsExpanded;
                SavePlacement();
            };
            DiagramSplitter.IsEnabled = TheDiagramPanel.IsExpanded;

            _detailsHeight = Math.Max(DetailsMinHeight, p.DetailsPanelHeight);
            ShowDetails(p.DetailsPanelExpanded);
            if (Enum.TryParse(p.LastPage, out PulsePage page) && Enum.IsDefined(typeof(PulsePage), page))
                ShowPage(page);

            // Auto-load data on first open — no need to press Refresh manually.
            _viewModel.RefreshCommand.Execute(null);
        }

        private void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            SavePlacement();
            _viewModel.SaveExpandState();
            _viewModel.FlushPendingAssignments();
        }

        private void SavePlacement()
        {
            if (_detailsExpanded && DetailsRow.ActualHeight >= DetailsMinHeight)
                _detailsHeight = DetailsRow.ActualHeight;

            // A maximized or minimized window keeps the size it goes back to
            Rect bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            if (bounds.IsEmpty) return;

            WindowPlacementService.Save(new WindowPlacementService.PlacementData
            {
                Left                 = bounds.Left,
                Top                  = bounds.Top,
                Width                = bounds.Width,
                Height               = bounds.Height,
                DiagramPanelWidth    = TheDiagramPanel.GetExpandedWidth(),
                DiagramPanelExpanded = TheDiagramPanel.IsExpanded,
                DetailsPanelExpanded = _detailsExpanded,
                DetailsPanelHeight   = _detailsHeight,
                LastPage             = _page.ToString(),
            });
        }

        // ── Pages ─────────────────────────────────────────────────────────

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            // Fires while InitializeComponent is still making the pages
            if (ChecksPage == null) return;
            if (sender == NavTopology) ShowPage(PulsePage.Topology);
            else if (sender == NavCapacity) ShowPage(PulsePage.Capacity);
            else if (sender == NavChecks) ShowPage(PulsePage.Checks);
        }

        private void ShowPage(PulsePage page)
        {
            if (page == _page) return;
            // The new page comes from the direction of travel in the sidebar
            Motion.SetFromY(PageElement(page), page > _page ? 8.0 : -8.0);
            _page = page;

            TopologyPage.Visibility = page == PulsePage.Topology ? Visibility.Visible : Visibility.Collapsed;
            CapacityPage.Visibility = page == PulsePage.Capacity ? Visibility.Visible : Visibility.Collapsed;
            ChecksPage.Visibility   = page == PulsePage.Checks   ? Visibility.Visible : Visibility.Collapsed;

            NavButton(page).IsChecked = true;
            PageTitleText.Text = PageTitle(page);
            PageSubtitleText.Text = PageSubtitle(page);
        }

        private static string PageTitle(PulsePage page)
            => page == PulsePage.Topology ? "Devices" : page.ToString();

        private static string PageSubtitle(PulsePage page)
        {
            switch (page)
            {
                case PulsePage.Capacity: return "Free addresses, current, batteries and cables";
                case PulsePage.Checks:   return "What is wrong, where, and what to do about it";
                default:                 return "Panels, loops, circuits and devices";
            }
        }

        private FrameworkElement PageElement(PulsePage page)
        {
            switch (page)
            {
                case PulsePage.Capacity: return CapacityPage;
                case PulsePage.Checks:   return ChecksPage;
                default:                 return TopologyPage;
            }
        }

        private RadioButton NavButton(PulsePage page)
        {
            switch (page)
            {
                case PulsePage.Capacity: return NavCapacity;
                case PulsePage.Checks:   return NavChecks;
                default:                 return NavTopology;
            }
        }

        // ── What the pages are about ──────────────────────────────────────

        private void WholeSystem_Click(object sender, RoutedEventArgs e)
            => _viewModel.Topology.SelectedNode = null;

        private void SelectionPopup_Click(object sender, RoutedEventArgs e)
            => SelectionPopup.IsOpen = false;

        // ── Details under the tree ────────────────────────────────────────

        private void DetailsToggle_Click(object sender, RoutedEventArgs e)
        {
            ShowDetails(!_detailsExpanded);
            SavePlacement();
        }

        private void ShowDetails(bool expanded)
        {
            if (!expanded && _detailsExpanded && DetailsRow.ActualHeight >= DetailsMinHeight)
                _detailsHeight = DetailsRow.ActualHeight;

            _detailsExpanded = expanded;
            DetailsRow.MinHeight = expanded ? DetailsMinHeight : 0;
            DetailsRow.Height = new GridLength(expanded ? _detailsHeight : DetailsHeaderHeight);
            DetailsBody.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            DetailsSplitter.IsEnabled = expanded;
            DetailsToggleIcon.Kind = expanded ? PackIconKind.ChevronDown : PackIconKind.ChevronUp;
            SetName(DetailsToggle, expanded ? "Hide the details" : "Show the details");
            UpdateDetailsLayout();
        }

        private void DetailsTab_Checked(object sender, RoutedEventArgs e)
        {
            // Fires while InitializeComponent is still making the panels
            if (MetricsPanel == null) return;
            if (!_detailsExpanded) ShowDetails(true);
            else UpdateDetailsLayout();
        }

        /// <summary>Details and metrics side by side when there is room, one of them otherwise.</summary>
        private void UpdateDetailsLayout()
        {
            bool both = TopologyPage.ActualWidth >= SideBySideWidth;
            bool showsMetrics = both || MetricsTab.IsChecked == true;
            bool showsDetails = both || !showsMetrics;

            DetailsTabs.Visibility    = both ? Visibility.Collapsed : Visibility.Visible;
            DetailsHeading.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
            InspectorHost.Visibility  = showsDetails ? Visibility.Visible : Visibility.Collapsed;
            MetricsHost.Visibility    = showsMetrics ? Visibility.Visible : Visibility.Collapsed;
            MetricsHost.BorderThickness = new Thickness(both ? 1 : 0, 0, 0, 0);
            InspectorColumn.Width = new GridLength(showsDetails ? 1 : 0, GridUnitType.Star);
            MetricsColumn.Width   = new GridLength(showsMetrics ? 1 : 0, GridUnitType.Star);

            // The details never push the tree out of the page
            double most = TopologyPage.ActualHeight - 140 - 12;
            if (_detailsExpanded && most > DetailsMinHeight)
                DetailsRow.MaxHeight = most;
        }

        // ── Window ────────────────────────────────────────────────────────

        private void UpdateLayoutMode()
        {
            IsCompact = ActualWidth < CompactWidth;
            SidebarColumn.Width = new GridLength(IsCompact ? 60 : 212);
            PageSubtitleText.Visibility = ActualWidth < SubtitleWidth ? Visibility.Collapsed : Visibility.Visible;
        }

        private void Minimize_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

        private void Maximize_Click(object sender, RoutedEventArgs e) => DialogFrame.ToggleMaximized(this);

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Appearance_Click(object sender, RoutedEventArgs e)
        {
            ThemeManager.IsDarkMode = !ThemeManager.IsDarkMode;
            UpdateAppearanceButton();
        }

        /// <summary>The button says what it does next.</summary>
        private void UpdateAppearanceButton()
        {
            bool isDark = ThemeManager.IsDarkMode;
            AppearanceIcon.Kind = isDark ? PackIconKind.WeatherSunny : PackIconKind.WeatherNight;
            AppearanceText.Text = isDark ? "Light appearance" : "Dark appearance";
        }

        private static void SetName(FrameworkElement element, string name)
        {
            element.ToolTip = name;
            System.Windows.Automation.AutomationProperties.SetName(element, name);
        }
    }
}
