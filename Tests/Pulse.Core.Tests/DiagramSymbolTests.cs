using System;
using System.Collections.Generic;
using System.Linq;
using Pulse.Core.Graph.Canvas;
using Pulse.Core.Modules;
using Pulse.Core.Settings;
using Pulse.Core.SystemModel;
using Pulse.Modules.FireAlarm;
using Pulse.UI.ViewModels;
using Xunit;

namespace Pulse.Core.Tests
{
    /// <summary>Pulse's own symbols, the types they are chosen for and the look of a loop.</summary>
    public class DiagramSymbolTests
    {
        [Fact]
        public void BuiltInSymbols_AreCompleteAndTellableApart()
        {
            Assert.Equal(13, BuiltInSymbols.All.Count);
            Assert.Equal(13, BuiltInSymbols.All.Select(symbol => symbol.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Equal(13, BuiltInSymbols.All.Select(symbol => symbol.Id).Distinct().Count());
            foreach (CustomSymbolDefinition symbol in BuiltInSymbols.All)
            {
                Assert.True(BuiltInSymbols.IsBuiltIn(symbol.Id));
                Assert.NotEmpty(symbol.Elements);
                Assert.All(symbol.Elements.Where(element => element.Type != SymbolElementType.Circle)
                    .SelectMany(element => element.Points), point =>
                {
                    Assert.InRange(point.X, -0.01, symbol.ViewboxWidthMm + 0.01);
                    Assert.InRange(point.Y, -0.01, symbol.ViewboxHeightMm + 0.01);
                });
            }
        }

        [Fact]
        public void ASymbolOfTheUser_StandsInForTheOneWithItsName()
        {
            var own = new CustomSymbolDefinition { Name = "siren" };
            IReadOnlyList<CustomSymbolDefinition> all = BuiltInSymbols.With(new[] { own });

            Assert.Equal(13, all.Count);
            Assert.Same(own, all.Single(symbol => string.Equals(symbol.Name, "Siren", StringComparison.OrdinalIgnoreCase)));
        }

        [Theory]
        [InlineData("Optiline suitsuandur", null, BuiltInSymbols.SmokeDetector)]
        [InlineData("Optiline suitsuandur, vilkuri ja sireeniga", null, BuiltInSymbols.SmokeDetectorSounder)]
        [InlineData("Temperatuuriandur", null, BuiltInSymbols.HeatDetector)]
        [InlineData("Temperatuuriandur diff", null, BuiltInSymbols.HeatDetectorDifferential)]
        [InlineData("Sise, Pindpaigaldus", "ATS-Käsiteadusti", BuiltInSymbols.ManualCallPoint)]
        [InlineData("Häiresireen, IP45", null, BuiltInSymbols.Siren)]
        [InlineData("Häiresireen, IP66 Vilkuriga", null, BuiltInSymbols.SirenBeacon)]
        [InlineData("Adresseeritava süsteemi sisend-väljundmoodul", null, BuiltInSymbols.OutputModule)]
        [InlineData("Sisendmoodul", null, BuiltInSymbols.InputModule)]
        [InlineData("Konventsionaalne liinimoodul", "ATS_Sisendmoodul", BuiltInSymbols.LineModule)]
        [InlineData("Toiteplokk_24v", null, BuiltInSymbols.PowerSupply)]
        [InlineData("Optical smoke detector", null, BuiltInSymbols.SmokeDetector)]
        [InlineData("Conventional smoke detector", null, BuiltInSymbols.SmokeDetector)]
        [InlineData("Heat detector", null, BuiltInSymbols.HeatDetector)]
        [InlineData("Manual call point", null, BuiltInSymbols.ManualCallPoint)]
        [InlineData("Sounder beacon", null, BuiltInSymbols.SirenBeacon)]
        [InlineData("Loop isolator", null, null)]
        [InlineData("Type 1", null, null)]
        public void ADeviceType_GetsItsSymbolFromItsName(string type, string family, string symbol)
            => Assert.Equal(symbol, DeviceKinds.SymbolFor(type, family));

        [Fact]
        public void TheRole_DecidesBeforeTheName()
        {
            Assert.Equal(BuiltInSymbols.Siren, DeviceKinds.SymbolFor("Type 1", null, DeviceRole.Sounder));
            Assert.Equal(BuiltInSymbols.InputModule, DeviceKinds.SymbolFor("Sisend-väljundmoodul", null, DeviceRole.InputModule));
            Assert.Equal(BuiltInSymbols.HeatDetector, DeviceKinds.SymbolFor("Temperatuuriandur", null, DeviceRole.Detector));
        }

        [Fact]
        public void ALoop_LooksLikeWhatMostOfItsDevicesDo()
        {
            DeviceDuty Of(params string[] symbols) => LoopLook.DutyOf(symbols.Select(DeviceKinds.DutyOf).ToList());

            Assert.Equal(DeviceDuty.Detection, Of(BuiltInSymbols.SmokeDetector, BuiltInSymbols.SmokeDetector, BuiltInSymbols.Siren));
            Assert.Equal(DeviceDuty.Alarm, Of(BuiltInSymbols.SmokeDetectorSounder, BuiltInSymbols.Siren));
            Assert.Equal(DeviceDuty.Control, Of(BuiltInSymbols.OutputModule, BuiltInSymbols.OutputModule, BuiltInSymbols.InputModule));
            Assert.Equal(DeviceDuty.Detection, Of());

            Assert.False(LoopLook.IsOnTheRight(DeviceDuty.Detection));
            Assert.True(LoopLook.IsOnTheRight(DeviceDuty.Alarm));
            Assert.True(LoopLook.IsDashed(DeviceDuty.Control));
        }

        [Fact]
        public void TheScene_HasTheSymbolsAndSidesOfTheLoops()
        {
            FireAlarmPayload payload = System(("Loop 1", "Optiline suitsuandur"), ("Loop 2", "Häiresireen, IP45"));
            var vm = new DiagramViewModel();
            vm.LoadPanels(payload.Panels, payload.Loops, new DeviceConfigStore());

            LoopCluster detection = vm.Scene.Panels.Single().Loops[0], sirens = vm.Scene.Panels.Single().Loops[1];
            Assert.False(detection.IsFlipped);
            Assert.Equal(LoopLook.DetectionColor, detection.WireColor);
            Assert.All(detection.Devices, device => Assert.Equal(BuiltInSymbols.SmokeDetector, device.SymbolKey));
            Assert.True(sirens.IsFlipped);
            Assert.Equal(LoopLook.AlarmColor, sirens.WireColor);
            Assert.All(sirens.Devices, device => Assert.False(device.CanShorten));
        }

        // ── The Symbols window ──────────────────────────────────────────────

        [Fact]
        public void OnlyChoicesOfTheUser_AreStored()
        {
            SymbolMappingViewModel vm = Window(new Dictionary<string, string> { ["Type 1"] = "My symbol" });
            Assert.Equal(3, vm.MappedCount);
            SymbolMappingEntryViewModel smoke = vm.FilteredEntries.Single(entry => entry.DeviceType == "Optiline suitsuandur");
            Assert.Equal(BuiltInSymbols.SmokeDetector, smoke.SymbolName);
            Assert.Equal(BuiltInSymbols.SmokeDetector, smoke.Symbol.Name);

            Assert.Equal(new[] { "Type 1=My symbol" }, Saved(vm));

            // A symbol the user took away stays away
            smoke.ClearSymbolCommand.Execute(null);
            Assert.Null(smoke.Symbol);
            Assert.Equal(new[] { "Optiline suitsuandur=", "Type 1=My symbol" }, Saved(vm));
        }

        [Fact]
        public void PulsesOwnSymbol_FollowsTheRole()
        {
            SymbolMappingViewModel vm = Window(new Dictionary<string, string>());
            SymbolMappingEntryViewModel type = vm.FilteredEntries.Single(entry => entry.DeviceType == "Type 1");
            Assert.False(type.HasSymbol);

            type.Role = DeviceRoles.DisplayName(DeviceRole.Sounder);
            Assert.Equal(BuiltInSymbols.Siren, type.SymbolName);
            type.SymbolName = "My symbol";
            type.Role = DeviceRoles.DisplayName(DeviceRole.Detector);
            Assert.Equal("My symbol", type.SymbolName);
        }

        private static SymbolMappingViewModel Window(Dictionary<string, string> mappings)
            => new SymbolMappingViewModel(
                new ModuleData
                {
                    Payload = System(("Loop 1", "Optiline suitsuandur"), ("Loop 2", "Häiresireen, IP45"), ("Loop 3", "Type 1"))
                },
                mappings, BuiltInSymbols.With(new[] { new CustomSymbolDefinition { Name = "My symbol" } }));

        private static string[] Saved(SymbolMappingViewModel vm)
        {
            Dictionary<string, string> saved = null;
            Action<Dictionary<string, string>> keep = mappings => saved = mappings;
            vm.Saved += keep;
            vm.SaveCommand.Execute(null);
            vm.Saved -= keep;
            return saved.OrderBy(pair => pair.Key).Select(pair => pair.Key + "=" + pair.Value).ToArray();
        }

        // ── Settings ────────────────────────────────────────────────────────

        [Fact]
        public void SettingsOfTheEarlierLook_StartWithTheNewOneOnce()
        {
            var old = new DiagramCanvasSettings
            {
                ShowAddressLabels = false, ShowRepetitions = false, DeviceSpacingPx = 14, ShowWarnings = false
            };
            old.InCurrentLook();
            Assert.True(old.ShowAddressLabels && old.ShowRepetitions);
            Assert.Equal(0, old.DeviceSpacingPx);
            Assert.False(old.ShowWarnings);

            old.ShowAddressLabels = false;
            Assert.False(old.InCurrentLook().ShowAddressLabels);
        }

        /// <summary>One panel with loops of four devices of a type.</summary>
        private static FireAlarmPayload System(params (string Loop, string Type)[] loops)
        {
            var payload = new FireAlarmPayload();
            var panel = new Panel("panel", "ATS");
            payload.Panels.Add(panel);
            foreach ((string name, string type) in loops)
            {
                var loop = new Loop(name, name) { PanelId = panel.EntityId };
                panel.Loops.Add(loop);
                payload.Loops.Add(loop);
                for (int i = 1; i <= 4; i++)
                {
                    var device = new AddressableDevice(name + "-" + i, type)
                    {
                        Address = i.ToString(), DeviceType = type, LoopId = loop.EntityId, PanelId = panel.EntityId
                    };
                    loop.Devices.Add(device);
                    payload.Devices.Add(device);
                }
            }
            return payload;
        }
    }
}
