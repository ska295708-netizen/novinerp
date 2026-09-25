using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.Finance;

namespace NovinERP.Application.Finance;

/// <summary>داشبورد مالی، فهرست اسناد، مانده صندوق/بانک و سال‌های مالی.</summary>
public sealed class FinanceQueryService(IAppDbContext db, LedgerService ledger, InventoryPostingService inventoryPosting)
{
    public async Task<FinanceSummaryDto> SummaryAsync(CancellationToken ct = default)
    {
        var accounts = await db.Accounts.AsNoTracking().ToListAsync(ct);
        var byKey = accounts.Where(a => a.SystemKey != null).GroupBy(a => a.SystemKey!).ToDictionary(g => g.Key, g => g.First().Id);
        var all = await ledger.BalancesAsync(null, null, ct);
        decimal Bal(string key) => byKey.TryGetValue(key, out var id) ? all.GetValueOrDefault(id) : 0;

        var treasuries = await TreasuryBalancesAsync(all, ct);
        var localNow = PersianDate.ToLocal(DateTime.UtcNow);
        var pc = new PersianCalendar();
        var monthStart = PersianDate.ToUtc(pc.ToDateTime(pc.GetYear(localNow), pc.GetMonth(localNow), 1, 0, 0, 0, 0));
        var fy = await ledger.FiscalYearForAsync(DateTime.UtcNow, ct);

        var costGroup = accounts.Where(a => a.Code.StartsWith("51", StringComparison.Ordinal) && a.IsPostable).Select(a => a.Id).ToHashSet();
        var revenue = accounts.Where(a => a.Type == AccountType.Revenue).Select(a => a.Id).ToHashSet();
        var sales = new[] { AccountKeys.Sales, AccountKeys.SalesReturns }.Where(byKey.ContainsKey).Select(k => byKey[k]).ToHashSet();
        var pl = accounts.Where(a => a.Type is AccountType.Revenue or AccountType.Expense).Select(a => a.Id).ToHashSet();

        var month = await ledger.BalancesAsync(monthStart, null, ct);
        var netSalesMonth = -month.Where(b => sales.Contains(b.Key)).Sum(b => b.Value);
        var costMonth = month.Where(b => costGroup.Contains(b.Key)).Sum(b => b.Value);
        var year = await ledger.BalancesAsync(fy.StartDate, fy.EndDate, ct);
        var profitYear = -year.Where(b => pl.Contains(b.Key)).Sum(b => b.Value);

        // روند فروش خالص ۱۲ ماه اخیر
        var trendFrom = PersianDate.ToUtc(pc.AddMonths(pc.ToDateTime(pc.GetYear(localNow), pc.GetMonth(localNow), 1, 0, 0, 0, 0), -11));
        var salesLines = await ledger.PostedLines(trendFrom, null).Where(l => sales.Contains(l.AccountId))
            .Select(l => new { l.JournalEntry!.DocumentDate, l.Debit, l.Credit }).ToListAsync(ct);
        var trend = new List<TrendPointDto>();
        for (var i = 11; i >= 0; i--)
        {
            var mLocal = pc.AddMonths(pc.ToDateTime(pc.GetYear(localNow), pc.GetMonth(localNow), 1, 0, 0, 0, 0), -i);
            var from = PersianDate.ToUtc(mLocal);
            var to = PersianDate.ToUtc(pc.AddMonths(mLocal, 1));
            var v = salesLines.Where(l => l.DocumentDate >= from && l.DocumentDate < to).Sum(l => l.Credit - l.Debit);
            trend.Add(new TrendPointDto(from, PersianDate.MonthNames[pc.GetMonth(mLocal) - 1], (double)v));
        }

        var overdue = await db.Invoices.AsNoTracking()
            .Where(i => i.Type == InvoiceType.Sales && (i.Status == InvoiceStatus.Posted || i.Status == InvoiceStatus.PartiallyPaid) && i.DueDate < DateTime.UtcNow)
            .Select(i => new { i.Total, i.PaidAmount }).ToListAsync(ct);

        return new FinanceSummaryDto(
            treasuries.Where(t => t.Kind == nameof(TreasuryKind.Cash)).Sum(t => t.Balance),
            treasuries.Where(t => t.Kind == nameof(TreasuryKind.Bank)).Sum(t => t.Balance),
            Bal(AccountKeys.Receivables), -Bal(AccountKeys.Payables), Bal(AccountKeys.ChequesReceivable), -Bal(AccountKeys.ChequesPayable),
            netSalesMonth, netSalesMonth - costMonth, profitYear, overdue.Sum(i => i.Total - i.PaidAmount),
            await inventoryPosting.UnpostedCountAsync(ct), await db.JournalEntries.CountAsync(j => j.Status == JournalStatus.Draft, ct),
            trend, treasuries);
    }

    public async Task<List<TreasuryBalanceDto>> TreasuryBalancesAsync(Dictionary<Guid, decimal>? balances = null, CancellationToken ct = default)
    {
        balances ??= await ledger.BalancesAsync(null, null, ct);
        var list = await db.TreasuryAccounts.AsNoTracking().Where(t => t.IsActive).OrderBy(t => t.Code).ToListAsync(ct);
        // اگر چند صندوق/بانک به یک حساب معین متصل باشند، مانده فقط یک بار (برای اولی) نمایش داده می‌شود
        var seen = new HashSet<Guid>();
        return list.Select(t => new TreasuryBalanceDto(t.Id, t.Code, t.Name, t.Kind.ToString(), t.Kind.Title(),
            seen.Add(t.AccountId) ? balances.GetValueOrDefault(t.AccountId) : 0)).ToList();
    }

    public async Task<List<JournalDto>> JournalsAsync(DateTime? from, DateTime? to, string? status, string? source, string? search, CancellationToken ct = default)
    {
        var q = db.JournalEntries.AsNoTracking().AsQueryable();
        if (from.HasValue) q = q.Where(j => j.DocumentDate >= from);
        if (to.HasValue) q = q.Where(j => j.DocumentDate < to);
        if (Enum.TryParse<JournalStatus>(status, true, out var st)) q = q.Where(j => j.Status == st);
        if (Enum.TryParse<JournalSource>(source, true, out var src)) q = q.Where(j => j.Source == src);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(j => j.Number.Contains(s) || j.Description.Contains(s));
        }
        return (await q.OrderByDescending(j => j.DocumentDate).ThenByDescending(j => j.Number).Take(500).ToListAsync(ct)).Select(LedgerService.ToDto).ToList();
    }

    public async Task<JournalDetailDto> JournalAsync(Guid id, CancellationToken ct = default)
    {
        var e = await db.JournalEntries.AsNoTracking().Include(j => j.Lines).ThenInclude(l => l.Account)
            .FirstOrDefaultAsync(j => j.Id == id, ct) ?? throw new NotFoundException("سند", id);
        var parties = await PartyNamesAsync(e.Lines.Where(l => l.PartyId.HasValue).Select(l => l.PartyId!.Value).ToList(), ct);
        var centers = await db.CostCenters.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        return new JournalDetailDto(LedgerService.ToDto(e), e.Lines.OrderBy(l => l.LineNo).Select(l => new JournalLineDto(l.LineNo, l.AccountId,
            l.Account?.Code ?? "", l.Account?.Name ?? "", l.Debit, l.Credit, l.Description, l.PartyType.ToString(), l.PartyId,
            l.PartyId is { } p ? parties.GetValueOrDefault(p) : null, l.CostCenterId is { } c ? centers.GetValueOrDefault(c) : null)).ToList());
    }

    public async Task<Dictionary<Guid, string>> PartyNamesAsync(List<Guid> ids, CancellationToken ct)
    {
        var d = await db.Customers.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        foreach (var (k, v) in await db.Suppliers.AsNoTracking().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct)) d[k] = v;
        return d;
    }

    public async Task<List<AccountDto>> AccountsAsync(bool postableOnly, CancellationToken ct = default) =>
        (await db.Accounts.AsNoTracking().Where(a => !postableOnly || (a.IsPostable && a.IsActive)).OrderBy(a => a.Code).ToListAsync(ct))
        .Select(a => new AccountDto(a.Id, a.Code, a.Name, a.Type.ToString(), a.Type.Title(), a.ParentId, a.Level, a.IsPostable, a.SystemKey, a.IsActive))
        .ToList();

    public async Task<List<FiscalYearDto>> FiscalYearsAsync(CancellationToken ct = default) =>
        (await db.FiscalYears.AsNoTracking().OrderByDescending(f => f.StartDate).ToListAsync(ct))
        .Select(f => new FiscalYearDto(f.Id, f.Name, f.StartDate, f.EndDate, f.IsClosed, f.ClosedAt)).ToList();
}
