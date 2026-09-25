using Microsoft.AspNetCore.Mvc;
using NovinERP.Application.Finance;
using NovinERP.Contracts;

namespace NovinERP.Server.Endpoints;

public static class FinanceEndpoints
{
    /// <summary>حسابداری: اسناد، فاکتورها، دریافت و پرداخت، چک‌ها، سند انبار و سال مالی.</summary>
    public static RouteGroupBuilder MapFinanceEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/finance").WithTags("حسابداری و مالی").RequireAuthorization(Permissions.Finance.View);

        g.MapGet("/summary", (FinanceQueryService s, CancellationToken ct) => s.SummaryAsync(ct)).WithSummary("داشبورد مالی");
        g.MapGet("/accounts", (bool? postableOnly, FinanceQueryService s, CancellationToken ct) => s.AccountsAsync(postableOnly ?? false, ct));
        g.MapGet("/treasuries", (FinanceQueryService s, CancellationToken ct) => s.TreasuryBalancesAsync(null, ct));
        g.MapGet("/fiscal-years", (FinanceQueryService s, CancellationToken ct) => s.FiscalYearsAsync(ct));
        g.MapPost("/fiscal-years/{id:guid}/close", async (Guid id, LedgerService s, CancellationToken ct) =>
        {
            var fy = await s.CloseFiscalYearAsync(id, ct);
            return OperationResult.Ok($"{fy.Name} بسته شد.", fy.Id);
        }).RequireAuthorization(Permissions.Finance.Close).WithSummary("بستن سال مالی و انتقال سود و زیان به سود انباشته");

        // ---- اسناد حسابداری
        g.MapGet("/journals", (DateTime? from, DateTime? to, string? status, string? source, string? search, FinanceQueryService s, CancellationToken ct) =>
            s.JournalsAsync(from, to, status, source, search, ct));
        g.MapGet("/journals/{id:guid}", (Guid id, FinanceQueryService s, CancellationToken ct) => s.JournalAsync(id, ct));
        g.MapPost("/journals", async ([FromBody] CreateJournalRequest r, LedgerService s, CancellationToken ct) =>
        {
            var e = await s.CreateAsync(r.Date, r.Description, Domain.Finance.JournalSource.Manual, null,
                r.Lines.Select(l => new LineSpec(l.AccountId, l.Debit, l.Credit, l.Description,
                    Enum.TryParse<Domain.Finance.PartyType>(l.PartyType, true, out var pt) ? pt : Domain.Finance.PartyType.None, l.PartyId, l.CostCenterId)),
                r.Post, ct);
            return OperationResult.Ok($"سند {e.Number} ثبت شد.", e.Id);
        }).RequireAuthorization(Permissions.Finance.Edit).WithSummary("ثبت سند دستی (کنترل تراز خودکار)");
        g.MapPost("/journals/{id:guid}/post", async (Guid id, LedgerService s, CancellationToken ct) =>
            OperationResult.Ok($"سند {(await s.PostAsync(id, ct)).Number} قطعی شد.", id)).RequireAuthorization(Permissions.Finance.Post);
        g.MapPost("/journals/{id:guid}/reverse", async (Guid id, DateTime? date, LedgerService s, CancellationToken ct) =>
        {
            var r = await s.ReverseAsync(id, date, ct);
            return OperationResult.Ok($"سند برگشتی {r.Number} صادر شد.", r.Id);
        }).RequireAuthorization(Permissions.Finance.Post);
        g.MapDelete("/journals/{id:guid}", async (Guid id, LedgerService s, CancellationToken ct) =>
        {
            await s.DeleteDraftAsync(id, ct);
            return OperationResult.Ok("سند پیش‌نویس حذف شد.");
        }).RequireAuthorization(Permissions.Finance.Edit);

        // ---- فاکتورها
        g.MapGet("/invoices", (string? type, string? status, Guid? partyId, bool? openOnly, InvoiceService s, CancellationToken ct) =>
            s.ListAsync(type, status, partyId, openOnly ?? false, ct));
        g.MapGet("/invoices/{id:guid}", (Guid id, InvoiceService s, CancellationToken ct) => s.GetAsync(id, ct));
        g.MapPost("/invoices", async ([FromBody] CreateInvoiceRequest r, InvoiceService s, CancellationToken ct) =>
        {
            var i = await s.CreateAsync(r, ct);
            return OperationResult.Ok($"فاکتور {i.Number} ثبت شد.", i.Id);
        }).RequireAuthorization(Permissions.Finance.Edit);
        g.MapPost("/invoices/from-order", async ([FromBody] InvoiceFromOrderRequest r, InvoiceService s, CancellationToken ct) =>
        {
            var i = await s.FromOrderAsync(r, ct);
            return OperationResult.Ok($"فاکتور {i.Number} از روی سفارش صادر شد.", i.Id);
        }).RequireAuthorization(Permissions.Finance.Edit).WithSummary("صدور فاکتور از مانده سفارش فروش/خرید");
        g.MapPost("/invoices/{id:guid}/post", async (Guid id, InvoiceService s, CancellationToken ct) =>
            OperationResult.Ok($"فاکتور {(await s.PostAsync(id, ct)).Number} قطعی شد.", id))
            .RequireAuthorization(Permissions.Finance.Post).WithSummary("قطعی کردن فاکتور: حواله/رسید انبار و سند حسابداری");
        g.MapPost("/invoices/{id:guid}/cancel", async (Guid id, InvoiceService s, CancellationToken ct) =>
        {
            await s.CancelAsync(id, ct);
            return OperationResult.Ok("فاکتور باطل شد.");
        }).RequireAuthorization(Permissions.Finance.Edit);

        // ---- دریافت و پرداخت
        g.MapGet("/payments", (string? direction, bool? chequesOnly, PaymentService s, CancellationToken ct) => s.ListAsync(direction, chequesOnly ?? false, ct));
        g.MapPost("/payments", async ([FromBody] CreatePaymentRequest r, PaymentService s, CancellationToken ct) =>
        {
            var p = await s.CreateAsync(r, ct);
            return OperationResult.Ok($"سند {p.Number} ثبت شد.", p.Id);
        }).RequireAuthorization(Permissions.Finance.Edit);
        g.MapPost("/payments/{id:guid}/post", async (Guid id, PaymentService s, CancellationToken ct) =>
            OperationResult.Ok($"سند {(await s.PostAsync(id, ct)).Number} قطعی شد.", id)).RequireAuthorization(Permissions.Finance.Post);
        g.MapPost("/payments/{id:guid}/cancel", async (Guid id, PaymentService s, CancellationToken ct) =>
        {
            await s.CancelAsync(id, ct);
            return OperationResult.Ok("سند باطل شد.");
        }).RequireAuthorization(Permissions.Finance.Post);
        g.MapPost("/payments/{id:guid}/cheque", async (Guid id, [FromBody] ChequeActionRequest r, PaymentService s, CancellationToken ct) =>
        {
            var p = await s.ChequeActionAsync(id, r, ct);
            return OperationResult.Ok($"وضعیت چک {p.ChequeNumber}: {p.ChequeStatus}", p.Id);
        }).RequireAuthorization(Permissions.Finance.Post).WithSummary("وصول (clear) یا برگشت (bounce) چک");

        // ---- سند انبار
        g.MapPost("/inventory-posting", (DateTime? before, InventoryPostingService s, CancellationToken ct) => s.PostAsync(before, ct))
            .RequireAuthorization(Permissions.Finance.Post).WithSummary("صدور سند حسابداری تراکنش‌های انبار تا تاریخ");
        return api;
    }

    /// <summary>برچسب بارکد/QR: خروجی PDF، ZPL و ارسال مستقیم به چاپگر حرارتی شبکه‌ای.</summary>
    public static RouteGroupBuilder MapLabelEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/labels").WithTags("برچسب و بارکد").RequireAuthorization();
        g.MapGet("/templates", () => Infrastructure.Labels.LabelService.Templates);
        g.MapGet("/printers", (Infrastructure.Labels.LabelService s, CancellationToken ct) => s.PrintersAsync(ct));
        g.MapPut("/printers", async ([FromBody] List<LabelPrinterDto> printers, Infrastructure.Labels.LabelService s, CancellationToken ct) =>
        {
            await s.SavePrintersAsync(printers, ct);
            return OperationResult.Ok("چاپگرهای برچسب ذخیره شد.");
        }).RequireAuthorization(Permissions.Administration.Settings);
        g.MapPost("/pdf", async ([FromBody] LabelRequest r, Infrastructure.Labels.LabelService s, CancellationToken ct) =>
            Results.File(s.Pdf(await s.LoadAsync(r.Kind, r.Ids, ct), r.Template, r.Symbology, r.Copies), "application/pdf", $"labels-{r.Kind}.pdf"))
            .WithSummary("فایل PDF برچسب‌ها (متن کامل فارسی)");
        g.MapPost("/zpl", async ([FromBody] LabelRequest r, Infrastructure.Labels.LabelService s, CancellationToken ct) =>
            Results.Text(Infrastructure.Labels.LabelService.Zpl(await s.LoadAsync(r.Kind, r.Ids, ct), r.Template, r.Symbology, r.Copies), "text/plain"))
            .WithSummary("فرمان ZPL برای چاپگرهای Zebra");
        g.MapPost("/print", async ([FromBody] LabelRequest r, Infrastructure.Labels.LabelService s, CancellationToken ct) =>
            OperationResult.Ok($"{await s.PrintAsync(r, ct)} برچسب به چاپگر ارسال شد."))
            .WithSummary("ارسال مستقیم به چاپگر برچسب تعریف‌شده");
        return api;
    }
}
