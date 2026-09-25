using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.Finance;
using NovinERP.Domain.Production;

namespace NovinERP.Application.Finance;

/// <summary>
/// صدور سند حسابداری تراکنش‌های انبار (یک سند خلاصه برای هر روز):
/// رسید خرید، مصرف و رسید تولید (با جذب دستمزد و سربار)، ضایعات، مغایرت انبارگردانی و مصرف تعمیرات.
/// تراکنش‌هایی که همراه فاکتور ثبت شده‌اند قبلاً در سند فاکتور آمده‌اند و تکرار نمی‌شوند.
/// </summary>
public sealed class InventoryPostingService(IAppDbContext db, LedgerService ledger)
{
    /// <summary>برای تراکنش‌های بدون اثر مالی (مبلغ صفر) تا دوباره بررسی نشوند.</summary>
    public static readonly Guid NoImpact = Guid.Empty;

    public Task<int> UnpostedCountAsync(CancellationToken ct = default) =>
        db.InventoryTransactions.CountAsync(t => t.JournalEntryId == null && t.Type != InventoryTransactionType.Transfer, ct);

    /// <summary>ثبت تراکنش‌های روزهای قبل از <paramref name="beforeUtc"/> (پیش‌فرض: ابتدای امروز).</summary>
    public async Task<InventoryPostingResultDto> PostAsync(DateTime? beforeUtc = null, CancellationToken ct = default)
    {
        var before = beforeUtc ?? PersianDate.ToUtc(PersianDate.ToLocal(DateTime.UtcNow).Date);
        var pending = await db.InventoryTransactions.Include(t => t.Item)
            .Where(t => t.JournalEntryId == null && t.Type != InventoryTransactionType.Transfer && t.TransactionDate < before)
            .OrderBy(t => t.TransactionDate).ToListAsync(ct);
        if (pending.Count == 0) return new InventoryPostingResultDto(0, 0, 0);

        // نسبت هزینه‌های تبدیل (دستمزد، ماشین، سربار) در بهای رسید تولید هر دستور کار
        var woIds = pending.Where(t => t.Type == InventoryTransactionType.ProductionReceipt && t.ReferenceId.HasValue)
            .Select(t => t.ReferenceId!.Value).Distinct().ToList();
        var conversion = (await db.WorkOrders.AsNoTracking().Where(w => woIds.Contains(w.Id))
                .Select(w => new { w.Id, w.MaterialCost, Conv = w.LaborCost + w.MachineCost + w.OverheadCost }).ToListAsync(ct))
            .ToDictionary(w => w.Id, w => w.MaterialCost + w.Conv > 0 ? Math.Clamp(w.Conv / (w.MaterialCost + w.Conv), 0, 1) : 0m);

        var vouchers = 0;
        var count = 0;
        decimal amount = 0;
        foreach (var day in pending.GroupBy(t => PersianDate.ToLocal(t.TransactionDate).Date))
        {
            var fy = await ledger.FiscalYearForAsync(PersianDate.ToUtc(day.Key), ct);
            if (fy.IsClosed) continue; // سال بسته: اصلاح فقط با سند دستی

            var debit = new Dictionary<string, decimal>();
            var credit = new Dictionary<string, decimal>();
            void Add(Dictionary<string, decimal> d, string key, decimal v) { if (v != 0) d[key] = d.GetValueOrDefault(key) + v; }

            foreach (var t in day)
            {
                var value = LedgerService.Money(Math.Abs(t.Quantity * t.UnitCost));
                if (value == 0) continue;
                var inv = InvoiceService.InventoryAccountKey(t.Item?.Type ?? ItemType.RawMaterial);
                var inbound = t.Quantity > 0;
                switch (t.Type)
                {
                    case InventoryTransactionType.PurchaseReceipt when t.ReferenceType == "Opening":
                        Add(debit, inv, value); Add(credit, AccountKeys.Capital, value); break; // موجودی اول دوره
                    case InventoryTransactionType.PurchaseReceipt: Add(debit, inv, value); Add(credit, AccountKeys.Grni, value); break;
                    case InventoryTransactionType.PurchaseReturn: Add(debit, AccountKeys.Grni, value); Add(credit, inv, value); break;
                    case InventoryTransactionType.SalesIssue: Add(debit, AccountKeys.Cogs, value); Add(credit, inv, value); break;
                    case InventoryTransactionType.SalesReturn: Add(debit, inv, value); Add(credit, AccountKeys.Cogs, value); break;
                    case InventoryTransactionType.ProductionIssue: Add(debit, AccountKeys.Wip, value); Add(credit, inv, value); break;
                    case InventoryTransactionType.ProductionReturn: Add(debit, inv, value); Add(credit, AccountKeys.Wip, value); break;
                    case InventoryTransactionType.ProductionReceipt:
                        Add(debit, inv, value);
                        Add(credit, AccountKeys.Wip, value);
                        var conv = LedgerService.Money(value * (t.ReferenceId is { } w ? conversion.GetValueOrDefault(w) : 0));
                        Add(debit, AccountKeys.Wip, conv);
                        Add(credit, AccountKeys.AppliedConversion, conv);
                        break;
                    case InventoryTransactionType.Scrap: Add(debit, AccountKeys.Scrap, value); Add(credit, inv, value); break;
                    case InventoryTransactionType.MaintenanceIssue: Add(debit, AccountKeys.Maintenance, value); Add(credit, inv, value); break;
                    default: // تعدیل مثبت/منفی و انبارگردانی
                        if (inbound) { Add(debit, inv, value); Add(credit, AccountKeys.InventoryAdjustment, value); }
                        else { Add(debit, AccountKeys.InventoryAdjustment, value); Add(credit, inv, value); }
                        break;
                }
            }

            // مبالغ یک حساب در دو طرف سند خالص می‌شوند
            var keys = debit.Keys.Union(credit.Keys).ToList();
            var lines = new List<LineSpec>();
            foreach (var k in keys)
            {
                var net = debit.GetValueOrDefault(k) - credit.GetValueOrDefault(k);
                if (net == 0) continue;
                var account = await ledger.AccountAsync(k, ct);
                lines.Add(new LineSpec(account.Id, net > 0 ? net : 0, net < 0 ? -net : 0, "خلاصه تراکنش‌های انبار"));
            }

            Guid entryId = NoImpact;
            if (lines.Count >= 2)
            {
                // تاریخ سند: زمان آخرین تراکنش همان روز (نه پایان روز، تا سند امروز در آینده قرار نگیرد)
                var entry = await ledger.CreateAsync(day.Max(t => t.TransactionDate),
                    $"سند خودکار انبار {day.Key.ToShamsi(false)} ({day.Count()} تراکنش)", JournalSource.Inventory, null, lines, true, ct);
                entryId = entry.Id;
                vouchers++;
                amount += entry.TotalDebit;
            }
            foreach (var t in day) t.JournalEntryId = entryId;
            count += day.Count();
            await db.SaveChangesAsync(ct);
        }
        return new InventoryPostingResultDto(vouchers, count, amount);
    }
}
