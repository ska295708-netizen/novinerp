using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;
using NovinERP.Application.Abstractions;

namespace NovinERP.Infrastructure.Export;

/// <summary>خواندن فایل‌های Excel، CSV، JSON و XML به ردیف‌های کلید/مقدار.</summary>
public sealed class TabularImporter : ITabularImporter
{
    public IReadOnlyList<Dictionary<string, string?>> Read(Stream stream, string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".xlsx" or ".xlsm" => ReadExcel(stream),
            ".csv" or ".txt" => ReadCsv(stream),
            ".json" => ReadJson(stream),
            ".xml" => ReadXml(stream),
            _ => throw new BusinessException($"قالب فایل «{ext}» پشتیبانی نمی‌شود. (xlsx, csv, json, xml)")
        };
    }

    private static List<Dictionary<string, string?>> ReadExcel(Stream stream)
    {
        using var wb = new XLWorkbook(stream);
        var ws = wb.Worksheets.First();
        var used = ws.RangeUsed();
        if (used is null) return [];
        var firstRow = used.FirstRow().RowNumber();
        var lastRow = used.LastRow().RowNumber();
        var lastCol = used.LastColumn().ColumnNumber();

        // اگر سطر اول عنوان ادغام‌شده باشد (خروجی خود سیستم)، سطر دوم سرستون است
        var headerRow = firstRow;
        var nonEmptyFirst = Enumerable.Range(1, lastCol).Count(c => !ws.Cell(firstRow, c).IsEmpty());
        if (nonEmptyFirst <= 1 && lastRow > firstRow) headerRow = firstRow + 1;

        var headers = Enumerable.Range(1, lastCol).Select(c => ws.Cell(headerRow, c).GetString().Trim()).ToList();
        var result = new List<Dictionary<string, string?>>();
        for (var r = headerRow + 1; r <= lastRow; r++)
        {
            var row = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            var any = false;
            for (var c = 1; c <= lastCol; c++)
            {
                if (string.IsNullOrEmpty(headers[c - 1])) continue;
                var cell = ws.Cell(r, c);
                string? v = cell.IsEmpty() ? null : cell.DataType switch
                {
                    XLDataType.Number => cell.GetDouble().ToString(CultureInfo.InvariantCulture),
                    XLDataType.DateTime => cell.GetDateTime().ToString("O"),
                    XLDataType.Boolean => cell.GetBoolean() ? "true" : "false",
                    _ => cell.GetString().Trim()
                };
                if (v is not null) any = true;
                row[headers[c - 1]] = v;
            }
            if (any) result.Add(row);
        }
        return result;
    }

    private static List<Dictionary<string, string?>> ReadCsv(Stream stream)
    {
        using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
        using var csv = new CsvReader(reader, new CsvConfiguration(CultureInfo.InvariantCulture) { DetectDelimiter = true, BadDataFound = null, MissingFieldFound = null });
        var result = new List<Dictionary<string, string?>>();
        if (!csv.Read() || !csv.ReadHeader()) return result;
        var headers = csv.HeaderRecord ?? [];
        while (csv.Read())
        {
            var row = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in headers) row[h.Trim()] = csv.GetField(h);
            result.Add(row);
        }
        return result;
    }

    private static List<Dictionary<string, string?>> ReadJson(Stream stream)
    {
        using var doc = JsonDocument.Parse(stream);
        var array = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement
            : doc.RootElement.TryGetProperty("items", out var items) ? items : throw new BusinessException("فایل JSON باید آرایه‌ای از اشیاء باشد.");
        return array.EnumerateArray().Select(e => e.EnumerateObject().ToDictionary(p => p.Name,
            p => p.Value.ValueKind == JsonValueKind.Null ? null : p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText(),
            StringComparer.OrdinalIgnoreCase)).ToList();
    }

    private static List<Dictionary<string, string?>> ReadXml(Stream stream)
    {
        var doc = XDocument.Load(stream);
        return doc.Root?.Elements().Select(r => r.Elements().ToDictionary(e => System.Xml.XmlConvert.DecodeName(e.Name.LocalName), e => (string?)e.Value, StringComparer.OrdinalIgnoreCase)).ToList() ?? [];
    }
}
