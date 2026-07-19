using System.Collections.Generic;
using System.Linq;
using Pulse.Core.Modules;
using Pulse.Core.Rules;

namespace Pulse.Modules.FireAlarm.Rules
{
    /// <summary>
    /// Detects gaps in the numeric address sequence of each loop — a missing
    /// address often means a decommissioned or deleted device that the panel
    /// configuration still references.
    ///
    /// Loops are only checked when every assigned address parses as an integer
    /// (non-numeric addressing schemes are skipped entirely), at least two
    /// devices carry an address, and the used range is plausibly sized.
    ///
    /// Severity: Info — a gap is a prompt to verify, not necessarily a defect.
    /// </summary>
    public class AddressGapRule : IRule
    {
        /// <summary>Ranges wider than this are treated as bad data and skipped.</summary>
        private const int MaxPlausibleRange = 1000;

        /// <summary>Maximum individual missing addresses listed before summarising.</summary>
        private const int MaxListedGaps = 10;

        public string Name => "AddressGap";
        public string Description => "Loop has gaps in its numeric address sequence.";
        public Severity DefaultSeverity => Severity.Info;

        public IReadOnlyList<RuleResult> Evaluate(ModuleData data)
        {
            var results = new List<RuleResult>();
            var fa = data.GetPayload<FireAlarmPayload>();
            if (fa == null) return results;

            var limits = fa.ComplianceLimits;
            if (limits != null && !limits.CheckAddressGaps) return results;

            foreach (var loop in fa.Loops)
            {
                var addresses = new SortedSet<int>();
                bool numeric = true;
                int addressedDevices = 0;

                foreach (var device in loop.Devices)
                {
                    if (string.IsNullOrWhiteSpace(device.Address)) continue;
                    addressedDevices++;

                    if (int.TryParse(device.Address.Trim(), out int addr))
                        addresses.Add(addr);
                    else
                    {
                        numeric = false;
                        break;
                    }
                }

                if (!numeric || addressedDevices < 2 || addresses.Count < 2) continue;

                int min = addresses.Min;
                int max = addresses.Max;
                if (max - min + 1 > MaxPlausibleRange) continue;

                var missing = new List<int>();
                for (int a = min; a <= max; a++)
                {
                    if (!addresses.Contains(a))
                        missing.Add(a);
                }
                if (missing.Count == 0) continue;

                string panelName = fa.Panels.Find(p => p.EntityId == loop.PanelId)?.DisplayName ?? "?";
                string gapList = string.Join(", ", missing.Take(MaxListedGaps))
                                 + (missing.Count > MaxListedGaps ? ", …" : string.Empty);

                results.Add(new RuleResult(
                    Name,
                    DefaultSeverity,
                    $"Loop '{loop.DisplayName}' on panel '{panelName}': {missing.Count} address(es) " +
                    $"missing in the used range {min}–{max} ({gapList}). " +
                    "Possible decommissioned devices — verify against the panel configuration.",
                    loop.RevitElementId,
                    loop.EntityId));
            }

            return results;
        }
    }
}
