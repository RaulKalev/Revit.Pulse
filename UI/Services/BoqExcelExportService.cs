using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ClosedXML.Excel;

namespace Pulse.UI.Services
{
    public sealed class BoqExportColumn
    {
        public string FieldKey { get; }
        public string Header { get; }

        public BoqExportColumn(string fieldKey, string header)
        {
            FieldKey = fieldKey ?? string.Empty;
            Header = header ?? string.Empty;
        }
    }

    /// <summary>Writes the visible BOQ view to a formatted Excel workbook.</summary>
    public static class BoqExcelExportService
    {
        public static void Save(
            string filePath,
            IReadOnlyList<BoqExportColumn> columns,
            IReadOnlyList<IReadOnlyList<object>> rows,
            bool grouped)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("An export path is required.", nameof(filePath));
            if (columns == null || columns.Count == 0)
                throw new ArgumentException("At least one visible BOQ column is required.", nameof(columns));
            if (rows == null) throw new ArgumentNullException(nameof(rows));

            using (var workbook = new XLWorkbook())
            {
                var sheet = workbook.Worksheets.Add("BOQ");

                for (int columnIndex = 0; columnIndex < columns.Count; columnIndex++)
                    sheet.Cell(1, columnIndex + 1).Value = columns[columnIndex].Header;

                var header = sheet.Range(1, 1, 1, columns.Count);
                header.Style.Font.Bold = true;
                header.Style.Font.FontColor = XLColor.White;
                header.Style.Fill.BackgroundColor = XLColor.FromHtml("#356A9A");
                header.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;

                for (int rowIndex = 0; rowIndex < rows.Count; rowIndex++)
                {
                    var values = rows[rowIndex] ?? Array.Empty<object>();
                    int targetRow = rowIndex + 2;

                    for (int columnIndex = 0; columnIndex < columns.Count; columnIndex++)
                    {
                        object value = columnIndex < values.Count ? values[columnIndex] : null;
                        WriteValue(sheet.Cell(targetRow, columnIndex + 1), columns[columnIndex], value);
                    }

                    if (grouped)
                    {
                        var groupedRow = sheet.Range(targetRow, 1, targetRow, columns.Count);
                        groupedRow.Style.Font.Bold = true;
                        groupedRow.Style.Fill.BackgroundColor = XLColor.FromHtml("#EAF2F8");
                    }
                }

                int lastRow = Math.Max(1, rows.Count + 1);
                var usedRange = sheet.Range(1, 1, lastRow, columns.Count);
                usedRange.Style.Border.BottomBorder = XLBorderStyleValues.Hair;
                usedRange.Style.Border.BottomBorderColor = XLColor.FromHtml("#D9E2EA");
                usedRange.SetAutoFilter();
                sheet.SheetView.FreezeRows(1);
                sheet.Columns(1, columns.Count).AdjustToContents();

                // Prevent exceptionally long Revit parameter values from producing
                // impractically wide worksheets.
                foreach (var column in sheet.Columns(1, columns.Count))
                {
                    if (column.Width > 60) column.Width = 60;
                }

                string directory = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                workbook.SaveAs(filePath);
            }
        }

        private static void WriteValue(IXLCell cell, BoqExportColumn column, object value)
        {
            if (value == null)
            {
                cell.Value = string.Empty;
                return;
            }

            bool numericColumn = IsNumericColumn(column);
            if (numericColumn && TryConvertToDouble(value, out double number))
            {
                cell.Value = number;
                cell.Style.NumberFormat.Format = IsWholeNumberColumn(column) ? "0" : "0.00";
                return;
            }

            cell.Value = value.ToString() ?? string.Empty;
        }

        private static bool IsNumericColumn(BoqExportColumn column)
        {
            string key = $"{column.FieldKey} {column.Header}".ToLowerInvariant();
            return key.Contains("quantity")
                || key.Contains("length")
                || key.Contains("count")
                || key.Contains("_count");
        }

        private static bool IsWholeNumberColumn(BoqExportColumn column)
        {
            string key = $"{column.FieldKey} {column.Header}".ToLowerInvariant();
            return key.Contains("count") || key.Contains("_count");
        }

        private static bool TryConvertToDouble(object value, out double number)
        {
            if (value is byte || value is short || value is int || value is long
                || value is float || value is double || value is decimal)
            {
                number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                return true;
            }

            string text = value.ToString();
            return double.TryParse(
                       text,
                       NumberStyles.Float | NumberStyles.AllowThousands,
                       CultureInfo.InvariantCulture,
                       out number)
                || double.TryParse(
                       text,
                       NumberStyles.Float | NumberStyles.AllowThousands,
                       CultureInfo.CurrentCulture,
                       out number);
        }
    }
}
