using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using Pulse.Core.Diagnostics;

namespace Pulse.Core.Settings
{
    /// <summary>
    /// Reads and writes the <see cref="DeviceConfigStore"/> to/from a local JSON file
    /// at <c>%APPDATA%\Pulse\device-config.json</c>.
    /// </summary>
    public static class DeviceConfigService
    {
        /// <summary>Fired on the calling thread whenever the config is saved to disk.</summary>
        public static event Action ConfigSaved;

        private static readonly string StorePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Pulse",
            "device-config.json");

        private sealed class ModuleConfigCache
        {
            public readonly object Gate = new object();
            public readonly Dictionary<string, object> Values =
                new Dictionary<string, object>(StringComparer.Ordinal);
        }

        private static readonly ConditionalWeakTable<DeviceConfigStore, ModuleConfigCache>
            ModuleConfigCaches = new ConditionalWeakTable<DeviceConfigStore, ModuleConfigCache>();

        internal static DateTime GetLastWriteTimeUtc()
            => File.Exists(StorePath) ? File.GetLastWriteTimeUtc(StorePath) : DateTime.MinValue;

        /// <summary>
        /// Load the device configuration from disk.
        /// Returns an empty <see cref="DeviceConfigStore"/> if the file does not exist or cannot be read.
        /// </summary>
        public static DeviceConfigStore Load()
        {
            using (PerformanceScope performance = PerformanceTrace.Start("Config.Device.Load"))
            {
            try
            {
                if (File.Exists(StorePath))
                {
                    var json = File.ReadAllText(StorePath);
                    performance.SetCounter("bytes", json.Length);
                    var store = DeserializeOrDefault(json);
                    performance.SetCounter("controlPanels", store.ControlPanels?.Count ?? 0);
                    performance.SetCounter("loopModules", store.LoopModules?.Count ?? 0);
                    performance.SetCounter("wires", store.Wires?.Count ?? 0);
                    return store;
                }
            }
            catch
            {
                // Fall through — return fresh store
            }

            return new DeviceConfigStore();
            }
        }

        internal static DeviceConfigStore DeserializeOrDefault(string json)
        {
            try
            {
                return JsonConvert.DeserializeObject<DeviceConfigStore>(json)
                       ?? new DeviceConfigStore();
            }
            catch
            {
                return new DeviceConfigStore();
            }
        }

        /// <summary>
        /// Persist the device configuration to disk, creating the directory if needed.
        /// </summary>
        public static void Save(DeviceConfigStore store)
        {
            using (PerformanceScope performance = PerformanceTrace.Start("Config.Device.Save"))
            {
            if (store == null) throw new ArgumentNullException(nameof(store));

            var dir = Path.GetDirectoryName(StorePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            var json = JsonConvert.SerializeObject(store, Formatting.Indented);
            performance.SetCounter("bytes", json.Length);
            File.WriteAllText(StorePath, json);
            ModuleConfigCaches.Remove(store);
            ConfigSaved?.Invoke();
            }
        }

        /// <summary>
        /// Load the module-specific hardware config for <paramref name="moduleId"/> from the store.
        /// Returns a default-constructed <typeparamref name="T"/> if no blob exists yet.
        /// </summary>
        public static T LoadModuleConfig<T>(string moduleId) where T : IModuleDeviceConfig, new()
        {
            if (string.IsNullOrEmpty(moduleId)) throw new ArgumentNullException(nameof(moduleId));
            var store = Load();
            if (store.ModuleConfigBlobs != null &&
                store.ModuleConfigBlobs.TryGetValue(moduleId, out var json) &&
                !string.IsNullOrEmpty(json))
            {
                var result = JsonConvert.DeserializeObject<T>(json);
                return result != null ? result : new T();
            }
            return new T();
        }

        /// <summary>
        /// Load the module-specific hardware config for <paramref name="moduleId"/> from an
        /// already-loaded <paramref name="store"/>, without touching disk.
        /// Returns a default-constructed <typeparamref name="T"/> if no blob exists yet.
        /// </summary>
        public static T LoadModuleConfig<T>(DeviceConfigStore store, string moduleId)
            where T : IModuleDeviceConfig, new()
        {
            if (store == null)  throw new ArgumentNullException(nameof(store));
            if (string.IsNullOrEmpty(moduleId)) throw new ArgumentNullException(nameof(moduleId));

            ModuleConfigCache cache = ModuleConfigCaches.GetOrCreateValue(store);
            string cacheKey = moduleId + "|" + typeof(T).AssemblyQualifiedName;
            lock (cache.Gate)
            {
                if (cache.Values.TryGetValue(cacheKey, out object cached))
                    return (T)cached;

                T result = new T();
                if (store.ModuleConfigBlobs != null &&
                    store.ModuleConfigBlobs.TryGetValue(moduleId, out var json) &&
                    !string.IsNullOrEmpty(json))
                {
                    T parsed = JsonConvert.DeserializeObject<T>(json);
                    result = parsed != null ? parsed : new T();
                }

                cache.Values[cacheKey] = result;
                return result;
            }
        }

        /// <summary>Update a module blob on an already-loaded store without performing I/O.</summary>
        public static void SetModuleConfig<T>(
            DeviceConfigStore store,
            string moduleId,
            T config)
            where T : IModuleDeviceConfig
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (string.IsNullOrEmpty(moduleId)) throw new ArgumentNullException(nameof(moduleId));
            if (config == null) throw new ArgumentNullException(nameof(config));

            if (store.ModuleConfigBlobs == null)
                store.ModuleConfigBlobs = new Dictionary<string, string>();
            store.ModuleConfigBlobs[moduleId] = JsonConvert.SerializeObject(config, Formatting.Indented);

            ModuleConfigCache cache = ModuleConfigCaches.GetOrCreateValue(store);
            string cacheKey = moduleId + "|" + typeof(T).AssemblyQualifiedName;
            lock (cache.Gate)
                cache.Values[cacheKey] = config;
        }

        /// <summary>
        /// Persist the module-specific hardware config for <paramref name="moduleId"/> to disk.
        /// Only the module's blob is updated; all other store data is preserved.
        /// </summary>
        public static void SaveModuleConfig(string moduleId, IModuleDeviceConfig config)
        {
            if (string.IsNullOrEmpty(moduleId)) throw new ArgumentNullException(nameof(moduleId));
            if (config == null) throw new ArgumentNullException(nameof(config));

            var store = Load();
            SetModuleConfig(store, moduleId, config);
            Save(store);
        }
    }
}
