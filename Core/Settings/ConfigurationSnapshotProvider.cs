using System;
using System.Collections.Generic;

namespace Pulse.Core.Settings
{
    [Flags]
    public enum ConfigurationSnapshotKind
    {
        None = 0,
        DeviceConfig = 1,
        CustomSymbols = 2,
        DiagramCanvas = 4,
        All = DeviceConfig | CustomSymbols | DiagramCanvas
    }

    public sealed class ConfigurationSnapshotChangedEventArgs : EventArgs
    {
        public ConfigurationSnapshotKind Kind { get; }
        public long Revision { get; }

        public ConfigurationSnapshotChangedEventArgs(
            ConfigurationSnapshotKind kind,
            long revision)
        {
            Kind = kind;
            Revision = revision;
        }
    }

    /// <summary>
    /// Stable, read-mostly configuration values used by one or more refresh/UI operations.
    /// Consumers must not mutate DeviceConfig or CustomSymbols. DiagramCanvas is mutated only
    /// by the owning diagram settings editor immediately before saving and invalidating it.
    /// </summary>
    public sealed class ConfigurationSnapshot
    {
        public long Revision { get; }
        public DeviceConfigStore DeviceConfig { get; }
        public IReadOnlyList<CustomSymbolDefinition> CustomSymbols { get; }
        public DiagramCanvasSettings DiagramCanvas { get; }

        internal ConfigurationSnapshot(
            long revision,
            DeviceConfigStore deviceConfig,
            IReadOnlyList<CustomSymbolDefinition> customSymbols,
            DiagramCanvasSettings diagramCanvas)
        {
            Revision = revision;
            DeviceConfig = deviceConfig ?? new DeviceConfigStore();
            CustomSymbols = customSymbols ?? new List<CustomSymbolDefinition>();
            DiagramCanvas = diagramCanvas ?? new DiagramCanvasSettings();
        }

        /// <summary>
        /// Returns the module config parsed once for this snapshot's device-store identity.
        /// </summary>
        public T GetModuleConfig<T>(string moduleId)
            where T : IModuleDeviceConfig, new()
        {
            return DeviceConfigService.LoadModuleConfig<T>(DeviceConfig, moduleId);
        }
    }

    /// <summary>File/service boundary used by the provider and deterministic unit tests.</summary>
    public interface IConfigurationSnapshotSource
    {
        event Action<ConfigurationSnapshotKind> Changed;

        DeviceConfigStore LoadDeviceConfig();
        IReadOnlyList<CustomSymbolDefinition> LoadCustomSymbols();
        DiagramCanvasSettings LoadDiagramCanvasSettings();

        DateTime GetDeviceConfigLastWriteTimeUtc();
        DateTime GetCustomSymbolsLastWriteTimeUtc();
        DateTime GetDiagramCanvasLastWriteTimeUtc();
    }

    public interface IConfigurationSnapshotProvider
    {
        long ConfigurationRevision { get; }
        event EventHandler<ConfigurationSnapshotChangedEventArgs> SnapshotChanged;

        ConfigurationSnapshot GetSnapshot(bool checkForExternalChanges = false);
        void CheckForExternalChanges();
        void Invalidate(ConfigurationSnapshotKind kind);
    }

    /// <summary>
    /// Process/session cache for JSON-backed configuration. Reads each source at most once per
    /// invalidated component revision and atomically publishes complete snapshots.
    /// </summary>
    public sealed class ConfigurationSnapshotProvider : IConfigurationSnapshotProvider, IDisposable
    {
        private static readonly Lazy<ConfigurationSnapshotProvider> SharedInstance =
            new Lazy<ConfigurationSnapshotProvider>(() =>
                new ConfigurationSnapshotProvider(new FileConfigurationSnapshotSource()));

        private readonly object _gate = new object();
        private readonly IConfigurationSnapshotSource _source;

        private DeviceConfigStore _deviceConfig;
        private IReadOnlyList<CustomSymbolDefinition> _customSymbols;
        private DiagramCanvasSettings _diagramCanvas;
        private ConfigurationSnapshot _snapshot;

        private DateTime _deviceTimestampUtc;
        private DateTime _symbolsTimestampUtc;
        private DateTime _canvasTimestampUtc;
        private long _revision;
        private bool _disposed;

        public static ConfigurationSnapshotProvider Shared => SharedInstance.Value;

        public event EventHandler<ConfigurationSnapshotChangedEventArgs> SnapshotChanged;

        public long ConfigurationRevision
        {
            get { lock (_gate) return _revision; }
        }

        public ConfigurationSnapshotProvider(IConfigurationSnapshotSource source)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
            _source.Changed += OnSourceChanged;
        }

        public ConfigurationSnapshot GetSnapshot(bool checkForExternalChanges = false)
        {
            if (checkForExternalChanges) CheckForExternalChanges();

            lock (_gate)
            {
                ThrowIfDisposed();

                if (_deviceConfig == null)
                {
                    _deviceConfig = _source.LoadDeviceConfig() ?? new DeviceConfigStore();
                    _deviceTimestampUtc = _source.GetDeviceConfigLastWriteTimeUtc();
                }
                if (_customSymbols == null)
                {
                    _customSymbols = _source.LoadCustomSymbols()
                        ?? new List<CustomSymbolDefinition>();
                    _symbolsTimestampUtc = _source.GetCustomSymbolsLastWriteTimeUtc();
                }
                if (_diagramCanvas == null)
                {
                    _diagramCanvas = _source.LoadDiagramCanvasSettings()
                        ?? new DiagramCanvasSettings();
                    _canvasTimestampUtc = _source.GetDiagramCanvasLastWriteTimeUtc();
                }

                if (_revision == 0)
                    _revision = 1;

                if (_snapshot == null)
                {
                    _snapshot = new ConfigurationSnapshot(
                        _revision,
                        _deviceConfig,
                        _customSymbols,
                        _diagramCanvas);
                }

                return _snapshot;
            }
        }

        public void CheckForExternalChanges()
        {
            ConfigurationSnapshotKind changed = ConfigurationSnapshotKind.None;

            lock (_gate)
            {
                ThrowIfDisposed();

                if (_deviceConfig != null
                    && _source.GetDeviceConfigLastWriteTimeUtc() != _deviceTimestampUtc)
                    changed |= ConfigurationSnapshotKind.DeviceConfig;
                if (_customSymbols != null
                    && _source.GetCustomSymbolsLastWriteTimeUtc() != _symbolsTimestampUtc)
                    changed |= ConfigurationSnapshotKind.CustomSymbols;
                if (_diagramCanvas != null
                    && _source.GetDiagramCanvasLastWriteTimeUtc() != _canvasTimestampUtc)
                    changed |= ConfigurationSnapshotKind.DiagramCanvas;
            }

            if (changed != ConfigurationSnapshotKind.None)
                Invalidate(changed);
        }

        public void Invalidate(ConfigurationSnapshotKind kind)
        {
            if (kind == ConfigurationSnapshotKind.None) return;

            long revision;
            lock (_gate)
            {
                ThrowIfDisposed();

                if ((kind & ConfigurationSnapshotKind.DeviceConfig) != 0)
                    _deviceConfig = null;
                if ((kind & ConfigurationSnapshotKind.CustomSymbols) != 0)
                    _customSymbols = null;
                if ((kind & ConfigurationSnapshotKind.DiagramCanvas) != 0)
                    _diagramCanvas = null;

                _snapshot = null;
                revision = ++_revision;
            }

            SnapshotChanged?.Invoke(
                this,
                new ConfigurationSnapshotChangedEventArgs(kind, revision));
        }

        private void OnSourceChanged(ConfigurationSnapshotKind kind)
        {
            Invalidate(kind);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _source.Changed -= OnSourceChanged;
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ConfigurationSnapshotProvider));
        }
    }

    internal sealed class FileConfigurationSnapshotSource : IConfigurationSnapshotSource
    {
        public event Action<ConfigurationSnapshotKind> Changed;

        public FileConfigurationSnapshotSource()
        {
            DeviceConfigService.ConfigSaved += OnDeviceConfigSaved;
            CustomSymbolLibraryService.ConfigSaved += OnCustomSymbolsSaved;
            DiagramCanvasSettingsService.ConfigSaved += OnDiagramCanvasSaved;
        }

        public DeviceConfigStore LoadDeviceConfig() => DeviceConfigService.Load();

        public IReadOnlyList<CustomSymbolDefinition> LoadCustomSymbols()
            => CustomSymbolLibraryService.Load();

        public DiagramCanvasSettings LoadDiagramCanvasSettings()
            => DiagramCanvasSettingsService.Load();

        public DateTime GetDeviceConfigLastWriteTimeUtc()
            => DeviceConfigService.GetLastWriteTimeUtc();

        public DateTime GetCustomSymbolsLastWriteTimeUtc()
            => CustomSymbolLibraryService.GetLastWriteTimeUtc();

        public DateTime GetDiagramCanvasLastWriteTimeUtc()
            => DiagramCanvasSettingsService.GetLastWriteTimeUtc();

        private void OnDeviceConfigSaved()
            => Changed?.Invoke(ConfigurationSnapshotKind.DeviceConfig);

        private void OnCustomSymbolsSaved()
            => Changed?.Invoke(ConfigurationSnapshotKind.CustomSymbols);

        private void OnDiagramCanvasSaved()
            => Changed?.Invoke(ConfigurationSnapshotKind.DiagramCanvas);
    }
}
