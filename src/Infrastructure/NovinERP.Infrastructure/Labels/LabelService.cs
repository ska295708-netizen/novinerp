using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Contracts;
using NovinERP.Domain.Platform;
using NovinERP.Infrastructure.Export;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ZXing;
using ZXing.Common;

namespace NovinERP.Infrastructure.Labels;

/// <summary>اطلاعات یک برچسب: عنوان، کد قابل اسکن و فیلدهای نمایشی.</summary>
public sealed record LabelData(string Title, string Code, string BarcodeContent, IReadOnlyList<(string Key, string Value)> Fields);

public sealed record LabelTemplate(string Key, string Title, float WidthMm, float HeightMm, int Columns = 0, int Rows = 0);

/// <summary>
/// چاپ برچسب بارکد/QR برای کالا، بچ، انبار، محل انبار، دستور کار (کارت همراه تولید) و ماشین (برچسب دارایی):
/// خروجی PDF با متن کامل فارسی برای هر چاپگری، و ZPL برای چاپگرهای حرارتی Zebra که مستقیماً از طریق شبکه ارسال می‌شود.
/// </summary>
public sealed class LabelService(IAppDbContext db, ICurrentUser user)
{
    public const string PrintersSettingKey = "Labels.Printers";

    public static readonly IReadOnlyList<LabelTemplate> Templates =
    [
        new("small", "کوچک ۵۰×۳۰ میلی‌متر", 50, 30),
        new("medium", "متوسط ۷۰×۴۰ میلی‌متر", 70, 40),
        new("large", "بزرگ ۱۰۰×۶۰ میلی‌متر", 100, 60),
        new("a4", "ورق A4 (۲۴ برچسب ۷۰×۳۷)", 69.9f, 36.9f, 3, 8)
    ];

    private static readonly Dictionary<string, string> KindPermissions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["item"] = Permissions.Inventory.View, ["lot"] = Permissions.Inventory.View, ["warehouse"] = Permissions.Inventory.View,
        ["location"] = Permissions.Inventory.View, ["workorder"] = Permissions.Production.View, ["machine"] = Permissions.Maintenance.View
    };

    // ------------------------------------------------------------------ داده
    public async Task<List<LabelData>> LoadAsync(string kind, IReadOnlyList<Guid> ids, CancellationToken ct = default)
    {
        if (!KindPermissions.TryGetValue(kind, out var permission)) throw new BusinessException("نوع برچسب نامعتبر است.");
        if (!user.HasPermission(permission)) throw new ForbiddenException();
        if (ids.Count == 0) throw new BusinessException("حداقل یک مورد برای چاپ برچسب انتخاب کنید.");
        if (ids.Count > 500) throw new BusinessException("حداکثر ۵۰۰ برچسب در هر درخواست.");
        List<LabelData> list = kind.ToLowerInvariant() switch
        {
            "item" => (await db.Items.AsNoTracking().Include(i => i.Uom).Where(i => ids.Contains(i.Id)).ToListAsync(ct))
                .Select(i => new LabelData(i.Name, i.Code, string.IsNullOrWhiteSpace(i.Barcode) ? i.Code : i.Barcode!,
                    [("نوع", i.Type.Title()), ("واحد", i.Uom?.Name ?? "-"), ("بارکد", i.Barcode ?? "-")])).ToList(),
            "lot" => (await db.Lots.AsNoTracking().Include(l => l.Item).Where(l => ids.Contains(l.Id)).ToListAsync(ct))
                .Select(l => new LabelData(l.Item?.Name ?? "", l.LotNumber, l.LotNumber,
                    [("کالا", l.Item?.Code ?? "-"), ("تولید", Date(l.ManufactureDate)), ("انقضا", Date(l.ExpiryDate)), ("کیفیت", l.QualityStatus.Title())])).ToList(),
            "warehouse" => (await db.Warehouses.AsNoTracking().Where(w => ids.Contains(w.Id)).ToListAsync(ct))
                .Select(w => new LabelData(w.Name, w.Code, w.Code, [("نوع", w.IsScrapWarehouse ? "ضایعات" : w.IsQuarantine ? "قرنطینه" : w.IsWip ? "پای کار" : "انبار")])).ToList(),
            "location" => (await db.StorageLocations.AsNoTracking().Where(l => ids.Contains(l.Id)).ToListAsync(ct))
                .Select(l => new LabelData(l.Name, l.Code, l.Code, [("راهرو", l.Aisle ?? "-"), ("قفسه", l.Rack ?? "-"), ("طبقه", l.Level ?? "-")])).ToList(),
            "workorder" => (await db.WorkOrders.AsNoTracking().Include(w => w.Item).Where(w => ids.Contains(w.Id)).ToListAsync(ct))
                .Select(w => new LabelData(w.Item?.Name ?? "", w.Number, w.Number,
                    [("کالا", w.Item?.Code ?? "-"), ("مقدار", w.PlannedQty.ToString("#,0.##", CultureInfo.InvariantCulture)),
                     ("شروع", w.PlannedStart.ToShamsi()), ("سررسید", w.DueDate.ToShamsi()), ("اولویت", w.Priority.Title())])).ToList(),
            "machine" => (await db.Machines.AsNoTracking().Include(m => m.WorkCenter).Where(m => ids.Contains(m.Id)).ToListAsync(ct))
                .Select(m => new LabelData(m.Name, m.Code, m.Code,
                    [("مرکز کاری", m.WorkCenter?.Name ?? "-"), ("سازنده", m.Manufacturer ?? "-"), ("مدل", m.Model ?? "-"), ("سریال", m.SerialNumber ?? "-")])).ToList(),
            _ => []
        };
        if (list.Count == 0) throw new NotFoundException("مورد برای چاپ", ids[0]);
        return list;
    }

    private static string Date(DateOnly? d) => d.HasValue ? d.Value.ToDateTime(TimeOnly.MinValue).ToShamsi(false) : "-";

    public static LabelTemplate Template(string key) =>
        Templates.FirstOrDefault(t => t.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) ?? Templates[1];

    // ------------------------------------------------------------------ بارکد
    private static BarcodeFormat Format(string symbology) => symbology.ToLowerInvariant() switch
    {
        "code128" => BarcodeFormat.CODE_128,
        "datamatrix" => BarcodeFormat.DATA_MATRIX,
        _ => BarcodeFormat.QR_CODE
    };

    /// <summary>بارکد به صورت SVG برداری (کیفیت چاپ بالا در هر اندازه).</summary>
    /// <param name="aspect">نسبت عرض به ارتفاع کادر بارکد خطی (Code128) تا بدون اعوجاج کادر را پر کند.</param>
    public static string BarcodeSvg(string content, string symbology, double aspect = 4)
    {
        var format = Format(symbology);
        var hints = new Dictionary<EncodeHintType, object> { [EncodeHintType.MARGIN] = 0, [EncodeHintType.CHARACTER_SET] = "UTF-8" };
        if (format == BarcodeFormat.QR_CODE) hints[EncodeHintType.ERROR_CORRECTION] = ZXing.QrCode.Internal.ErrorCorrectionLevel.M;
        var matrix = new MultiFormatWriter().encode(content, format, format == BarcodeFormat.CODE_128 ? 0 : 1, 1, hints);
        var w = matrix.Width;
        var linear = format == BarcodeFormat.CODE_128;
        var h = linear ? 1 : matrix.Height;
        var barHeight = linear ? Math.Max(1, (int)Math.Round(w / Math.Max(0.5, aspect))) : 1;
        var path = new StringBuilder();
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                if (!matrix[x, y]) continue;
                var run = 1;
                while (x + run < w && matrix[x + run, y]) run++;
                path.Append(CultureInfo.InvariantCulture, $"M{x} {y}h{run}v{barHeight}h-{run}z");
                x += run - 1;
            }
        }
        var viewHeight = linear ? barHeight : h;
        return $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {w} {viewHeight}\" shape-rendering=\"crispEdges\"><path d=\"{path}\" fill=\"#000\"/></svg>";
    }

    // ------------------------------------------------------------------ PDF
    public byte[] Pdf(IReadOnlyList<LabelData> labels, string templateKey, string symbology, int copies)
    {
        TabularExporter.EnsureFonts();
        QuestPDF.Settings.License = LicenseType.Community;
        var t = Template(templateKey);
        var items = labels.SelectMany(l => Enumerable.Repeat(l, Math.Clamp(copies, 1, 100))).ToList();
        var linear = Format(symbology) == BarcodeFormat.CODE_128;

        return Document.Create(doc =>
        {
            if (t.Columns > 0)
            {
                var perPage = t.Columns * t.Rows;
                foreach (var chunk in items.Chunk(perPage))
                {
                    doc.Page(page =>
                    {
                        page.Size(PageSizes.A4);
                        page.MarginVertical(0.5f, Unit.Millimetre); // ۸ ردیف × ۳۷ = ۲۹۶ میلی‌متر
                        page.MarginHorizontal(0);
                        page.DefaultTextStyle(x => x.FontFamily(TabularExporter.FontFamily).FontSize(7));
                        page.ContentFromRightToLeft();
                        page.Content().Column(col =>
                        {
                            foreach (var row in chunk.Chunk(t.Columns))
                                col.Item().Height(t.HeightMm, Unit.Millimetre).Row(r =>
                                {
                                    foreach (var l in row) r.ConstantItem(t.WidthMm, Unit.Millimetre).Padding(2, Unit.Millimetre).Element(c => Compose(c, l, symbology, linear, t));
                                });
                        });
                    });
                }
            }
            else
            {
                doc.Page(page =>
                {
                    page.Size(t.WidthMm, t.HeightMm, Unit.Millimetre);
                    page.Margin(2, Unit.Millimetre);
                    page.DefaultTextStyle(x => x.FontFamily(TabularExporter.FontFamily).FontSize(t.WidthMm >= 90 ? 9 : 7));
                    page.ContentFromRightToLeft();
                    page.Content().Column(col =>
                    {
                        for (var i = 0; i < items.Count; i++)
                        {
                            var l = items[i];
                            col.Item().Height(t.HeightMm - 4, Unit.Millimetre).Element(c => Compose(c, l, symbology, linear, t));
                            if (i < items.Count - 1) col.Item().PageBreak();
                        }
                    });
                });
            }
        }).GeneratePdf();
    }

    private static void Compose(IContainer c, LabelData l, string symbology, bool linear, LabelTemplate t)
    {
        var small = t.HeightMm < 35;
        var fields = small ? 1 : t.HeightMm < 45 ? 3 : 5;
        if (linear)
        {
            var barHeight = small ? 8f : t.HeightMm < 45 ? 12f : 18f;
            var svg = BarcodeSvg(l.BarcodeContent, symbology, (t.WidthMm - 8) / barHeight);
            // بودجه ارتفاع: متن بالا + بارکد + متن خوانای زیر بارکد (۵ میلی‌متر با فاصله خطوط فونت وزیرمتن)
            var textArea = Math.Max(4, t.HeightMm - 4 - barHeight - 5f);
            c.Column(col =>
            {
                // متن بالای برچسب در صورت طولانی بودن کوچک می‌شود تا هرگز از کادر بیرون نزند
                col.Item().Height(textArea, Unit.Millimetre).ScaleToFit().Column(text =>
                {
                    text.Item().Text(l.Title).Bold().FontSize(small ? 7 : 9).ClampLines(1);
                    foreach (var (k, v) in l.Fields.Take(fields)) text.Item().Text($"{k}: {v}").FontSize(6.5f).ClampLines(1);
                });
                col.Item().Height(barHeight, Unit.Millimetre).AlignCenter().Svg(svg).FitArea();
                col.Item().AlignCenter().Text(l.BarcodeContent).FontSize(6.5f).DirectionFromLeftToRight();
            });
            return;
        }
        var size = Math.Min(t.HeightMm - 6, t.WidthMm * 0.45f);
        var code = BarcodeSvg(l.BarcodeContent, symbology);
        c.Row(row =>
        {
            row.ConstantItem(size, Unit.Millimetre).AlignMiddle().Height(size, Unit.Millimetre).Svg(code).FitArea();
            row.ConstantItem(2, Unit.Millimetre);
            row.RelativeItem().ScaleToFit().Column(col =>
            {
                col.Item().Text(l.Title).Bold().FontSize(small ? 7 : 9).ClampLines(2);
                col.Item().Text(l.Code).FontSize(small ? 7 : 8).DirectionFromLeftToRight();
                foreach (var (k, v) in l.Fields.Take(fields + 1)) col.Item().Text($"{k}: {v}").FontSize(6.5f).ClampLines(1);
            });
        });
    }

    // ------------------------------------------------------------------ ZPL (Zebra)
    /// <summary>
    /// ZPL برای چاپگرهای حرارتی (۲۰۳ dpi). چاپگرهای Zebra فارسی را اتصالی نمی‌نویسند، بنابراین فقط کدها،
    /// اعداد و تاریخ‌ها چاپ می‌شوند؛ برای برچسب با متن کامل فارسی از خروجی PDF استفاده کنید.
    /// </summary>
    public static string Zpl(IReadOnlyList<LabelData> labels, string templateKey, string symbology, int copies)
    {
        var t = Template(templateKey);
        const int dpmm = 8;
        int W(float mm) => (int)Math.Round(mm * dpmm);
        var format = Format(symbology);
        var sb = new StringBuilder();
        foreach (var l in labels)
        {
            sb.Append("^XA^CI28");
            sb.Append(CultureInfo.InvariantCulture, $"^PW{W(t.WidthMm)}^LL{W(t.HeightMm)}^LH0,0");
            var content = Sanitize(l.BarcodeContent);
            var textX = W(2);
            if (format == BarcodeFormat.CODE_128)
            {
                sb.Append(CultureInfo.InvariantCulture, $"^FO{W(3)},{W(t.HeightMm * 0.45f)}^BY2^BCN,{W(t.HeightMm * 0.3f)},Y,N,N^FD{content}^FS");
            }
            else
            {
                var magnification = t.HeightMm >= 50 ? 6 : t.HeightMm >= 38 ? 4 : 3;
                sb.Append(format == BarcodeFormat.DATA_MATRIX
                    ? string.Create(CultureInfo.InvariantCulture, $"^FO{W(2)},{W(2)}^BXN,{magnification + 2},200^FD{content}^FS")
                    : string.Create(CultureInfo.InvariantCulture, $"^FO{W(1)},{W(1)}^BQN,2,{magnification}^FDMA,{content}^FS"));
                textX = W(t.HeightMm);
            }
            var y = W(2);
            foreach (var text in new[] { l.Code }.Concat(l.Fields.Select(f => f.Value)).Select(Sanitize).Where(s => s.Length > 0 && s != "-").Take(4))
            {
                sb.Append(CultureInfo.InvariantCulture, $"^FO{textX},{y}^A0N,{W(3)},{W(3)}^FD{text}^FS");
                y += W(4);
                if (format == BarcodeFormat.CODE_128 && y > W(t.HeightMm * 0.4f)) break;
            }
            sb.Append(CultureInfo.InvariantCulture, $"^PQ{Math.Clamp(copies, 1, 100)}^XZ\n");
        }
        return sb.ToString();
    }

    /// <summary>فقط نویسه‌های لاتین (ارقام فارسی به لاتین)؛ حذف نویسه‌های کنترلی ZPL.</summary>
    private static string Sanitize(string s) =>
        Regex.Replace(s.ToLatinDigits(), @"[^ -~]", "").Replace("^", "").Replace("~", "").Trim();

    // ------------------------------------------------------------------ چاپگرها
    public async Task<List<LabelPrinterDto>> PrintersAsync(CancellationToken ct = default)
    {
        var json = await db.AppSettings.AsNoTracking().Where(s => s.Key == PrintersSettingKey).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<List<LabelPrinterDto>>(json, JsonSerializerOptions.Web) ?? [];
    }

    public async Task SavePrintersAsync(IReadOnlyList<LabelPrinterDto> printers, CancellationToken ct = default)
    {
        if (!user.HasPermission(Permissions.Administration.Settings)) throw new ForbiddenException();
        foreach (var p in printers)
            if (string.IsNullOrWhiteSpace(p.Name) || !TryParseAddress(p.Address, out _, out _))
                throw new BusinessException($"آدرس چاپگر «{p.Name}» نامعتبر است (نمونه: 192.168.1.50:9100).");
        var setting = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == PrintersSettingKey, ct);
        if (setting is null) db.AppSettings.Add(setting = new AppSetting { Key = PrintersSettingKey, Group = "Labels" });
        setting.Value = JsonSerializer.Serialize(printers, JsonSerializerOptions.Web);
        await db.SaveChangesAsync(ct);
    }

    private static bool TryParseAddress(string address, out string host, out int port)
    {
        host = "";
        port = 9100;
        var parts = address.Trim().Split(':');
        if (parts.Length is < 1 or > 2 || string.IsNullOrWhiteSpace(parts[0])) return false;
        host = parts[0];
        return parts.Length == 1 || int.TryParse(parts[1], out port) && port is > 0 and < 65536;
    }

    /// <summary>ارسال مستقیم ZPL به چاپگر شبکه‌ای؛ فقط چاپگرهای تعریف‌شده توسط مدیر مجازند.</summary>
    public async Task<int> PrintAsync(LabelRequest r, CancellationToken ct = default)
    {
        var printers = await PrintersAsync(ct);
        var printer = printers.FirstOrDefault(p => p.Name == r.Printer) ?? (r.Printer is null ? printers.FirstOrDefault() : null)
                      ?? throw new BusinessException("چاپگر برچسب تعریف نشده است (تنظیمات ← چاپگرهای برچسب).");
        var labels = await LoadAsync(r.Kind, r.Ids, ct);
        var zpl = Zpl(labels, r.Template, r.Symbology, r.Copies);
        TryParseAddress(printer.Address, out var host, out var port);
        using var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            await client.ConnectAsync(host, port, timeout.Token);
            await using var stream = client.GetStream();
            await stream.WriteAsync(Encoding.UTF8.GetBytes(zpl), timeout.Token);
            await stream.FlushAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or IOException)
        {
            throw new BusinessException($"ارتباط با چاپگر «{printer.Name}» ({printer.Address}) برقرار نشد.");
        }
        return labels.Count * Math.Clamp(r.Copies, 1, 100);
    }
}
