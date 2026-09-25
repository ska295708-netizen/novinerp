using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml;
using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;
using NovinERP.Application.Abstractions;
using NovinERP.Contracts;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace NovinERP.Infrastructure.Export;

/// <summary>خروجی حرفه‌ای راست‌به‌چپ در قالب‌های Excel، CSV، JSON، XML، PDF و HTML.</summary>
public sealed class TabularExporter : ITabularExporter
{
    private static readonly object FontLock = new();
    private static bool _fontsRegistered;
    public const string FontFamily = "Vazirmatn";

    public TabularExporter()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        // نویسه‌هایی که در فونت نیستند (مثلاً ایموجی در داده کاربر) نباید باعث شکست کل خروجی PDF شوند
        QuestPDF.Settings.ThrowOnMissingTextGlyphs = false;
        EnsureFonts();
    }

    public static void EnsureFonts()
    {
        lock (FontLock)
        {
            if (_fontsRegistered) return;
            var asm = typeof(TabularExporter).Assembly;
            foreach (var name in asm.GetManifestResourceNames().Where(n => n.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)))
            {
                using var s = asm.GetManifestResourceStream(name)!;
                QuestPDF.Drawing.FontManager.RegisterFontFromStream(s);
            }
            _fontsRegistered = true;
        }
    }

    public byte[] Export(string title, IReadOnlyList<ReportColumnDto> columns, IReadOnlyList<Dictionary<string, object?>> rows, string format,
        IReadOnlyDictionary<string, string>? summary = null) => format.ToLowerInvariant() switch
    {
        "xlsx" => Excel(title, columns, rows, summary),
        "csv" => Csv(columns, rows),
        "json" => Json(rows),
        "xml" => Xml(title, columns, rows),
        "pdf" => Pdf(title, columns, rows, summary),
        "html" => Html(title, columns, rows, summary),
        _ => throw new BusinessException($"قالب «{format}» پشتیبانی نمی‌شود.")
    };

    public static string FormatCell(object? value, ReportColumnDto? col = null) => value switch
    {
        null => "",
        DateTime dt => dt.TimeOfDay == TimeSpan.Zero ? dt.ToShamsi() : dt.ToShamsiDateTime(),
        DateOnly d => d.ToShamsi(),
        TimeOnly t => t.ToString("HH:mm"),
        bool b => b ? "بله" : "خیر",
        decimal m => col?.Type == "percent" ? m.ToString("0.##", CultureInfo.InvariantCulture) + "٪" : m.ToString(col?.Format ?? "#,0.##", CultureInfo.InvariantCulture),
        double d => col?.Type == "percent" ? d.ToString("0.##", CultureInfo.InvariantCulture) + "٪" : d.ToString(col?.Format ?? "#,0.##", CultureInfo.InvariantCulture),
        float f => f.ToString("#,0.##", CultureInfo.InvariantCulture),
        JsonElement je => je.ToString(),
        _ => value.ToString() ?? ""
    };

    // ------------------------------------------------------------------ Excel
    private static byte[] Excel(string title, IReadOnlyList<ReportColumnDto> columns, IReadOnlyList<Dictionary<string, object?>> rows, IReadOnlyDictionary<string, string>? summary)
    {
        using var wb = new XLWorkbook();
        var sheetName = new string(title.Where(c => !"[]:*?/\\".Contains(c)).ToArray());
        var ws = wb.Worksheets.Add(sheetName.Length > 30 ? sheetName[..30] : sheetName.Length == 0 ? "Sheet1" : sheetName);
        ws.RightToLeft = true;
        ws.Style.Font.FontName = "Vazirmatn";
        ws.Style.Font.FontSize = 10;

        var colCount = Math.Max(1, columns.Count);
        ws.Cell(1, 1).Value = title;
        ws.Range(1, 1, 1, colCount).Merge().Style
            .Font.SetBold().Font.SetFontSize(14).Font.SetFontColor(XLColor.White)
            .Fill.SetBackgroundColor(XLColor.FromHtml("#1e3a8a"))
            .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        ws.Row(1).Height = 26;

        for (var c = 0; c < columns.Count; c++)
        {
            var cell = ws.Cell(2, c + 1);
            cell.Value = columns[c].Title;
            cell.Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#e0e7ff"))
                .Border.SetOutsideBorder(XLBorderStyleValues.Thin).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        }

        for (var r = 0; r < rows.Count; r++)
        {
            for (var c = 0; c < columns.Count; c++)
            {
                var col = columns[c];
                var cell = ws.Cell(r + 3, c + 1);
                var v = rows[r].GetValueOrDefault(col.Key);
                switch (v)
                {
                    case null: break;
                    case decimal m: cell.Value = m; cell.Style.NumberFormat.Format = col.Type == "percent" ? "0.0#" : "#,##0.##"; break;
                    case double d: cell.Value = d; cell.Style.NumberFormat.Format = col.Type == "percent" ? "0.0#" : "#,##0.##"; break;
                    case int i: cell.Value = i; break;
                    case long l: cell.Value = l; break;
                    case bool b: cell.Value = b ? "✓" : ""; cell.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center); break;
                    case Guid g: cell.Value = g.ToString(); break;
                    default: cell.Value = FormatCell(v, col); break;
                }
                if (r % 2 == 1) cell.Style.Fill.SetBackgroundColor(XLColor.FromHtml("#f8fafc"));
            }
        }

        if (rows.Count > 0 && columns.Count > 0)
        {
            var range = ws.Range(2, 1, rows.Count + 2, columns.Count);
            range.Style.Border.SetInsideBorder(XLBorderStyleValues.Hair).Border.SetOutsideBorder(XLBorderStyleValues.Thin);
            range.SetAutoFilter();
        }
        ws.SheetView.FreezeRows(2);

        if (summary is { Count: > 0 })
        {
            var row = rows.Count + 4;
            foreach (var (k, v) in summary)
            {
                ws.Cell(row, 1).Value = k;
                ws.Cell(row, 1).Style.Font.SetBold();
                ws.Cell(row, 2).Value = v;
                row++;
            }
        }
        ws.PageSetup.Footer.Center.AddText($"تهیه‌شده در نوین ERP — {DateTime.UtcNow.ToShamsiDateTime()}");
        ws.PageSetup.PageOrientation = columns.Count > 6 ? XLPageOrientation.Landscape : XLPageOrientation.Portrait;
        ws.PageSetup.FitToPages(1, 0);
        ws.Columns(1, colCount).AdjustToContents(2, rows.Count + 2, 8, 60);

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    // ------------------------------------------------------------------ CSV
    private static byte[] Csv(IReadOnlyList<ReportColumnDto> columns, IReadOnlyList<Dictionary<string, object?>> rows)
    {
        using var ms = new MemoryStream();
        using (var writer = new StreamWriter(ms, new UTF8Encoding(true)))
        using (var csv = new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture)))
        {
            foreach (var c in columns) csv.WriteField(c.Title);
            csv.NextRecord();
            foreach (var r in rows)
            {
                foreach (var c in columns)
                {
                    var v = r.GetValueOrDefault(c.Key);
                    csv.WriteField(v is decimal or double or int or long ? Convert.ToString(v, CultureInfo.InvariantCulture) : FormatCell(v, c));
                }
                csv.NextRecord();
            }
        }
        return ms.ToArray();
    }

    // ------------------------------------------------------------------ JSON / XML
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static byte[] Json(IReadOnlyList<Dictionary<string, object?>> rows) => JsonSerializer.SerializeToUtf8Bytes(rows, JsonOpts);

    private static byte[] Xml(string title, IReadOnlyList<ReportColumnDto> columns, IReadOnlyList<Dictionary<string, object?>> rows)
    {
        using var ms = new MemoryStream();
        using (var w = XmlWriter.Create(ms, new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) }))
        {
            w.WriteStartElement("Data");
            w.WriteAttributeString("title", title);
            w.WriteAttributeString("generatedAt", DateTime.UtcNow.ToString("O"));
            foreach (var r in rows)
            {
                w.WriteStartElement("Row");
                foreach (var c in columns)
                {
                    var v = r.GetValueOrDefault(c.Key);
                    if (v is null) continue;
                    w.WriteElementString(XmlConvert.EncodeLocalName(c.Key), v switch
                    {
                        DateTime dt => dt.ToString("O"),
                        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                        _ => v.ToString()
                    });
                }
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }
        return ms.ToArray();
    }

    // ------------------------------------------------------------------ PDF
    private static byte[] Pdf(string title, IReadOnlyList<ReportColumnDto> columns, IReadOnlyList<Dictionary<string, object?>> rows, IReadOnlyDictionary<string, string>? summary)
    {
        var landscape = columns.Count > 6;
        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(landscape ? PageSizes.A4.Landscape() : PageSizes.A4);
                page.Margin(25);
                page.ContentFromRightToLeft();
                page.DefaultTextStyle(t => t.FontFamily(FontFamily).FontSize(columns.Count > 10 ? 7 : 9));

                page.Header().PaddingBottom(8).Row(row =>
                {
                    row.RelativeItem().Column(col =>
                    {
                        col.Item().Text(title).FontSize(15).Bold().FontColor("#1e3a8a");
                        col.Item().Text($"تاریخ تهیه: {DateTime.UtcNow.ToShamsiDateTime()}".ToPersianDigits()).FontSize(8).FontColor(Colors.Grey.Darken1);
                    });
                    row.ConstantItem(120).AlignLeft().AlignMiddle().Text("نوین ERP").FontSize(13).Bold().FontColor("#0ea5e9");
                });

                page.Content().Column(col =>
                {
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(cd =>
                        {
                            foreach (var _ in columns) cd.RelativeColumn();
                        });
                        table.Header(h =>
                        {
                            foreach (var c in columns)
                                h.Cell().Background("#1e3a8a").Padding(4).AlignCenter().Text(c.Title).FontColor(Colors.White).Bold();
                        });
                        for (var i = 0; i < rows.Count; i++)
                        {
                            string bg = i % 2 == 0 ? "#ffffff" : "#f1f5f9";
                            foreach (var c in columns)
                                table.Cell().Background(bg).BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3)
                                    .AlignCenter().Text(FormatCell(rows[i].GetValueOrDefault(c.Key), c));
                        }
                    });
                    if (summary is { Count: > 0 })
                    {
                        col.Item().PaddingTop(12).Background("#eef2ff").Padding(8).Column(s =>
                        {
                            foreach (var (k, v) in summary) s.Item().Text(t => { t.Span(k + ": ").Bold(); t.Span(v); });
                        });
                    }
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("صفحه ");
                    t.CurrentPageNumber();
                    t.Span(" از ");
                    t.TotalPages();
                });
            });
        }).GeneratePdf();
    }

    // ------------------------------------------------------------------ HTML (چاپ)
    private static byte[] Html(string title, IReadOnlyList<ReportColumnDto> columns, IReadOnlyList<Dictionary<string, object?>> rows, IReadOnlyDictionary<string, string>? summary)
    {
        var sb = new StringBuilder();
        sb.Append($"<!doctype html><html dir=\"rtl\" lang=\"fa\"><head><meta charset=\"utf-8\"><title>{WebUtility.HtmlEncode(title)}</title>");
        sb.Append("<style>body{font-family:Vazirmatn,Tahoma;margin:24px}table{border-collapse:collapse;width:100%}th{background:#1e3a8a;color:#fff}th,td{border:1px solid #cbd5e1;padding:6px;text-align:center}tr:nth-child(even){background:#f1f5f9}</style></head><body>");
        sb.Append($"<h2>{WebUtility.HtmlEncode(title)}</h2><p>{DateTime.UtcNow.ToShamsiDateTime()}</p><table><thead><tr>");
        foreach (var c in columns) sb.Append($"<th>{WebUtility.HtmlEncode(c.Title)}</th>");
        sb.Append("</tr></thead><tbody>");
        foreach (var r in rows)
        {
            sb.Append("<tr>");
            foreach (var c in columns) sb.Append($"<td>{WebUtility.HtmlEncode(FormatCell(r.GetValueOrDefault(c.Key), c))}</td>");
            sb.Append("</tr>");
        }
        sb.Append("</tbody></table>");
        if (summary is not null) foreach (var (k, v) in summary) sb.Append($"<p><b>{WebUtility.HtmlEncode(k)}:</b> {WebUtility.HtmlEncode(v)}</p>");
        sb.Append("<script>window.print&&setTimeout(()=>window.print(),300)</script></body></html>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }
}
