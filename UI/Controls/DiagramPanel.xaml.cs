using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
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
        private const double MarginTop      = 16;
        private const double MarginBottom   = 16;

        private bool _isExpanded  = false;
        private bool _isAnimating = false;

        // ── Zoom ─────────────────────────────────────────────────────────
        private const double ZoomMin  = 0.15;
        private const double ZoomMax  = 6.0;
        private const double ZoomStep = 0.12;   // fractional step per wheel tick
        private double _zoom = 1.0;

        /// <summary>The zoom at which the whole drawing is seen. Less than 1 when panels stand side by side.</summary>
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
        private double    _moveOriginalElev;
        // Cached after each DrawLevels — used by Move mouse handler
        private double _drawMinElev;
        private double _drawRange;
        private double _drawDrawH;
        private double _drawOriginY;
        private double _pendingMoveElevation;
        private double? _pendingDragY;
        private bool _dragRenderScheduled;
        private string _hoverHitId;

        // Popup target: level name + kind ("line" | "text-above" | "text-below")
        private string _popupTargetLevel;
        private string _popupTargetKind;

        // Tracks visual elements by tag for highlighting
        private readonly Dictionary<string, FrameworkElement> _visualElements =
            new Dictionary<string, FrameworkElement>();
        private FrameworkElement _selectedVisual;
        private Brush            _selectedOriginalBrush;
        private string           _highlightKey;

        // ── Retained renderer ─────────────────────────────────────────────
        // The legacy renderer remains available as a temporary parity fallback.
        private static readonly bool UseLegacyRenderer = false;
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

        // ── Repetition compression ────────────────────────────────────────

        private struct WireSlot
        {
            public bool   IsDots;        // true = ··· placeholder
            public string DeviceType;    // meaningful when IsDots == false
            public int    AddressIndex;  // index into loopInfo.DeviceAddresses / DeviceTypesByAddress
        }

        /// <summary>
        /// Compresses a wire row of <paramref name="count"/> raw device types (starting at
        /// <paramref name="offset"/> in <paramref name="allTypes"/>) into a slot list.
        /// Runs of 4+ consecutive identical types are collapsed to: first + dots + last.
        /// </summary>
        private static List<WireSlot> BuildCompressedRow(
            IReadOnlyList<string> allTypes, int offset, int count)
        {
            var raw = new string[count];
            for (int i = 0; i < count; i++)
                raw[i] = (offset + i < allTypes.Count) ? allTypes[offset + i] : null;

            var result = new List<WireSlot>(count);
            int j = 0;
            while (j < count)
            {
                string type     = raw[j];
                int    runStart = j;
                // Advance while same type (null == null is OK for string ==)
                while (j < count && raw[j] == type) j++;
                int runLen = j - runStart;

                if (runLen >= 4)
                {
                    result.Add(new WireSlot { DeviceType = raw[runStart], AddressIndex = offset + runStart }); // first
                    result.Add(new WireSlot { IsDots     = true,          AddressIndex = -1 });                // ···
                    result.Add(new WireSlot { DeviceType = raw[j - 1],   AddressIndex = offset + j - 1 });    // last
                }
                else
                {
                    for (int k = runStart; k < j; k++)
                        result.Add(new WireSlot { DeviceType = raw[k], AddressIndex = offset + k });
                }
            }
            return result;
        }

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
                _currentVm.PropertyChanged            -= OnDiagramViewModelPropertyChanged;
                _currentVm.FlipStateChanged           = null;
            }

            _currentVm = DataContext as DiagramViewModel;

            if (_currentVm != null)
            {
                _currentVm.PropertyChanged            += OnDiagramViewModelPropertyChanged;
                _currentVm.FlipStateChanged           = ScheduleFullRender;
            }

            ApplyConfigurationSnapshot();

            ScheduleFullRender();
        }

        private void OnLevelsChanged(object sender, NotifyCollectionChangedEventArgs e)
            => ScheduleFullRender();

        private void OnDiagramViewModelPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (string.Equals(e.PropertyName, nameof(DiagramViewModel.Scene), StringComparison.Ordinal))
                ScheduleFullRender();
        }

        private void ApplyConfigurationSnapshot()
        {
            ConfigurationSnapshot snapshot = _configurationSnapshots.GetSnapshot();
            _symbolLibrary = snapshot.CustomSymbols;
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
            if (!Keyboard.IsKeyDown(Key.LeftCtrl) && !Keyboard.IsKeyDown(Key.RightCtrl)) return;

            // Mouse position relative to DiagramContent (the viewport)
            Point mouse = e.GetPosition(DiagramContent);

            double oldZoom = _zoom;
            double delta   = e.Delta > 0 ? ZoomStep : -ZoomStep;
            _zoom = Math.Max(ZoomMin, Math.Min(ZoomMax, _zoom + _zoom * delta));
            _isViewMoved = true;

            // Zoom towards the cursor:
            // new_translate = mouse - (mouse - old_translate) * (new_zoom / old_zoom)
            double ratio    = _zoom / oldZoom;
            _zoomST.ScaleX  = _zoom;
            _zoomST.ScaleY  = _zoom;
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
                scale = Math.Max(ZoomMin, Math.Min(ZoomMax, scale));
                _isViewMoved   = true;
                _zoom          = scale;
                _zoomST.ScaleX = scale;
                _zoomST.ScaleY = scale;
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
            _zoomTT.X      = 0.0;
            _zoomTT.Y      = 0.0;
        }

        /// <summary>Smaller than this the names cannot be read any more: then the drawing is scrolled.</summary>
        private const double SmallestWholeZoom = 0.6;

        private bool HasPaperSize()
        {
            string id = _canvasSettings?.SelectedPaperSizeId;
            return !string.IsNullOrEmpty(id)
                && _deviceStore?.PaperSizes?.Any(paper => paper.Id == id && paper.WidthMm > 0 && paper.HeightMm > 0) == true;
        }

        // ── Drawing ───────────────────────────────────────────────────────

        private void DrawLevels()
        {
            if (!UseLegacyRenderer)
            {
                RenderRetainedDiagram(DiagramDirtyLayers.All);
                return;
            }

            using (PerformanceScope scope = PerformanceTrace.Start("Diagram.Render"))
            {
                DrawLevelsCore();
                scope.SetCounter("uiElements", DiagramCanvas.Children.Count);
                scope.SetCounter("diagramPrimitives", DiagramCanvas.Children.Count);
                scope.SetCounter("indexedVisuals", _visualElements.Count);
                scope.SetCounter("levels", _currentVm?.Levels?.Count ?? 0);
                scope.SetCounter("panels", _currentVm?.Panels?.Count ?? 0);
                if (scope.IsEnabled)
                    scope.SetCounter("hitTestElements", DiagramCanvas.Children
                        .OfType<UIElement>()
                        .Count(element => element.IsHitTestVisible));
            }
        }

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
                    // Panels side by side need more width than the pane has. The drawing is made for the zoom at which it
                    // is seen whole, so that it still fills the height
                    double needed = DiagramLayoutEngine.WidthNeeded(_currentVm.Scene);
                    _wholeZoom = needed > DiagramContent.ActualWidth && !HasPaperSize()
                        ? Math.Max(SmallestWholeZoom, DiagramContent.ActualWidth / needed)
                        : 1.0;
                    var request = new DiagramLayoutRequest(
                        _currentVm.Scene,
                        _canvasSettings,
                        _deviceStore?.PaperSizes,
                        _symbolLibrary,
                        DiagramContent.ActualWidth / _wholeZoom,
                        DiagramContent.ActualHeight / _wholeZoom);
                    _layoutSnapshot = _layoutEngine.Build(request);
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
                _drawMinElev = _layoutSnapshot.MinimumElevation;
                _drawRange = _layoutSnapshot.ElevationRange;
                _drawDrawH = _layoutSnapshot.DrawHeight;
                _drawOriginY = _layoutSnapshot.DrawTop;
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
            if (UseLegacyRenderer || _visualHost == null) return;
            using (PerformanceScope scope = PerformanceTrace.Start("Diagram.SelectionRender"))
            {
                _visualHost.UpdateSelection(_selectedPanelName,
                    _currentVm?.SelectedLoopKey, _highlightKey);
                scope.SetCounter("baseVisuals", _visualHost.VisualLayerCount - 1);
                scope.SetCounter("selectionVisuals", 1);
            }
        }

        private void DrawLevelsCore()
        {
            ClearHighlight();
            _visualElements.Clear();
            DiagramCanvas.Children.Clear();

            if (_currentVm == null || _currentVm.Levels.Count == 0) return;

            double w = DiagramContent.ActualWidth;
            double h = DiagramContent.ActualHeight;

            // Reset side-group cache each full redraw
            _loopSideGroupsCache.Clear();
            if (w < 1 || h < 1) return;

            DiagramCanvas.Height = h;

            var allLevels = _currentVm.Levels.OrderBy(l => l.Elevation).ToList();
            var panelOverlayBounds = new Dictionary<string, Rect>(StringComparer.OrdinalIgnoreCase);
            var loopOverlayAnchors = new Dictionary<string, System.Windows.Point>(StringComparer.OrdinalIgnoreCase);

            // Levels with a Deleted line are excluded from the Y-range.
            var rangeLevels = allLevels
                .Where(l => _currentVm.GetLineState(l.Name) != LevelState.Deleted)
                .ToList();

            if (rangeLevels.Count == 0) return;

            double minElev = rangeLevels.First().Elevation;
            double maxElev = rangeLevels.Last().Elevation;
            double range   = maxElev - minElev;
            if (range < 0.001) range = 1.0;

            // ── 1. Paper bounds — computed first, define the drawing coordinate system ─────────────
            // The paper fits the viewport at fitFactor preserving aspect ratio.
            // All content (level lines, panels, devices) is confined to the paper's inner margin.
            const double paperPad  = 10.0;
            var selPaper   = string.IsNullOrEmpty(_canvasSettings.SelectedPaperSizeId)
                                 ? null
                                 : _deviceStore.PaperSizes
                                             .FirstOrDefault(p => p.Id == _canvasSettings.SelectedPaperSizeId);
            bool   hasPaper      = selPaper != null && selPaper.WidthMm > 0 && selPaper.HeightMm > 0;
            _hasPaper = hasPaper;
            double pLeft = 0, pTop = 0, pW = 0, pH = 0, paperScale = 0;
            double marginLeftPx = 0, marginTopPx = 0, marginRightPx = 0, marginBottomPx = 0;
            if (hasPaper)
            {
                double availW  = w - 2 * paperPad;
                double availH  = h - 2 * paperPad;
                // Anchor the px/mm scale to A4 landscape (297×210 mm) filling 85% of the
                // viewport.  Every other paper size uses the SAME scale, so A3 (420×297)
                // renders 41% larger than A4, A2 another 41% above that, etc.
                const double anchorW   = 297.0;   // A4 landscape width mm
                const double anchorH   = 210.0;   // A4 landscape height mm
                const double anchorFit = 0.85;
                paperScale       = Math.Min(availW * anchorFit / anchorW,
                                            availH * anchorFit / anchorH);
                pW               = selPaper.WidthMm  * paperScale;
                pH               = selPaper.HeightMm * paperScale;
                pLeft            = paperPad + (availW - pW) / 2.0;
                pTop             = paperPad + (availH - pH) / 2.0;
                _paperLeft = pLeft; _paperTop = pTop; _paperW = pW; _paperH = pH;
                marginLeftPx     = selPaper.MarginLeftMm   * paperScale;
                marginTopPx      = selPaper.MarginTopMm    * paperScale;
                marginRightPx    = selPaper.MarginRightMm  * paperScale;
                marginBottomPx   = selPaper.MarginBottomMm * paperScale;
            }

            // Effective drawing bounds — level lines and panels must stay within these.
            double drawLeft   = hasPaper ? pLeft + marginLeftPx   : 8.0;
            double drawTop    = hasPaper ? pTop  + marginTopPx    : MarginTop;
            double drawBottom = hasPaper ? pTop  + pH - marginBottomPx : h - MarginBottom;
            double drawH      = drawBottom - drawTop;

            // ── 2. Pre-pass: compute required canvas width ─────────────────────────────────────────
            // Panels are centred within the drawing area; right-flipped loops may extend beyond it.
            double effectiveW  = hasPaper ? pW - marginLeftPx - marginRightPx : w - drawLeft - 8.0;
            double laneCenterX = drawLeft + effectiveW / 2.0;
            double totalW      = hasPaper ? pLeft + pW + pLeft : w;
            // Pre-estimated right bound used inside the pre-pass (drawRight is declared after this loop).
            double drawRightPre = hasPaper ? pLeft + pW - marginRightPx : totalW - 4.0;
            foreach (var panelPre in _currentVm.Panels)
            {
                if (!panelPre.Elevation.HasValue) continue;
                int lcPre = Math.Min(
                    panelPre.ConfigLoopCount > 0 ? panelPre.ConfigLoopCount : panelPre.LoopInfos.Count,
                    16);
                if (lcPre == 0) continue;
                const double lsWPre  = 200.0 - 26.0; // leftSecW
                double slWPre  = lsWPre / lcPre;
                double rLPre   = laneCenterX - 100.0;
                for (int liPre = 0; liPre < Math.Min(panelPre.LoopInfos.Count, lcPre); liPre++)
                {
                    var infPre = panelPre.LoopInfos[liPre];
                    if (infPre.Levels == null || infPre.Levels.Count == 0) continue;
                    bool flPre  = _currentVm.IsLoopFlipped(panelPre.Name, infPre.Name);
                    if (!flPre) continue;  // left-extending loops never widen the canvas
                    int  totPre = infPre.DeviceTypesByAddress.Count;
                    if (totPre == 0) continue;
                    int  wcPre  = _currentVm.GetLoopWireCount(panelPre.Name, infPre.Name);
                    int  mprPre = (int)Math.Ceiling((double)totPre / wcPre);
                    double lxPre = rLPre + slWPre * (liPre + 0.5);
                    double dsPre = (_canvasSettings.DeviceSpacingPx > 0)
                        ? _canvasSettings.DeviceSpacingPx
                        : (mprPre > 0 ? (drawRightPre - lxPre) / (mprPre + 1) : drawRightPre - lxPre);
                    // When wireCount > 2 there are inner rows whose devices reach col maxPerRow+1,
                    // so the far connector must sit one column further out at maxPerRow+2.
                    int extraColPre = wcPre > 2 ? 1 : 0;
                    double fePre   = lxPre + dsPre * (mprPre + 1 + extraColPre);
                    totalW = Math.Max(totalW, fePre + 10.0);
                }
            }
            DiagramCanvas.Width = totalW;

            // Final right draw-bound — no-paper follows expanded totalW; paper bound is fixed.
            double drawRight = hasPaper ? pLeft + pW - marginRightPx : totalW - 4.0;
            effectiveW       = drawRight - drawLeft;

            // ── 3. Paper border ──────────────────────────────────────────────────────────────────────
            if (hasPaper)
            {
                var paperBorder = new System.Windows.Shapes.Rectangle
                {
                    Width            = pW,
                    Height           = pH,
                    Stroke           = new SolidColorBrush(Color.FromArgb(0x55, 0xBB, 0xBB, 0xBB)),
                    StrokeThickness  = 1.0,
                    StrokeDashArray  = new DoubleCollection { 6, 4 },
                    Fill             = Brushes.Transparent,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(paperBorder, pLeft);
                Canvas.SetTop(paperBorder, pTop);
                DiagramCanvas.Children.Add(paperBorder);

                var paperLabel = new TextBlock
                {
                    Text             = selPaper.Name,
                    FontSize         = 8,
                    Foreground       = new SolidColorBrush(Color.FromArgb(0x55, 0xBB, 0xBB, 0xBB)),
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(paperLabel, pLeft + 5);
                Canvas.SetTop(paperLabel,  pTop  - 14);
                DiagramCanvas.Children.Add(paperLabel);
            }

            // Cache for move-mode Y↔elevation conversion
            _drawMinElev = minElev;
            _drawRange   = range;
            _drawDrawH   = drawH;
            _drawOriginY = drawTop;

            for (int i = 0; i < rangeLevels.Count; i++)
            {
                var level     = rangeLevels[i];
                var lineState = _currentVm.GetLineState(level.Name);

                double t = (level.Elevation - minElev) / range;
                double y = drawTop + (1.0 - t) * drawH;

                // ── Line ──────────────────────────────────────────────────
                bool isMovingLevel = _inMoveMode && _movingLevel != null
                                      && level.Name == _movingLevel.Name;

                if (lineState == LevelState.Visible || isMovingLevel)
                {
                    // Hit-test overlay only for normally-visible (clickable) lines
                    if (lineState == LevelState.Visible)
                    {
                        var hitLine = new Line
                        {
                            X1              = drawLeft,
                            X2              = drawRight,
                            Y1              = y,
                            Y2              = y,
                            Stroke          = Brushes.Transparent,
                            StrokeThickness = 10,
                            Tag             = level.Name + "|line",
                            Cursor          = Cursors.Hand
                        };
                        DiagramCanvas.Children.Add(hitLine);
                    }

                    var lineVisualBrush = isMovingLevel
                        ? new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xC1, 0x07)) // amber
                        : new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
                    double lineThickness = isMovingLevel ? 2.0 : 1.0;

                    var line = new Line
                    {
                        X1               = drawLeft,
                        X2               = drawRight,
                        Y1               = y,
                        Y2               = y,
                        Stroke           = lineVisualBrush,
                        StrokeThickness  = lineThickness,
                        IsHitTestVisible = false
                    };
                    if (!isMovingLevel)
                        line.StrokeDashArray = new DoubleCollection { 10, 4, 4, 4 };
                    DiagramCanvas.Children.Add(line);
                    _visualElements[level.Name + "|line"] = line;
                }

                // ── Text above this line (this level's name) ──────────────
                if (_currentVm.GetTextAboveState(level.Name) == LevelState.Visible)
                {
                    var nameLabel = new TextBlock
                    {
                        Text         = level.Name,
                        FontSize     = 8,
                        FontWeight   = FontWeights.SemiBold,
                        Foreground   = new SolidColorBrush(Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF)),
                        MaxWidth     = effectiveW - 16,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Tag          = level.Name + "|text-above",
                        Cursor       = Cursors.Hand
                    };
                    if (hasPaper) Canvas.SetLeft(nameLabel, drawLeft);
                    else          Canvas.SetRight(nameLabel, 0);
                    Canvas.SetTop(nameLabel, y - 13);
                    DiagramCanvas.Children.Add(nameLabel);
                    _visualElements[level.Name + "|text-above"] = nameLabel;
                }

                // ── Text below this line (previous level's name) ──────────
                if (i > 0)
                {
                    string prevName = null;
                    for (int p = i - 1; p >= 0; p--)
                    {
                        if (_currentVm.GetLineState(rangeLevels[p].Name) != LevelState.Deleted)
                        {
                            prevName = rangeLevels[p].Name;
                            break;
                        }
                    }

                    if (prevName != null && _currentVm.GetTextBelowState(prevName) == LevelState.Visible)
                    {
                        var prevLabel = new TextBlock
                        {
                            Text         = prevName,
                            FontSize     = 8,
                            FontWeight   = FontWeights.SemiBold,
                            Foreground   = new SolidColorBrush(Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF)),
                            MaxWidth     = effectiveW - 16,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            Tag          = prevName + "|text-below",
                            Cursor       = Cursors.Hand
                        };
                        if (hasPaper) Canvas.SetLeft(prevLabel, drawLeft);
                        else          Canvas.SetRight(prevLabel, 0);
                        Canvas.SetTop(prevLabel, y + 1);
                        DiagramCanvas.Children.Add(prevLabel);
                        _visualElements[prevName + "|text-below"] = prevLabel;
                    }
                }
            }

            // ── Panels ──────────────────────────────────────────────────────────
            if (_currentVm.Panels.Count > 0)
            {
                // Build a quick elevation→Y lookup for the visible levels
                var yLookup = rangeLevels
                    .Select(l => new
                    {
                        l.Elevation,
                        Y = drawTop + (1.0 - (l.Elevation - minElev) / range) * drawH
                    })
                    .ToList();

                foreach (var panel in _currentVm.Panels)
                {
                    if (!panel.Elevation.HasValue) continue;

                    double panelElev = panel.Elevation.Value;

                    // Floor: highest level at-or-below the panel
                    var floorEntry = yLookup.LastOrDefault(e2 => e2.Elevation <= panelElev + 0.001);
                    // Ceiling: lowest level strictly above the panel
                    var ceilEntry  = yLookup.FirstOrDefault(e2 => e2.Elevation > panelElev + 0.001);

                    if (floorEntry == null) continue;

                    double zoneBottom = floorEntry.Y;
                    double zoneTop    = ceilEntry != null ? ceilEntry.Y : drawTop;

                    // Fixed panel size — does not scale with canvas
                    const double panelFixedW = 200.0;
                    const double panelFixedH = 80.0;

                    // Skip zone if it is too narrow to contain the panel
                    if (zoneBottom - zoneTop < panelFixedH + 8) continue;

                    double rectW    = panelFixedW;
                    double rectH    = panelFixedH;
                    double rectLeft = drawLeft + (effectiveW - rectW) / 2.0;  // centred within drawing area

                    // Per-panel user settings (name, outCount, supply) — needed before rectTop
                    var panelCfg = GetPanelCfg(panel.Name);

                    // Height of everything drawn below the panel bottom edge:
                    //   • No outputs            → 0   (10 px gap directly from panel bottom)
                    //   • Outputs, no labels    → 14  (output cell height)
                    //   • Outputs with N labels → 14 + 8 + (N-1)*12  (cells + L-shaped lines)
                    int preLabeledCount = 0;
                    if (panelCfg.OutCount > 0)
                        for (int pi = 0; pi < panelCfg.OutCount; pi++)
                            if (panelCfg.OutputLabels.Count > pi
                                && !string.IsNullOrWhiteSpace(panelCfg.OutputLabels[pi]))
                                preLabeledCount++;

                    // Cells are nudged 1px up into the panel border; 13px of the 14px cell hangs below.
                    double belowPanelH = panelCfg.OutCount == 0  ? 0.0
                                       : preLabeledCount == 0    ? 13.0
                                       : 13.0 + 8.0 + (preLabeledCount - 1) * 12.0;

                    double rectTop  = zoneBottom - 10.0 - belowPanelH - rectH;

                    // Left section (loops + body) and right section (power/battery)
                    const double rightSecW = 26.0;
                    double leftSecW        = rectW - rightSecW;

                    // Common brushes
                    bool isPanelSelected = _selectedPanelName == panel.Name;
                    var panelStroke = isPanelSelected
                        ? new SolidColorBrush(Color.FromArgb(0xFF, 0x4F, 0xC3, 0xF7))
                        : new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
                    var panelDim    = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));
                    var panelDimmer = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));

                    // Panel-local line helper (separate name from the loop-wire helper defined later)
                    void PLine(Brush br, double x1, double y1, double x2, double y2, double thick = 1.0) =>
                        DiagramCanvas.Children.Add(new Line
                        {
                            X1 = x1, Y1 = y1, X2 = x2, Y2 = y2,
                            Stroke = br, StrokeThickness = thick, IsHitTestVisible = false
                        });

                    // ── Outer rectangle ──────────────────────────────────
                    var panelRect = new System.Windows.Shapes.Rectangle
                    {
                        Width            = rectW,
                        Height           = rectH,
                        Stroke           = panelStroke,
                        StrokeThickness  = 1,
                        Fill             = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
                        RadiusX          = 3,
                        RadiusY          = 3,
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(panelRect, rectLeft);
                    Canvas.SetTop(panelRect,  rectTop);
                    DiagramCanvas.Children.Add(panelRect);
                    panelOverlayBounds[panel.Name] = new Rect(rectLeft, rectTop, rectW, rectH);

                    // ── Clickable transparent overlay — opens the panel editor popup ──
                    var panelClickTarget = new System.Windows.Shapes.Rectangle
                    {
                        Width            = rectW,
                        Height           = rectH,
                        Fill             = Brushes.Transparent,
                        IsHitTestVisible = true,
                        Cursor           = Cursors.Hand,
                        Tag              = panel.Name
                    };
                    Canvas.SetLeft(panelClickTarget, rectLeft);
                    Canvas.SetTop(panelClickTarget,  rectTop);
                    // Capture loop-local values for the lambda
                    var _pName   = panel.Name;
                    var _pLeft   = rectLeft;
                    var _pTop    = rectTop;
                    var _pW      = rectW;
                    panelClickTarget.MouseLeftButtonUp += (_, e) =>
                    {
                        _selectedPanelName = _pName;
                        DrawLevels();
                        ShowPanelEditPopup(_pName, _pLeft + _pW / 2, _pTop);
                        e.Handled = true;
                    };
                    DiagramCanvas.Children.Add(panelClickTarget);

                    // ── Loop output header (left section only) ───────────
                    int loopCount = panel.ConfigLoopCount > 0
                        ? panel.ConfigLoopCount
                        : panel.LoopInfos.Count;
                    loopCount = Math.Min(loopCount, 16);

                    const double lblFont   = 7.0;
                    // Size the header to exactly fit the longest expected loop label ("Loop 10") + margin
                    var _headerProbe = new TextBlock { Text = "Loop 10", FontSize = lblFont };
                    _headerProbe.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                    double headerH     = _headerProbe.DesiredSize.Width + 8.0;
                    double approxLineH = lblFont * 1.55;

                    if (loopCount > 0 && rectH > headerH + 12)
                    {
                        double slotW = leftSecW / loopCount;

                        // Bottom border of header (left section only)
                        PLine(panelDim,
                              rectLeft + 1,        rectTop + headerH,
                              rectLeft + leftSecW,  rectTop + headerH);

                        for (int li = 0; li < loopCount; li++)
                        {
                            double cellLeft  = rectLeft + slotW * li;
                            double cellRight = cellLeft + slotW;

                            if (li < loopCount - 1)
                                PLine(panelDimmer, cellRight, rectTop + 1, cellRight, rectTop + headerH - 1);

                            string rawName   = li < panel.LoopInfos.Count ? panel.LoopInfos[li].Name : $"{li + 1}";
                            string fullLabel = rawName.StartsWith("Loop ", StringComparison.OrdinalIgnoreCase)
                                ? rawName : $"Loop {rawName}";

                            double lw = headerH - 4;
                            var rotLabel = new TextBlock
                            {
                                Text             = fullLabel,
                                FontSize         = lblFont,
                                Foreground       = panelStroke,
                                IsHitTestVisible = false,
                                Width            = lw,
                                TextTrimming     = TextTrimming.CharacterEllipsis
                            };
                            double cx = cellLeft + slotW / 2.0;
                            rotLabel.RenderTransform = new System.Windows.Media.RotateTransform(-90);
                            Canvas.SetLeft(rotLabel, cx - approxLineH / 2.0);
                            Canvas.SetTop(rotLabel,  rectTop + 2 + lw);
                            DiagramCanvas.Children.Add(rotLabel);
                        }
                    }

                    // ── Right section (power / battery) ──────────────────
                    double rsLeft = rectLeft + leftSecW;
                    double rsCX   = rsLeft + rightSecW / 2.0;

                    // Vertical divider between sections
                    PLine(panelDim, rsLeft, rectTop + 1, rsLeft, rectTop + rectH - 1);

                    // ---- Battery symbol — scaled to 0.5×0.5 so it fits the top half ----
                    double batAreaCY = rectTop + rectH / 4.0;
                    var batSymbol = new BatterySymbol
                    {
                        StrokeBrush     = panelStroke,
                        DimBrush        = panelDim,
                        RenderTransform = new System.Windows.Media.ScaleTransform(0.5, 0.5)
                    };
                    // Scaled: 52→26 wide, 60→30 tall. Centre it in the top-half cell.
                    Canvas.SetLeft(batSymbol, rsCX - 13);        // 13 = 26/2
                    Canvas.SetTop(batSymbol,  batAreaCY - 15);   // 15 = 30/2
                    DiagramCanvas.Children.Add(batSymbol);

                    // ---- Horizontal divider at panel vertical centre (battery / PSU boundary) ----
                    double rsDivY = rectTop + rectH / 2.0;
                    PLine(panelDim, rsLeft + 1, rsDivY, rsLeft + rightSecW - 1, rsDivY);

                    // ---- PSU / diagonal section — half width, centred ----
                    double diagTop   = rsDivY + 1;
                    double diagBoxH  = (rectTop + rectH - 2) - diagTop;
                    double psuW      = rightSecW - 4;
                    var psuSymbol = new PSUSymbol
                    {
                        StrokeBrush = panelStroke,
                        DimBrush    = panelDim,
                        Width       = psuW,
                        Height      = diagBoxH
                    };
                    Canvas.SetLeft(psuSymbol, rsLeft + (rightSecW - psuW) / 2.0);
                    Canvas.SetTop(psuSymbol,  diagTop);
                    DiagramCanvas.Children.Add(psuSymbol);

                    // ── Power connection: from right panel edge → L-path → IEC earth symbol + label ──
                    double pwrY        = rsDivY;                    // at the battery/PSU divider line
                    double gndX0       = rectLeft + rectW;          // panel right edge
                    double gndHorizLen = 14.0;                      // horizontal lead
                    double gndVertLen  = 14.0;                      // vertical drop
                    double gndX1       = gndX0 + gndHorizLen;      // elbow / earth symbol centre X
                    double gndY1       = pwrY  + gndVertLen;        // top bar of earth symbol

                    // Horizontal lead from panel edge to elbow
                    PLine(panelDim, gndX0, pwrY, gndX1, pwrY);
                    // Vertical drop from elbow to earth symbol
                    PLine(panelDim, gndX1, pwrY, gndX1, gndY1);
                    // IEC earth symbol — three decreasing bars below the vertical
                    PLine(panelStroke, gndX1 - 6, gndY1,     gndX1 + 6, gndY1);     // bar 1 (widest)
                    PLine(panelStroke, gndX1 - 4, gndY1 + 4, gndX1 + 4, gndY1 + 4); // bar 2
                    PLine(panelStroke, gndX1 - 2, gndY1 + 8, gndX1 + 2, gndY1 + 8); // bar 3 (narrowest)

                    // "Toide 230V" label + stub line at bottom-right corner of panel
                    double toideY      = rectTop + rectH - 1;    // 1px up so line bottom aligns with panel bottom edge
                    double toideLineX0 = rectLeft + rectW - 3;   // overlap panel stroke to eliminate gap
                    double toideLabelX = rectLeft + rectW + 5;   // text starts 5px from panel edge

                    var pwrLabel = new TextBlock
                    {
                        Text = panelCfg.Supply, FontSize = 6,
                        Foreground = panelDim, IsHitTestVisible = false
                    };
                    pwrLabel.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                    double toideStubLen = (toideLabelX - toideLineX0) + pwrLabel.DesiredSize.Width + 10.0;

                    PLine(panelDim, toideLineX0, toideY, toideLineX0 + toideStubLen, toideY);

                    Canvas.SetLeft(pwrLabel, toideLabelX);
                    Canvas.SetTop(pwrLabel,  toideY - pwrLabel.DesiredSize.Height - 1);
                    DiagramCanvas.Children.Add(pwrLabel);

                    // ── Body: subtitle lines + panel name (left section, below header) ──
                    double bodyTop = (loopCount > 0 && rectH > headerH + 12)
                        ? rectTop + headerH + 2
                        : rectTop;
                    double bodyH = (rectTop + rectH) - bodyTop;

                    // Sub-title lines from per-panel settings
                    var _nameParts = panelCfg.Name.Split('\n');
                    string _sub1Text = _nameParts.Length > 0 ? _nameParts[0] : string.Empty;
                    string _sub2Text = _nameParts.Length > 1 ? _nameParts[1] : string.Empty;

                    // Sub-title 1
                    var sub1 = new TextBlock
                    {
                        Text = _sub1Text,
                        FontSize = 5.5, FontWeight = FontWeights.SemiBold,
                        Foreground = panelDim,
                        TextAlignment = TextAlignment.Center,
                        MaxWidth = leftSecW - 4, IsHitTestVisible = false,
                        TextWrapping = TextWrapping.NoWrap,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    sub1.Measure(new System.Windows.Size(leftSecW - 4, double.PositiveInfinity));
                    Canvas.SetLeft(sub1, rectLeft + 2);
                    Canvas.SetTop(sub1,  bodyTop + 3);
                    DiagramCanvas.Children.Add(sub1);

                    // Sub-title 2
                    var sub2 = new TextBlock
                    {
                        Text = _sub2Text,
                        FontSize = 5.5,
                        Foreground = panelDim,
                        TextAlignment = TextAlignment.Center,
                        MaxWidth = leftSecW - 4, IsHitTestVisible = false,
                        TextWrapping = TextWrapping.NoWrap,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    sub2.Measure(new System.Windows.Size(leftSecW - 4, double.PositiveInfinity));
                    Canvas.SetLeft(sub2, rectLeft + 2);
                    Canvas.SetTop(sub2,  bodyTop + 11);
                    DiagramCanvas.Children.Add(sub2);

                    // Main panel name (larger, bold)
                    double nameAreaTop = bodyTop + 22;
                    double nameAreaH   = bodyH - 22;
                    var panelLabel = new TextBlock
                    {
                        Text          = panel.Name,
                        FontSize      = 11,
                        FontWeight    = FontWeights.Bold,
                        Foreground    = panelStroke,
                        TextWrapping  = TextWrapping.Wrap,
                        TextAlignment = TextAlignment.Center,
                        MaxWidth      = leftSecW - 8,
                        IsHitTestVisible = false
                    };
                    panelLabel.Measure(new System.Windows.Size(leftSecW - 8, double.PositiveInfinity));
                    double labelH = panelLabel.DesiredSize.Height;
                    Canvas.SetLeft(panelLabel, rectLeft + 4);
                    Canvas.SetTop(panelLabel,  nameAreaTop + Math.Max(0, (nameAreaH - labelH) / 2.0));
                    DiagramCanvas.Children.Add(panelLabel);

                    // ── Output cells below bottom-left of panel ───────────
                    int outCount = panelCfg.OutCount;
                    const double outCellW  = 11.0;
                    const double outCellH  = 14.0;
                    double outStartX       = rectLeft + 4;
                    double outY            = rectTop + rectH - 1.0;  // 1px overlap with panel bottom edge

                    for (int oi = 0; oi < outCount; oi++)
                    {
                        double ocx = outStartX + oi * outCellW;
                        var outRect = new System.Windows.Shapes.Rectangle
                        {
                            Width = outCellW, Height = outCellH,
                            Stroke = panelDim, StrokeThickness = 1,
                            Fill = new SolidColorBrush(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF)),
                            IsHitTestVisible = false
                        };
                        Canvas.SetLeft(outRect, ocx);
                        Canvas.SetTop(outRect,  outY);
                        DiagramCanvas.Children.Add(outRect);

                        const double outLblFont   = 4.5;
                        const double outLblLineH  = outLblFont * 1.55;  // approx rendered line height
                        double       outLblWidth  = outCellH - 2;        // text Width = visual span along cell height
                        var outLbl = new TextBlock
                        {
                            Text             = $"Out{oi + 1}",
                            FontSize         = outLblFont,
                            Foreground       = panelStroke,
                            IsHitTestVisible = false,
                            Width            = outLblWidth,
                            TextAlignment    = TextAlignment.Center,
                            TextTrimming     = TextTrimming.CharacterEllipsis
                        };
                        outLbl.RenderTransform = new System.Windows.Media.RotateTransform(-90);
                        // After -90° rotation: visual width  = outLblLineH (text height → horiz span)
                        //                      visual height = outLblWidth  (text Width  → vert  span)
                        // Horizontal centre: SetLeft = ocx + outCellW/2 - outLblLineH/2
                        // Vertical   centre: SetTop  = outY + outCellH/2 + outLblWidth/2
                        Canvas.SetLeft(outLbl, ocx  + outCellW  / 2.0 - outLblLineH / 2.0);
                        Canvas.SetTop(outLbl,  outY + outCellH  / 2.0 + outLblWidth  / 2.0);
                        DiagramCanvas.Children.Add(outLbl);
                    }

                    // ── Output lines (one per labeled output, L-shaped: stub down then right) ───────
                    {
                        const double lineLen   = 200.0;  // length of horizontal run
                        const double lineGapY  = 12.0;   // vertical spacing between horizontal lines
                        const double firstGapY =  8.0;   // gap from bottom of output cells to first line
                        const double lineThick =  0.8;
                        const double lblFontSz =  5.5;

                        // Collect labeled output indices, sorted right-to-left so the
                        // rightmost cell gets the topmost (shallowest) line — no stubs
                        // ever cross a horizontal run.
                        var labeledOuts = new System.Collections.Generic.List<int>();
                        for (int oi = 0; oi < outCount; oi++)
                            if (panelCfg.OutputLabels.Count > oi
                                && !string.IsNullOrWhiteSpace(panelCfg.OutputLabels[oi]))
                                labeledOuts.Add(oi);
                        labeledOuts.Sort((a, b) => b.CompareTo(a)); // descending → rightmost first

                        double lineY0 = outY + outCellH + firstGapY;

                        for (int slot = 0; slot < labeledOuts.Count; slot++)
                        {
                            int    oi      = labeledOuts[slot];
                            string userLbl = panelCfg.OutputLabels[oi];
                            double stubX   = outStartX + oi * outCellW + outCellW / 2.0;
                            double ly      = lineY0 + slot * lineGapY;

                            // Vertical stub from cell bottom to the horizontal run
                            PLine(panelStroke, stubX, outY + outCellH, stubX, ly, lineThick);

                            // Horizontal run to the right
                            PLine(panelStroke, stubX, ly, outStartX + lineLen, ly, lineThick);

                            // Label above the horizontal run
                            var lineLbl = new TextBlock
                            {
                                Text             = userLbl,
                                FontSize         = lblFontSz,
                                Foreground       = panelStroke,
                                IsHitTestVisible = false
                            };
                            Canvas.SetLeft(lineLbl, stubX + 2);
                            Canvas.SetTop(lineLbl,  ly - lblFontSz * 1.35);
                            DiagramCanvas.Children.Add(lineLbl);
                        }
                    }

                    // ── Loop wires (closed rectangular loops) ────────────────────
                    if (loopCount > 0 && panel.LoopInfos.Count > 0)
                    {
                        double slotWire        = leftSecW / loopCount;
                        const double circR     = 3.5;
                        double loopH           = _canvasSettings.WireSpacingPx;
                        double wireLeft  = drawLeft;
                        var strokeBrush = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
                        var circleFill  = new SolidColorBrush(Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF));
                        var circleStroke= new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));

                        // Pass 1: find the majority level (most devices) for each loop
                        var loopMajority = new Dictionary<int, (double Elevation, int TotalDevices, IReadOnlyList<(string, int)> TypeCounts)>();
                        for (int li2 = 0; li2 < panel.LoopInfos.Count; li2++)
                        {
                            var inf = panel.LoopInfos[li2];
                            if (inf.Levels == null || inf.Levels.Count == 0) continue;
                            var majority  = inf.Levels.OrderByDescending(ld => ld.DeviceCount).First();
                            int totalDevs = inf.Levels.Sum(ld => ld.DeviceCount);
                            loopMajority[li2] = (majority.Elevation, totalDevs, majority.TypeCounts);
                        }

                        // Pass 2: per-side stagger maps — key = "elevKey|L" or "elevKey|R"
                        // Loops are bucketed by (majority elevation, side) independently.
                        var sideLevelMap = new Dictionary<string, List<int>>();
                        foreach (var kvp in loopMajority)
                        {
                            var loopInfo2 = panel.LoopInfos[kvp.Key];
                            bool flip2    = _currentVm.IsLoopFlipped(panel.Name, loopInfo2.Name);
                            string side2  = flip2 ? "R" : "L";
                            string sKey   = Math.Round(kvp.Value.Elevation, 3).ToString("F3") + "|" + side2;
                            if (!sideLevelMap.TryGetValue(sKey, out var sl))
                                sideLevelMap[sKey] = sl = new List<int>();
                            sl.Add(kvp.Key);
                        }

                        double wireRight = drawRight;

                        // Sort each side group by rank (override → natural index fallback),
                        // then build the side-group cache used by the Move Up / Move Down popup.
                        foreach (var sKey in sideLevelMap.Keys.ToList())
                        {
                            sideLevelMap[sKey].Sort((a, b) =>
                            {
                                int rA = _currentVm.GetLoopRank(panel.Name, panel.LoopInfos[a].Name, a);
                                int rB = _currentVm.GetLoopRank(panel.Name, panel.LoopInfos[b].Name, b);
                                return rA.CompareTo(rB);
                            });
                            var orderedKeys = sideLevelMap[sKey]
                                .Select(idx => panel.Name + "::" + panel.LoopInfos[idx].Name)
                                .ToList();
                            foreach (var lk in orderedKeys)
                                _loopSideGroupsCache[lk] = orderedKeys;
                        }

                        // Pass 2.5: pre-compute effective height for every loop so the Y-placement
                        // pass has all heights available without revisiting GetLoopWireCount twice.
                        double wireSpacingGlobal = _canvasSettings.WireSpacingPx;
                        var loopEffH = new Dictionary<int, double>();
                        foreach (var kvp in loopMajority)
                        {
                            int wc2 = _currentVm.GetLoopWireCount(panel.Name, panel.LoopInfos[kvp.Key].Name);
                            loopEffH[kvp.Key] = wireSpacingGlobal * (wc2 - 1);
                        }

                        // Pass 3: draw one closed rectangle per loop, evenly spaced within zone
                        for (int li = 0; li < panel.LoopInfos.Count; li++)
                        {
                            if (!loopMajority.TryGetValue(li, out var maj)) continue;

                            var loopInfo  = panel.LoopInfos[li];
                            string loopKey = panel.Name + "::" + loopInfo.Name;
                            bool flipped  = _currentVm.IsLoopFlipped(panel.Name, loopInfo.Name);
                            bool selected = _currentVm.SelectedLoopKey == loopKey;

                            // Resolve wire color: selected → accent blue; wire color → wire hex; default → dim white
                            Brush wireBrush;
                            if (selected)
                            {
                                wireBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x4F, 0xC3, 0xF7));
                            }
                            else
                            {
                                string wireHex = _currentVm.GetLoopWireColor(panel.Name, loopInfo.Name);
                                if (!string.IsNullOrEmpty(wireHex))
                                {
                                    try
                                    {
                                        var wc = (Color)System.Windows.Media.ColorConverter.ConvertFromString(wireHex);
                                        wireBrush = new SolidColorBrush(Color.FromArgb(0xDD, wc.R, wc.G, wc.B));
                                    }
                                    catch { wireBrush = strokeBrush; }
                                }
                                else
                                {
                                    wireBrush = strokeBrush;
                                }
                            }

                            double laneX     = rectLeft + slotWire * (li + 0.5);
                            string elevKeyStr = Math.Round(maj.Elevation, 3).ToString("F3");
                            string sideKey   = elevKeyStr + "|" + (flipped ? "R" : "L");

                            var closest  = yLookup
                                .OrderBy(e2 => Math.Abs(e2.Elevation - maj.Elevation)).First();
                            double levelY = closest.Y;

                            // Zone ceiling = Y of the next level line above (smaller Y = higher up)
                            double zoneTopY = yLookup
                                .Where(e2 => e2.Y < levelY - 1)
                                .Select(e2 => e2.Y)
                                .DefaultIfEmpty(drawTop)
                                .Max();

                            // Per-loop wire geometry (height pre-computed in pass 2.5)
                            int    wireCount      = _currentVm.GetLoopWireCount(panel.Name, loopInfo.Name);
                            double wireSpacing    = wireSpacingGlobal;
                            double effectiveLoopH = loopEffH.TryGetValue(li, out var _leh) ? _leh : wireSpacing * (wireCount - 1);

                            var sideList = sideLevelMap.TryGetValue(sideKey, out var sl2)
                                ? sl2 : new List<int>();
                            int n    = Math.Max(sideList.Count, 1);
                            int rank = sideList.IndexOf(li);  // 0 = Loop 1 = bottom
                            if (rank < 0) rank = 0;

                            // Use the tallest loop in the group so effectiveLevelY is consistent
                            // for all loops sharing the same zone.
                            double maxGroupH = sideList.Count > 0
                                ? sideList.Max(idx => loopEffH.TryGetValue(idx, out var _h) ? _h : 0)
                                : effectiveLoopH;

                            // Loops must stay above the panel rect when on its floor level
                            double effectiveLevelY = Math.Min(levelY, rectTop - maxGroupH - 2);
                            double zoneAvail       = effectiveLevelY - zoneTopY;
                            if (zoneAvail < effectiveLoopH + 4) continue; // zone too tight

                            // Gap-based bottom-up placement:
                            // rank 0 → bottommost (Loop 1), rank n-1 → topmost
                            // Equal gap between every pair of adjacent boxes and at both ends.
                            double totalBoxH = sideList.Sum(idx => loopEffH.TryGetValue(idx, out var _lh) ? _lh : 0);
                            double gap = Math.Max(2.0, (zoneAvail - totalBoxH) / (n + 1));

                            // Sum heights of all loops ranked below this one
                            double heightsBelow = 0;
                            for (int r = 0; r < rank; r++)
                                heightsBelow += loopEffH.TryGetValue(sideList[r], out var _lb) ? _lb : 0;

                            double botY = effectiveLevelY - gap * (rank + 1) - heightsBelow;
                            double topY = botY - effectiveLoopH;

                            // ── Compute farEdge — direction depends on flip flag ───────────────
                            int    total     = loopInfo.DeviceTypesByAddress.Count;
                            int    maxPerRow = total > 0 ? (int)Math.Ceiling((double)total / wireCount) : 0;
                            // Default span: distance from spine to the natural draw boundary
                            double span0     = flipped ? drawRight - laneX : laneX - drawLeft;

                            // Device spacing: fixed setting or auto-fit to default span
                            double deviceSpacing = (_canvasSettings.DeviceSpacingPx > 0 && total > 0)
                                ? _canvasSettings.DeviceSpacingPx
                                : (maxPerRow > 0 ? span0 / (maxPerRow + 1) : span0);

                            // ── Pre-compute per-wire slot lists when repetitions enabled ──────
                            bool showRep = _canvasSettings.ShowRepetitions && total > 0;
                            List<WireSlot>[] wireSlotsByWi = null;
                            int compressedMaxPerRow = maxPerRow;
                            if (showRep)
                            {
                                // Compress all devices globally, then split evenly across wires
                                // so each wire gets the same number of visual slots regardless
                                // of how the uncollapsed devices were distributed.
                                var allSlots   = BuildCompressedRow(loopInfo.DeviceTypesByAddress, 0, total);
                                int totalSlots = allSlots.Count;
                                wireSlotsByWi  = new List<WireSlot>[wireCount];
                                int slotRem    = totalSlots;
                                int slotOff    = 0;
                                for (int wi2 = wireCount - 1; wi2 >= 0; wi2--)
                                {
                                    int sc = (slotRem + wi2) / (wi2 + 1);
                                    wireSlotsByWi[wi2] = allSlots.GetRange(slotOff, sc);
                                    slotOff += sc;
                                    slotRem -= sc;
                                }
                                // Ensure no wire ends with a dots slot — always end on a device.
                                // If a cut landed after "..." steal the following device from the next wire.
                                for (int wi2 = wireCount - 1; wi2 > 0; wi2--)
                                {
                                    var wSlots = wireSlotsByWi[wi2];
                                    if (wSlots.Count > 0 && wSlots[wSlots.Count - 1].IsDots)
                                    {
                                        var nextSlots = wireSlotsByWi[wi2 - 1];
                                        if (nextSlots.Count > 0)
                                        {
                                            wSlots.Add(nextSlots[0]);
                                            nextSlots.RemoveAt(0);
                                        }
                                    }
                                }
                                compressedMaxPerRow = wireSlotsByWi.Max(s => s?.Count ?? 0);
                            }

                            // farEdge: use compressed slot count when collapsed, uncompressed otherwise.
                            int effectiveMaxPerRow = showRep ? compressedMaxPerRow : maxPerRow;
                            double farEdge = laneX;
                            if (total > 0)
                            {
                                int extraCol = wireCount > 2 ? 1 : 0;
                                double requiredReach = deviceSpacing * (effectiveMaxPerRow + 1 + extraCol);
                                farEdge = flipped ? laneX + requiredReach : laneX - requiredReach;
                            }

                            // ── Serpentine: left spine + horizontal wires + right pair connectors ──
                            // wireYs[0]=bottom row (botY), wireYs[wc-1]=top row (topY)
                            double[] wireYs = new double[wireCount];
                            for (int wi = 0; wi < wireCount; wi++)
                                wireYs[wi] = botY - wi * wireSpacing;

                            // Spine: panel head → topmost row. Row 0 and row wireCount-1 both touch it;
                            // inner rows start at nearX so they never visually connect to the spine.
                            Line(wireBrush, laneX, rectTop, laneX, wireYs[wireCount - 1]);

                            // di=0 is the column nearest the spine; columns go away from laneX
                            double dirSign = flipped ? 1.0 : -1.0;
                            // nearX: one device-column away from spine — inner-pair connector column
                            double nearX   = laneX + dirSign * deviceSpacing;

                            // Row 0 and row wireCount-1 are "spine rows" — their horizontals start at laneX.
                            // Inner rows start at nearX and have devices pushed one extra column away.
                            double gapHalf  = deviceSpacing * 0.44;
                            double wireX0   = Math.Min(laneX,  farEdge);
                            double wireX1   = Math.Max(laneX,  farEdge);
                            double nearX_lo = Math.Min(nearX, farEdge);
                            double nearX_hi = Math.Max(nearX, farEdge);

                            // Pre-compute per-wire device counts (same allocation used later for devices)
                            int[] wdCounts = new int[wireCount];
                            int[] wdStarts = new int[wireCount];
                            {
                                int rem = total;
                                for (int wi = wireCount - 1; wi >= 0; wi--)
                                {
                                    int wd    = (rem + wi) / (wi + 1);
                                    int rowFB = wireCount - 1 - wi;
                                    wdCounts[rowFB] = wd;
                                    rem -= wd;
                                }
                                int s2 = 0;
                                for (int r = 0; r < wireCount; r++) { wdStarts[r] = s2; s2 += wdCounts[r]; }
                            }

                            for (int wi = 0; wi < wireCount; wi++)
                            {
                                double wyH       = wireYs[wi];
                                bool revWire     = (wi % 2 == 1);
                                bool isSpineRow  = (wi == 0 || wi == wireCount - 1);
                                int  colOffset   = isSpineRow ? 1 : 2;  // inner rows push devices 1 col further out
                                double rowX0     = isSpineRow ? wireX0 : nearX_lo;
                                double rowX1     = isSpineRow ? wireX1 : nearX_hi;
                                var slotRow      = wireSlotsByWi?[wireCount - 1 - wi];
                                if (slotRow == null || !slotRow.Any(s => s.IsDots))
                                {
                                    Line(wireBrush, rowX0, wyH, rowX1, wyH);
                                }
                                else
                                {
                                    int slotCntH = slotRow.Count;
                                    int rowDevsW = wdCounts[wi];
                                    // Use fixed spacing from settings — do not stretch slots to fill span
                                    double rowSpW    = deviceSpacing;
                                    double rowGapW   = rowSpW * 0.44;
                                    var gaps = new List<(double lo, double hi)>();
                                    for (int si = 0; si < slotCntH; si++)
                                    {
                                        if (!slotRow[si].IsDots) continue;
                                        int lDi   = revWire ? slotCntH - 1 - si : si;
                                        double sx = laneX + dirSign * (deviceSpacing * colOffset + rowSpW * lDi);
                                        gaps.Add((sx - rowGapW, sx + rowGapW));
                                    }
                                    gaps.Sort((a, b) => a.lo.CompareTo(b.lo));
                                    double curX = rowX0;
                                    foreach (var g in gaps)
                                    {
                                        if (g.lo > curX) Line(wireBrush, curX, wyH, g.lo, wyH);
                                        curX = Math.Max(curX, g.hi);
                                    }
                                    if (curX < rowX1) Line(wireBrush, curX, wyH, rowX1, wyH);
                                }
                            }

                            // Far-side connectors: outer pairs (0↔1), (2↔3), … at farEdge.
                            for (int wi = 0; wi + 1 < wireCount; wi += 2)
                                Line(wireBrush, farEdge, wireYs[wi], farEdge, wireYs[wi + 1]);

                            // Near connectors: inner transitions (1↔2), (3↔4), … at nearX.
                            for (int wi = 1; wi + 1 < wireCount; wi += 2)
                                Line(wireBrush, nearX, wireYs[wi], nearX, wireYs[wi + 1]);

                            // ── Hit-test rectangle ─────────────────────────────────
                            var hitRect = new System.Windows.Shapes.Rectangle
                            {
                                Width  = Math.Max(Math.Abs(farEdge - laneX), 8),
                                Height = effectiveLoopH + 4,
                                Fill   = Brushes.Transparent,
                                Tag    = "loop::" + loopKey,
                                Cursor = Cursors.Hand
                            };
                            Canvas.SetLeft(hitRect, wireX0);
                            Canvas.SetTop(hitRect,  topY - 2);
                            DiagramCanvas.Children.Add(hitRect);
                            loopOverlayAnchors[loopKey] = new System.Windows.Point(
                                laneX + dirSign * 10.0,
                                topY);

                            if (total <= 0) continue;

                            var flatTypes = loopInfo.DeviceTypesByAddress;

                            // ── Per-wire device allocation already computed above ─────────────

                            // ── Device drawing ─────────────────────────────────────
                            // rowFB=0 → bottom wire, lowest addresses, L→R ascending
                            // rowFB=1 → next wire, L→R but address order reversed
                            for (int rowFB = 0; rowFB < wireCount; rowFB++)
                            {
                                double wY      = wireYs[rowFB];
                                int wireDevs   = wdCounts[rowFB];
                                int wireStart  = wdStarts[rowFB];
                                bool revRow    = (rowFB % 2 == 1);
                                var slots      = wireSlotsByWi?[wireCount - 1 - rowFB];
                                int slotCount  = slots != null ? slots.Count : wireDevs;

                                bool isSpineRow2 = (rowFB == 0 || rowFB == wireCount - 1);
                                int  devColOff   = isSpineRow2 ? 1 : 2; // inner rows: push 1 col away from nearX connector
                                // Use fixed spacing from settings — do not stretch collapsed slots
                                double rowDevSp = deviceSpacing;
                                double rowDotStep = rowDevSp * 0.44 * 0.65;
                                for (int di = 0; di < slotCount; di++)
                                {
                                    // First device anchored at col devColOff; rest spaced by rowDevSp
                                    double devX = laneX + dirSign * (deviceSpacing * devColOff + rowDevSp * di);

                                    // Reversed rows: map display index to reversed slot/address
                                    int edi = revRow && slots != null ? slotCount - 1 - di : di;

                                    if (slots != null && slots[edi].IsDots)
                                    {
                                        double dotR    = 1.5;
                                        double dotStep = rowDotStep;
                                        for (int d = -1; d <= 1; d++)
                                        {
                                            var dot = new Ellipse
                                            {
                                                Width = dotR * 2, Height = dotR * 2,
                                                Fill  = wireBrush, IsHitTestVisible = false
                                            };
                                            Canvas.SetLeft(dot, devX + d * dotStep - dotR);
                                            Canvas.SetTop(dot,  wY  - dotR);
                                            DiagramCanvas.Children.Add(dot);
                                        }
                                        continue;
                                    }

                                    string devType;
                                    int    addrIdx;
                                    if (slots != null)
                                    {
                                        devType = slots[edi].DeviceType;
                                        addrIdx = slots[edi].AddressIndex;
                                    }
                                    else
                                    {
                                        int physDi = revRow ? wireDevs - 1 - di : di;
                                        addrIdx    = wireStart + physDi;
                                        devType    = addrIdx < flatTypes.Count ? flatTypes[addrIdx] : null;
                                    }

                                    // ── Address label (rotated pill above device) ──────────────
                                    if (_canvasSettings.ShowAddressLabels)
                                    {
                                        string devAddr = addrIdx >= 0 && addrIdx < loopInfo.DeviceAddresses.Count
                                            ? loopInfo.DeviceAddresses[addrIdx] : string.Empty;
                                        string shortLoop = loopInfo.Name.StartsWith("Loop ",
                                            StringComparison.OrdinalIgnoreCase)
                                            ? loopInfo.Name.Substring(5).Trim() : loopInfo.Name;
                                        if (int.TryParse(shortLoop, out int ln)) shortLoop = ln.ToString("D2");
                                        if (int.TryParse(devAddr,   out int an)) devAddr   = an.ToString("D3");
                                        string labelText = shortLoop + "." + devAddr;

                                        const double labelFontSize = 7.0;
                                        const double labelPadH     = 2.0;
                                        const double labelPadV     = 0.8;
                                        const double borderThick   = 0.75;
                                        const double labelBorderH  = labelFontSize + labelPadV * 2 + borderThick * 2 + 0.5;
                                        double labelOffset = _canvasSettings.LabelOffsetPx;

                                        var addrLabel = new Border
                                        {
                                            Height           = labelBorderH,
                                            BorderBrush      = wireBrush,
                                            BorderThickness  = new Thickness(borderThick),
                                            CornerRadius     = new CornerRadius(labelBorderH / 2.0),
                                            Background       = Brushes.Transparent,
                                            Padding          = new Thickness(labelPadH, labelPadV, labelPadH, labelPadV),
                                            IsHitTestVisible = false,
                                            LayoutTransform  = new System.Windows.Media.RotateTransform(-90),
                                            Child = new TextBlock
                                            {
                                                Text              = labelText,
                                                FontSize          = labelFontSize,
                                                Foreground        = wireBrush,
                                                VerticalAlignment = VerticalAlignment.Center
                                            }
                                        };
                                        addrLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                                        double pillVisualLen = addrLabel.DesiredSize.Height;
                                        double idealTop = wY - circR - labelOffset - pillVisualLen;
                                        double safeTop  = Math.Max(MarginTop - 2.0, idealTop);
                                        Canvas.SetLeft(addrLabel, devX - labelBorderH / 2.0);
                                        Canvas.SetTop(addrLabel,  safeTop);
                                        DiagramCanvas.Children.Add(addrLabel);
                                    }

                                    // ── Symbol / circle ────────────────────────────────────────
                                    string slotSymKey = devType != null
                                        ? _currentVm.GetDeviceTypeSymbol(devType) : null;
                                    CustomSymbolDefinition slotSym = slotSymKey != null && _symbolLibrary != null
                                        ? _symbolLibrary.FirstOrDefault(s =>
                                            string.Equals(s.Name, slotSymKey, StringComparison.OrdinalIgnoreCase))
                                        : null;

                                    if (slotSym != null)
                                    {
                                        AddSymbolToCanvas(devX, wY, circR * 2.8, slotSym, circleStroke);
                                    }
                                    else
                                    {
                                        var circle = new Ellipse
                                        {
                                            Width = circR * 2, Height = circR * 2,
                                            Stroke = circleStroke, StrokeThickness = 1,
                                            Fill = circleFill, IsHitTestVisible = false
                                        };
                                        Canvas.SetLeft(circle, devX - circR);
                                        Canvas.SetTop(circle,  wY  - circR);
                                        DiagramCanvas.Children.Add(circle);
                                    }
                                }
                            }
                        }

                        // Local helper to add a line without repeating boilerplate
                        void Line(Brush stroke, double x1, double y1, double x2, double y2) =>
                            DiagramCanvas.Children.Add(new Line
                            {
                                X1 = x1, Y1 = y1, X2 = x2, Y2 = y2,
                                Stroke = stroke, StrokeThickness = 1, IsHitTestVisible = false
                            });
                    }
                }
            }

            DrawDiagramOverlays(panelOverlayBounds, loopOverlayAnchors);
            UpdateRestoreButton();
        }

        private void DrawDiagramOverlays(
            IReadOnlyDictionary<string, Rect> panelBounds,
            IReadOnlyDictionary<string, System.Windows.Point> loopAnchors)
        {
            if (!_canvasSettings.ShowWarnings || _currentVm?.Scene == null) return;

            foreach (var overlay in _currentVm.Scene.Overlays)
            {
                FrameworkElement visual;
                double left;
                double top;

                if (overlay.Kind == Pulse.Core.Graph.Canvas.OverlayKind.CapacityGauge)
                {
                    if (!panelBounds.TryGetValue(overlay.TargetKey, out Rect panelRect)) continue;
                    var label = new TextBlock
                    {
                        Text = $"{Math.Round((overlay.Fraction ?? 0) * 100)}%",
                        FontSize = 7,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = Brushes.Black
                    };
                    var chip = new Border
                    {
                        Background = GetOverlayBrush(overlay.Severity),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
                        BorderThickness = new Thickness(0.5),
                        CornerRadius = new CornerRadius(5),
                        Padding = new Thickness(4, 1, 4, 1),
                        Child = label,
                        ToolTip = overlay.Message
                    };
                    chip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    visual = chip;
                    left = panelRect.Left + 4;
                    top = panelRect.Top - chip.DesiredSize.Height / 2.0;
                }
                else
                {
                    bool isPanel = panelBounds.TryGetValue(overlay.TargetKey, out Rect panelRect);
                    System.Windows.Point anchor;
                    if (isPanel)
                        anchor = new System.Windows.Point(panelRect.Right, panelRect.Top);
                    else if (!loopAnchors.TryGetValue(overlay.TargetKey, out anchor))
                        continue;

                    const double diameter = 18.0;
                    visual = new Border
                    {
                        Width = diameter,
                        Height = diameter,
                        CornerRadius = new CornerRadius(diameter / 2.0),
                        Background = GetOverlayBrush(overlay.Severity),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(0xEE, 0xFF, 0xFF, 0xFF)),
                        BorderThickness = new Thickness(1),
                        ToolTip = overlay.Message,
                        Child = new TextBlock
                        {
                            Text = overlay.Count.ToString(),
                            FontSize = 8,
                            FontWeight = FontWeights.Bold,
                            Foreground = Brushes.Black,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            TextAlignment = TextAlignment.Center
                        }
                    };
                    left = anchor.X - diameter / 2.0;
                    top = anchor.Y - diameter / 2.0;
                }

                visual.IsHitTestVisible = true;
                if (overlay.RevitElementId.HasValue)
                {
                    visual.Cursor = Cursors.Hand;
                    long elementId = overlay.RevitElementId.Value;
                    visual.MouseLeftButtonUp += (_, e) =>
                    {
                        _currentVm.SelectOverlayElement(elementId);
                        e.Handled = true;
                    };
                }
                Canvas.SetLeft(visual, left);
                Canvas.SetTop(visual, top);
                Panel.SetZIndex(visual, 100);
                DiagramCanvas.Children.Add(visual);
            }
        }

        private static Brush GetOverlayBrush(Pulse.Core.Rules.Severity severity)
        {
            switch (severity)
            {
                case Pulse.Core.Rules.Severity.Error:
                    return new SolidColorBrush(Color.FromRgb(220, 107, 107));
                case Pulse.Core.Rules.Severity.Warning:
                    return new SolidColorBrush(Color.FromRgb(255, 193, 7));
                default:
                    return new SolidColorBrush(Color.FromRgb(100, 181, 246));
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
            _currentVm?.AddLineToSelectedLoop(); // act before close so SelectedLoopKey is still set
            LoopPopup.IsOpen = false;
        }

        private void LoopPopupRemoveLine_Click(object sender, RoutedEventArgs e)
        {
            _currentVm?.RemoveLineFromSelectedLoop();
            LoopPopup.IsOpen = false;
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

            DiagramHitRegion retainedHit = UseLegacyRenderer || _layoutSnapshot == null
                ? null
                : _visualHost.HitTestRegion(e.GetPosition(_visualHost));
            var tag = retainedHit?.ActionKey
                ?? (e.OriginalSource as FrameworkElement)?.Tag as string;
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
                LoopPopupTitle.Text = lName;

                bool isFlipped = _currentVm.IsLoopFlipped(pName, lName);
                LoopPopupFlipButton.Content = MakeButtonContent(
                    PackIconKind.SwapHorizontal,
                    isFlipped ? "Flip to left side" : "Flip to right side");

                int wires = _currentVm.GetLoopWireCount(pName, lName);
                LoopPopupAddLineButton.Content = MakeButtonContent(
                    PackIconKind.Plus,
                    $"Add line ({wires} \u2192 {wires + 1})");
                LoopPopupAddLineButton.IsEnabled = wires < 8;
                LoopPopupRemoveLineButton.Content = MakeButtonContent(
                    PackIconKind.Minus,
                    $"Remove line ({wires} \u2192 {wires - 1})");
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
            if (UseLegacyRenderer && _visualElements.TryGetValue(tag, out var visual))
                HighlightElement(visual);
            else
                UpdateSelectionLayer();

            var state = GetStateForKind(_popupTargetLevel, _popupTargetKind);
            ConfigurePopup(_popupTargetLevel, _popupTargetKind, state);
            LevelPopup.IsOpen = true;
            e.Handled = true;
        }

        // ── Highlight ─────────────────────────────────────────────────────

        private static readonly SolidColorBrush AccentBrush =
            new SolidColorBrush(Color.FromRgb(0x4F, 0xC3, 0xF7)); // Material Blue 300

        private void HighlightElement(FrameworkElement el)
        {
            ClearHighlight();
            if (el is Line ln)
            {
                _selectedOriginalBrush = ln.Stroke;
                ln.Stroke              = AccentBrush;
            }
            else if (el is TextBlock tb)
            {
                _selectedOriginalBrush = tb.Foreground;
                tb.Foreground          = AccentBrush;
            }
            _selectedVisual = el;
        }

        private void ClearHighlight()
        {
            _highlightKey = null;
            if (_selectedVisual == null)
            {
                UpdateSelectionLayer();
                return;
            }
            if (_selectedVisual is Line ln)
                ln.Stroke          = _selectedOriginalBrush;
            else if (_selectedVisual is TextBlock tb)
                tb.Foreground      = _selectedOriginalBrush;
            _selectedVisual        = null;
            _selectedOriginalBrush = null;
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
            _moveOriginalElev = lev.Elevation;
            _pendingMoveElevation = lev.Elevation;
            _inMoveMode       = true;
            DiagramContent.Cursor = Cursors.SizeNS;
            DiagramContent.CaptureMouse();
            DiagramContent.Focus();
            if (_layoutSnapshot != null)
            {
                double initialY = _layoutSnapshot.DrawTop
                    + (1.0 - (lev.Elevation - _layoutSnapshot.MinimumElevation)
                    / _layoutSnapshot.ElevationRange) * _layoutSnapshot.DrawHeight;
                _visualHost.UpdateDragFeedback(initialY);
            }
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

            if (!_inMoveMode || _movingLevel == null || _drawRange < 0.001)
            {
                if (!UseLegacyRenderer && _layoutSnapshot != null)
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

            // Invert the draw formula:  y = drawTop + (1 - (elev-min)/range) * drawH
            double t       = 1.0 - (canvasY - _drawOriginY) / _drawDrawH;
            double newElev = _drawMinElev + t * _drawRange;

            // Clamp between immediate neighbours so the line can't jump past them
            var others = _currentVm.Levels
                .Where(l => l != _movingLevel
                         && _currentVm.GetLineState(l.Name) != LevelState.Deleted)
                .OrderBy(l => l.Elevation)
                .ToList();

            const double gap = 0.0001;
            double lo = others.Where(l => l.Elevation <= _moveOriginalElev - gap)
                               .Select(l => l.Elevation)
                               .DefaultIfEmpty(double.MinValue).Max();
            double hi = others.Where(l => l.Elevation >= _moveOriginalElev + gap)
                               .Select(l => l.Elevation)
                               .DefaultIfEmpty(double.MaxValue).Min();

            if (lo > double.MinValue) newElev = Math.Max(lo + gap, newElev);
            if (hi < double.MaxValue) newElev = Math.Min(hi - gap, newElev);

            if (Math.Abs(newElev - _pendingMoveElevation) < 1e-9) return;
            _pendingMoveElevation = newElev;
            double feedbackY = _drawOriginY
                + (1.0 - (newElev - _drawMinElev) / _drawRange) * _drawDrawH;
            ScheduleDragFeedback(feedbackY);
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
            if (!TryGetExportBounds(paper, out Rect bounds)) return;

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
                DiagramExportService.SavePng(
                    UseLegacyRenderer ? (FrameworkElement)DiagramCanvas : _visualHost,
                    bounds,
                    paper,
                    dpi,
                    DiagramContent.Background,
                    dialog.FileName);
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
            if (!TryGetExportBounds(paper, out Rect bounds)) return;

            try
            {
                DiagramExportService.Print(
                    UseLegacyRenderer ? (FrameworkElement)DiagramCanvas : _visualHost,
                    bounds,
                    paper,
                    DiagramContent.Background,
                    $"Pulse diagram — {paper.Name}");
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

        private bool TryGetExportBounds(PaperSizeConfig paper, out Rect bounds)
        {
            bounds = Rect.Empty;
            if (paper == null || !_hasPaper || _paperW <= 0 || _paperH <= 0)
            {
                MessageBox.Show(
                    "Select a valid paper size and render the diagram before exporting.",
                    "Pulse — Diagram Export",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return false;
            }

            bounds = new Rect(_paperLeft, _paperTop, _paperW, _paperH);
            return true;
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

        // ── Custom symbol rendering ───────────────────────────────────────

        /// <summary>
        /// Renders a <see cref="CustomSymbolDefinition"/> on the diagram canvas so that the
        /// symbol's snap origin is aligned to (cx, cy).  The symbol is scaled so the larger
        /// of its two viewbox dimensions equals <paramref name="sizePx"/>.
        /// Falls back silently if the symbol has no elements.
        /// </summary>
        private void AddSymbolToCanvas(double cx, double cy, double sizePx,
                                        CustomSymbolDefinition symbol, Brush defaultStroke)
        {
            if (symbol?.Elements == null || symbol.Elements.Count == 0) return;

            // Use a fixed 10mm reference so that all symbols render at the same px/mm
            // ratio regardless of their viewbox size.  sizePx therefore means:
            // "how many canvas pixels should 10mm of symbol content occupy".
            // (Previously this divided by Math.Max(ViewboxWidthMm, ViewboxHeightMm) which
            // caused symbols with different viewbox dimensions to appear at inconsistent scales.)
            const double SymbolRefMm = 10.0;
            double scale = sizePx / SymbolRefMm;  // px per mm

            // Align the snap origin to the device centre position
            double ox = cx - symbol.SnapOriginXMm * scale;
            double oy = cy - symbol.SnapOriginYMm * scale;

            foreach (var el in symbol.Elements)
            {
                var shape = CreateDiagramShape(el, scale, ox, oy, defaultStroke);
                if (shape == null) continue;
                DiagramCanvas.Children.Add(shape);
            }
        }

        private static UIElement CreateDiagramShape(SymbolElement el, double scale,
                                                     double ox, double oy, Brush defaultStroke)
        {
            var stroke = TryParseBrush(el.StrokeColor) ?? defaultStroke;
            var fill   = el.IsFilled ? (TryParseBrush(el.FillColor) ?? Brushes.Transparent) : Brushes.Transparent;
            double thick = Math.Max(0.6, el.StrokeThicknessMm * scale);

            switch (el.Type)
            {
                case SymbolElementType.Line:
                {
                    if (el.Points.Count < 2) return null;
                    return new Line
                    {
                        X1 = ox + el.Points[0].X * scale, Y1 = oy + el.Points[0].Y * scale,
                        X2 = ox + el.Points[1].X * scale, Y2 = oy + el.Points[1].Y * scale,
                        Stroke = stroke, StrokeThickness = thick, IsHitTestVisible = false
                    };
                }
                case SymbolElementType.Polyline:
                {
                    if (el.Points.Count < 2) return null;
                    var pts = new PointCollection(
                        el.Points.Select(p => new Point(ox + p.X * scale, oy + p.Y * scale)));
                    if (el.IsClosed || el.IsFilled)
                        return new Polygon  { Points = pts, Stroke = stroke, StrokeThickness = thick, Fill = fill, IsHitTestVisible = false };
                    return new Polyline { Points = pts, Stroke = stroke, StrokeThickness = thick, IsHitTestVisible = false };
                }
                case SymbolElementType.Circle:
                {
                    if (el.Points.Count < 2) return null;
                    double cx2 = ox + el.Points[0].X * scale, cy2 = oy + el.Points[0].Y * scale;
                    double r = Math.Sqrt(
                        Math.Pow((ox + el.Points[1].X * scale) - cx2, 2) +
                        Math.Pow((oy + el.Points[1].Y * scale) - cy2, 2));
                    if (r < 0.3) return null;
                    var e2 = new Ellipse { Width = r * 2, Height = r * 2, Stroke = stroke, StrokeThickness = thick, Fill = fill, IsHitTestVisible = false };
                    Canvas.SetLeft(e2, cx2 - r);
                    Canvas.SetTop(e2,  cy2 - r);
                    return e2;
                }
                case SymbolElementType.Rectangle:
                {
                    if (el.Points.Count < 2) return null;
                    double rx = Math.Min(el.Points[0].X, el.Points[1].X) * scale + ox;
                    double ry = Math.Min(el.Points[0].Y, el.Points[1].Y) * scale + oy;
                    double rw = Math.Abs(el.Points[1].X - el.Points[0].X) * scale;
                    double rh = Math.Abs(el.Points[1].Y - el.Points[0].Y) * scale;
                    if (rw < 0.5 || rh < 0.5) return null;
                    var rect = new System.Windows.Shapes.Rectangle { Width = rw, Height = rh, Stroke = stroke, StrokeThickness = thick, Fill = fill, IsHitTestVisible = false };
                    Canvas.SetLeft(rect, rx);
                    Canvas.SetTop(rect,  ry);
                    return rect;
                }
            }
            return null;
        }

        private static Brush TryParseBrush(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return null;
            try
            {
                var c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
                return new SolidColorBrush(c);
            }
            catch { return null; }
        }
    }
}
