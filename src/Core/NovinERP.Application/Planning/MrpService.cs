using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Application.Production;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.Engineering;
using NovinERP.Domain.MasterData;
using NovinERP.Domain.Planning;
using NovinERP.Domain.Purchasing;

namespace NovinERP.Application.Planning;

/// <summary>
/// موتور برنامه‌ریزی احتیاجات مواد (MRP II):
/// محاسبه سطح پایین‌ترین کد (LLC)، نیاز ناخالص از سفارش‌ها و پیش‌بینی، کسر موجودی و
/// دریافت‌های برنامه‌ریزی‌شده، تعیین اندازه انباشته، انفجار BOM و Pegging.
/// </summary>
public sealed class MrpService(IAppDbContext db, NumberingService numbering, WorkOrderService workOrders, ICurrentUser user)
{
    private sealed record Requirement(DateTime Date, decimal Qty, string Peg);
    private sealed record Receipt(DateTime Date, decimal Qty);

    public async Task<MrpRunResultDto> RunAsync(MrpRunRequest request, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var today = DateTime.UtcNow.Date;
        var horizon = today.AddDays(request.HorizonDays);

        var items = await db.Items.AsNoTracking().Where(i => i.IsActive).ToDictionaryAsync(i => i.Id, ct);
        var boms = await db.Boms.AsNoTracking().Include(b => b.Lines).Where(b => b.IsDefault).ToListAsync(ct);
        var bomByItem = boms.GroupBy(b => b.ItemId).ToDictionary(g => g.Key, g => g.OrderByDescending(b => b.CreatedAt).First());
        var routings = await db.Routings.AsNoTracking().Include(r => r.Operations).Where(r => r.IsDefault).ToListAsync(ct);
        var routingByItem = routings.GroupBy(r => r.ItemId).ToDictionary(g => g.Key, g => g.First());

        var llc = ComputeLowLevelCodes(items.Keys, bomByItem);

        // موجودی در دسترس (بدون انبار ضایعات و قرنطینه)
        var excludedWh = await db.Warehouses.Where(w => w.IsScrapWarehouse || w.IsQuarantine).Select(w => w.Id).ToListAsync(ct);
        var onHand = await db.StockBalances.Where(b => !excludedWh.Contains(b.WarehouseId))
            .GroupBy(b => b.ItemId).Select(g => new { g.Key, Qty = g.Sum(x => x.Quantity - x.Reserved) })
            .ToDictionaryAsync(x => x.Key, x => x.Qty, ct);

        var gross = items.Keys.ToDictionary(k => k, _ => new List<Requirement>());
        var receipts = items.Keys.ToDictionary(k => k, _ => new List<Receipt>());

        // 1) تقاضای مستقل: سفارش‌های فروش باز
        var soLines = await db.SalesOrderLines.AsNoTracking().Include(l => l.SalesOrder)
            .Where(l => l.SalesOrder!.Status != OrderStatus.Cancelled && l.SalesOrder.Status != OrderStatus.Closed && l.SalesOrder.Status != OrderStatus.Delivered
                        && l.SalesOrder.Status != OrderStatus.Draft && l.Quantity > l.DeliveredQty)
            .ToListAsync(ct);
        foreach (var l in soLines.Where(l => gross.ContainsKey(l.ItemId)))
        {
            var due = l.DueDate ?? l.SalesOrder!.DueDate;
            if (due > horizon) continue;
            gross[l.ItemId].Add(new Requirement(due < today ? today : due, l.Quantity - l.DeliveredQty, $"سفارش فروش {l.SalesOrder!.Number}"));
        }

        // 2) پیش‌بینی (مصرف پیش‌بینی توسط سفارش‌ها در همان ماه)
        if (request.IncludeForecast)
        {
            var forecasts = await db.DemandForecasts.AsNoTracking().Where(f => f.PeriodStart >= today.AddDays(-31) && f.PeriodStart <= horizon).ToListAsync(ct);
            foreach (var f in forecasts.Where(f => gross.ContainsKey(f.ItemId)))
            {
                var monthEnd = f.PeriodStart.AddMonths(1);
                var soInPeriod = gross[f.ItemId].Where(r => r.Date >= f.PeriodStart && r.Date < monthEnd).Sum(r => r.Qty);
                var net = f.Quantity - soInPeriod;
                if (net > 0) gross[f.ItemId].Add(new Requirement(f.PeriodStart < today ? today : f.PeriodStart, net, "پیش‌بینی فروش"));
            }
        }

        // 3) دریافت‌های برنامه‌ریزی‌شده: سفارش خرید و دستور کار باز
        var poLines = await db.PurchaseOrderLines.AsNoTracking().Include(l => l.PurchaseOrder)
            .Where(l => l.PurchaseOrder!.Status != OrderStatus.Cancelled && l.PurchaseOrder.Status != OrderStatus.Closed && l.Quantity > l.ReceivedQty)
            .ToListAsync(ct);
        foreach (var l in poLines.Where(l => receipts.ContainsKey(l.ItemId)))
            receipts[l.ItemId].Add(new Receipt(l.DueDate ?? l.PurchaseOrder!.ExpectedDate, l.Quantity - l.ReceivedQty));

        var openWos = await db.WorkOrders.AsNoTracking().Include(w => w.Materials)
            .Where(w => w.Status == WorkOrderStatus.Planned || w.Status == WorkOrderStatus.Released || w.Status == WorkOrderStatus.InProgress || w.Status == WorkOrderStatus.OnHold || w.Status == WorkOrderStatus.Draft)
            .ToListAsync(ct);
        foreach (var w in openWos)
        {
            if (receipts.ContainsKey(w.ItemId)) receipts[w.ItemId].Add(new Receipt(w.PlannedEnd, Math.Max(0, w.PlannedQty - w.GoodQty)));
            foreach (var m in w.Materials.Where(m => m.RequiredQty > m.IssuedQty && gross.ContainsKey(m.ItemId)))
                gross[m.ItemId].Add(new Requirement(w.PlannedStart < today ? today : w.PlannedStart, m.RequiredQty - m.IssuedQty, $"دستور کار {w.Number}"));
        }

        // درخواست‌های خرید باز نیز دریافت محسوب می‌شوند
        var openPrs = await db.PurchaseRequests.AsNoTracking().Where(p => p.Status == CaseStatus.Open || p.Status == CaseStatus.InProgress).ToListAsync(ct);
        foreach (var p in openPrs.Where(p => receipts.ContainsKey(p.ItemId)))
            receipts[p.ItemId].Add(new Receipt(p.NeedDate, p.Quantity));

        // 4) پردازش سطح به سطح
        var run = new MrpRun { HorizonDays = request.HorizonDays, IncludeForecast = request.IncludeForecast, RespectSafetyStock = request.RespectSafetyStock, CreatedBy = user.UserName };
        var suggestions = new List<MrpSuggestion>();
        foreach (var itemId in llc.OrderBy(kv => kv.Value).Select(kv => kv.Key))
        {
            var item = items[itemId];
            var reqs = gross[itemId].OrderBy(r => r.Date).ToList();
            var safety = request.RespectSafetyStock ? item.SafetyStock : 0;
            if (reqs.Count == 0 && onHand.GetValueOrDefault(itemId) >= safety) continue;

            var poh = onHand.GetValueOrDefault(itemId) - safety;
            var rec = receipts[itemId].OrderBy(r => r.Date).ToList();
            var recIndex = 0;

            // اگر حتی بدون تقاضا زیر موجودی اطمینان هستیم، یک نیاز امروز اضافه شود
            if (reqs.Count == 0 && poh < 0) reqs.Add(new Requirement(today, 0, "تأمین موجودی اطمینان"));

            foreach (var r in reqs)
            {
                while (recIndex < rec.Count && rec[recIndex].Date <= r.Date) poh += rec[recIndex++].Qty;
                poh -= r.Qty;
                if (poh >= 0) continue;

                var shortage = -poh;
                var qty = LotSize(item, shortage);
                var leadDays = LeadTimeDays(item, routingByItem.GetValueOrDefault(itemId), qty);
                var release = r.Date.AddDays(-leadDays);
                var isMake = item.Procurement == ProcurementType.Make || (bomByItem.ContainsKey(itemId) && item.Procurement != ProcurementType.Buy);

                suggestions.Add(new MrpSuggestion
                {
                    MrpRunId = run.Id,
                    ItemId = itemId,
                    Type = isMake ? MrpSuggestionType.Produce : MrpSuggestionType.Purchase,
                    BomLevel = llc[itemId],
                    Quantity = qty,
                    NeedDate = r.Date,
                    ReleaseDate = release,
                    GrossRequirement = r.Qty,
                    ProjectedOnHand = poh + qty,
                    Pegging = r.Peg
                });
                poh += qty;

                // انفجار BOM برای سفارش برنامه‌ریزی‌شده
                if (isMake && bomByItem.TryGetValue(itemId, out var bom))
                {
                    var factor = qty / (bom.BaseQuantity == 0 ? 1 : bom.BaseQuantity);
                    foreach (var line in bom.Lines.Where(l => gross.ContainsKey(l.ComponentId)))
                        gross[line.ComponentId].Add(new Requirement(release < today ? today : release, line.GrossQuantity * factor, $"تولید {item.Code} ({qty:0.##})"));
                }
            }
        }

        // پیشنهاد تسریع برای دریافت‌هایی که دیرتر از نیاز هستند
        foreach (var s in suggestions.Where(s => s.ReleaseDate < today)) s.Pegging = "⚠ تأخیر: " + s.Pegging;

        run.Suggestions = suggestions;
        run.SuggestionCount = suggestions.Count;
        run.DurationMs = sw.ElapsedMilliseconds;

        // حذف پیشنهادهای اجرانشده اجراهای قبلی
        var oldRuns = await db.MrpRuns.Where(r => r.RunAt < run.RunAt).OrderByDescending(r => r.RunAt).Skip(9).ToListAsync(ct);
        foreach (var old in oldRuns)
        {
            var olds = await db.MrpSuggestions.Where(s => s.MrpRunId == old.Id).ToListAsync(ct);
            db.MrpSuggestions.RemoveRange(olds);
            db.MrpRuns.Remove(old);
        }

        db.MrpRuns.Add(run);
        await db.SaveChangesAsync(ct);
        sw.Stop();

        foreach (var s in suggestions) s.Item = items[s.ItemId];
        return new MrpRunResultDto(run.Id, run.RunAt, sw.ElapsedMilliseconds, llc.Count,
            suggestions.OrderBy(s => s.BomLevel).ThenBy(s => s.ReleaseDate).Select(ToDto).ToList());
    }

    public static MrpSuggestionDto ToDto(MrpSuggestion s) => new(s.Id, s.Type.ToString(), s.Type.Title(), s.ItemId,
        s.Item?.Code ?? "", s.Item?.Name ?? "", s.BomLevel, s.Quantity, s.NeedDate, s.ReleaseDate, s.GrossRequirement,
        s.ProjectedOnHand, s.Pegging, s.IsFirmed, s.IsLate);

    public async Task<MrpRunResultDto?> GetLatestAsync(CancellationToken ct = default)
    {
        var run = await db.MrpRuns.AsNoTracking().OrderByDescending(r => r.RunAt).FirstOrDefaultAsync(ct);
        if (run is null) return null;
        var list = await db.MrpSuggestions.AsNoTracking().Include(s => s.Item).Where(s => s.MrpRunId == run.Id)
            .OrderBy(s => s.BomLevel).ThenBy(s => s.ReleaseDate).ToListAsync(ct);
        return new MrpRunResultDto(run.Id, run.RunAt, run.DurationMs, 0, list.Select(ToDto).ToList());
    }

    /// <summary>تبدیل پیشنهاد به سند واقعی (دستور کار یا درخواست خرید).</summary>
    public async Task<OperationResult> FirmAsync(Guid suggestionId, CancellationToken ct = default)
    {
        var s = await db.MrpSuggestions.Include(x => x.Item).FirstOrDefaultAsync(x => x.Id == suggestionId, ct)
                ?? throw new NotFoundException("پیشنهاد MRP", suggestionId);
        if (s.IsFirmed) return OperationResult.Fail("این پیشنهاد قبلاً اجرا شده است.");

        if (s.Type == MrpSuggestionType.Produce)
        {
            var wo = await workOrders.CreateAsync(new CreateWorkOrderRequest(s.ItemId, s.Quantity,
                s.ReleaseDate < DateTime.UtcNow ? DateTime.UtcNow : s.ReleaseDate, s.NeedDate, s.IsLate ? "High" : "Normal", null,
                Notes: $"ایجادشده از MRP — {s.Pegging}"), ct);
            s.IsFirmed = true;
            s.CreatedDocumentId = wo.Id;
            await db.SaveChangesAsync(ct);
            return OperationResult.Ok($"دستور کار {wo.Number} ایجاد شد.", wo.Id);
        }

        var pr = new PurchaseRequest
        {
            Number = await numbering.NextAsync("PurchaseRequest", ct),
            ItemId = s.ItemId,
            Quantity = s.Quantity,
            NeedDate = s.NeedDate,
            RequestedBy = user.UserName,
            Source = "MRP",
            Notes = s.Pegging,
            CreatedBy = user.UserName
        };
        db.PurchaseRequests.Add(pr);
        s.IsFirmed = true;
        s.CreatedDocumentId = pr.Id;
        await db.SaveChangesAsync(ct);
        return OperationResult.Ok($"درخواست خرید {pr.Number} ایجاد شد.", pr.Id);
    }

    public async Task<int> FirmAllAsync(Guid runId, CancellationToken ct = default)
    {
        var ids = await db.MrpSuggestions.Where(s => s.MrpRunId == runId && !s.IsFirmed).OrderByDescending(s => s.BomLevel).Select(s => s.Id).ToListAsync(ct);
        foreach (var id in ids) await FirmAsync(id, ct);
        return ids.Count;
    }

    public static decimal LotSize(Item item, decimal shortage)
    {
        var qty = Math.Max(shortage, item.MinOrderQty);
        if (item.OrderMultiple > 0) qty = Math.Ceiling(qty / item.OrderMultiple) * item.OrderMultiple;
        return Math.Ceiling(qty * 1000) / 1000;
    }

    private static int LeadTimeDays(Item item, Routing? routing, decimal qty)
    {
        if (item.LeadTimeDays > 0) return item.LeadTimeDays;
        if (routing is null) return 1;
        var minutes = routing.Operations.Sum(o => o.TotalMinutes(qty));
        return Math.Max(1, (int)Math.Ceiling((double)minutes / (16 * 60)));
    }

    /// <summary>محاسبه پایین‌ترین سطح هر کالا در کل ساختارهای BOM.</summary>
    public static Dictionary<Guid, int> ComputeLowLevelCodes(IEnumerable<Guid> itemIds, IReadOnlyDictionary<Guid, Bom> bomByItem)
    {
        var llc = itemIds.ToDictionary(i => i, _ => 0);
        bool changed;
        var guard = 0;
        do
        {
            changed = false;
            foreach (var (parent, bom) in bomByItem)
            {
                if (!llc.TryGetValue(parent, out var parentLevel)) continue;
                foreach (var line in bom.Lines)
                {
                    if (!llc.TryGetValue(line.ComponentId, out var childLevel)) continue;
                    if (childLevel <= parentLevel)
                    {
                        llc[line.ComponentId] = parentLevel + 1;
                        changed = true;
                    }
                }
            }
            if (++guard > 50) throw new BusinessException("ساختار BOM حلقوی است (یک کالا جزء خودش شده است).");
        } while (changed);
        return llc;
    }
}
