using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.Finance;
using NovinERP.Domain.Platform;

namespace NovinERP.Application.Finance;

/// <summary>کاربرد سیستمی حساب‌ها برای صدور خودکار اسناد.</summary>
public static class AccountKeys
{
    public const string Cash = "Cash", Bank = "Bank", ChequesReceivable = "ChequesReceivable", Receivables = "Receivables",
        VatIn = "VatIn", InventoryMaterials = "InventoryMaterials", InventoryProducts = "InventoryProducts", Wip = "Wip",
        Payables = "Payables", ChequesPayable = "ChequesPayable", VatOut = "VatOut", Grni = "Grni",
        RetainedEarnings = "RetainedEarnings", Capital = "Capital", Sales = "Sales", SalesReturns = "SalesReturns", Cogs = "Cogs",
        AppliedConversion = "AppliedConversion", Scrap = "Scrap", InventoryAdjustment = "InventoryAdjustment",
        Maintenance = "Maintenance", GeneralExpense = "GeneralExpense";
}

/// <summary>یک ردیف سند در حال ساخت.</summary>
public sealed record LineSpec(Guid AccountId, decimal Debit, decimal Credit, string? Description = null,
    PartyType PartyType = PartyType.None, Guid? PartyId = null, Guid? CostCenterId = null);

/// <summary>
/// هسته دفتر کل: سال مالی، صدور سند با کنترل تراز، قطعی کردن، برگشت سند و مانده حساب‌ها.
/// مبالغ به ریال و بدون اعشار ثبت می‌شوند.
/// </summary>
public sealed class LedgerService(IAppDbContext db, NumberingService numbering, ICurrentUser user)
{
    private Dictionary<string, Account>? _byKey;

    public static decimal Money(decimal v) => Math.Round(v, 0, MidpointRounding.AwayFromZero);

    /// <summary>کنترل مجوز در خود سرویس تا همه مسیرها (وب، API، دسکتاپ) یکسان محافظت شوند.</summary>
    internal static void Require(ICurrentUser user, string permission)
    {
        if (!user.HasPermission(permission)) throw new ForbiddenException();
    }

    public async Task<Account> AccountAsync(string systemKey, CancellationToken ct = default)
    {
        _byKey ??= (await db.Accounts.Where(a => a.SystemKey != null && a.IsActive).ToListAsync(ct))
            .GroupBy(a => a.SystemKey!).ToDictionary(g => g.Key, g => g.First());
        return _byKey.TryGetValue(systemKey, out var a) ? a
            : throw new BusinessException($"حسابی با کاربرد سیستمی «{systemKey}» در کدینگ حساب‌ها تعریف نشده است.");
    }

    // ------------------------------------------------------------------ سال مالی
    /// <summary>بازه سال شمسی (شروع ۱ فروردین تا شروع سال بعد) به وقت UTC.</summary>
    public static (DateTime Start, DateTime End) ShamsiYearRange(int year)
    {
        var pc = new PersianCalendar();
        return (PersianDate.ToUtc(pc.ToDateTime(year, 1, 1, 0, 0, 0, 0)), PersianDate.ToUtc(pc.ToDateTime(year + 1, 1, 1, 0, 0, 0, 0)));
    }

    /// <summary>سال مالی دربرگیرنده تاریخ؛ اگر وجود نداشته باشد برای همان سال شمسی ایجاد می‌شود.</summary>
    public async Task<FiscalYear> FiscalYearForAsync(DateTime dateUtc, CancellationToken ct = default)
    {
        var fy = db.FiscalYears.Local.FirstOrDefault(f => f.Contains(dateUtc))
                 ?? await db.FiscalYears.FirstOrDefaultAsync(f => f.StartDate <= dateUtc && f.EndDate > dateUtc, ct);
        if (fy is null)
        {
            var year = PersianDate.Year(PersianDate.ToLocal(dateUtc));
            var (start, end) = ShamsiYearRange(year);
            fy = new FiscalYear { Name = $"سال مالی {year}", StartDate = start, EndDate = end };
            db.FiscalYears.Add(fy);
        }
        return fy;
    }

    private async Task<FiscalYear> OpenFiscalYearAsync(DateTime dateUtc, CancellationToken ct)
    {
        var fy = await FiscalYearForAsync(dateUtc, ct);
        if (fy.IsClosed) throw new BusinessException($"{fy.Name} بسته شده است و ثبت سند در آن امکان‌پذیر نیست.");
        return fy;
    }

    // ------------------------------------------------------------------ سند
    public async Task<JournalEntry> CreateAsync(DateTime dateUtc, string description, JournalSource source, Guid? sourceId,
        IEnumerable<LineSpec> lines, bool post, CancellationToken ct = default)
    {
        Require(user, post ? Permissions.Finance.Post : Permissions.Finance.Edit);
        var list = lines.Select(l => l with { Debit = Money(l.Debit), Credit = Money(l.Credit) })
            .Where(l => l.Debit != 0 || l.Credit != 0).ToList();
        if (string.IsNullOrWhiteSpace(description)) throw new BusinessException("شرح سند الزامی است.");
        if (list.Count < 2) throw new BusinessException("سند باید حداقل دو ردیف با مبلغ داشته باشد.");
        foreach (var l in list)
        {
            if (l.Debit < 0 || l.Credit < 0) throw new BusinessException("مبالغ بدهکار و بستانکار نمی‌توانند منفی باشند.");
            if (l.Debit > 0 && l.Credit > 0) throw new BusinessException("هر ردیف فقط می‌تواند بدهکار یا بستانکار باشد.");
        }
        var debit = list.Sum(l => l.Debit);
        var credit = list.Sum(l => l.Credit);
        if (debit != credit) throw new BusinessException($"سند تراز نیست: جمع بدهکار {debit:#,0} و جمع بستانکار {credit:#,0}.");

        var ids = list.Select(l => l.AccountId).Distinct().ToList();
        var accounts = await db.Accounts.Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        foreach (var l in list)
        {
            if (!accounts.TryGetValue(l.AccountId, out var a)) throw new NotFoundException("حساب", l.AccountId);
            if (!a.IsPostable) throw new BusinessException($"حساب «{a.Code} - {a.Name}» حساب کل است؛ از حساب‌های معین استفاده کنید.");
            if (!a.IsActive) throw new BusinessException($"حساب «{a.Code} - {a.Name}» غیرفعال است.");
            if (a.RequiresParty && l.PartyId is null) throw new BusinessException($"برای حساب «{a.Code} - {a.Name}» انتخاب طرف حساب الزامی است.");
        }

        var fy = await OpenFiscalYearAsync(dateUtc, ct);
        var entry = new JournalEntry
        {
            Number = await numbering.NextAsync("Journal", ct),
            DocumentDate = dateUtc,
            Description = description.Length > 500 ? description[..500] : description,
            Source = source,
            SourceId = sourceId,
            FiscalYearId = fy.Id,
            TotalDebit = debit,
            TotalCredit = credit,
            CreatedBy = user.UserName,
            Lines = list.Select((l, i) => new JournalLine
            {
                LineNo = i + 1, AccountId = l.AccountId, Debit = l.Debit, Credit = l.Credit,
                Description = l.Description is { Length: > 500 } d ? d[..500] : l.Description,
                PartyType = l.PartyType, PartyId = l.PartyId, CostCenterId = l.CostCenterId
            }).ToList()
        };
        if (post) MarkPosted(entry);
        db.JournalEntries.Add(entry);
        await db.SaveChangesAsync(ct);
        return entry;
    }

    private void MarkPosted(JournalEntry e)
    {
        e.Status = JournalStatus.Posted;
        e.PostedAt = DateTime.UtcNow;
        e.PostedBy = user.UserName;
    }

    public async Task<JournalEntry> PostAsync(Guid id, CancellationToken ct = default)
    {
        Require(user, Permissions.Finance.Post);
        var e = await db.JournalEntries.FirstOrDefaultAsync(j => j.Id == id, ct) ?? throw new NotFoundException("سند", id);
        if (e.Status != JournalStatus.Draft) throw new BusinessException("فقط سند پیش‌نویس قابل قطعی شدن است.");
        await OpenFiscalYearAsync(e.DocumentDate, ct);
        MarkPosted(e);
        await db.SaveChangesAsync(ct);
        return e;
    }

    public async Task DeleteDraftAsync(Guid id, CancellationToken ct = default)
    {
        Require(user, Permissions.Finance.Edit);
        var e = await db.JournalEntries.Include(j => j.Lines).FirstOrDefaultAsync(j => j.Id == id, ct) ?? throw new NotFoundException("سند", id);
        if (e.Status != JournalStatus.Draft) throw new BusinessException("سند قطعی حذف نمی‌شود؛ از برگشت سند استفاده کنید.");
        if (e.Source != JournalSource.Manual) throw new BusinessException("سندهای خودکار از طریق سند مبدأ مدیریت می‌شوند.");
        db.JournalEntries.Remove(e);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>برگشت سند دستی قطعی با صدور سند معکوس.</summary>
    public async Task<JournalEntry> ReverseAsync(Guid id, DateTime? dateUtc, CancellationToken ct = default)
    {
        Require(user, Permissions.Finance.Post);
        var e = await db.JournalEntries.FirstOrDefaultAsync(j => j.Id == id, ct) ?? throw new NotFoundException("سند", id);
        if (e.Source is not (JournalSource.Manual or JournalSource.Inventory))
            throw new BusinessException("سندهای فاکتور و دریافت/پرداخت از طریق فاکتور برگشتی یا ابطال همان سند اصلاح می‌شوند.");
        return await ReverseCoreAsync(e, dateUtc ?? DateTime.UtcNow, $"برگشت سند {e.Number}", ct);
    }

    internal async Task<JournalEntry> ReverseCoreAsync(JournalEntry e, DateTime dateUtc, string description, CancellationToken ct)
    {
        if (e.Status != JournalStatus.Posted) throw new BusinessException("فقط سند قطعی قابل برگشت است.");
        var lines = await db.JournalLines.Where(l => l.JournalEntryId == e.Id).OrderBy(l => l.LineNo).ToListAsync(ct);
        var reversal = await CreateAsync(dateUtc, description, JournalSource.Reversal, e.Id,
            lines.Select(l => new LineSpec(l.AccountId, l.Credit, l.Debit, l.Description, l.PartyType, l.PartyId, l.CostCenterId)), true, ct);
        reversal.ReversalOfId = e.Id;
        e.Status = JournalStatus.Reversed;
        await db.SaveChangesAsync(ct);
        return reversal;
    }

    // ------------------------------------------------------------------ مانده‌ها
    /// <summary>ردیف‌های قطعی (شامل برگشت‌خورده‌ها و برگشت آن‌ها که یکدیگر را خنثی می‌کنند) در بازه.</summary>
    public IQueryable<JournalLine> PostedLines(DateTime? fromUtc, DateTime? toUtc) =>
        db.JournalLines.AsNoTracking().Where(l => l.JournalEntry!.Status != JournalStatus.Draft
            && (fromUtc == null || l.JournalEntry.DocumentDate >= fromUtc)
            && (toUtc == null || l.JournalEntry.DocumentDate < toUtc));

    /// <summary>مانده (بدهکار منهای بستانکار) هر حساب تا تاریخ.</summary>
    public async Task<Dictionary<Guid, decimal>> BalancesAsync(DateTime? fromUtc, DateTime? toUtc, CancellationToken ct = default)
    {
        var rows = await PostedLines(fromUtc, toUtc).Select(l => new { l.AccountId, l.Debit, l.Credit }).ToListAsync(ct);
        return rows.GroupBy(r => r.AccountId).ToDictionary(g => g.Key, g => g.Sum(x => x.Debit) - g.Sum(x => x.Credit));
    }

    // ------------------------------------------------------------------ بستن سال مالی
    /// <summary>
    /// بستن سال مالی: مانده حساب‌های درآمد و هزینه به سود (زیان) انباشته منتقل و سال قفل می‌شود.
    /// حساب‌های ترازنامه‌ای به صورت تجمعی به سال بعد منتقل می‌شوند.
    /// </summary>
    public async Task<FiscalYear> CloseFiscalYearAsync(Guid fiscalYearId, CancellationToken ct = default)
    {
        Require(user, Permissions.Finance.Close);
        var fy = await db.FiscalYears.FirstOrDefaultAsync(f => f.Id == fiscalYearId, ct) ?? throw new NotFoundException("سال مالی", fiscalYearId);
        if (fy.IsClosed) throw new BusinessException("این سال مالی قبلاً بسته شده است.");
        if (await db.JournalEntries.AnyAsync(j => j.FiscalYearId == fy.Id && j.Status == JournalStatus.Draft, ct))
            throw new BusinessException("سندهای پیش‌نویس این سال را ابتدا قطعی یا حذف کنید.");
        if (await db.FiscalYears.AnyAsync(f => f.EndDate <= fy.StartDate && !f.IsClosed, ct))
            throw new BusinessException("ابتدا سال‌های مالی قبلی را ببندید.");

        var pl = await db.Accounts.Where(a => a.Type == AccountType.Revenue || a.Type == AccountType.Expense).Select(a => a.Id).ToListAsync(ct);
        var balances = (await BalancesAsync(fy.StartDate, fy.EndDate, ct)).Where(b => pl.Contains(b.Key) && b.Value != 0).ToList();
        if (balances.Count > 0)
        {
            var retained = await AccountAsync(AccountKeys.RetainedEarnings, ct);
            var lines = balances.Select(b => new LineSpec(b.Key, b.Value < 0 ? -b.Value : 0, b.Value > 0 ? b.Value : 0, "بستن حساب")).ToList();
            var profit = -balances.Sum(b => b.Value); // درآمد بستانکار است
            lines.Add(new LineSpec(retained.Id, profit < 0 ? -profit : 0, profit > 0 ? profit : 0, profit >= 0 ? "سود سال" : "زیان سال"));
            var closing = await CreateAsync(fy.EndDate.AddSeconds(-1), $"سند اختتامیه {fy.Name}", JournalSource.Closing, fy.Id, lines, true, ct);
            fy.ClosingEntryId = closing.Id;
        }
        fy.IsClosed = true;
        fy.ClosedAt = DateTime.UtcNow;
        await FiscalYearForAsync(fy.EndDate, ct); // سال بعد
        await db.SaveChangesAsync(ct);
        return fy;
    }

    public static JournalDto ToDto(JournalEntry e) => new(e.Id, e.Number, e.DocumentDate, e.Description, e.Status.ToString(), e.Status.Title(),
        e.Source.ToString(), e.Source.Title(), e.TotalDebit, e.TotalCredit, e.CreatedBy, e.PostedBy, e.ReversalOfId);
}

/// <summary>کدینگ پیش‌فرض حساب‌ها، سال مالی جاری و صندوق/بانک اولیه.</summary>
public sealed class FinanceSetupService(IAppDbContext db, LedgerService ledger)
{
    private sealed record Def(string Code, string Name, AccountType Type, string? Parent, string? Key = null, bool Party = false);

    private static readonly Def[] Chart =
    [
        new("1", "دارایی‌ها", AccountType.Asset, null),
        new("11", "دارایی‌های جاری", AccountType.Asset, "1"),
        new("1101", "صندوق", AccountType.Asset, "11", AccountKeys.Cash),
        new("1102", "بانک‌ها", AccountType.Asset, "11", AccountKeys.Bank),
        new("1103", "اسناد دریافتنی (چک‌های دریافتی)", AccountType.Asset, "11", AccountKeys.ChequesReceivable),
        new("1104", "حساب‌های دریافتنی تجاری", AccountType.Asset, "11", AccountKeys.Receivables, true),
        new("1105", "مالیات بر ارزش افزوده خرید", AccountType.Asset, "11", AccountKeys.VatIn),
        new("1106", "موجودی مواد اولیه و قطعات", AccountType.Asset, "11", AccountKeys.InventoryMaterials),
        new("1107", "موجودی کالای ساخته‌شده", AccountType.Asset, "11", AccountKeys.InventoryProducts),
        new("1108", "کالای در جریان ساخت", AccountType.Asset, "11", AccountKeys.Wip),
        new("1109", "پیش‌پرداخت‌ها", AccountType.Asset, "11"),
        new("12", "دارایی‌های غیرجاری", AccountType.Asset, "1"),
        new("1201", "ماشین‌آلات و تجهیزات", AccountType.Asset, "12"),
        new("1202", "ساختمان و تأسیسات", AccountType.Asset, "12"),
        new("1203", "استهلاک انباشته", AccountType.Asset, "12"),
        new("2", "بدهی‌ها", AccountType.Liability, null),
        new("21", "بدهی‌های جاری", AccountType.Liability, "2"),
        new("2101", "حساب‌های پرداختنی تجاری", AccountType.Liability, "21", AccountKeys.Payables, true),
        new("2102", "اسناد پرداختنی (چک‌های صادره)", AccountType.Liability, "21", AccountKeys.ChequesPayable),
        new("2103", "مالیات بر ارزش افزوده فروش", AccountType.Liability, "21", AccountKeys.VatOut),
        new("2104", "کالای دریافتی فاکتورنشده", AccountType.Liability, "21", AccountKeys.Grni),
        new("2105", "حقوق و دستمزد پرداختنی", AccountType.Liability, "21"),
        new("2106", "پیش‌دریافت‌ها", AccountType.Liability, "21"),
        new("3", "حقوق صاحبان سهام", AccountType.Equity, null),
        new("31", "سرمایه و اندوخته‌ها", AccountType.Equity, "3"),
        new("3101", "سرمایه", AccountType.Equity, "31", AccountKeys.Capital),
        new("3102", "سود (زیان) انباشته", AccountType.Equity, "31", AccountKeys.RetainedEarnings),
        new("4", "درآمدها", AccountType.Revenue, null),
        new("41", "درآمد عملیاتی", AccountType.Revenue, "4"),
        new("4101", "فروش کالا", AccountType.Revenue, "41", AccountKeys.Sales),
        new("4102", "برگشت از فروش و تخفیفات", AccountType.Revenue, "41", AccountKeys.SalesReturns),
        new("42", "درآمدهای غیرعملیاتی", AccountType.Revenue, "4"),
        new("4201", "سایر درآمدها", AccountType.Revenue, "42"),
        new("5", "بهای تمام‌شده و هزینه‌ها", AccountType.Expense, null),
        new("51", "بهای تمام‌شده", AccountType.Expense, "5"),
        new("5101", "بهای تمام‌شده کالای فروش‌رفته", AccountType.Expense, "51", AccountKeys.Cogs),
        new("5102", "دستمزد و سربار جذب‌شده تولید", AccountType.Expense, "51", AccountKeys.AppliedConversion),
        new("5103", "هزینه ضایعات", AccountType.Expense, "51", AccountKeys.Scrap),
        new("5104", "مغایرت موجودی انبار", AccountType.Expense, "51", AccountKeys.InventoryAdjustment),
        new("52", "هزینه‌های عملیاتی", AccountType.Expense, "5"),
        new("5201", "حقوق و دستمزد", AccountType.Expense, "52"),
        new("5202", "هزینه تعمیر و نگهداری", AccountType.Expense, "52", AccountKeys.Maintenance),
        new("5203", "هزینه انرژی", AccountType.Expense, "52"),
        new("5204", "هزینه‌های عمومی و اداری", AccountType.Expense, "52", AccountKeys.GeneralExpense),
        new("5205", "هزینه استهلاک", AccountType.Expense, "52"),
        new("53", "هزینه‌های مالی", AccountType.Expense, "5"),
        new("5301", "کارمزد و هزینه‌های بانکی", AccountType.Expense, "53")
    ];

    /// <summary>ایجاد کدینگ و تنظیمات اولیه (فقط اگر حسابی تعریف نشده باشد) — ایمن برای اجرای مکرر.</summary>
    public async Task EnsureAsync(CancellationToken ct = default)
    {
        if (!await db.Accounts.AnyAsync(ct))
        {
            var byCode = new Dictionary<string, Account>();
            foreach (var d in Chart)
            {
                var a = new Account
                {
                    Code = d.Code, Name = d.Name, Type = d.Type, Level = d.Code.Length switch { 1 => 1, 2 => 2, _ => 3 },
                    IsPostable = d.Code.Length > 2, SystemKey = d.Key, RequiresParty = d.Party,
                    ParentId = d.Parent is null ? null : byCode[d.Parent].Id
                };
                byCode[d.Code] = a;
                db.Accounts.Add(a);
            }
            db.TreasuryAccounts.Add(new TreasuryAccount { Code = "CASH-01", Name = "صندوق مرکزی", Kind = TreasuryKind.Cash, AccountId = byCode["1101"].Id });
            db.TreasuryAccounts.Add(new TreasuryAccount
            {
                Code = "BANK-01", Name = "بانک ملت - حساب جاری", Kind = TreasuryKind.Bank, AccountId = byCode["1102"].Id, BankName = "بانک ملت"
            });
            if (!await db.AppSettings.AnyAsync(s => s.Key == FinanceSettings.VatRateKey, ct))
                db.AppSettings.Add(new AppSetting { Key = FinanceSettings.VatRateKey, Value = "10", Group = "Finance" });
            await db.SaveChangesAsync(ct);
        }
        await ledger.FiscalYearForAsync(DateTime.UtcNow, ct);
        await db.SaveChangesAsync(ct);
    }
}

public static class FinanceSettings
{
    public const string VatRateKey = "Finance.VatRate";

    public static async Task<decimal> VatRateAsync(IAppDbContext db, CancellationToken ct)
    {
        var v = await db.AppSettings.Where(s => s.Key == VatRateKey).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var r) ? r : 10m;
    }
}
