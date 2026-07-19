using Pulse.Core.Modules;
using Pulse.Core.SystemModel;
using Pulse.Modules.FireAlarm;

namespace Pulse.Core.Tests
{
    internal sealed class FireAlarmTestDataBuilder
    {
        private int _nextDeviceNumber = 1;

        public ModuleData Data { get; }
        public FireAlarmPayload Payload { get; }

        public FireAlarmTestDataBuilder()
        {
            Payload = new FireAlarmPayload();
            Data = new ModuleData
            {
                ModuleName = "Fire Alarm",
                Payload = Payload,
            };
        }

        public Panel AddPanel(string id = "panel-1", string name = "Panel 1")
        {
            var panel = new Panel(id, name);
            Payload.Panels.Add(panel);
            return panel;
        }

        public Loop AddLoop(Panel panel, string id = "loop-1", string name = "Loop 1")
        {
            var loop = new Loop(id, name)
            {
                PanelId = panel?.EntityId,
            };

            Payload.Loops.Add(loop);
            panel?.Loops.Add(loop);
            return loop;
        }

        public AddressableDevice AddDevice(
            Loop loop = null,
            Panel panel = null,
            string address = null,
            string type = "Detector",
            long? elementId = null,
            string id = null)
        {
            int number = _nextDeviceNumber++;
            var device = new AddressableDevice(id ?? "device-" + number, "Device " + number)
            {
                Address = address ?? number.ToString(),
                DeviceType = type,
                RevitElementId = elementId ?? number,
                LoopId = loop?.EntityId,
                PanelId = panel?.EntityId ?? loop?.PanelId,
                CurrentDraw = 10.0,
                LevelName = "Level 1",
            };

            Payload.Devices.Add(device);
            loop?.Devices.Add(device);
            return device;
        }

        public Zone AddZone(string id, string name, params AddressableDevice[] devices)
        {
            var zone = new Zone(id, name);
            foreach (var device in devices)
            {
                zone.DeviceIds.Add(device.EntityId);
                device.SetProperty("_Zone", name);
            }

            Payload.Zones.Add(zone);
            return zone;
        }

        public SubCircuit AddSubCircuit(
            int hostElementId,
            string id = "sc-1",
            string name = "NAC-1",
            params int[] memberElementIds)
        {
            var subCircuit = new SubCircuit(id, hostElementId, name);
            if (memberElementIds != null)
                subCircuit.DeviceElementIds.AddRange(memberElementIds);
            Payload.SubCircuits.Add(subCircuit);
            return subCircuit;
        }
    }
}
