using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Newtonsoft.Json;

namespace Pulse.UI
{
    /// <summary>
    /// The appearance of every Pulse window: the dark or light palette, plus the Windows accessibility preferences
    ///  - High contrast       → palette built from the system high-contrast colours,
    ///  - Transparency off    → solid materials (no gradients/shadows),
    ///  - Animations off      → <see cref="ReducedMotion"/> (the Motion helper fades only).
    /// Only the palette dictionary is swapped; the shared styles stay merged. The choice is kept per user in
    /// %APPDATA%\Pulse\appearance.json, so it is the same in every project and window.
    /// </summary>
    public static class ThemeManager
    {
        private class Appearance
        {
            public bool IsDarkMode { get; set; } = true;
        }

        private const string ThemeFolder = "pack://application:,,,/Pulse;component/UI/Themes/";

        private static readonly Dictionary<Window, ResourceDictionary[]> Applied = new Dictionary<Window, ResourceDictionary[]>();
        private static Appearance _appearance;

        /// <summary>Preferences file. Overridable so test harnesses never touch the user's real preferences.</summary>
        public static string PrefsPath { get; set; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pulse", "appearance.json");

        /// <summary>Dark or light. Setting it changes every open window at once and remembers the choice.</summary>
        public static bool IsDarkMode
        {
            get => Current.IsDarkMode;
            set
            {
                if (Current.IsDarkMode == value) return;
                Current.IsDarkMode = value;
                Save();
                ApplyToAll();
            }
        }

        /// <summary>Raised after the open windows have got another palette.</summary>
        public static event EventHandler ThemeChanged;

        /// <summary>Gives the window the current palette and keeps it up to date until the window closes.</summary>
        public static void Attach(Window window)
        {
            if (window == null || Applied.ContainsKey(window)) return;
            SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
            SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
            Apply(window);
            window.Closed += (s, e) =>
            {
                Applied.Remove(window);
                if (Applied.Count == 0) SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
            };
        }

        // ------------------------------------------------------------------ accessibility preferences

        /// <summary>Windows "Animation effects" switched off.</summary>
        public static bool ReducedMotion => !SystemParameters.ClientAreaAnimation;

        /// <summary>Windows "Transparency effects" (Settings → Personalization → Colors) switched off.</summary>
        private static bool SolidMaterials
        {
            get
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                        return key?.GetValue("EnableTransparency") is int on && on == 0;
                }
                catch
                {
                    return false;
                }
            }
        }

        private static void OnSystemParametersChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SystemParameters.HighContrast)) ApplyToAll();
        }

        // ------------------------------------------------------------------ apply

        private static void ApplyToAll()
        {
            foreach (Window window in Applied.Keys.ToList()) Apply(window);
            ThemeChanged?.Invoke(null, EventArgs.Empty);
        }

        private static void Apply(Window window)
        {
            try
            {
                ResourceDictionary[] palette = BuildDictionaries();
                var merged = window.Resources.MergedDictionaries;

                // The new palette goes in before the old one is taken out, so no key is ever missing in between.
                // It has to win over what is still there, and the last merged dictionary does.
                var old = merged.Where(IsPaletteSource).ToList();
                if (Applied.TryGetValue(window, out ResourceDictionary[] before)) old.AddRange(before);
                foreach (ResourceDictionary dictionary in palette) merged.Add(dictionary);
                foreach (ResourceDictionary dictionary in old) merged.Remove(dictionary);
                Applied[window] = palette;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("Pulse: applying the appearance failed: " + ex);
            }
        }

        /// <summary>The palette that the XAML merges for the designer; the window's own replaces it.</summary>
        private static bool IsPaletteSource(ResourceDictionary dictionary)
        {
            string source = dictionary.Source?.OriginalString;
            return source != null && (source.EndsWith("/DarkTheme.xaml") || source.EndsWith("/LightTheme.xaml"));
        }

        private static ResourceDictionary[] BuildDictionaries()
        {
            if (SystemParameters.HighContrast) return new[] { BuildHighContrast() };

            // A copy without a Source, so that it is never taken for the designer's palette
            var palette = new ResourceDictionary();
            palette.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri(ThemeFolder + (IsDarkMode ? "DarkTheme.xaml" : "LightTheme.xaml"), UriKind.Absolute)
            });
            ResourceDictionary materials = SolidMaterials
                ? BuildSolidMaterials(palette)
                : new ResourceDictionary { ["Shadow.Opacity"] = IsDarkMode ? 0.45 : 0.16 };
            return new[] { palette, materials };
        }

        /// <summary>Reduced transparency: materials become solid surfaces with a defined edge, no shadows.</summary>
        private static ResourceDictionary BuildSolidMaterials(ResourceDictionary palette)
        {
            return new ResourceDictionary
            {
                ["Sidebar.Material"] = palette["Surface.Inset"],
                ["Toolbar.Material"] = palette["Window.Background"],
                ["Floating.Material"] = palette["Surface.Raised"],
                ["Floating.Edge"] = palette["Surface.Stroke"],
                ["Sidebar.Edge"] = palette["Surface.Stroke"],
                ["Shadow.Opacity"] = 0.0
            };
        }

        /// <summary>High contrast: every brush maps to a Windows system colour so the user's scheme is honoured.</summary>
        private static ResourceDictionary BuildHighContrast()
        {
            SolidColorBrush Brush(Color colour)
            {
                var brush = new SolidColorBrush(colour);
                brush.Freeze();
                return brush;
            }

            SolidColorBrush window = Brush(SystemColors.WindowColor);
            SolidColorBrush text = Brush(SystemColors.WindowTextColor);
            SolidColorBrush highlight = Brush(SystemColors.HighlightColor);
            SolidColorBrush hot = Brush(SystemColors.HotTrackColor);
            SolidColorBrush button = Brush(SystemColors.ControlColor);

            var palette = new ResourceDictionary();
            foreach (string key in new[]
            {
                "Window.Background", "Sidebar.Material", "Toolbar.Material", "Floating.Material", "Surface.Content", "Surface.Raised",
                "Surface.Inset", "Input.Fill", "Control.Fill", "Row.Alternate", "Status.Ok.Subtle", "Status.Info.Subtle",
                "Status.Warning.Subtle", "Status.Error.Subtle", "Status.Neutral.Subtle", "Accent.Subtle", "Viewer.CanvasBrush"
            }) palette[key] = window;
            foreach (string key in new[]
            {
                "Window.Stroke", "Sidebar.Edge", "Floating.Edge", "Surface.Stroke", "Separator", "Control.Stroke", "Input.Stroke",
                "Input.StrokeHover", "Text.Primary", "Text.Secondary", "Text.Tertiary", "Status.Ok", "Status.Info", "Status.Warning",
                "Status.Error", "Status.Neutral"
            }) palette[key] = text;
            foreach (string key in new[] { "Accent", "Accent.Hover", "Accent.Pressed", "Row.Selected", "Row.SelectedInactive", "Control.FillPressed", "Control.Plain.Pressed" })
                palette[key] = highlight;
            foreach (string key in new[] { "Control.FillHover", "Control.Plain.Hover", "Row.Hover" }) palette[key] = button;
            palette["Text.Disabled"] = Brush(SystemColors.GrayTextColor);
            palette["Text.OnAccent"] = Brush(SystemColors.HighlightTextColor);
            palette["Accent.Text"] = hot;
            palette["Focus.Ring"] = hot;
            palette["Scrim"] = Brush(Color.FromArgb(0x80, 0, 0, 0));
            palette["Shadow.Color"] = Colors.Black;
            palette["Shadow.Opacity"] = 0.0;
            return palette;
        }

        // ------------------------------------------------------------------ preferences

        private static Appearance Current
        {
            get
            {
                if (_appearance != null) return _appearance;
                try
                {
                    if (File.Exists(PrefsPath)) _appearance = JsonConvert.DeserializeObject<Appearance>(File.ReadAllText(PrefsPath));
                }
                catch
                {
                    // A file that cannot be read leaves the default
                }
                return _appearance ?? (_appearance = new Appearance());
            }
        }

        private static void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PrefsPath));
                File.WriteAllText(PrefsPath, JsonConvert.SerializeObject(Current, Formatting.Indented));
            }
            catch
            {
                // Preferences are best effort
            }
        }
    }
}
