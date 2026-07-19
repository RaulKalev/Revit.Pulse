using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulse.Core.Modules;
using Pulse.Core.Settings;

namespace Pulse.Modules.FireAlarm
{
    /// <summary>
    /// Owns the DeviceType → <see cref="DeviceRole"/> assignments for the
    /// Fire Alarm module.
    ///
    /// Roles are persisted as an opaque JSON blob in
    /// <see cref="TopologyAssignmentsStore.ModuleBlobs"/> under
    /// <see cref="BlobKey"/>, so Core carries no dependency on the FA-specific
    /// <see cref="DeviceRole"/> type. The blob is a
    /// <c>Dictionary&lt;string, string&gt;</c> of normalised DeviceType key →
    /// stable enum name, so renumbering the enum never corrupts stored data.
    ///
    /// The service maintains a lazy in-memory cache of the deserialised
    /// dictionary. The cache is invalidated by calling <see cref="OnStoreLoaded"/>
    /// whenever <see cref="TopologyAssignmentsService.Load"/> replaces the
    /// underlying store (i.e. on every document open / module switch).
    /// </summary>
    public sealed class FireAlarmDeviceRoleService
    {
        /// <summary>
        /// The key under which this service stores its blob in
        /// <see cref="TopologyAssignmentsStore.ModuleBlobs"/>.
        /// </summary>
        public const string BlobKey = "FireAlarm.DeviceRoles";

        private readonly TopologyAssignmentsService _assignmentsService;
        private Dictionary<string, DeviceRole> _cache;

        public FireAlarmDeviceRoleService(TopologyAssignmentsService assignmentsService)
        {
            _assignmentsService = assignmentsService
                ?? throw new ArgumentNullException(nameof(assignmentsService));
        }

        // ── Cache lifecycle ──────────────────────────────────────────────────────────

        /// <summary>
        /// Invalidates the in-memory cache. Must be called immediately after
        /// <see cref="TopologyAssignmentsService.Load"/> replaces the store so the
        /// next access re-deserialises from the new blob.
        /// </summary>
        public void OnStoreLoaded()
        {
            _cache = null;
        }

        // ── Read access ──────────────────────────────────────────────────────────────

        /// <summary>
        /// Live read-only view of all role assignments keyed by normalised
        /// DeviceType. Never null — empty when no roles are assigned.
        /// Entries never carry <see cref="DeviceRole.None"/>.
        /// </summary>
        public IReadOnlyDictionary<string, DeviceRole> Roles => EnsureCache();

        /// <summary>
        /// Returns the assigned role for a raw DeviceType string
        /// (normalised internally), or <see cref="DeviceRole.None"/>.
        /// </summary>
        public DeviceRole GetRole(string deviceType)
        {
            EnsureCache().TryGetValue(DeviceRoles.NormalizeType(deviceType), out var role);
            return role;
        }

        // ── Write access ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Replaces the full role map with <paramref name="roles"/> (normalised
        /// DeviceType key → role; <see cref="DeviceRole.None"/> entries are dropped)
        /// and serialises it into the store. The caller is responsible for the
        /// subsequent <see cref="TopologyAssignmentsService.RequestSave"/>.
        /// </summary>
        public void ApplyRoles(IReadOnlyDictionary<string, DeviceRole> roles)
        {
            var cache = new Dictionary<string, DeviceRole>(StringComparer.OrdinalIgnoreCase);
            if (roles != null)
            {
                foreach (var kvp in roles)
                {
                    if (kvp.Value == DeviceRole.None) continue;
                    cache[DeviceRoles.NormalizeType(kvp.Key)] = kvp.Value;
                }
            }
            _cache = cache;
            PersistToStore();
        }

        // ── Private helpers ──────────────────────────────────────────────────────────

        private Dictionary<string, DeviceRole> EnsureCache()
        {
            if (_cache != null) return _cache;

            _cache = new Dictionary<string, DeviceRole>(StringComparer.OrdinalIgnoreCase);

            _assignmentsService.Store.ModuleBlobs.TryGetValue(BlobKey, out var json);
            if (!string.IsNullOrEmpty(json))
            {
                Dictionary<string, string> raw = null;
                try
                {
                    raw = JsonConvert.DeserializeObject<Dictionary<string, string>>(json);
                }
                catch
                {
                    // Corrupt blob — treat as no assignments rather than failing the load.
                }

                if (raw != null)
                {
                    foreach (var kvp in raw)
                    {
                        var role = DeviceRoles.Parse(kvp.Value);
                        if (role != DeviceRole.None)
                            _cache[DeviceRoles.NormalizeType(kvp.Key)] = role;
                    }
                }
            }
            return _cache;
        }

        private void PersistToStore()
        {
            var raw = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in EnsureCache())
                raw[kvp.Key] = kvp.Value.ToString();
            _assignmentsService.Store.ModuleBlobs[BlobKey] = JsonConvert.SerializeObject(raw);
        }
    }
}
