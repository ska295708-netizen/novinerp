using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Application.Reports;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.Finance;

namespace NovinERP.Application.Finance;

/// <summary>پایه گزارش‌های مالی (نیازمند مجوز مشاهده حسابداری).</summary>
public abstract class FinanceReportBase(IAppDbContext db, LedgerService ledger) : ReportBase
{
    protected const string Category = "مالی";
    protected static readonly ReportParameterDto AccountParam = new("accountId", "حساب", "lookup:accounts", null);
    protected static readonly ReportParameterDto CustomerParam = new("customerId", "مشتری", "lookup:customers", null);
    protected static readonly ReportParameterDto SupplierParam = new("supplierId", "تأمین‌کننده", "lookup:suppliers", null);
    protected static readonly ReportParameterDto AsOfParam = new("to", "تا تاریخ", "date", null);

    public override string Permission => Permissions.Finance.View;
    protected IAppDbContext Db => db;
    protected LedgerService Ledger => ledger;

    /// <summary>گزارش خالی با راهنما وقتی پارامتر الزامی (حساب/طرف حساب) هنوز انتخاب نشده است.</summary>
    protected ReportResultDto SelectFirst(string what) =>
        New().Col("date", "تاریخ").Col("number", "شماره سند").Col("desc", "شرح").Col("debit", "بدهکار", "money", "#,0")
            .Col("credit", "بستانکار", "money", "#,0").Col("balance", "مانده", "money", "#,0")
            .Summary("راهنما", $"ابتدا {what} را انتخاب کنید.").Build();

    protected async Task<List<Account>> AccountsAsync(CancellationToken ct) => await db.Accounts.AsNoTracking().OrderBy(a => a.Code).ToListAsync(ct);

    /// <summary>ردیف‌های قطعی یک حساب/طرف حساب با مانده ابتدای دوره و مانده جاری (دفتر حساب / صورتحساب).</summary>
    protected async Task<ReportResultDto> LedgerAsync(ReportBuilder b, IQueryable<JournalLine> filter, DateTime from, DateTime to, bool creditNature, CancellationToken ct)
    {
        var opening = await filter.Where(l => l.JournalEntry!.Status != JournalStatus.Draft && l.JournalEntry.DocumentDate < from)
            .Select(l => new { l.Debit, l.Credit }).ToListAsync(ct);
        var rows = await filter.Where(l => l.JournalEntry!.Status != JournalStatus.Draft && l.JournalEntry.DocumentDate >= from && l.JournalEntry.DocumentDate < to)
            .Select(l => new { l.JournalEntry!.DocumentDate, l.JournalEntry.Number, Desc = l.Description ?? l.JournalEntry.Description, l.Debit, l.Credit })
            .ToListAsync(ct);
        var sign = creditNature ? -1 : 1;
        var balance = sign * opening.Sum(o => o.Debit - o.Credit);
        b.Col("date", "تاریخ").Col("number", "شماره سند").Col("desc", "شرح").Col("debit", "بدهکار", "money", "#,0", true)
            .Col("credit", "بستانکار", "money", "#,0", true).Col("balance", "مانده", "money", "#,0");
        b.Row(("date", from.ToShamsi()), ("number", ""), ("desc", "مانده از قبل"), ("debit", 0m), ("credit", 0m), ("balance", balance));
        foreach (var r in rows.OrderBy(r => r.DocumentDate).ThenBy(r => r.Number))
        {
            balance += sign * (r.Debit - r.Credit);
            b.Row(("date", r.DocumentDate.ToShamsi()), ("number", r.Number), ("desc", r.Desc), ("debit", r.Debit), ("credit", r.Credit), ("balance", balance));
        }
        return b.Summary("مانده پایان دوره", balance.ToString("#,0")).Build();
    }
}

public sealed class TrialBalanceReport(IAppDbContext db, LedgerService ledger) : FinanceReportBase(db, ledger)
{
    public override ReportDefinitionDto Definition => new("trial-balance", "تراز آزمایشی", Category,
        "مانده ابتدای دوره، گردش و مانده پایان دوره حساب‌های معین", "balance", null, [FromParam, ToParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var accounts = await AccountsAsync(ct);
        var opening = await Ledger.BalancesAsync(null, p.From, ct);
        var period = await Ledger.PostedLines(p.From, p.To).Select(l => new { l.AccountId, l.Debit, l.Credit }).ToListAsync(ct);
        var turnover = period.GroupBy(x => x.AccountId).ToDictionary(g => g.Key, g => (D: g.Sum(x => x.Debit), C: g.Sum(x => x.Credit)));
        var b = New().Col("code", "کد").Col("name", "نام حساب").Col("opening", "مانده ابتدای دوره", "money", "#,0", true)
            .Col("debit", "گردش بدهکار", "money", "#,0", true).Col("credit", "گردش بستانکار", "money", "#,0", true)
            .Col("closingDebit", "مانده بدهکار", "money", "#,0", true).Col("closingCredit", "مانده بستانکار", "money", "#,0", true);
        foreach (var a in accounts.Where(a => a.IsPostable))
        {
            var o = opening.GetValueOrDefault(a.Id);
            var (d, c) = turnover.GetValueOrDefault(a.Id);
            if (o == 0 && d == 0 && c == 0) continue;
            var close = o + d - c;
            b.Row(("code", a.Code), ("name", a.Name), ("opening", o), ("debit", d), ("credit", c),
                ("closingDebit", close > 0 ? close : 0m), ("closingCredit", close < 0 ? -close : 0m));
        }
        var totalD = period.Sum(x => x.Debit);
        var totalC = period.Sum(x => x.Credit);
        return b.Summary("جمع گردش بدهکار", totalD.ToString("#,0")).Summary("جمع گردش بستانکار", totalC.ToString("#,0"))
            .Summary("وضعیت", totalD == totalC ? "تراز است" : "ناتراز!").Build();
    }
}

public sealed class GeneralLedgerReport(IAppDbContext db, LedgerService ledger) : FinanceReportBase(db, ledger)
{
    public override ReportDefinitionDto Definition => new("general-ledger", "دفتر حساب (معین)", Category,
        "ریز گردش یک حساب با مانده جاری", "menu_book", null, [AccountParam, FromParam, ToParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        if (p.Guid("accountId") is not { } id) return SelectFirst("حساب");
        var a = await Db.Accounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("حساب", id);
        var b = new ReportBuilder(Definition.Key, $"دفتر حساب {a.Code} - {a.Name}");
        return await LedgerAsync(b, Db.JournalLines.AsNoTracking().Where(l => l.AccountId == id), p.From, p.To,
            a.Type is AccountType.Liability or AccountType.Equity or AccountType.Revenue, ct);
    }
}

public sealed class CustomerStatementReport(IAppDbContext db, LedgerService ledger) : FinanceReportBase(db, ledger)
{
    public override ReportDefinitionDto Definition => new("customer-statement", "صورتحساب مشتری", Category,
        "گردش حساب دریافتنی یک مشتری (فاکتورها، دریافت‌ها و چک‌ها)", "person", null, [CustomerParam, FromParam, ToParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        if (p.Guid("customerId") is not { } id) return SelectFirst("مشتری");
        var name = await Db.Customers.Where(c => c.Id == id).Select(c => c.Name).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("مشتری", id);
        var ar = await Ledger.AccountAsync(AccountKeys.Receivables, ct);
        return await LedgerAsync(new ReportBuilder(Definition.Key, $"صورتحساب {name}"),
            Db.JournalLines.AsNoTracking().Where(l => l.AccountId == ar.Id && l.PartyId == id), p.From, p.To, false, ct);
    }
}

public sealed class SupplierStatementReport(IAppDbContext db, LedgerService ledger) : FinanceReportBase(db, ledger)
{
    public override ReportDefinitionDto Definition => new("supplier-statement", "صورتحساب تأمین‌کننده", Category,
        "گردش حساب پرداختنی یک تأمین‌کننده", "local_shipping", null, [SupplierParam, FromParam, ToParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        if (p.Guid("supplierId") is not { } id) return SelectFirst("تأمین‌کننده");
        var name = await Db.Suppliers.Where(c => c.Id == id).Select(c => c.Name).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("تأمین‌کننده", id);
        var ap = await Ledger.AccountAsync(AccountKeys.Payables, ct);
        return await LedgerAsync(new ReportBuilder(Definition.Key, $"صورتحساب {name}"),
            Db.JournalLines.AsNoTracking().Where(l => l.AccountId == ap.Id && l.PartyId == id), p.From, p.To, true, ct);
    }
}

public sealed class IncomeStatementReport(IAppDbContext db, LedgerService ledger) : FinanceReportBase(db, ledger)
{
    public override ReportDefinitionDto Definition => new("income-statement", "صورت سود و زیان", Category,
        "فروش خالص، بهای تمام‌شده، سود ناخالص، هزینه‌ها و سود خالص دوره", "trending_up", null, [FromParam, ToParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var accounts = await AccountsAsync(ct);
        var bal = await Ledger.BalancesAsync(p.From, p.To, ct);
        decimal Group(string prefix, bool credit) => accounts.Where(a => a.IsPostable && a.Code.StartsWith(prefix, StringComparison.Ordinal))
            .Sum(a => (credit ? -1 : 1) * bal.GetValueOrDefault(a.Id));
        var b = New().Col("title", "شرح").Col("amount", "مبلغ", "money", "#,0");
        void Detail(string prefix, bool credit)
        {
            foreach (var a in accounts.Where(a => a.IsPostable && a.Code.StartsWith(prefix, StringComparison.Ordinal)))
            {
                var v = (credit ? -1 : 1) * bal.GetValueOrDefault(a.Id);
                if (v != 0) b.Row(("title", "    " + a.Name), ("amount", v));
            }
        }
        var sales = Group("41", true);
        b.Row(("title", "فروش خالص"), ("amount", sales)); Detail("41", true);
        var cost = Group("51", false);
        b.Row(("title", "بهای تمام‌شده"), ("amount", -cost)); Detail("51", false);
        var gross = sales - cost;
        b.Row(("title", "سود (زیان) ناخالص"), ("amount", gross));
        var opex = Group("52", false);
        b.Row(("title", "هزینه‌های عملیاتی"), ("amount", -opex)); Detail("52", false);
        var operating = gross - opex;
        b.Row(("title", "سود (زیان) عملیاتی"), ("amount", operating));
        var other = Group("42", true);
        var finance = Group("53", false);
        b.Row(("title", "سایر درآمدها"), ("amount", other));
        b.Row(("title", "هزینه‌های مالی"), ("amount", -finance));
        var net = operating + other - finance;
        b.Row(("title", "سود (زیان) خالص"), ("amount", net));
        return b.Summary("حاشیه سود ناخالص", sales == 0 ? "-" : $"{Math.Round(gross * 100 / sales, 1)}٪")
            .Summary("سود خالص", net.ToString("#,0")).Build();
    }
}

public sealed class BalanceSheetReport(IAppDbContext db, LedgerService ledger) : FinanceReportBase(db, ledger)
{
    public override ReportDefinitionDto Definition => new("balance-sheet", "ترازنامه", Category,
        "دارایی‌ها، بدهی‌ها و حقوق صاحبان سهام در تاریخ گزارش", "account_balance", null, [AsOfParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var accounts = await AccountsAsync(ct);
        var bal = await Ledger.BalancesAsync(null, p.To, ct);
        var b = New().Col("section", "بخش").Col("code", "کد").Col("title", "شرح").Col("amount", "مبلغ", "money", "#,0");
        decimal Section(AccountType type, string title, bool credit)
        {
            decimal total = 0;
            foreach (var ledgerAcc in accounts.Where(a => a.Type == type && a.Level == 2))
            {
                var v = accounts.Where(a => a.IsPostable && a.Code.StartsWith(ledgerAcc.Code, StringComparison.Ordinal))
                    .Sum(a => (credit ? -1 : 1) * bal.GetValueOrDefault(a.Id));
                if (v == 0) continue;
                b.Row(("section", title), ("code", ledgerAcc.Code), ("title", ledgerAcc.Name), ("amount", v));
                total += v;
            }
            return total;
        }
        var assets = Section(AccountType.Asset, "دارایی‌ها", false);
        b.Row(("section", "دارایی‌ها"), ("code", ""), ("title", "جمع دارایی‌ها"), ("amount", assets));
        var liabilities = Section(AccountType.Liability, "بدهی‌ها", true);
        var equity = Section(AccountType.Equity, "حقوق صاحبان سهام", true);
        // سود (زیان) سال‌های بسته‌نشده هنوز در حساب‌های درآمد/هزینه است
        var unclosed = -accounts.Where(a => a.Type is AccountType.Revenue or AccountType.Expense).Sum(a => bal.GetValueOrDefault(a.Id));
        if (unclosed != 0) b.Row(("section", "حقوق صاحبان سهام"), ("code", ""), ("title", "سود (زیان) دوره جاری"), ("amount", unclosed));
        var right = liabilities + equity + unclosed;
        b.Row(("section", "بدهی‌ها و حقوق صاحبان سهام"), ("code", ""), ("title", "جمع بدهی‌ها و حقوق صاحبان سهام"), ("amount", right));
        return b.Summary("جمع دارایی‌ها", assets.ToString("#,0")).Summary("جمع بدهی‌ها و حقوق صاحبان سهام", right.ToString("#,0"))
            .Summary("وضعیت", assets == right ? "تراز است" : "ناتراز!").Build();
    }
}

public abstract class AgingReportBase(IAppDbContext db, LedgerService ledger, InvoiceType type) : FinanceReportBase(db, ledger)
{
    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var open = await Db.Invoices.AsNoTracking().Include(i => i.Customer).Include(i => i.Supplier)
            .Where(i => i.Type == type && (i.Status == InvoiceStatus.Posted || i.Status == InvoiceStatus.PartiallyPaid)).ToListAsync(ct);
        var rows = open.GroupBy(i => i.Customer?.Name ?? i.Supplier?.Name ?? "?").Select(g =>
        {
            decimal Bucket(int min, int max) => g.Where(i => (now - i.DueDate).TotalDays >= min && (now - i.DueDate).TotalDays < max).Sum(i => i.OpenAmount);
            return new Dictionary<string, object?>
            {
                ["party"] = g.Key, ["count"] = g.Count(), ["current"] = Bucket(int.MinValue, 0), ["d30"] = Bucket(0, 31),
                ["d60"] = Bucket(31, 61), ["d90"] = Bucket(61, 91), ["older"] = Bucket(91, int.MaxValue), ["total"] = g.Sum(i => i.OpenAmount)
            };
        }).OrderByDescending(r => (decimal)r["total"]!);
        return New().Col("party", "طرف حساب").Col("count", "تعداد فاکتور", "number").Col("current", "سررسید نشده", "money", "#,0", true)
            .Col("d30", "۱ تا ۳۰ روز", "money", "#,0", true).Col("d60", "۳۱ تا ۶۰ روز", "money", "#,0", true)
            .Col("d90", "۶۱ تا ۹۰ روز", "money", "#,0", true).Col("older", "بیش از ۹۰ روز", "money", "#,0", true)
            .Col("total", "جمع مانده", "money", "#,0", true).Rows(rows, r => r).Chart("bar", "party", "total").Build();
    }
}

public sealed class ReceivablesAgingReport(IAppDbContext db, LedgerService ledger) : AgingReportBase(db, ledger, InvoiceType.Sales)
{
    public override ReportDefinitionDto Definition => new("ar-aging", "سنی مطالبات (حساب‌های دریافتنی)", Category,
        "مانده فاکتورهای فروش به تفکیک مدت گذشته از سررسید", "hourglass_bottom", "bar", []);
}

public sealed class PayablesAgingReport(IAppDbContext db, LedgerService ledger) : AgingReportBase(db, ledger, InvoiceType.Purchase)
{
    public override ReportDefinitionDto Definition => new("ap-aging", "سنی بدهی‌ها (حساب‌های پرداختنی)", Category,
        "مانده فاکتورهای خرید به تفکیک مدت گذشته از سررسید", "hourglass_top", "bar", []);
}

public sealed class InvoiceRegisterReport(IAppDbContext db, LedgerService ledger) : FinanceReportBase(db, ledger)
{
    public override ReportDefinitionDto Definition => new("invoice-register", "دفتر فاکتورهای فروش و خرید", Category,
        null, "request_quote", null, [FromParam, ToParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var list = await Db.Invoices.AsNoTracking().Include(i => i.Customer).Include(i => i.Supplier)
            .Where(i => i.DocumentDate >= p.From && i.DocumentDate < p.To && i.Status != InvoiceStatus.Cancelled)
            .OrderBy(i => i.DocumentDate).ToListAsync(ct);
        return New().Col("number", "شماره").Col("date", "تاریخ").Col("type", "نوع").Col("party", "طرف حساب").Col("status", "وضعیت")
            .Col("net", "مبلغ پس از تخفیف", "money", "#,0", true).Col("tax", "مالیات", "money", "#,0", true)
            .Col("total", "مبلغ کل", "money", "#,0", true).Col("paid", "تسویه‌شده", "money", "#,0", true)
            .Rows(list, i => new Dictionary<string, object?>
            {
                ["number"] = i.Number, ["date"] = i.DocumentDate.ToShamsi(), ["type"] = i.Type.Title(), ["party"] = i.Customer?.Name ?? i.Supplier?.Name,
                ["status"] = i.Status.Title(), ["net"] = i.SubTotal - i.DiscountAmount, ["tax"] = i.TaxAmount, ["total"] = i.Total, ["paid"] = i.PaidAmount
            }).Build();
    }
}

public sealed class VatReport(IAppDbContext db, LedgerService ledger) : FinanceReportBase(db, ledger)
{
    public override ReportDefinitionDto Definition => new("vat-report", "مالیات بر ارزش افزوده", Category,
        "خلاصه فروش و خرید مشمول، مالیات دریافتنی/پرداختنی دوره (برای اظهارنامه فصلی)", "receipt", null, [FromParam, ToParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var list = await Db.Invoices.AsNoTracking()
            .Where(i => i.DocumentDate >= p.From && i.DocumentDate < p.To && i.Status != InvoiceStatus.Draft && i.Status != InvoiceStatus.Cancelled)
            .Select(i => new { i.Type, Net = i.SubTotal - i.DiscountAmount, i.TaxAmount }).ToListAsync(ct);
        decimal Sum(InvoiceType t, bool tax) => list.Where(x => x.Type == t).Sum(x => tax ? x.TaxAmount : x.Net);
        var salesBase = Sum(InvoiceType.Sales, false) - Sum(InvoiceType.SalesReturn, false);
        var salesVat = Sum(InvoiceType.Sales, true) - Sum(InvoiceType.SalesReturn, true);
        var buyBase = Sum(InvoiceType.Purchase, false) - Sum(InvoiceType.PurchaseReturn, false);
        var buyVat = Sum(InvoiceType.Purchase, true) - Sum(InvoiceType.PurchaseReturn, true);
        return New().Col("title", "شرح").Col("base", "مبلغ مشمول", "money", "#,0").Col("vat", "مالیات و عوارض", "money", "#,0")
            .Row(("title", "فروش خالص"), ("base", salesBase), ("vat", salesVat))
            .Row(("title", "خرید خالص"), ("base", buyBase), ("vat", buyVat))
            .Row(("title", salesVat >= buyVat ? "مالیات قابل پرداخت" : "مالیات قابل استرداد"), ("base", null), ("vat", Math.Abs(salesVat - buyVat)))
            .Build();
    }
}

public sealed class ChequeReport(IAppDbContext db, LedgerService ledger) : FinanceReportBase(db, ledger)
{
    public override ReportDefinitionDto Definition => new("cheques", "چک‌های دریافتی و پرداختی", Category,
        "چک‌ها بر اساس تاریخ سررسید و وضعیت", "payments", null, [FromParam, ToParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var list = await Db.Payments.AsNoTracking().Include(x => x.Customer).Include(x => x.Supplier)
            .Where(x => x.Method == PaymentMethod.Cheque && x.Status != InvoiceStatus.Cancelled && x.Status != InvoiceStatus.Draft
                        && x.ChequeDueDate >= p.From && x.ChequeDueDate < p.To)
            .OrderBy(x => x.ChequeDueDate).ToListAsync(ct);
        return New().Col("due", "سررسید").Col("number", "شماره چک").Col("direction", "نوع").Col("party", "طرف حساب").Col("bank", "بانک")
            .Col("amount", "مبلغ", "money", "#,0", true).Col("status", "وضعیت")
            .Rows(list, x => new Dictionary<string, object?>
            {
                ["due"] = x.ChequeDueDate.ToShamsi(), ["number"] = x.ChequeNumber, ["direction"] = x.Direction == PaymentDirection.Receipt ? "دریافتی" : "پرداختی",
                ["party"] = x.Customer?.Name ?? x.Supplier?.Name, ["bank"] = x.ChequeBank, ["amount"] = x.Amount, ["status"] = x.ChequeStatus.Title()
            }).Build();
    }
}
