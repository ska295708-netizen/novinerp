using NovinERP.Infrastructure.Labels;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace NovinERP.Tests;

public class LabelTests
{
    private static readonly LabelData[] Samples =
    [
        new("پنکه رومیزی ۴۰ سانتی نوین با نام بسیار طولانی برای آزمون شکستن خط", "FG-FAN-40", "626768385654",
            [("نوع", "محصول نهایی"), ("واحد", "عدد"), ("بارکد", "626768385654"), ("تولید", "۱۴۰۵/۰۷/۰۱"), ("انقضا", "-")]),
        new("موتور ۴۰ وات", "PT-MOT-40", "LOT-1405-00012", [("کالا", "PT-MOT-40")])
    ];

    public static TheoryData<string, string> Cases()
    {
        var d = new TheoryData<string, string>();
        foreach (var t in LabelService.Templates)
            foreach (var s in new[] { "qr", "code128", "datamatrix" })
                d.Add(t.Key, s);
        return d;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Pdf_labels_render_for_every_template_and_symbology(string template, string symbology)
    {
        var service = new LabelService(null!, null!);
        var copies = template == "a4" ? 15 : 2;
        var pdf = service.Pdf(Samples, template, symbology, copies);
        var text = System.Text.Encoding.Latin1.GetString(pdf);
        Assert.StartsWith("%PDF", text);
        // هر برچسب دقیقاً یک صفحه (رول) یا ۲۴ برچسب در هر ورق A4 — هیچ محتوایی به صفحه بعد سرریز نکند
        var pages = System.Text.RegularExpressions.Regex.Matches(text, @"/Type\s*/Page[^s]").Count;
        Assert.Equal(template == "a4" ? (int)Math.Ceiling(Samples.Length * copies / 24.0) : Samples.Length * copies, pages);
    }

    [Fact]
    public void Zpl_contains_barcodes_and_only_printable_latin_text()
    {
        var zpl = LabelService.Zpl(Samples, "medium", "qr", 3);
        Assert.Equal(2, zpl.Split("^XA").Length - 1);
        Assert.Contains("^BQN,2,4^FDMA,626768385654^FS", zpl);
        Assert.Contains("^PQ3", zpl);
        Assert.DoesNotContain("پنکه", zpl); // چاپگرهای Zebra متن فارسی را اتصالی چاپ نمی‌کنند
        Assert.Contains("1405/07/01", zpl); // ارقام فارسی به لاتین
        Assert.Contains("^BCN", LabelService.Zpl(Samples, "small", "code128", 1));
    }

    [Fact]
    public void Barcode_svg_is_vector()
    {
        var svg = LabelService.BarcodeSvg("FG-FAN-40", "qr");
        Assert.StartsWith("<svg", svg);
        Assert.Contains("<path d=\"M", svg);
    }
}

[Collection("app")]
public class LabelPrintingTests(AppFixture app)
{
    [Fact]
    public async Task Labels_are_sent_to_the_configured_network_printer_only()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var received = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var reader = new StreamReader(client.GetStream());
            return await reader.ReadToEndAsync();
        });

        await using var s = app.Scope();
        var labels = s.ServiceProvider.GetRequiredService<LabelService>();
        var db = s.ServiceProvider.GetRequiredService<NovinERP.Infrastructure.Persistence.AppDbContext>();
        await labels.SavePrintersAsync([new NovinERP.Contracts.LabelPrinterDto("Zebra انبار", $"127.0.0.1:{port}")]);
        var item = await db.Items.FirstAsync();

        var count = await labels.PrintAsync(new NovinERP.Contracts.LabelRequest("item", [item.Id], "medium", "qr", 2, "Zebra انبار"));
        var zpl = await received.WaitAsync(TimeSpan.FromSeconds(10));
        listener.Stop();

        Assert.Equal(2, count);
        Assert.Contains("^XA", zpl);
        Assert.Contains(item.Code, zpl);
        Assert.Contains("^PQ2", zpl);
        // فقط چاپگرهای تعریف‌شده (جلوگیری از ارسال به آدرس دلخواه)
        await Assert.ThrowsAsync<NovinERP.Application.Abstractions.BusinessException>(() =>
            labels.PrintAsync(new NovinERP.Contracts.LabelRequest("item", [item.Id], Printer: "10.0.0.1:9100")));
    }
}
