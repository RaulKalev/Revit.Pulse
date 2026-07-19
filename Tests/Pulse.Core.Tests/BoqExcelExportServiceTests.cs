using System;
using System.Collections.Generic;
using System.IO;
using ClosedXML.Excel;
using Pulse.UI.Services;
using Xunit;

namespace Pulse.Core.Tests
{
    public class BoqExcelExportServiceTests
    {
        [Fact]
        public void Save_CreatesFormattedWorkbookWithNumericQuantity()
        {
            string path = Path.Combine(Path.GetTempPath(), $"Pulse-BOQ-{Guid.NewGuid():N}.xlsx");
            try
            {
                var columns = new[]
                {
                    new BoqExportColumn("TypeName", "Type"),
                    new BoqExportColumn("Quantity", "Quantity")
                };
                IReadOnlyList<IReadOnlyList<object>> rows = new[]
                {
                    (IReadOnlyList<object>)new object[] { "Smoke detector", "12.5" }
                };

                BoqExcelExportService.Save(path, columns, rows, grouped: true);

                using (var workbook = new XLWorkbook(path))
                {
                    var sheet = workbook.Worksheet("BOQ");
                    Assert.Equal("Type", sheet.Cell(1, 1).GetString());
                    Assert.Equal("Smoke detector", sheet.Cell(2, 1).GetString());
                    Assert.Equal(12.5, sheet.Cell(2, 2).GetDouble(), 3);
                    Assert.True(sheet.Cell(1, 1).Style.Font.Bold);
                    Assert.True(sheet.Cell(2, 1).Style.Font.Bold);
                    Assert.NotNull(sheet.AutoFilter);
                }
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }
    }
}
