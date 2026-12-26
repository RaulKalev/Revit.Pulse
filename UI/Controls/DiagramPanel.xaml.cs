using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using MaterialDesignThemes.Wpf;
using Microsoft.Win32;
using Pulse.Core.Diagnostics;
using Pulse.Core.Graph.Canvas;
using Pulse.Core.Modules;
using Pulse.Core.Settings;
using Pulse.UI.Services;
using Pulse.UI.ViewModels;

namespace Pulse.UI.Controls
{
    public partial class DiagramPanel : UserControl
    {
        private const double ExpandedWidth  = 560;
        private const double CollapsedWidth = 40;

        // Tracks the user's last expanded width so GridSplitter resizes are preserved
        // across collapse/expand cycles and across sessions.
        private double _expandedWidth = ExpandedWidth;

        private bool _isExpanded  = false;
        private bool _isAnimating = false;

        // ── Zoom ─────────────────────────────────────────────────────────
        private const double ZoomMin  = 0.15;
        private const double ZoomMax  = 6.0;
        private const double ZoomStep = 0.12;   // fractional step per wheel tick
        private double _zoom = 1.0;

        /// <summary>The zoom at which the whole drawing is seen.</summary>
        private double _wholeZoom = 1.0;

        /// <summary>True once the user has zoomed or moved the drawing: from then on it stays where they put it.</summary>
        private bool _isViewMoved;
        private readonly ScaleTransform     _zoomST = new ScaleTransform(1, 1);
        private readonly TranslateTransform _zoomTT = new TranslateTransform(0, 0);

        // ── Pan ──────────────────────────────────────────────────────────
        private bool   _isPanning;
        private Point  _panStart;
        private double _panStartX;
        private double _panStartY;

        // ── Paper bounds (saved by DrawLevels for zoom-to-fit) ────────────
        private double _paperLeft;
        private double _paperTop;
        private double _paperW;
        private double _paperH;
        private bool   _hasPaper;

        // ── Move mode ─────────────────────────────────────────────────────
        private bool      _inMoveMode;
        private LevelInfo _movingLevel;
        private double _pendingMoveElevation;
        private double? _pendingDragY;
        private bool _dragRenderScheduled;
        private string _hoverHitId;

        // Popup target: level name + kind ("line" | "text-above" | "text-below")
        private string _popupTargetLevel;
        private string _popupTargetKind;

        // The level line or name whose menu is open
        private string _highlightKey;

        // ── Retained renderer ─────────────────────────────────────────────
        private readonly DiagramLayoutEngine _layoutEngine = new DiagramLayoutEngine();
        private readonly DiagramVisualHost _visualHost = new DiagramVisualHost();
        private DiagramLayoutSnapshot _layoutSnapshot;
        private DispatcherOperation _scheduledRender;
        private DiagramDirtyLayers _pendingDirtyLayers = DiagramDirtyLayers.None;

        private readonly IConfigurationSnapshotProvider _configurationSnapshots =
            ConfigurationSnapshotProvider.Shared;
        private bool _configurationSubscribed;
        private bool _suppressPaperSelection;

        // Session snapshots used by every redraw until a save/external change invalidates them.
        private IReadOnlyList<CustomSymbolDefinition> _symbolLibrary;
        private DeviceConfigStore _deviceStore = new DeviceConfigStore();

        // Canvas drawing settings (loaded from disk, editable via popup)
        private DiagramCanvasSettings _canvasSettings = new DiagramCanvasSettings();

        public DiagramPanel()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;

            // Apply the zoom transform group to the canvas once on construction.
            var tg = new TransformGroup();
            tg.Children.Add(_zoomST);
            tg.Children.Add(_zoomTT);
            DiagramCanvas.RenderTransform = tg;
            DiagramCanvas.Children.Add(_visualHost);
            LevelPopup.Closed += (_, __) => ClearHighlight();
            LoopPopup.Closed  += (_, __) =>
            {
                if (_currentVm != null) _currentVm.SelectedLoopKey = null;
                UpdateSelectionLayer();
            };
            PanelPopup.Closed += (_, __) =>
            {
                _selectedPanelName = null;
                UpdateSelectionLayer();
            };
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (!_configurationSubscribed)
            {
                _configurationSnapshots.SnapshotChanged += OnConfigurationSnapshotChanged;
                _configurationSubscribed = true;
            }

            ApplyConfigurationSnapshot();
            ApplyState();
            LoadPaperSizes();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            if (_dragRenderScheduled)
            {
                CompositionTarget.Rendering -= OnDragCompositionFrame;
                _dragRenderScheduled = false;
            }
            if (!_configurationSubscribed) return;
            _configurationSnapshots.SnapshotChanged -= OnConfigurationSnapshotChanged;
            _configurationSubscribed = false;
        }

        // ── Toggle ────────────────────────────────────────────────────────

        private void ToggleButton_Click(object sender, RoutedEventArgs e)
        {
            // Snapshot the live column width before collapsing so it is preserved.
            if (_isExpanded && Parent is Grid g)
            {
                int col = Grid.GetColumn(this);
                if (col >= 0 && col < g.ColumnDefinitions.Count)
                    _expandedWidth = g.ColumnDefinitions[col].Width.Value;
            }

            _isExpanded = !_isExpanded;
            ApplyState(animate: true);
            PanelStateChanged?.Invoke();
        }

        /// <summary>Fired whenever the panel is expanded or collapsed, so the host can persist state immediately.</summary>
        public event Action PanelStateChanged;

        /// <summary>Whether the panel is currently expanded.</summary>
        public bool IsExpanded => _isExpanded;

        /// <summary>Restores the width and the open or hidden state of a previous session.</summary>
        public void RestoreState(double savedExpandedWidth, bool expanded)
        {
            if (savedExpandedWidth >= CollapsedWidth + 1)
                _expandedWidth = savedExpandedWidth;
            _isExpanded = expanded;
            ApplyState();
        }

        /// <summary>Returns the current expanded width for persistence (reads live column when expanded).</summary>
        public double GetExpandedWidth()
        {
            if (_isExpanded && Parent is Grid g)
            {
                int col = Grid.GetColumn(this);
                if (col >= 0 && col < g.ColumnDefinitions.Count)
                    return g.ColumnDefinitions[col].Width.Value;
            }
            return _expandedWidth;
        }

        private void ApplyState(bool animate = false)
        {
            if (animate && IsLoaded && !ThemeManager.ReducedMotion && Parent is Grid parentGrid)
            {
                int col = Grid.GetColumn(this);
                if (col >= 0 && col < parentGrid.ColumnDefinitions.Count)
                {
                    var    cd   = parentGrid.ColumnDefinitions[col];
                    double from = _isExpanded ? CollapsedWidth : cd.Width.Value;
                    double to   = _isExpanded ? Math.Max(_expandedWidth, ExpandedMinWidth) : CollapsedWidth;

                    // Show expanded UI immediately so content slides in with the panel.
                    if (_isExpanded)
                        ApplyExpandedVisuals();

                    // Temporarily unlock constraints so the animation can move freely.
                    cd.MinWidth  = CollapsedWidth;
                    cd.MaxWidth  = double.MaxValue;
                    _isAnimating = true;
                    PageHost(parentGrid).SizeChanged -= OnParentGridSizeChanged;

                    var anim = new GridLengthAnimation
                    {
                        From           = new GridLength(from),
                        To             = new GridLength(to),
                        Duration       = new Duration(TimeSpan.FromMilliseconds(180)),
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
                        FillBehavior   = FillBehavior.Stop,
                    };
                    anim.Completed += (s, e) =>
                    {
                        _isAnimating = false;
                        cd.BeginAnimation(ColumnDefinition.WidthProperty, null);
                        SetParentColumnWidth(_isExpanded ? _expandedWidth : CollapsedWidth);
                        if (!_isExpanded)
                            ApplyCollapsedVisuals();
                        else
                            ScheduleFullRender();
                    };
                    cd.BeginAnimation(ColumnDefinition.WidthProperty, anim);
                    return;
                }
            }

            // Non-animated path (RestoreState / initial load).
            SetParentColumnWidth(_isExpanded ? _expandedWidth : CollapsedWidth);
            if (_isExpanded)
            {
                ApplyExpandedVisuals();
                ScheduleFullRender();
            }
            else
            {
                ApplyCollapsedVisuals();
            }
        }

        private void ApplyExpandedVisuals()
        {
            HeaderBorder.Visibility   = Visibility.Visible;
            ToggleHost.Visibility     = Visibility.Visible;
            CanvasBackdrop.Visibility = Visibility.Visible;
            DiagramContent.Visibility = Visibility.Visible;
            CollapsedLabel.Visibility = Visibility.Collapsed;
        }

        private void ApplyCollapsedVisuals()
        {
            HeaderBorder.Visibility   = Visibility.Collapsed;
            ToggleHost.Visibility     = Visibility.Collapsed;
            CanvasBackdrop.Visibility = Visibility.Collapsed;
            DiagramContent.Visibility = Visibility.Collapsed;
            CollapsedLabel.Visibility = Visibility.Visible;
        }

        // Minimum width the remaining columns must keep: the page (456) and the splitter (12).
        private const double LeftBlockReserved = 468;

        // Minimum column width when the panel is expanded.
        private const double ExpandedMinWidth = 480;

        /// <summary>
        /// The element around the grid. A grid whose columns ask for more than there is reports the width it asked for;
        /// the element around it keeps the width there is.
        /// </summary>
        private static FrameworkElement PageHost(Grid parentGrid) => parentGrid.Parent as FrameworkElement ?? parentGrid;

        private static double AvailableWidth(Grid parentGrid) => PageHost(parentGrid).ActualWidth;

        private void SetParentColumnWidth(double width)
        {
            if (Parent is Grid parentGrid)
            {
                int col = Grid.GetColumn(this);
                if (col >= 0 && col < parentGrid.ColumnDefinitions.Count)
                {
                    var cd      = parentGrid.ColumnDefinitions[col];
                    double minW = _isExpanded ? ExpandedMinWidth : CollapsedWidth;
                    double maxW = _isExpanded
                        ? Math.Max(ExpandedMinWidth, AvailableWidth(parentGrid) - LeftBlockReserved)
                        : CollapsedWidth;
                    cd.MinWidth = minW;
                    cd.MaxWidth = maxW;
                    cd.Width    = new GridLength(Math.Max(minW, Math.Min(width, maxW)));
                }

                // Keep MaxWidth (and clamped Width) current whenever the page is resized.
                var host = PageHost(parentGrid);
                host.SizeChanged -= OnParentGridSizeChanged;
                if (_isExpanded)
                    host.SizeChanged += OnParentGridSizeChanged;
            }
        }

        private void OnParentGridSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_isAnimating) return;
            if (!(Parent is Grid parentGrid)) return;
            int col = Grid.GetColumn(this);
            if (col < 0 || col >= parentGrid.ColumnDefinitions.Count) return;
            var cd     = parentGrid.ColumnDefinitions[col];
            double cap = Math.Max(ExpandedMinWidth, AvailableWidth(parentGrid) - LeftBlockReserved);
            cd.MaxWidth = cap;
            // Clamp current width into [ExpandedMinWidth, cap].
            double cur = cd.Width.Value;
            if (cur > cap)
                cd.Width = new GridLength(cap);
            else if (cur < ExpandedMinWidth)
                cd.Width = new GridLength(ExpandedMinWidth);
        }

        // ── DataContext / Levels wiring ───────────────────────────────────

        private DiagramViewModel _currentVm;

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_currentVm != null)
            {
                _currentVm.PropertyChanged -= OnDiagramViewModelPropertyChanged;
            }

            _currentVm = DataContext as DiagramViewModel;

            if (_currentVm != null)
            {
                _currentVm.PropertyChanged += OnDiagramViewModelPropertyChanged;
            }

            ApplyConfigurationSnapshot();

            ScheduleFullRender();
        }

        private void OnDiagramViewModelPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (string.Equals(e.PropertyName, nameof(DiagramViewModel.Scene), StringComparison.Ordinal))
                ScheduleFullRender();
        }

        private void ApplyConfigurationSnapshot()
        {
            ConfigurationSnapshot snapshot = _configurationSnapshots.GetSnapshot();
            _symbolLibrary = BuiltInSymbols.With(snapshot.CustomSymbols);
            _canvasSettings = snapshot.DiagramCanvas;
            _deviceStore = snapshot.DeviceConfig;
        }

        private void OnConfigurationSnapshotChanged(
            object sender,
            ConfigurationSnapshotChangedEventArgs e)
        {
            if ((e.Kind & ConfigurationSnapshotKind.All) == 0) return;

            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, (System.Action)(() =>
            {
                ApplyConfigurationSnapshot();
                LoadPaperSizes();
                ScheduleFullRender();
            }));
        }

        // ── SizeChanged ───────────────────────────────────────────────────
        // Intentionally NOT redrawing on resize — layout is fixed once drawn
        // so elements don't scale/reposition as the panel is resized.
        private void DiagramContent_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateScrollBars();

        /// <summary>
        /// No scrollbars while the drawing fits. Left to themselves they stay after the drawing got smaller, because each of
        /// them takes the room that the other one needs to go.
        /// </summary>
        private void UpdateScrollBars()
        {
            bool fits = !(DiagramCanvas.Width * _wholeZoom > DiagramContent.ActualWidth + 0.5)
                     && !(DiagramCanvas.Height * _wholeZoom > DiagramContent.ActualHeight + 0.5);
            ScrollBarVisibility bars = fits ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
            DiagramScrollViewer.HorizontalScrollBarVisibility = bars;
            DiagramScrollViewer.VerticalScrollBarVisibility = bars;
        }

        /// <summary>Draws the diagram for the room it has now, when something beside it appeared or went away.</summary>
        internal void DrawForNewSize() => ScheduleFullRender();

        // ── Zoom handlers ─────────────────────────────────────────────────

        private void DiagramContent_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            // Always mark handled so the inner ScrollViewer never consumes wheel events.
            e.Handled = true;

            // Mouse position relative to DiagramContent (the viewport)
            Point mouse = e.GetPosition(DiagramContent);

            double oldZoom = _zoom;
            double delta   = e.Delta > 0 ? ZoomStep : -ZoomStep;
            _zoom = Math.Max(Math.Min(ZoomMin, _wholeZoom), Math.Min(ZoomMax, _zoom + _zoom * delta));
            _isViewMoved = true;

            // Zoom towards the cursor:
            // new_translate = mouse - (mouse - old_translate) * (new_zoom / old_zoom)
            double ratio    = _zoom / oldZoom;
            _zoomST.ScaleX  = _zoom;
            _zoomST.ScaleY  = _zoom;
            _visualHost.ShowAtZoom(_zoom);
            _zoomTT.X       = mouse.X - (mouse.X - _zoomTT.X) * ratio;
            _zoomTT.Y       = mouse.Y - (mouse.Y - _zoomTT.Y) * ratio;

            e.Handled = true;
        }

        private void DiagramContent_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Middle)
            {
                // Double-click → fit paper in viewport (or reset to 1:1 if no paper)
                if (e.ClickCount == 2)
                {
                    _isPanning = false;
                    DiagramContent.ReleaseMouseCapture();
                    DiagramContent.Cursor = Cursors.Arrow;

                    FitInView();
                    e.Handled = true;
                    return;
                }

                // Single middle-button press → start panning
                _isPanning  = true;
                _panStart   = e.GetPosition(DiagramContent);
                _panStartX  = _zoomTT.X;
                _panStartY  = _zoomTT.Y;
                DiagramContent.CaptureMouse();
                DiagramContent.Cursor = Cursors.SizeAll;
                e.Handled = true;
            }
        }

        private void FitButton_Click(object sender, RoutedEventArgs e) => FitInView();

        /// <summary>Fits the paper in the view, or the whole drawing when no paper is chosen.</summary>
        private void FitInView()
        {
            if (_hasPaper && _paperW > 0 && _paperH > 0)
            {
                double vw = DiagramContent.ActualWidth;
                double vh = DiagramContent.ActualHeight;
                const double fitPad = 0.90;
                double scale = Math.Min(vw / _paperW, vh / _paperH) * fitPad;
                scale = Math.Max(Math.Min(ZoomMin, _wholeZoom), Math.Min(ZoomMax, scale));
                _isViewMoved   = true;
                _zoom          = scale;
                _zoomST.ScaleX = scale;
                _zoomST.ScaleY = scale;
                _visualHost.ShowAtZoom(_zoom);
                _zoomTT.X      = vw / 2.0 - (_paperLeft + _paperW / 2.0) * scale;
                _zoomTT.Y      = vh / 2.0 - (_paperTop  + _paperH / 2.0) * scale;
            }
            else
            {
                ShowWhole();
                // The pane may have another size than when the drawing was made
                ScheduleFullRender();
            }
        }

        /// <summary>The drawing as it was made for the pane, neither moved nor zoomed.</summary>
        private void ShowWhole()
        {
            _isViewMoved   = false;
            _zoom          = _wholeZoom;
            _zoomST.ScaleX = _wholeZoom;
            _zoomST.ScaleY = _wholeZoom;
            _visualHost.ShowAtZoom(_zoom);
            _zoomTT.X      = 0.0;
            _zoomTT.Y      = 0.0;
        }

        // ── Drawing ───────────────────────────────────────────────────────

        private void ScheduleFullRender()
            => ScheduleRender(DiagramDirtyLayers.All);

        private void ScheduleRender(DiagramDirtyLayers dirtyLayers)
        {
            _pendingDirtyLayers |= dirtyLayers;
            if (_scheduledRender != null
                && _scheduledRender.Status == DispatcherOperationStatus.Pending)
                return;

            _scheduledRender = Dispatcher.BeginInvoke(DispatcherPriority.Loaded,
                new System.Action(() =>
                {
                    DiagramDirtyLayers pending = _pendingDirtyLayers;
                    _pendingDirtyLayers = DiagramDirtyLayers.None;
                    _scheduledRender = null;
                    RenderRetainedDiagram(pending);
                }));
        }

        private void RenderRetainedDiagram(DiagramDirtyLayers dirtyLayers)
        {
            using (PerformanceScope scope = PerformanceTrace.Start("Diagram.Render"))
            {
                if (_currentVm == null || DiagramContent.ActualWidth < 1 || DiagramContent.ActualHeight < 1)
                {
                    _layoutSnapshot = null;
                    _visualHost.SetSnapshot(null, DiagramDirtyLayers.All);
                    return;
                }

                using (PerformanceScope layoutScope = PerformanceTrace.Start("Diagram.Layout"))
                {
                    // The drawing is as large as its symbols need; the layout says at which zoom all of it is seen
                    _layoutSnapshot = _layoutEngine.Build(new DiagramLayoutRequest(
                        _currentVm.Scene,
                        _canvasSettings,
                        _deviceStore?.PaperSizes,
                        _symbolLibrary,
                        DiagramContent.ActualWidth,
                        DiagramContent.ActualHeight));
                    _wholeZoom = _layoutSnapshot.WholeZoom;
                    layoutScope.SetCounter("primitives", _layoutSnapshot.PrimitiveCount);
                    layoutScope.SetCounter("hitRegions", _layoutSnapshot.HitRegions.Count);
                }

                if (!DiagramCanvas.Children.Contains(_visualHost))
                    DiagramCanvas.Children.Add(_visualHost);
                Canvas.SetLeft(_visualHost, 0);
                Canvas.SetTop(_visualHost, 0);
                Panel.SetZIndex(_visualHost, 0);
                DiagramCanvas.Width = _layoutSnapshot.Width;
                DiagramCanvas.Height = _layoutSnapshot.Height;
                UpdateScrollBars();
                _visualHost.SetSnapshot(_layoutSnapshot,
                    dirtyLayers & ~DiagramDirtyLayers.Selection);
                UpdateSelectionLayer();

                _loopSideGroupsCache.Clear();
                foreach (KeyValuePair<string, IReadOnlyList<string>> pair in _layoutSnapshot.LoopSideGroups)
                    _loopSideGroupsCache[pair.Key] = pair.Value.ToList();

                _hasPaper = _layoutSnapshot.PaperBounds.HasValue;
                if (_hasPaper)
                {
                    DiagramRect paper = _layoutSnapshot.PaperBounds.Value;
                    _paperLeft = paper.X;
                    _paperTop = paper.Y;
                    _paperW = paper.Width;
                    _paperH = paper.Height;
                }
                if (!_isViewMoved && _zoom != _wholeZoom) ShowWhole();
                UpdateRestoreButton();

                scope.SetCounter("uiElements", 1);
                scope.SetCounter("diagramPrimitives", _layoutSnapshot.PrimitiveCount);
                scope.SetCounter("indexedVisuals", _visualHost.VisualLayerCount);
                scope.SetCounter("hitTestElements", _layoutSnapshot.HitRegions.Count);
                scope.SetCounter("levels", _currentVm.Scene.Levels.Count);
                scope.SetCounter("panels", _currentVm.Scene.Panels.Count);
            }
        }

        private void UpdateSelectionLayer()
        {
            if (_visualHost == null) return;
            using (PerformanceScope scope = PerformanceTrace.Start("Diagram.SelectionRender"))
            {
                _visualHost.UpdateSelection(_selectedPanelName,
                    _currentVm?.SelectedLoopKey, _highlightKey);
                scope.SetCounter("baseVisuals", _visualHost.VisualLayerCount - 1);
                scope.SetCounter("selectionVisuals", 1);
            }
        }

        // ── Loop popup ────────────────────────────────────────────────────

        private string _popupLoopKey;      // "panelName::loopName" open in LoopPopup
        private string _moveUpTargetKey;   // loopKey one rank above the popup's loop (null if none)
        private string _moveDownTargetKey; // loopKey one rank below the popup's loop (null if none)
        private int    _popupNaturalIdx;
        private int    _moveUpNaturalIdx;
        private int    _moveDownNaturalIdx;
        private bool   _suppressWireChange;

        // Side-group cache rebuilt each DrawLevels: loopKey → sorted list of loopKeys in same group
        private readonly Dictionary<string, List<string>> _loopSideGroupsCache
            = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        private void LoopPopupFlip_Click(object sender, RoutedEventArgs e)
        {
            LoopPopup.IsOpen = false;
            _currentVm?.FlipSelectedLoop();
        }

        private void LoopPopupAddLine_Click(object sender, RoutedEventArgs e)
        {
            _currentVm?.SetRowsOfSelectedLoop(RowsOfPopupLoop() + 1); // act before close so SelectedLoopKey is still set
            LoopPopup.IsOpen = false;
        }

        private void LoopPopupRemoveLine_Click(object sender, RoutedEventArgs e)
        {
            _currentVm?.SetRowsOfSelectedLoop(RowsOfPopupLoop() - 1);
            LoopPopup.IsOpen = false;
        }

        /// <summary>The rows the loop is drawn with. A long loop has more than two before anybody chose a number.</summary>
        private int RowsOfPopupLoop()
        {
            int rows = 0;
            return _popupLoopKey != null && _layoutSnapshot?.LoopRows.TryGetValue(_popupLoopKey, out rows) == true ? rows : 2;
        }

        private void LoopPopupMoveUp_Click(object sender, RoutedEventArgs e)
        {
            if (_currentVm == null || _moveUpTargetKey == null) return;
            _currentVm.SwapLoopRanks(_popupLoopKey, _moveUpTargetKey, _popupNaturalIdx, _moveUpNaturalIdx);
            LoopPopup.IsOpen = false;
        }

        private void LoopPopupMoveDown_Click(object sender, RoutedEventArgs e)
        {
            if (_currentVm == null || _moveDownTargetKey == null) return;
            _currentVm.SwapLoopRanks(_popupLoopKey, _moveDownTargetKey, _popupNaturalIdx, _moveDownNaturalIdx);
            LoopPopup.IsOpen = false;
        }

        private void LoopPopupWireCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressWireChange) return;
            if (!LoopPopup.IsOpen || _currentVm == null || string.IsNullOrEmpty(_popupLoopKey)) return;

            var selected = LoopPopupWireCombo.SelectedItem as string;
            int dbl2 = _popupLoopKey.IndexOf("::", StringComparison.Ordinal);
            string pName = dbl2 >= 0 ? _popupLoopKey.Substring(0, dbl2) : _popupLoopKey;
            string lName = dbl2 >= 0 ? _popupLoopKey.Substring(dbl2 + 2) : _popupLoopKey;

            string wireName = (selected == null || selected == "(None)") ? null : selected;
            _currentVm.SetLoopWire(pName, lName, wireName);
        }

        // ── Level context popup ───────────────────────────────────────────

        private void DiagramContent_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_inMoveMode)
            {
                ExitMoveMode(commit: true);
                e.Handled = true;
            }
        }

        private void DiagramContent_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Middle && _isPanning)
            {
                _isPanning = false;
                DiagramContent.ReleaseMouseCapture();
                DiagramContent.Cursor = Cursors.Arrow;
                e.Handled = true;
            }
        }

        private void DiagramCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            // Commit move mode on any left-click
            if (_inMoveMode)
            {
                ExitMoveMode(commit: true);
                e.Handled = true;
                return;
            }

            if (_currentVm == null) return;

            DiagramHitRegion retainedHit = _layoutSnapshot == null
                ? null
                : _visualHost.HitTestRegion(e.GetPosition(_visualHost));
            string tag = retainedHit?.ActionKey;
            if (string.IsNullOrEmpty(tag)) return;

            // ── Overlay click → select the corresponding Revit element ───
            if (tag.StartsWith("overlay::", StringComparison.Ordinal))
            {
                if (retainedHit?.RevitElementId != null)
                    _currentVm.SelectOverlayElement(retainedHit.RevitElementId.Value);
                e.Handled = true;
                return;
            }

            // ── Panel click → selection layer + editor popup ─────────────
            if (tag.StartsWith("panel::", StringComparison.Ordinal))
            {
                _selectedPanelName = tag.Substring(7);
                UpdateSelectionLayer();
                DiagramRect bounds = retainedHit?.Bounds ?? default(DiagramRect);
                ShowPanelEditPopup(_selectedPanelName,
                    bounds.X + bounds.Width / 2, bounds.Y);
                e.Handled = true;
                return;
            }

            // ── Loop wire click → show loop popup ─────────────────────────
            if (tag.StartsWith("loop::", StringComparison.Ordinal))
            {
                _popupLoopKey = tag.Substring(6); // "panelName::loopName"
                _currentVm.SelectedLoopKey = _popupLoopKey;
                UpdateSelectionLayer();

                int dbl2      = _popupLoopKey.IndexOf("::", StringComparison.Ordinal);
                string pName  = dbl2 >= 0 ? _popupLoopKey.Substring(0, dbl2)  : _popupLoopKey;
                string lName  = dbl2 >= 0 ? _popupLoopKey.Substring(dbl2 + 2) : _popupLoopKey;
                LoopPopupTitle.Text = DiagramLayoutEngine.LoopTitle(lName);

                bool isFlipped = _currentVm.IsLoopFlipped(pName, lName);
                LoopPopupFlipButton.Content = MakeButtonContent(
                    PackIconKind.SwapHorizontal,
                    isFlipped ? "Flip to left side" : "Flip to right side");

                int wires = RowsOfPopupLoop();
                LoopPopupAddLineButton.Content = MakeButtonContent(
                    PackIconKind.Plus,
                    $"Add row ({wires} \u2192 {wires + 1})");
                LoopPopupAddLineButton.IsEnabled = wires < DiagramViewModel.MostRows;
                LoopPopupRemoveLineButton.Content = MakeButtonContent(
                    PackIconKind.Minus,
                    $"Remove row ({wires} \u2192 {wires - 1})");
                LoopPopupRemoveLineButton.Visibility = wires > 2
                    ? Visibility.Visible : Visibility.Collapsed;

                // Move Up / Move Down — look up the sorted side group built by DrawLevels
                _moveUpTargetKey   = null;
                _moveDownTargetKey = null;
                _popupNaturalIdx   = 0;
                _moveUpNaturalIdx  = 0;
                _moveDownNaturalIdx = 0;

                if (_loopSideGroupsCache.TryGetValue(_popupLoopKey, out var group))
                {
                    var panel2    = _currentVm.Panels.FirstOrDefault(p => p.Name == pName);
                    int myPosInGrp = group.IndexOf(_popupLoopKey);
                    _popupNaturalIdx = panel2.LoopInfos != null
                        ? panel2.LoopInfos.ToList().FindIndex(l => l.Name == lName)
                        : 0;

                    if (myPosInGrp > 0) // there is a loop below
                    {
                        _moveDownTargetKey = group[myPosInGrp - 1];
                        string dnName = _moveDownTargetKey.Contains("::") ? _moveDownTargetKey.Substring(_moveDownTargetKey.IndexOf("::")+2) : _moveDownTargetKey;
                        _moveDownNaturalIdx = panel2.LoopInfos != null
                            ? panel2.LoopInfos.ToList().FindIndex(l => l.Name == dnName)
                            : 0;
                    }
                    if (myPosInGrp < group.Count - 1) // there is a loop above
                    {
                        _moveUpTargetKey = group[myPosInGrp + 1];
                        string upName = _moveUpTargetKey.Contains("::") ? _moveUpTargetKey.Substring(_moveUpTargetKey.IndexOf("::")+2) : _moveUpTargetKey;
                        _moveUpNaturalIdx = panel2.LoopInfos != null
                            ? panel2.LoopInfos.ToList().FindIndex(l => l.Name == upName)
                            : 0;
                    }
                }

                LoopPopupMoveUpButton.IsEnabled   = _moveUpTargetKey   != null;
                LoopPopupMoveDownButton.IsEnabled = _moveDownTargetKey != null;
                LoopPopupMoveUpButton.Visibility   = Visibility.Visible;
                LoopPopupMoveDownButton.Visibility = Visibility.Visible;

                // Populate wire combobox
                _suppressWireChange = true;
                var wireNames = new System.Collections.Generic.List<string> { "(None)" };
                wireNames.AddRange(_currentVm.GetAvailableWireNames());
                LoopPopupWireCombo.ItemsSource = wireNames;
                string currentWire = _currentVm.GetLoopWire(pName, lName);
                LoopPopupWireCombo.SelectedItem = string.IsNullOrEmpty(currentWire) ? "(None)" : currentWire;
                LoopPopupWireRow.Visibility = wireNames.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
                _suppressWireChange = false;

                LoopPopup.IsOpen = true;
                e.Handled = true;
                return;
            }

            // ── Level popup (existing) ────────────────────────────────────
            int sep = tag.LastIndexOf('|');
            if (sep < 0) return;

            _popupTargetLevel = tag.Substring(0, sep);
            _popupTargetKind  = tag.Substring(sep + 1); // "line" | "text-above" | "text-below"

            // Highlight the clicked element without rebuilding base layout.
            _highlightKey = tag;
            UpdateSelectionLayer();

            var state = GetStateForKind(_popupTargetLevel, _popupTargetKind);
            ConfigurePopup(_popupTargetLevel, _popupTargetKind, state);
            LevelPopup.IsOpen = true;
            e.Handled = true;
        }

        // ── Highlight ─────────────────────────────────────────────────────

        private void ClearHighlight()
        {
            _highlightKey = null;
            UpdateSelectionLayer();
        }

        private LevelState GetStateForKind(string levelName, string kind)
        {
            switch (kind)
            {
                case "line":       return _currentVm.GetLineState(levelName);
                case "text-above": return _currentVm.GetTextAboveState(levelName);
                default:           return _currentVm.GetTextBelowState(levelName);
            }
        }

        private void SetStateForKind(string levelName, string kind, LevelState state)
        {
            switch (kind)
            {
                case "line":       _currentVm.SetLineState(levelName, state);      break;
                case "text-above": _currentVm.SetTextAboveState(levelName, state); break;
                default:           _currentVm.SetTextBelowState(levelName, state); break;
            }
        }

        private void ConfigurePopup(string levelName, string kind, LevelState state)
        {
            string kindDisplay = kind == "line" ? "Line" : "Text";
            PopupLevelName.Text = $"{levelName} \u2014 {kindDisplay}";

            // Move button only makes sense for line elements
            PopupMoveButton.Visibility = kind == "line" ? Visibility.Visible : Visibility.Collapsed;
            if (kind == "line")
                PopupMoveButton.Content = MakeButtonContent(PackIconKind.ArrowUpDown, "Move");

            switch (state)
            {
                case LevelState.Visible:
                    PopupVisibilityButton.Content    = MakeButtonContent(PackIconKind.EyeOff, "Hide");
                    PopupVisibilityButton.Visibility = Visibility.Visible;
                    PopupDeleteButton.Content        = MakeButtonContent(PackIconKind.TrashCanOutline, "Delete");
                    PopupDeleteButton.Visibility     = Visibility.Visible;
                    break;

                case LevelState.Hidden:
                    PopupVisibilityButton.Content    = MakeButtonContent(PackIconKind.Eye, "Show");
                    PopupVisibilityButton.Visibility = Visibility.Visible;
                    PopupDeleteButton.Content        = MakeButtonContent(PackIconKind.TrashCanOutline, "Delete");
                    PopupDeleteButton.Visibility     = Visibility.Visible;
                    break;

                case LevelState.Deleted:
                    PopupVisibilityButton.Content    = MakeButtonContent(PackIconKind.Restore, "Restore");
                    PopupVisibilityButton.Visibility = Visibility.Visible;
                    PopupDeleteButton.Visibility     = Visibility.Collapsed;
                    break;
            }
        }

        // ── Per-panel diagram settings helpers ──────────────────────────────

        private string _popupPanelName;    // panel name currently open in PanelPopup
        private string _selectedPanelName; // panel whose border is highlighted

        private PanelDiagramSettings GetPanelCfg(string panelName)
        {
            if (_canvasSettings.PanelSettings.TryGetValue(panelName, out var cfg))
                return cfg;
            return new PanelDiagramSettings();
        }

        private void ShowPanelEditPopup(string panelName, double canvasX, double canvasY)
        {
            _popupPanelName = panelName;
            var cfg = GetPanelCfg(panelName);

            PanelPopupTitle.Text    = panelName;
            PanelPopupName.Text     = cfg.Name.Replace("\n", System.Environment.NewLine);
            PanelPopupOutCount.Text = cfg.OutCount.ToString();
            PanelPopupSupply.Text   = cfg.Supply;

            RefreshOutputsPanel(cfg.OutCount, cfg.OutputLabels);

            PanelPopup.IsOpen = true;

            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,
                new Action(() => PanelPopupName.Focus()));
        }

        /// <summary>Rebuilds the per-output label text-boxes inside the popup.</summary>
        private void RefreshOutputsPanel(int count, System.Collections.Generic.List<string> existingLabels = null)
        {
            PanelPopupOutputsPanel.Children.Clear();
            for (int i = 0; i < count; i++)
            {
                var row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Margin      = new Thickness(0, 0, 0, 4)
                };

                var lbl = new TextBlock
                {
                    Text  = $"Out {i + 1}",
                    Style = (Style)FindResource("Type.Label"),
                    Width = 48
                };

                var tb = new TextBox
                {
                    Text   = (existingLabels != null && existingLabels.Count > i)
                             ? existingLabels[i] : string.Empty,
                    Style  = (Style)FindResource("Input.Text"),
                    Height = (double)FindResource("Size.ControlSmall"),
                    Width  = 182
                };
                System.Windows.Automation.AutomationProperties.SetName(tb, $"Output {i + 1} label");

                row.Children.Add(lbl);
                row.Children.Add(tb);
                PanelPopupOutputsPanel.Children.Add(row);
            }
        }

        private void PanelPopupOutDown_Click(object sender, RoutedEventArgs e)
        {
            if (int.TryParse(PanelPopupOutCount.Text, out int v) && v > 0)
            {
                PanelPopupOutCount.Text = (v - 1).ToString();
                RefreshOutputsPanel(v - 1, CurrentOutputLabels());
            }
        }

        private void PanelPopupOutUp_Click(object sender, RoutedEventArgs e)
        {
            if (int.TryParse(PanelPopupOutCount.Text, out int v))
            {
                PanelPopupOutCount.Text = (v + 1).ToString();
                RefreshOutputsPanel(v + 1, CurrentOutputLabels());
            }
        }

        /// <summary>Reads current output label values from the dynamic popup panel.</summary>
        private System.Collections.Generic.List<string> CurrentOutputLabels()
        {
            var list = new System.Collections.Generic.List<string>();
            foreach (FrameworkElement row in PanelPopupOutputsPanel.Children)
            {
                if (row is StackPanel sp)
                    foreach (UIElement child in sp.Children)
                        if (child is TextBox tb)
                            list.Add(tb.Text.Trim());
            }
            return list;
        }

        private void PanelPopupSave_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_popupPanelName)) return;

            string newName = PanelPopupName.Text
                .Replace(System.Environment.NewLine, "\n").TrimEnd();
            string supply = PanelPopupSupply.Text.Trim();
            if (!int.TryParse(PanelPopupOutCount.Text.Trim(), out int newOut) || newOut < 0)
                newOut = GetPanelCfg(_popupPanelName).OutCount;

            _canvasSettings.PanelSettings[_popupPanelName] = new PanelDiagramSettings
            {
                Name         = newName,
                OutCount     = newOut,
                Supply       = supply,
                OutputLabels = CurrentOutputLabels()
            };
            DiagramCanvasSettingsService.Save(_canvasSettings);
            PanelPopup.IsOpen = false;
        }

        private static StackPanel MakeButtonContent(PackIconKind iconKind, string label)
        {
            // Colour and type size come from the button (Button.MenuLine)
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new PackIcon
            {
                Kind              = iconKind,
                Width             = 15,
                Height            = 15,
                VerticalAlignment = VerticalAlignment.Center,
                Margin            = new Thickness(0, 0, 8, 0)
            });
            sp.Children.Add(new TextBlock
            {
                Text              = label,
                VerticalAlignment = VerticalAlignment.Center
            });
            return sp;
        }

        private void PopupVisibility_Click(object sender, RoutedEventArgs e)
        {
            LevelPopup.IsOpen = false;
            if (_currentVm == null || _popupTargetLevel == null) return;

            var cur  = GetStateForKind(_popupTargetLevel, _popupTargetKind);
            var next = cur == LevelState.Visible ? LevelState.Hidden : LevelState.Visible;
            SetStateForKind(_popupTargetLevel, _popupTargetKind, next);

            ScheduleFullRender();
        }

        private void PopupMove_Click(object sender, RoutedEventArgs e)
        {
            LevelPopup.IsOpen = false;
            if (_currentVm == null || _popupTargetLevel == null) return;

            var lev = _currentVm.Levels.FirstOrDefault(l => l.Name == _popupTargetLevel);
            if (lev == null) return;

            _movingLevel      = lev;
            _pendingMoveElevation = lev.Elevation;
            _inMoveMode       = true;
            DiagramContent.Cursor = Cursors.SizeNS;
            DiagramContent.CaptureMouse();
            DiagramContent.Focus();
            _visualHost.UpdateDragFeedback(_layoutSnapshot?.LevelY(lev.Name));
        }

        private void DiagramContent_MouseMove(object sender, MouseEventArgs e)
        {
            // ── Middle-mouse pan ─────────────────────────────────────────
            if (_isPanning)
            {
                Point cur = e.GetPosition(DiagramContent);
                _isViewMoved = true;
                _zoomTT.X = _panStartX + (cur.X - _panStart.X);
                _zoomTT.Y = _panStartY + (cur.Y - _panStart.Y);
                e.Handled = true;
                return;
            }

            if (!_inMoveMode || _movingLevel == null || _layoutSnapshot == null)
            {
                if (_layoutSnapshot != null)
                {
                    DiagramHitRegion hit = _visualHost.HitTestRegion(e.GetPosition(_visualHost));
                    string hitId = hit?.Id;
                    if (!string.Equals(hitId, _hoverHitId, StringComparison.Ordinal))
                    {
                        _hoverHitId = hitId;
                        DiagramContent.Cursor = hit == null ? Cursors.Arrow : Cursors.Hand;
                        DiagramContent.ToolTip = hit?.ToolTip;
                    }
                }
                return;
            }

            // Convert mouse position (DiagramContent space) → canvas space (undo zoom transform)
            Point mouse   = e.GetPosition(DiagramContent);
            double canvasY = (mouse.Y - _zoomTT.Y) / _zoomST.ScaleY;

            // The line on screen stands where the level will be: between its neighbours, and with room for its floor
            DiagramLevelMove move = _layoutSnapshot.MoveLevel(_movingLevel.Name, canvasY);
            if (Math.Abs(move.Elevation - _pendingMoveElevation) < 1e-9) return;
            _pendingMoveElevation = move.Elevation;
            ScheduleDragFeedback(move.Y);
        }

        private void ScheduleDragFeedback(double canvasY)
        {
            _pendingDragY = canvasY;
            if (_dragRenderScheduled) return;
            _dragRenderScheduled = true;
            CompositionTarget.Rendering += OnDragCompositionFrame;
        }

        private void OnDragCompositionFrame(object sender, EventArgs e)
        {
            CompositionTarget.Rendering -= OnDragCompositionFrame;
            _dragRenderScheduled = false;
            if (_inMoveMode)
            {
                using (PerformanceScope scope = PerformanceTrace.Start("Diagram.DragFrame"))
                {
                    _visualHost.UpdateDragFeedback(_pendingDragY);
                    scope.SetCounter("baseVisuals", _visualHost.VisualLayerCount - 1);
                    scope.SetCounter("feedbackVisuals", 1);
                }
            }
        }

        private void DiagramContent_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!_inMoveMode) return;
            if (e.Key == Key.Escape)
            {
                ExitMoveMode(commit: false);
                e.Handled = true;
            }
            else if (e.Key == Key.Return || e.Key == Key.Enter)
            {
                ExitMoveMode(commit: true);
                e.Handled = true;
            }
        }

        private void ExitMoveMode(bool commit)
        {
            if (!_inMoveMode) return;
            _inMoveMode = false;
            if (commit && _movingLevel != null)
            {
                _movingLevel.Elevation = _pendingMoveElevation;
                _currentVm?.PersistLevelElevationOffset(_movingLevel.Name, _movingLevel.Elevation);
            }
            _pendingDragY = null;
            if (_dragRenderScheduled)
            {
                CompositionTarget.Rendering -= OnDragCompositionFrame;
                _dragRenderScheduled = false;
            }
            _visualHost.UpdateDragFeedback(null);
            _movingLevel = null;
            DiagramContent.ReleaseMouseCapture();
            DiagramContent.Cursor = Cursors.Arrow;
            ScheduleFullRender();
        }

        private void PopupDelete_Click(object sender, RoutedEventArgs e)
        {
            LevelPopup.IsOpen = false;
            if (_currentVm == null || _popupTargetLevel == null) return;

            SetStateForKind(_popupTargetLevel, _popupTargetKind, LevelState.Deleted);

            ScheduleFullRender();
        }

        // ── Restore panel ─────────────────────────────────────────────────

        private void UpdateRestoreButton()
        {
            if (_currentVm == null) { RestoreButton.Visibility = Visibility.Collapsed; return; }
            RestoreButton.Visibility = _currentVm.GetNonVisibleItems().Count > 0
                ? Visibility.Visible : Visibility.Collapsed;
        }

        // ── Paper size selector ─────────────────────────────────────────

        private void LoadPaperSizes()
        {
            _suppressPaperSelection = true;
            try
            {
                var sizes = _deviceStore.PaperSizes;
                PaperSizeCombo.ItemsSource = sizes;

                if (!string.IsNullOrEmpty(_canvasSettings.SelectedPaperSizeId))
                    PaperSizeCombo.SelectedValue = _canvasSettings.SelectedPaperSizeId;
                else if (sizes.Count > 0)
                    PaperSizeCombo.SelectedIndex = 0;
            }
            finally
            {
                _suppressPaperSelection = false;
            }
        }

        private void PaperSizeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressPaperSelection) return;
            if (PaperSizeCombo.SelectedItem is PaperSizeConfig selected)
            {
                _canvasSettings.SelectedPaperSizeId = selected.Id;
                DiagramCanvasSettingsService.Save(_canvasSettings);
            }
        }

        // ── Export / print ───────────────────────────────────────────────

        private void ExportPngButton_Click(object sender, RoutedEventArgs e)
        {
            var paper = PaperSizeCombo.SelectedItem as PaperSizeConfig;
            if (!CanExport(paper)) return;

            int dpi = GetSelectedExportDpi();
            var dialog = new SaveFileDialog
            {
                Title = "Export Pulse Diagram to PNG",
                Filter = "PNG Image (*.png)|*.png",
                DefaultExt = ".png",
                AddExtension = true,
                OverwritePrompt = true,
                FileName = $"Pulse_Diagram_{SanitizeFileName(paper.Name)}_{dpi}dpi.png"
            };

            if (dialog.ShowDialog() != true) return;

            try
            {
                DiagramVisualHost sheet = DrawOnPaper(paper, out Rect bounds);
                DiagramExportService.SavePng(sheet, bounds, paper, dpi, Brushes.White, dialog.FileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Diagram export failed.\n\n{ex.Message}",
                    "Pulse — Diagram Export",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void PrintButton_Click(object sender, RoutedEventArgs e)
        {
            var paper = PaperSizeCombo.SelectedItem as PaperSizeConfig;
            if (!CanExport(paper)) return;

            try
            {
                DiagramVisualHost sheet = DrawOnPaper(paper, out Rect bounds);
                DiagramExportService.Print(sheet, bounds, paper, Brushes.White, $"Pulse diagram — {paper.Name}");
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Diagram printing failed.\n\n{ex.Message}",
                    "Pulse — Diagram Print",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private bool CanExport(PaperSizeConfig paper)
        {
            if (paper != null && paper.WidthMm > 0 && paper.HeightMm > 0 && _currentVm != null
                && _currentVm.Scene.Levels.Any(level => level.IncludedInLayout)) return true;
            MessageBox.Show(
                "Choose a paper size first, and refresh when the diagram is empty.",
                "Pulse — Diagram Export",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return false;
        }

        /// <summary>
        /// The diagram as it goes out: black on white in the colours of the drawing, whatever the theme on screen, and on
        /// the paper chosen in the bar even when the diagram on screen is drawn without one.
        /// </summary>
        internal DiagramVisualHost DrawOnPaper(PaperSizeConfig paper, out Rect bounds)
        {
            DiagramLayoutSnapshot layout = new DiagramLayoutEngine().Build(new DiagramLayoutRequest(
                _currentVm.Scene,
                _canvasSettings.OnPaper(paper.Id),
                new[] { paper },
                _symbolLibrary,
                Math.Max(1, DiagramContent.ActualWidth),
                Math.Max(1, DiagramContent.ActualHeight)));
            var host = new DiagramVisualHost { Ink = Brushes.Black, Paper = Brushes.White, IsOnPaper = true };

            // The frame around the paper is for the screen
            host.SetSnapshot(layout, DiagramDirtyLayers.All & ~DiagramDirtyLayers.Background);
            host.Measure(new Size(layout.Width, layout.Height));
            host.Arrange(new Rect(0, 0, layout.Width, layout.Height));

            DiagramRect sheet = layout.PaperBounds.Value;
            bounds = new Rect(sheet.X, sheet.Y, sheet.Width, sheet.Height);
            return host;
        }

        private int GetSelectedExportDpi()
        {
            var item = ExportDpiCombo.SelectedItem as ComboBoxItem;
            return item != null && int.TryParse(item.Tag?.ToString(), out int dpi)
                ? dpi
                : 300;
        }

        private static string SanitizeFileName(string value)
        {
            string result = string.IsNullOrWhiteSpace(value) ? "Diagram" : value;
            foreach (char c in System.IO.Path.GetInvalidFileNameChars())
                result = result.Replace(c, '_');
            return result;
        }

        /// <summary>Closes the menus of the diagram. True when one was open.</summary>
        public bool CloseMenus()
        {
            bool closed = false;
            foreach (var menu in new[] { LoopPopup, PanelPopup, LevelPopup, CanvasSettingsPopup })
            {
                if (!menu.IsOpen) continue;
                menu.IsOpen = false;
                closed = true;
            }
            return closed;
        }

        // ── Canvas settings popup ───────────────────────────────────────

        private void CanvasSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            // Populate textboxes with current values
            TbWireSpacing.Text    = _canvasSettings.WireSpacingPx.ToString("F1",
                System.Globalization.CultureInfo.InvariantCulture);
            TbDeviceSpacing.Text  = _canvasSettings.DeviceSpacingPx.ToString("F1",
                System.Globalization.CultureInfo.InvariantCulture);
            CbShowRepetitions.IsChecked   = _canvasSettings.ShowRepetitions;
            CbShowAddressLabels.IsChecked  = _canvasSettings.ShowAddressLabels;
            CbShowWarnings.IsChecked       = _canvasSettings.ShowWarnings;
            TbLabelOffset.Text             = _canvasSettings.LabelOffsetPx.ToString("F1",
                System.Globalization.CultureInfo.InvariantCulture);
            CanvasSettingsPopup.IsOpen = true;
        }

        private void BtnCanvasSettingsApply_Click(object sender, RoutedEventArgs e)
        {
            if (double.TryParse(TbWireSpacing.Text,
                    System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out double ws) && ws >= 4)
                _canvasSettings.WireSpacingPx = ws;

            if (double.TryParse(TbDeviceSpacing.Text,
                    System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out double ds) && ds >= 0)
                _canvasSettings.DeviceSpacingPx = ds;

            _canvasSettings.ShowRepetitions   = CbShowRepetitions.IsChecked   == true;
            _canvasSettings.ShowAddressLabels  = CbShowAddressLabels.IsChecked == true;
            _canvasSettings.ShowWarnings       = CbShowWarnings.IsChecked      == true;

            if (double.TryParse(TbLabelOffset.Text,
                    System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out double lo) && lo >= 0)
                _canvasSettings.LabelOffsetPx = lo;

            DiagramCanvasSettingsService.Save(_canvasSettings);
            CanvasSettingsPopup.IsOpen = false;
        }

        private void RestoreButton_Click(object sender, RoutedEventArgs e)
        {
            BuildRestoreList();
            RestorePopup.IsOpen = true;
        }

        private void BuildRestoreList()
        {
            RestoreList.Children.Clear();
            if (_currentVm == null) return;

            foreach (var item in _currentVm.GetNonVisibleItems())
            {
                string colorKey = item.State == LevelState.Hidden ? "Status.Warning" : "Status.Error";

                string kindDisplay;
                if (item.Kind == "line")
                    kindDisplay = "Line";
                else if (item.Kind == "text-above")
                    kindDisplay = "Text \u2191";
                else
                    kindDisplay = "Text \u2193";

                var row = new DockPanel { Margin = new Thickness(12, 2, 8, 2) };

                var restoreBtn = new Button
                {
                    Content           = "Restore",
                    Style             = (Style)FindResource("Button.Plain"),
                    VerticalAlignment = VerticalAlignment.Center
                };

                var captured = item;
                restoreBtn.Click += (s, args) =>
                {
                    SetStateForKind(captured.LevelName, captured.Kind, LevelState.Visible);
                    BuildRestoreList();
                    if (_currentVm.GetNonVisibleItems().Count == 0)
                        RestorePopup.IsOpen = false;
                    ScheduleFullRender();
                };

                DockPanel.SetDock(restoreBtn, Dock.Right);
                row.Children.Add(restoreBtn);

                var label = new TextBlock
                {
                    Text              = $"{captured.LevelName} \u2014 {kindDisplay}",
                    FontSize          = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin            = new Thickness(0, 0, 12, 0),
                    TextTrimming      = TextTrimming.CharacterEllipsis,
                    ToolTip           = item.State == LevelState.Hidden ? "Hidden" : "Deleted"
                };
                label.SetResourceReference(TextBlock.ForegroundProperty, colorKey);
                row.Children.Add(label);

                RestoreList.Children.Add(row);
            }
        }
    }
}
