using System;
using System.Collections.Generic;
using Pulse.Core.Boq;
using Pulse.Core.Modules;
using Pulse.Core.Settings;
using Xunit;

namespace Pulse.Core.Tests
{
    public class ParameterExtractionPlanTests
    {
        [Fact]
        public void Create_DeduplicatesMappingsCategoriesAndBoqFieldsCaseInsensitively()
        {
            var settings = new ModuleSettings
            {
                Categories = new List<string>
                {
                    " Fire Alarm Devices ",
                    "fire alarm devices",
                    string.Empty,
                    "Electrical Equipment"
                },
                ParameterMappings = new List<ParameterMapping>
                {
                    new ParameterMapping { LogicalName = "Panel", RevitParameterName = " FA_Panel " },
                    new ParameterMapping { LogicalName = "PanelDuplicate", RevitParameterName = "fa_panel" },
                    new ParameterMapping { LogicalName = "Empty", RevitParameterName = "  " }
                }
            };
            var boq = new BoqSettings
            {
                VisibleColumns = new List<BoqColumnDefinition>
                {
                    new BoqColumnDefinition("Manufacturer", "Manufacturer", true)
                    {
                        IsDiscovered = true
                    },
                    new BoqColumnDefinition("Unused Hidden Field", "Unused", false)
                    {
                        IsDiscovered = true
                    },
                    new BoqColumnDefinition("FamilyName", "Family", true)
                },
                CustomColumns = new List<BoqCustomColumnDefinition>
                {
                    new BoqCustomColumnDefinition
                    {
                        ColumnKey = "Label",
                        SourceKeys = new List<string> { "Manufacturer", " Model ", "FamilyName" }
                    }
                }
            };

            ParameterExtractionPlan plan = ParameterExtractionPlan.Create(settings, boq);

            Assert.Equal(new[] { "FA_Panel", "Manufacturer", "Model" }, plan.RequestedNames);
            Assert.DoesNotContain("Unused Hidden Field", plan.RequestedNames);
            Assert.Equal(new[] { "Fire Alarm Devices", "Electrical Equipment" }, settings.GetDistinctCategories());
        }

        [Fact]
        public void Resolve_PreservesInstanceOverTypePrecedenceAndMissingDefaults()
        {
            var plan = new ParameterExtractionPlan(new[] { "Shared", "TypeOnly", "Missing" });
            var instance = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["shared"] = "instance"
            };
            var type = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Shared"] = "type",
                ["TypeOnly"] = "from-type"
            };

            Dictionary<string, string> values = plan.Resolve(instance, type);

            Assert.Equal("instance", values["Shared"]);
            Assert.Equal("from-type", values["TypeOnly"]);
            Assert.Equal(string.Empty, values["Missing"]);
        }

        [Fact]
        public void WithAdditional_ReturnsSamePlanWhenNamesAreAlreadyCovered()
        {
            var plan = new ParameterExtractionPlan(new[] { "Panel", "Loop" });

            Assert.Same(plan, plan.WithAdditional(new[] { "panel", " Loop " }));
            Assert.Equal(
                new[] { "Panel", "Loop", "Address" },
                plan.WithAdditional(new[] { "Address" }).RequestedNames);
        }

        [Theory]
        [InlineData("24 V", 999.0, "24")]
        [InlineData("-1,50 m", 999.0, "-1.50")]
        [InlineData("0.4 mA", 999.0, "0.4")]
        [InlineData("not formatted", 2.75, "2.75")]
        [InlineData(null, 2.75, "2.75")]
        public void FormatDouble_PreservesExistingDisplayAndRawFallbackSemantics(
            string display,
            double raw,
            string expected)
        {
            Assert.Equal(expected, ParameterValueFormatter.FormatDouble(display, raw));
        }

        [Fact]
        public void Formatter_CharacterizesStringIntegerAndElementIdValues()
        {
            Assert.Equal("Detector", ParameterValueFormatter.FormatString("Detector"));
            Assert.Equal("-12", ParameterValueFormatter.FormatInteger(-12));
            Assert.Equal("9876543210", ParameterValueFormatter.FormatElementId(9876543210));
            Assert.Equal("By Category", ParameterValueFormatter.FormatOther("By Category"));
        }
    }
}
