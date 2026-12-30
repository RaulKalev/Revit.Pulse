using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Pulse.Core.Diagnostics;

namespace Pulse.Core.Settings
{
    /// <summary>
    /// User-editable labels and counts for a single fire-alarm panel symbol on the diagram canvas.
    /// Keyed by panel name inside <see cref="DiagramCanvasSettings.PanelSettings"/>.
    /// </summary>
    public class PanelDiagramSettings
    {
        /// <summary>
        /// Subtitle shown inside the panel symbol (the "Tulekahjusignalisatsiooni…" line).
        /// Supports two display lines separated by '\n'.
        /// </summary>
        [JsonProperty("name")]
        public string Name { get; set; } = "Tulekahjusignalisatsiooni keskseade\nAnaloogadresseeritav";

        /// <summary>Number of output cells drawn below the panel symbol.</summary>
        [JsonProperty("outCount")]
        public int OutCount { get; set; } = 5;

        /// <summary>Supply label drawn at the bottom-right corner of the panel symbol.</summary>
        [JsonProperty("supply")]
        public string Supply { get; set; } = "Toide 230V";

        /// <summary>
        /// Per-output custom labels. Index 0 = Out1, etc.
        /// Shorter than OutCount → remaining outputs fall back to "Out{n}".
        /// </summary>
        [JsonProperty("outputLabels")]
        public List<string> OutputLabels { get; set; } = new List<string>();
    }

    /// <summary>
    /// Per-machine visual settings for the diagram canvas panel.
    /// Saved to %APPDATA%\Pulse\diagram-canvas-settings.json.
    /// </summary>
    public class DiagramCanvasSettings
    {
        /// <summary>The look the settings were made for: 0 before the diagram took the look of the Revit drawings.</summary>
        [JsonProperty("look")]
        public int Look { get; set; }

        /// <summary>
        /// Least vertical distance (in canvas pixels) between adjacent wire rows of the same loop. Rows with tall symbols
        /// or tags stand further apart by themselves.
        /// Default: 13.0 px.
        /// </summary>
        [JsonProperty("wireSpacingPx")]
        public double WireSpacingPx { get; set; } = 13.0;

        /// <summary>
        /// Fixed horizontal distance (in canvas pixels) between consecutive device slots
        /// on a loop wire.  0 means automatic, as in the Revit drawings. Less makes the symbols smaller.
        /// Default: 0 (automatic).
        /// </summary>
        [JsonProperty("deviceSpacingPx")]
        public double DeviceSpacingPx { get; set; } = 0.0;

        /// <summary>
        /// When true, runs of 4+ consecutive same-type devices on a wire row are collapsed
        /// to first … last with the middle replaced by a ··· marker and a gap in the wire line.
        /// Default: true.
        /// </summary>
        [JsonProperty("showRepetitions")]
        public bool ShowRepetitions { get; set; } = true;

        /// <summary>
        /// When true, each device slot displays a small upright address tag above it.
        /// Default: true.
        /// </summary>
        [JsonProperty("showAddressLabels")]
        public bool ShowAddressLabels { get; set; } = true;

        /// <summary>When true, validation badges and capacity chips are rendered.</summary>
        [JsonProperty("showWarnings")]
        public bool ShowWarnings { get; set; } = true;

        /// <summary>
        /// Vertical distance in canvas pixels between the wire centre and the
        /// near edge of the address label. Default: 10 px.
        /// </summary>
        [JsonProperty("labelOffsetPx")]
        public double LabelOffsetPx { get; set; } = 10.0;

        /// <summary>
        /// Per-panel overrides for subtitle, output count and supply label.
        /// Keyed by panel name.
        /// </summary>
        [JsonProperty("panelSettings")]
        public Dictionary<string, PanelDiagramSettings> PanelSettings { get; set; }
            = new Dictionary<string, PanelDiagramSettings>();

        /// <summary>
        /// ID of the <see cref="PaperSizeConfig"/> currently selected in the diagram canvas.
        /// Empty string means no paper size is selected.
        /// </summary>
        [JsonProperty("selectedPaperSizeId")]
        public string SelectedPaperSizeId { get; set; } = string.Empty;

        /// <summary>The same settings with another paper.</summary>
        public DiagramCanvasSettings OnPaper(string paperSizeId)
        {
            var copy = (DiagramCanvasSettings)MemberwiseClone();
            copy.SelectedPaperSizeId = paperSizeId;
            return copy;
        }

        private const int CurrentLook = 1;

        /// <summary>
        /// Settings saved for the earlier look start with the new one once: address tags on, long rows shortened, distances
        /// as in the drawings. After that every choice is the user's again.
        /// </summary>
        public DiagramCanvasSettings InCurrentLook()
        {
            if (Look >= CurrentLook) return this;
            Look = CurrentLook;
            ShowAddressLabels = true;
            ShowRepetitions = true;
            DeviceSpacingPx = 0;
            WireSpacingPx = 13;
            LabelOffsetPx = 10;
            return this;
        }
    }

    /// <summary>
    /// Reads and writes <see cref="DiagramCanvasSettings"/> to a local JSON file.
    /// </summary>
    public static class DiagramCanvasSettingsService
    {
        public static event Action ConfigSaved;

        private static readonly string StorePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Pulse",
            "diagram-canvas-settings.json");

        internal static DateTime GetLastWriteTimeUtc()
            => File.Exists(StorePath) ? File.GetLastWriteTimeUtc(StorePath) : DateTime.MinValue;

        public static DiagramCanvasSettings Load()
        {
            using (PerformanceScope performance = PerformanceTrace.Start("Config.DiagramCanvas.Load"))
            {
            try
            {
                if (File.Exists(StorePath))
                {
                    var json = File.ReadAllText(StorePath);
                    performance.SetCounter("bytes", json.Length);
                    return (JsonConvert.DeserializeObject<DiagramCanvasSettings>(json)
                           ?? new DiagramCanvasSettings()).InCurrentLook();
                }
            }
            catch { /* fall through */ }
            return new DiagramCanvasSettings().InCurrentLook();
            }
        }

        public static void Save(DiagramCanvasSettings settings)
        {
            using (PerformanceScope performance = PerformanceTrace.Start("Config.DiagramCanvas.Save"))
            {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            var dir = Path.GetDirectoryName(StorePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            string json = JsonConvert.SerializeObject(settings, Formatting.Indented);
            performance.SetCounter("bytes", json.Length);
            File.WriteAllText(StorePath, json);
            ConfigSaved?.Invoke();
            }
        }
    }
}
