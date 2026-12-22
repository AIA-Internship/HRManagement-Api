using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using HRManagement.Domain.Models.Payload.TimesheetDtos.Queries.Dto;

namespace HRManagement.Application.Features.Timesheet;

public interface ITimesheetExcelExporter
{
    byte[] GenerateExcel(ReportTimesheetResponseDto report);
    string BuildFileName(ReportTimesheetResponseDto report);
}

public sealed class TimesheetExcelExporter : ITimesheetExcelExporter
{
    private static readonly XNamespace SpreadsheetNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace RelationshipsNs = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace ContentTypesNs = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly DateTime ExcelEpoch = new(1899, 12, 30);

    private const int DataStartRow = 5;
    private const int MaxTemplateDays = 31;

    private static readonly IReadOnlyDictionary<string, string> WeekdayStyles = new Dictionary<string, string>
    {
        ["B"] = "45",
        ["C"] = "46",
        ["D"] = "44",
        ["E"] = "52",
        ["F"] = "53",
        ["G"] = "54"
    };

    private static readonly IReadOnlyDictionary<string, string> WeekendStyles = new Dictionary<string, string>
    {
        ["B"] = "45",
        ["C"] = "46",
        ["D"] = "57",
        ["E"] = "55",
        ["F"] = "56",
        ["G"] = "59"
    };

    private readonly Lazy<byte[]> _templateBytes = new(LoadTemplateBytes);

    public byte[] GenerateExcel(ReportTimesheetResponseDto report)
    {
        ArgumentNullException.ThrowIfNull(report);
        ValidatePeriod(report.Year, report.Month);

        using var templateStream = new MemoryStream(_templateBytes.Value, writable: false);
        using var sourceArchive = new ZipArchive(templateStream, ZipArchiveMode.Read);
        using var outputStream = new MemoryStream();

        using (var targetArchive = new ZipArchive(outputStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in sourceArchive.Entries)
            {
                if (string.Equals(entry.FullName, "xl/calcChain.xml", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var targetEntry = targetArchive.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                using var sourceEntryStream = entry.Open();
                using var targetEntryStream = targetEntry.Open();

                if (string.Equals(entry.FullName, "[Content_Types].xml", StringComparison.OrdinalIgnoreCase))
                {
                    UpdateContentTypes(sourceEntryStream, targetEntryStream);
                }
                else if (string.Equals(entry.FullName, "xl/_rels/workbook.xml.rels", StringComparison.OrdinalIgnoreCase))
                {
                    UpdateWorkbookRelationships(sourceEntryStream, targetEntryStream);
                }
                else if (string.Equals(entry.FullName, "xl/worksheets/sheet1.xml", StringComparison.OrdinalIgnoreCase))
                {
                    UpdateWorksheet(sourceEntryStream, targetEntryStream, report);
                }
                else
                {
                    sourceEntryStream.CopyTo(targetEntryStream);
                }
            }
        }

        return outputStream.ToArray();
    }

    public string BuildFileName(ReportTimesheetResponseDto report)
    {
        ArgumentNullException.ThrowIfNull(report);
        ValidatePeriod(report.Year, report.Month);

        var rawName = (report.EmployeeName ?? string.Empty).Trim();
        var collapsed = Regex.Replace(rawName, @"\s+", "_");
        var invalidChars = Path.GetInvalidFileNameChars();
        var cleanedBuilder = new StringBuilder(collapsed.Length);

        foreach (var ch in collapsed)
        {
            if (Array.IndexOf(invalidChars, ch) < 0)
            {
                cleanedBuilder.Append(ch);
            }
        }

        var cleanName = cleanedBuilder.ToString().Trim('_');
        if (string.IsNullOrEmpty(cleanName))
        {
            cleanName = "Employee";
        }

        var monthName = new DateTime(report.Year, report.Month, 1).ToString("MMMM", CultureInfo.InvariantCulture);
        return $"Timesheet_AIA_{cleanName}_{monthName}_{report.Year}.xlsx";
    }

    private static byte[] LoadTemplateBytes()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resourceName = assembly
            .GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith("Timesheet_AIA_Template.xlsx", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Embedded timesheet Excel template resource could not be found.");

        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Unable to open embedded resource '{resourceName}'.");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static void ValidatePeriod(int year, int month)
    {
        if (year is < 1900 or > 2100)
        {
            throw new ArgumentOutOfRangeException(nameof(year), year, "Year must be between 1900 and 2100.");
        }

        if (month is < 1 or > 12)
        {
            throw new ArgumentOutOfRangeException(nameof(month), month, "Month must be between 1 and 12.");
        }
    }

    private static void UpdateContentTypes(Stream source, Stream target)
    {
        var doc = XDocument.Load(source, LoadOptions.PreserveWhitespace);
        doc.Root?
            .Elements(ContentTypesNs + "Override")
            .Where(el => string.Equals((string?)el.Attribute("PartName"), "/xl/calcChain.xml", StringComparison.OrdinalIgnoreCase))
            .Remove();

        doc.Save(target, SaveOptions.DisableFormatting);
    }

    private static void UpdateWorkbookRelationships(Stream source, Stream target)
    {
        var doc = XDocument.Load(source, LoadOptions.PreserveWhitespace);
        doc.Root?
            .Elements(RelationshipsNs + "Relationship")
            .Where(el => string.Equals((string?)el.Attribute("Target"), "calcChain.xml", StringComparison.OrdinalIgnoreCase))
            .Remove();

        doc.Save(target, SaveOptions.DisableFormatting);
    }

    private static void UpdateWorksheet(Stream source, Stream target, ReportTimesheetResponseDto report)
    {
        var doc = XDocument.Load(source, LoadOptions.PreserveWhitespace);
        var root = doc.Root ?? throw new InvalidOperationException("Invalid worksheet XML.");
        var sheetData = root.Element(SpreadsheetNs + "sheetData")
            ?? throw new InvalidOperationException("Worksheet sheetData element is missing.");

        var rowMap = sheetData
            .Elements(SpreadsheetNs + "row")
            .Where(r => int.TryParse((string?)r.Attribute("r"), out _))
            .ToDictionary(r => int.Parse((string)r.Attribute("r")!, CultureInfo.InvariantCulture));

        // 1. Header cells
        var headerEmpRow = GetOrCreateRow(sheetData, rowMap, 2);
        var g2 = GetOrCreateCell(headerEmpRow, "G2", defaultStyle: "71");
        SetInlineStringCell(g2, report.EmployeeName ?? string.Empty);

        var headerMonthRow = GetOrCreateRow(sheetData, rowMap, 3);
        var d3 = GetOrCreateCell(headerMonthRow, "D3", defaultStyle: "72");
        SetNumberCell(d3, ToExcelDateSerial(new DateOnly(report.Year, report.Month, 1)));

        // 2. Build lookup keyed by yyyy-MM-dd (DateKey with Date fallback)
        var dayMap = new Dictionary<string, WeeklyDayRowDto>(StringComparer.OrdinalIgnoreCase);
        foreach (var dayItem in report.Days ?? [])
        {
            var key = !string.IsNullOrWhiteSpace(dayItem.DateKey)
                ? dayItem.DateKey.Trim()
                : (dayItem.Date ?? string.Empty).Trim();

            if (!string.IsNullOrEmpty(key))
            {
                dayMap[key] = dayItem;
            }
        }

        // 3. Populate data rows (Rows 5..35)
        var daysInMonth = DateTime.DaysInMonth(report.Year, report.Month);
        for (var day = 1; day <= MaxTemplateDays; day++)
        {
            var rowNumber = DataStartRow + day - 1;
            var rowEl = GetOrCreateRow(sheetData, rowMap, rowNumber);

            if (day > daysInMonth)
            {
                ApplyRowStyles(rowEl, rowNumber, WeekdayStyles);
                foreach (var col in new[] { "B", "C", "D", "E", "F", "G" })
                {
                    ClearCell(GetOrCreateCell(rowEl, $"{col}{rowNumber}"));
                }
                SetRowHeight(rowEl, "18");
                continue;
            }

            var currentDate = new DateOnly(report.Year, report.Month, day);
            var isWeekend = currentDate.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            var dateKey = currentDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            dayMap.TryGetValue(dateKey, out var dayData);
            var hasWork = dayData is not null && dayData.TotalMinutes > 0;
            var hasRemark = !hasWork && dayData is not null && !string.IsNullOrWhiteSpace(dayData.Remark);

            var styles = isWeekend && !hasWork ? WeekendStyles : WeekdayStyles;
            ApplyRowStyles(rowEl, rowNumber, styles);

            var cellB = GetOrCreateCell(rowEl, $"B{rowNumber}", styles["B"]);
            var cellC = GetOrCreateCell(rowEl, $"C{rowNumber}", styles["C"]);
            var cellD = GetOrCreateCell(rowEl, $"D{rowNumber}", styles["D"]);
            var cellE = GetOrCreateCell(rowEl, $"E{rowNumber}", styles["E"]);
            var cellF = GetOrCreateCell(rowEl, $"F{rowNumber}", styles["F"]);
            var cellG = GetOrCreateCell(rowEl, $"G{rowNumber}", styles["G"]);

            SetInlineStringCell(cellB, currentDate.ToString("ddd", CultureInfo.InvariantCulture));
            SetNumberCell(cellC, ToExcelDateSerial(currentDate));

            if (hasWork)
            {
                var hours = Math.Round(dayData!.TotalMinutes / 60.0, 2, MidpointRounding.AwayFromZero);
                var leaveItems = dayData.Leaves ?? [];
                var leaveTasks = leaveItems
                    .Select(l => !string.IsNullOrWhiteSpace(l.Description)
                        ? $"{(string.IsNullOrWhiteSpace(l.DisplayLabel) ? "LEAVE" : l.DisplayLabel.Trim())} - {l.Description.Trim()}"
                        : (string.IsNullOrWhiteSpace(l.DisplayLabel) ? "LEAVE" : l.DisplayLabel.Trim()))
                    .Select(t => SanitizeXmlText(t));
                var taskText = string.Join("\n", (dayData.Tasks ?? [])
                    .Where(t => !string.IsNullOrWhiteSpace(t))
                    .Select(t => SanitizeXmlText(t).Trim())
                    .Concat(leaveTasks));
                var locText = string.Join(", ", (dayData.Locations ?? [])
                    .Where(l => !string.IsNullOrWhiteSpace(l))
                    .Select(l => l.Trim())
                    .Concat(leaveItems.Count > 0 ? ["LEAVE"] : [])
                    .Distinct(StringComparer.OrdinalIgnoreCase));
                var projText = string.Join(", ", (dayData.Projects ?? [])
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Select(p => p.Trim())
                    .Concat(leaveItems.Select(l => string.IsNullOrWhiteSpace(l.DisplayLabel) ? "LEAVE" : l.DisplayLabel.Trim()))
                    .Distinct(StringComparer.OrdinalIgnoreCase));

                SetNumberCell(cellD, hours);
                SetInlineStringCell(cellE, taskText);
                SetInlineStringCell(cellF, locText);
                SetInlineStringCell(cellG, projText);

                var estimatedLines = EstimateWrappedLines(taskText, charsPerLine: 62);
                var rowHeight = Math.Max(20, estimatedLines * 15 + 6);
                SetRowHeight(rowEl, rowHeight.ToString(CultureInfo.InvariantCulture));
            }
            else if (hasRemark)
            {
                SetNumberCell(cellD, 0);
                SetInlineStringCell(cellE, dayData!.Remark.Trim());
                ClearCell(cellF);
                ClearCell(cellG);
                SetRowHeight(rowEl, "18");
            }
            else
            {
                ClearCell(cellD);
                ClearCell(cellE);
                ClearCell(cellF);
                ClearCell(cellG);
                SetRowHeight(rowEl, "18");
            }
        }

        // 4. Constrain conditional formatting so unused rows 33..35 are never shaded
        UpdateConditionalFormatting(root, daysInMonth);

        // 5. Footer signatures (Row 42)
        var footerRow = GetOrCreateRow(sheetData, rowMap, 42);
        var c42 = GetOrCreateCell(footerRow, "C42", defaultStyle: "62");
        SetInlineStringCell(c42, report.EmployeeName ?? string.Empty);

        var g42 = GetOrCreateCell(footerRow, "G42", defaultStyle: "25");
        var supervisorName = string.IsNullOrWhiteSpace(report.SupervisorName) || report.SupervisorName.Trim() == "-"
            ? string.Empty
            : report.SupervisorName.Trim();
        SetInlineStringCell(g42, supervisorName);

        doc.Save(target, SaveOptions.DisableFormatting);
    }

    private static void UpdateConditionalFormatting(XElement root, int daysInMonth)
    {
        var lastRow = DataStartRow + daysInMonth - 1;
        var cfElements = root.Elements(SpreadsheetNs + "conditionalFormatting").ToList();

        if (cfElements.Count == 0)
        {
            return;
        }

        var primary = cfElements[0];
        primary.SetAttributeValue("sqref", $"B{DataStartRow}:F{lastRow}");

        var formula = primary.Element(SpreadsheetNs + "cfRule")?.Element(SpreadsheetNs + "formula");
        if (formula is not null)
        {
            formula.Value = $"WEEKDAY($C{DataStartRow},3)>4";
        }

        foreach (var extra in cfElements.Skip(1))
        {
            extra.Remove();
        }
    }

    private static void ApplyRowStyles(XElement rowEl, int rowNumber, IReadOnlyDictionary<string, string> styles)
    {
        foreach (var (col, styleId) in styles)
        {
            var cell = GetOrCreateCell(rowEl, $"{col}{rowNumber}", styleId);
            cell.SetAttributeValue("s", styleId);
        }
    }

    private static void SetRowHeight(XElement rowEl, string height)
    {
        rowEl.SetAttributeValue("ht", height);
        rowEl.Attribute("customHeight")?.Remove();
    }

    private static int EstimateWrappedLines(string text, int charsPerLine)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 1;
        }

        var totalLines = 0;
        foreach (var line in text.Split('\n'))
        {
            totalLines += Math.Max(1, (int)Math.Ceiling(line.Length / (double)charsPerLine));
        }

        return Math.Max(1, totalLines);
    }

    private static XElement GetOrCreateRow(XElement sheetData, Dictionary<int, XElement> rowMap, int rowNumber)
    {
        if (rowMap.TryGetValue(rowNumber, out var existing))
        {
            return existing;
        }

        var newRow = new XElement(SpreadsheetNs + "row", new XAttribute("r", rowNumber.ToString(CultureInfo.InvariantCulture)));
        var nextRow = sheetData.Elements(SpreadsheetNs + "row")
            .FirstOrDefault(r => int.TryParse((string?)r.Attribute("r"), out var num) && num > rowNumber);

        if (nextRow is not null)
        {
            nextRow.AddBeforeSelf(newRow);
        }
        else
        {
            sheetData.Add(newRow);
        }

        rowMap[rowNumber] = newRow;
        return newRow;
    }

    private static XElement GetOrCreateCell(XElement rowEl, string cellRef, string? defaultStyle = null)
    {
        var existing = rowEl.Elements(SpreadsheetNs + "c")
            .FirstOrDefault(c => string.Equals((string?)c.Attribute("r"), cellRef, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            if (existing.Attribute("s") is null && !string.IsNullOrEmpty(defaultStyle))
            {
                existing.SetAttributeValue("s", defaultStyle);
            }
            return existing;
        }

        var cell = new XElement(SpreadsheetNs + "c", new XAttribute("r", cellRef));
        if (!string.IsNullOrEmpty(defaultStyle))
        {
            cell.SetAttributeValue("s", defaultStyle);
        }

        var targetColOrder = GetColumnOrder(cellRef);
        var nextCell = rowEl.Elements(SpreadsheetNs + "c")
            .FirstOrDefault(c => GetColumnOrder((string?)c.Attribute("r") ?? string.Empty) > targetColOrder);

        if (nextCell is not null)
        {
            nextCell.AddBeforeSelf(cell);
        }
        else
        {
            rowEl.Add(cell);
        }

        return cell;
    }

    private static int GetColumnOrder(string cellRef)
    {
        var order = 0;
        foreach (var ch in cellRef)
        {
            if (char.IsLetter(ch))
            {
                order = order * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
            }
            else
            {
                break;
            }
        }
        return order;
    }

    private static void SetInlineStringCell(XElement cell, string value)
    {
        var sanitized = SanitizeXmlText(value);
        ClearCell(cell);

        if (string.IsNullOrEmpty(sanitized))
        {
            return;
        }

        cell.SetAttributeValue("t", "inlineStr");
        var textElement = new XElement(SpreadsheetNs + "t", sanitized);
        if (NeedsXmlSpacePreserve(sanitized))
        {
            textElement.SetAttributeValue(XNamespace.Xml + "space", "preserve");
        }

        cell.Add(new XElement(SpreadsheetNs + "is", textElement));
    }

    private static void SetNumberCell(XElement cell, double value)
    {
        ClearCell(cell);
        cell.Add(new XElement(SpreadsheetNs + "v", value.ToString("0.##", CultureInfo.InvariantCulture)));
    }

    private static void SetNumberCell(XElement cell, int value)
    {
        ClearCell(cell);
        cell.Add(new XElement(SpreadsheetNs + "v", value.ToString(CultureInfo.InvariantCulture)));
    }

    private static void ClearCell(XElement cell)
    {
        cell.Attribute("t")?.Remove();
        cell.Elements(SpreadsheetNs + "f").Remove();
        cell.Elements(SpreadsheetNs + "v").Remove();
        cell.Elements(SpreadsheetNs + "is").Remove();
    }

    private static int ToExcelDateSerial(DateOnly date) =>
        (date.ToDateTime(TimeOnly.MinValue) - ExcelEpoch).Days;

    private static bool NeedsXmlSpacePreserve(string value) =>
        value.Length > 0 && (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]) || value.Contains('\n') || value.Contains('\t'));

    private static string SanitizeXmlText(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var normalized = value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var sb = new StringBuilder(normalized.Length);

        foreach (var ch in normalized)
        {
            if (ch == '\t' || ch == '\n' || (ch >= 0x20 && ch != 0xFFFE && ch != 0xFFFF && !char.IsSurrogate(ch)))
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }
}
