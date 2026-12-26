using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Shell;
using MaterialDesignThemes.Wpf;

namespace Pulse.UI
{
    /// <summary>
    /// The main window's frame for Pulse's other windows: no Windows title bar; the top strip moves the window and has the
    /// same buttons. The window's top <see cref="CaptionHeight"/> units must hold no controls of its own.
    /// </summary>
    public static class DialogFrame
    {
        public const double CaptionHeight = 52;

        /// <summary>
        /// Gives the window its frame and the current appearance. Call after InitializeComponent. A window that stays open beside
        /// the main window can also be minimized.
        /// </summary>
        public static void Apply(Window window, bool canMinimize = false)
        {
            ThemeManager.Attach(window);
            WindowChrome.SetWindowChrome(window, new WindowChrome
            {
                CaptionHeight = CaptionHeight,
                CornerRadius = new CornerRadius(0),
                GlassFrameThickness = new Thickness(0, 0, 0, 1),
                NonClientFrameEdges = NonClientFrameEdges.None,
                ResizeBorderThickness = new Thickness(6),
                UseAeroCaptionButtons = false
            });

            var content = (UIElement)window.Content;
            window.Content = null;
            var root = new Grid();
            root.SetResourceReference(Panel.BackgroundProperty, "Window.Background");
            root.Children.Add(content);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top
            };
            if (canMinimize)
            {
                Button minimize = CaptionButton(Icon(PackIconKind.WindowMinimize), "CaptionButton", "Minimize");
                minimize.Click += (s, e) => SystemCommands.MinimizeWindow(window);
                buttons.Children.Add(minimize);
            }
            PackIcon sizeIcon = null;
            Button resize = null;
            if (window.ResizeMode == ResizeMode.CanResize || window.ResizeMode == ResizeMode.CanResizeWithGrip)
            {
                sizeIcon = Icon(PackIconKind.WindowMaximize);
                resize = CaptionButton(sizeIcon, "CaptionButton", "Maximize");
                resize.Click += (s, e) => ToggleMaximized(window);
                buttons.Children.Add(resize);
            }
            Button close = CaptionButton(Icon(PackIconKind.WindowClose), "CaptionCloseButton", "Close");
            close.Click += (s, e) => window.Close();
            buttons.Children.Add(close);
            root.Children.Add(buttons);
            window.Content = root;

            window.StateChanged += (s, e) => UpdateMaximized(window, root, resize, sizeIcon);
        }

        public static void ToggleMaximized(Window window)
        {
            if (window.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(window);
            else SystemCommands.MaximizeWindow(window);
        }

        /// <summary>
        /// A maximized window that draws its own frame extends past the work area by the resize frame, so its content is padded
        /// back in; the button says what it does next.
        /// </summary>
        public static void UpdateMaximized(Window window, FrameworkElement root, Button button, PackIcon icon)
        {
            bool isMaximized = window.WindowState == WindowState.Maximized;
            Thickness frame = SystemParameters.WindowResizeBorderThickness;
            root.Margin = isMaximized
                ? new Thickness(frame.Left + 4, frame.Top + 4, frame.Right + 4, frame.Bottom + 4)
                : new Thickness(0);
            if (button == null) return;
            icon.Kind = isMaximized ? PackIconKind.WindowRestore : PackIconKind.WindowMaximize;
            Name(button, isMaximized ? "Restore down" : "Maximize");
        }

        private static PackIcon Icon(PackIconKind kind) => new PackIcon { Kind = kind, Width = 14, Height = 14 };

        private static Button CaptionButton(PackIcon icon, string style, string name)
        {
            var button = new Button { Content = icon };
            button.SetResourceReference(FrameworkElement.StyleProperty, style);
            Name(button, name);
            return button;
        }

        private static void Name(Button button, string name)
        {
            button.ToolTip = name;
            AutomationProperties.SetName(button, name);
        }
    }
}
