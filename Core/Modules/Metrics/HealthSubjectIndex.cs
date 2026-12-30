using System;
using System.Collections.Generic;
using System.Linq;
using Pulse.Core.Rules;
using Pulse.Core.SystemModel;
using Pulse.Modules.FireAlarm;
using Pulse.Modules.Lighting;

namespace Pulse.Core.Modules.Metrics
{
    /// <summary>
    /// Turns the entity ids in the rules' findings into names and places a person knows. Built once and shared by the
    /// lists of all panels and loops.
    /// </summary>
    public sealed class HealthSubjectIndex
    {
        private readonly Dictionary<string, AddressableDevice> _devices =
            new Dictionary<string, AddressableDevice>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Loop> _loops =
            new Dictionary<string, Loop>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Panel> _panels =
            new Dictionary<string, Panel>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _others =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public bool IsLighting { get; }

        public int DeviceCount => _devices.Count;

        public HealthSubjectIndex(ModuleData data)
        {
            var fireAlarm = data?.GetPayload<FireAlarmPayload>();
            var lighting  = data?.GetPayload<LightingPayload>();
            IsLighting = lighting != null;

            foreach (Panel panel in fireAlarm?.Panels ?? lighting?.Controllers ?? Enumerable.Empty<Panel>())
                _panels[panel.EntityId] = panel;
            foreach (Loop loop in fireAlarm?.Loops ?? lighting?.Lines ?? Enumerable.Empty<Loop>())
                _loops[loop.EntityId] = loop;
            foreach (AddressableDevice device in
                fireAlarm?.Devices ?? lighting?.Devices ?? Enumerable.Empty<AddressableDevice>())
                _devices[device.EntityId] = device;
            foreach (Zone zone in fireAlarm?.Zones ?? lighting?.Zones ?? Enumerable.Empty<Zone>())
                _others[zone.EntityId] = "Zone " + zone.DisplayName;
            foreach (SubCircuit circuit in fireAlarm?.SubCircuits ?? Enumerable.Empty<SubCircuit>())
                _others["subcircuit::" + circuit.Id] = string.IsNullOrWhiteSpace(circuit.Name) ? circuit.Id : circuit.Name;
        }

        /// <summary>The device, loop, zone or circuit of a finding. Null when it is about the system as a whole.</summary>
        public HealthSubject Describe(RuleResult finding)
        {
            if (finding == null) return null;

            AddressableDevice device;
            Loop loop;
            Panel panel;
            string other;
            if (finding.EntityId != null && _devices.TryGetValue(finding.EntityId, out device))
            {
                return new HealthSubject
                {
                    EntityId  = device.EntityId,
                    ElementId = finding.ElementId ?? device.RevitElementId,
                    Label     = device.DisplayName,
                    Detail    = PlaceOf(device),
                };
            }
            if (finding.EntityId != null && _loops.TryGetValue(finding.EntityId, out loop))
            {
                return new HealthSubject
                {
                    EntityId  = loop.EntityId,
                    ElementId = finding.ElementId ?? loop.RevitElementId,
                    Label     = Join(NameOfPanel(loop.PanelId), loop.DisplayName),
                    Detail    = finding.Message,
                };
            }
            if (finding.EntityId != null && _panels.TryGetValue(finding.EntityId, out panel))
            {
                return new HealthSubject
                {
                    EntityId  = panel.EntityId,
                    ElementId = finding.ElementId ?? panel.RevitElementId,
                    Label     = panel.DisplayName,
                    Detail    = finding.Message,
                };
            }
            if (finding.EntityId != null && _others.TryGetValue(finding.EntityId, out other))
            {
                return new HealthSubject
                {
                    EntityId  = finding.EntityId,
                    ElementId = finding.ElementId,
                    Label     = other,
                    Detail    = finding.Message,
                };
            }
            if (finding.ElementId.HasValue)
            {
                return new HealthSubject
                {
                    ElementId = finding.ElementId,
                    Label     = "Element " + finding.ElementId.Value,
                    Detail    = finding.Message,
                };
            }
            return null;
        }

        private string PlaceOf(AddressableDevice device)
        {
            Loop loop;
            string loopName = device.LoopId != null && _loops.TryGetValue(device.LoopId, out loop) ? loop.DisplayName : null;
            return Join(NameOfPanel(device.PanelId), loopName, device.LevelName);
        }

        private string NameOfPanel(string panelId)
        {
            Panel panel;
            return panelId != null && _panels.TryGetValue(panelId, out panel) ? panel.DisplayName : null;
        }

        private static string Join(params string[] parts)
            => string.Join(" \u00b7 ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
    }
}
