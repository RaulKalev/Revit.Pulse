using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Pulse.Core.Diagnostics;

namespace Pulse.Core.Settings
{
    /// <summary>
    /// Reads and writes the user's custom symbol library to
    /// <c>%APPDATA%\Pulse\custom-symbols.json</c>.
    /// </summary>
    public static class CustomSymbolLibraryService
    {
        public static event Action ConfigSaved;

        private static readonly string StorePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Pulse",
            "custom-symbols.json");

        internal static DateTime GetLastWriteTimeUtc()
            => File.Exists(StorePath) ? File.GetLastWriteTimeUtc(StorePath) : DateTime.MinValue;

        /// <summary>
        /// Load all custom symbol definitions from disk.
        /// Returns an empty list if the file does not exist or cannot be parsed.
        /// </summary>
        public static List<CustomSymbolDefinition> Load()
        {
            using (PerformanceScope performance = PerformanceTrace.Start("Config.Symbols.Load"))
            {
            try
            {
                if (File.Exists(StorePath))
                {
                    var json = File.ReadAllText(StorePath);
                    performance.SetCounter("bytes", json.Length);
                    var symbols = JsonConvert.DeserializeObject<List<CustomSymbolDefinition>>(json)
                                  ?? new List<CustomSymbolDefinition>();
                    performance.SetCounter("symbols", symbols.Count);
                    return symbols;
                }
            }
            catch
            {
                // Fall through
            }

            return new List<CustomSymbolDefinition>();
            }
        }

        /// <summary>
        /// Persist the full symbol library to disk, creating the directory if needed.
        /// </summary>
        public static void Save(IEnumerable<CustomSymbolDefinition> library)
        {
            using (PerformanceScope performance = PerformanceTrace.Start("Config.Symbols.Save"))
            {
            if (library == null) throw new ArgumentNullException(nameof(library));

            var dir = Path.GetDirectoryName(StorePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            var json = JsonConvert.SerializeObject(library, Formatting.Indented);
            performance.SetCounter("bytes", json.Length);
            File.WriteAllText(StorePath, json);
            ConfigSaved?.Invoke();
            }
        }
    }
}
