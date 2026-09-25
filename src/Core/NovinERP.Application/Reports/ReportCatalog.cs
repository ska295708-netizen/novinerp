using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Application.Dashboard;
using NovinERP.Application.Maintenance;
using NovinERP.Application.Planning;
using NovinERP.Application.Production;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.IIoT;

namespace NovinERP.Application.Reports;

public abstract class ReportBase : IReport
{
    protected static readonly ReportParameterDto FromParam = new("from", "از تاریخ", "date", null);
    protected static readonly ReportParameterDto ToParam = new("to", "تا تاریخ", "date", null);
    protected static readonly ReportParameterDto MachineParam = new("machineId", "ماشین", "lookup:machines", null);
    protected static readonly ReportParameterDto ItemParam = new("itemId", "کالا", "lookup:items", null);
    protected static readonly ReportParameterDto WarehouseParam = new("warehouseId", "انبار", "lookup:warehouses", null);

    public abstract ReportDefinitionDto Definition { get; }
    public virtual string Permission => Permissions.Reports.View;
    public abstract Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct);

    protected ReportBuilder New() => new(Definition.Key, Definition.Title);
    protected static string Sh(DateTime? d) => d.ToShamsi();
    protected static string ShDt(DateTime? d) => d.ToShamsiDateTime();
}

// ================================================================ تولید
public sealed class ProductionDailyReport(IAppDbContext db) : ReportBase
{
    public override ReportDefinitionDto Definition => new("production-daily", "تولید روزانه به تفکیک محصول", "تولید",
        "مقدار سالم، ضایعات و درصد ضایعات هر محصول در هر روز", "calendar_view_day", "bar", [FromParam, ToParam, ItemParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var item = p.Guid("itemId");
        var data = await db.ProductionReports.AsNoTracking().Include(r => r.WorkOrder).ThenInclude(w => w!.Item)
            .Where(r => r.EndTime >= p.From && r.EndTime < p.To && (item == null || r.WorkOrder!.ItemId == item))
            .Select(r => new { r.EndTime, Code = r.WorkOrder!.Item!.Code, Name = r.WorkOrder.Item.Name, r.GoodQty, r.ScrapQty }).ToListAsync(ct);
        var rows = data.GroupBy(r => (Day: PersianDate.ToLocal(r.EndTime).Date, r.Code, r.Name))
            .OrderBy(g => g.Key.Day).ThenBy(g => g.Key.Code)
            .Select(g =>
            {
                var good = g.Sum(x => x.GoodQty);
                var scrap = g.Sum(x => x.ScrapQty);
                return new Dictionary<string, object?>
                {
                    ["day"] = g.Key.Day.ToShamsi(false), ["code"] = g.Key.Code, ["name"] = g.Key.Name,
                    ["good"] = good, ["scrap"] = scrap, ["rate"] = good + scrap == 0 ? 0 : Math.Round(scrap * 100 / (good + scrap), 2)
                };
            });
        return New().Col("day", "تاریخ").Col("code", "کد کالا").Col("name", "نام کالا")
            .Col("good", "سالم", "number", "#,0", true).Col("scrap", "ضایعات", "number", "#,0", true).Col("rate", "درصد ضایعات", "percent")
            .Rows(rows, r => r).Chart("bar", "day", "good", "scrap").Build();
    }
}

public sealed class ProductionByMachineReport(IAppDbContext db) : ReportBase
{
    public override ReportDefinitionDto Definition => new("production-by-machine", "تولید به تفکیک ماشین", "تولید",
        null, "precision_manufacturing", "bar", [FromParam, ToParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var machines = await db.Machines.AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.Name, ct);
        var data = await db.ProductionReports.AsNoTracking().Where(r => r.MachineId != null && r.EndTime >= p.From && r.EndTime < p.To)
            .Select(r => new { r.MachineId, r.GoodQty, r.ScrapQty, r.StartTime, r.EndTime }).ToListAsync(ct);
        var rows = data.GroupBy(r => r.MachineId!.Value).Select(g => new Dictionary<string, object?>
        {
            ["machine"] = machines.GetValueOrDefault(g.Key, "?"), ["good"] = g.Sum(x => x.GoodQty), ["scrap"] = g.Sum(x => x.ScrapQty),
            ["hours"] = Math.Round(g.Sum(x => (x.EndTime - x.StartTime).TotalHours), 1),
            ["rate"] = Math.Round((double)g.Sum(x => x.GoodQty) / Math.Max(0.01, g.Sum(x => (x.EndTime - x.StartTime).TotalHours)), 1)
        }).OrderByDescending(r => r["good"]);
        return New().Col("machine", "ماشین").Col("good", "سالم", "number", "#,0", true).Col("scrap", "ضایعات", "number", "#,0", true)
            .Col("hours", "ساعت کارکرد", "number", "#,0.0", true).Col("rate", "نرخ تولید (در ساعت)", "number")
            .Rows(rows, r => r).Chart("bar", "machine", "good", "scrap").Build();
    }
}

public sealed class OeeByMachineReport(IAppDbContext db, OeeService oee) : ReportBase
{
    public override ReportDefinitionDto Definition => new("oee-by-machine", "OEE ماشین‌آلات", "تولید",
        "اثربخشی کلی تجهیزات با تفکیک دسترسی‌پذیری، عملکرد و کیفیت", "speed", "bar", [FromParam, ToParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var machines = await db.Machines.AsNoTracking().Where(m => m.IsActive).ToListAsync(ct);
        var result = await oee.CalculateManyAsync(machines, p.From, p.To, ct);
        var plant = DashboardService.Aggregate("کل", result.Values);
        return New().Col("machine", "ماشین").Col("availability", "دسترسی‌پذیری", "percent").Col("performance", "عملکرد", "percent")
            .Col("quality", "کیفیت", "percent").Col("oee", "OEE", "percent").Col("planned", "زمان برنامه (دقیقه)", "number", "#,0")
            .Col("downtime", "توقف (دقیقه)", "number", "#,0", true).Col("total", "کل تولید", "number", "#,0", true).Col("good", "سالم", "number", "#,0", true)
            .Rows(result.Values.OrderByDescending(o => o.Oee), o => new()
            {
                ["machine"] = o.Name, ["availability"] = o.Availability, ["performance"] = o.Performance, ["quality"] = o.Quality,
                ["oee"] = o.Oee, ["planned"] = o.PlannedMinutes, ["downtime"] = o.DowntimeMinutes, ["total"] = o.TotalCount, ["good"] = o.GoodCount
            })
            .Summary("OEE کل کارخانه", plant.Oee + "%").Summary("دسترسی‌پذیری", plant.Availability + "%")
            .Summary("عملکرد", plant.Performance + "%").Summary("کیفیت", plant.Quality + "%")
            .Chart("bar", "machine", "availability", "performance", "quality", "oee").Build();
    }
}

public sealed class OeeTrendReport(OeeService oee) : ReportBase
{
    public override ReportDefinitionDto Definition => new("oee-trend", "روند OEE روزانه", "تولید", null, "show_chart", "line",
        [new("days", "تعداد روز", "number", "30"), MachineParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var trend = await oee.DailyTrendAsync(p.Guid("machineId"), Math.Clamp(p.Int("days", 30), 1, 180), ct);
        return New().Col("day", "روز").Col("oee", "OEE", "percent").Col("target", "هدف", "percent")
            .Rows(trend, t => new() { ["day"] = t.Label, ["oee"] = t.Value, ["target"] = t.Target })
            .Chart("line", "day", "oee", "target").Build();
    }
}

public sealed class DowntimeParetoReport(IAppDbContext db) : ReportBase
{
    public override ReportDefinitionDto Definition => new("downtime-pareto", "پارتوی توقفات", "تولید",
        "تحلیل ۸۰/۲۰ دلایل توقف ماشین‌آلات", "stacked_bar_chart", "pareto", [FromParam, ToParam, MachineParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var m = p.Guid("machineId");
        var from = p.From; var to = p.To;
        var events = await db.DowntimeEvents.AsNoTracking().Include(d => d.Reason)
            .Where(d => d.StartTime < to && (d.EndTime == null || d.EndTime > from) && (m == null || d.MachineId == m)).ToListAsync(ct);
        var groups = events.GroupBy(e => (e.Reason?.Name ?? "بدون دلیل", e.Reason?.Category.Title() ?? "-"))
            .Select(g => (g.Key.Item1, g.Key.Item2, Count: g.Count(),
                Minutes: g.Sum(e => ((e.EndTime ?? to) > to ? to : e.EndTime ?? to).Subtract(e.StartTime < from ? from : e.StartTime).TotalMinutes)))
            .OrderByDescending(x => x.Minutes).ToList();
        var total = groups.Sum(g => g.Minutes);
        double cum = 0;
        return New().Col("reason", "دلیل").Col("category", "دسته").Col("count", "تعداد", "number", "#,0", true)
            .Col("minutes", "مدت (دقیقه)", "number", "#,0", true).Col("percent", "درصد", "percent").Col("cumulative", "درصد تجمعی", "percent")
            .Rows(groups, g =>
            {
                cum += g.Minutes;
                return new() { ["reason"] = g.Item1, ["category"] = g.Item2, ["count"] = g.Count, ["minutes"] = Math.Round(g.Minutes, 1),
                    ["percent"] = total == 0 ? 0 : Math.Round(g.Minutes * 100 / total, 1), ["cumulative"] = total == 0 ? 0 : Math.Round(cum * 100 / total, 1) };
            }).Chart("pareto", "reason", "minutes", "cumulative").Build();
    }
}

public sealed class DowntimeLogReport(WorkOrderService service) : ReportBase
{
    public override ReportDefinitionDto Definition => new("downtime-log", "ریز توقفات", "تولید", null, "timer_off", null, [FromParam, ToParam, MachineParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var list = await service.GetDowntimesAsync(p.Guid("machineId"), p.From, p.To, ct);
        return New().Col("machine", "ماشین").Col("start", "شروع").Col("end", "پایان").Col("minutes", "مدت (دقیقه)", "number", "#,0.0", true)
            .Col("reason", "دلیل").Col("category", "دسته").Col("source", "منبع").Col("remarks", "توضیحات")
            .Rows(list, d => new() { ["machine"] = d.Machine, ["start"] = ShDt(d.StartTime), ["end"] = ShDt(d.EndTime), ["minutes"] = d.DurationMinutes,
                ["reason"] = d.Reason, ["category"] = d.Category, ["source"] = d.Source, ["remarks"] = d.Remarks }).Build();
    }
}

public sealed class ScrapParetoReport(IAppDbContext db) : ReportBase
{
    public override ReportDefinitionDto Definition => new("scrap-pareto", "پارتوی ضایعات", "کیفیت", null, "delete_sweep", "pareto", [FromParam, ToParam, ItemParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var item = p.Guid("itemId");
        var reasons = await db.ScrapReasons.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        var data = await db.ProductionReports.AsNoTracking().Include(r => r.WorkOrder)
            .Where(r => r.ScrapQty > 0 && r.EndTime >= p.From && r.EndTime < p.To && (item == null || r.WorkOrder!.ItemId == item))
            .Select(r => new { r.ScrapReasonId, r.ScrapQty }).ToListAsync(ct);
        var groups = data.GroupBy(r => r.ScrapReasonId.HasValue ? reasons.GetValueOrDefault(r.ScrapReasonId.Value, "نامشخص") : "نامشخص")
            .Select(g => (Reason: g.Key, Qty: g.Sum(x => x.ScrapQty))).OrderByDescending(x => x.Qty).ToList();
        var total = groups.Sum(g => g.Qty);
        decimal cum = 0;
        return New().Col("reason", "دلیل ضایعات").Col("qty", "مقدار", "number", "#,0", true).Col("cumulative", "درصد تجمعی", "percent")
            .Rows(groups, g => { cum += g.Qty; return new() { ["reason"] = g.Reason, ["qty"] = g.Qty, ["cumulative"] = total == 0 ? 0 : Math.Round(cum * 100 / total, 1) }; })
            .Chart("pareto", "reason", "qty", "cumulative").Build();
    }
}

public sealed class WorkOrderStatusReport(IAppDbContext db) : ReportBase
{
    public override ReportDefinitionDto Definition => new("work-order-status", "وضعیت دستورات کار", "تولید", "پیشرفت، تأخیر و وضعیت همه دستورات کار", "assignment", "pie",
        [FromParam, ToParam, new("status", "وضعیت", "enum:WorkOrderStatus", null)]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var q = db.WorkOrders.AsNoTracking().Include(w => w.Item).Where(w => w.PlannedStart >= p.From.AddDays(-60) && w.PlannedStart < p.To);
        if (Enum.TryParse<WorkOrderStatus>(p["status"], out var st)) q = q.Where(w => w.Status == st);
        var list = await q.OrderByDescending(w => w.PlannedStart).ToListAsync(ct);
        return New().Col("number", "شماره").Col("item", "محصول").Col("status", "وضعیت").Col("planned", "برنامه", "number", "#,0", true)
            .Col("good", "سالم", "number", "#,0", true).Col("scrap", "ضایعات", "number", "#,0", true).Col("progress", "پیشرفت", "percent")
            .Col("start", "شروع برنامه").Col("due", "موعد").Col("late", "تأخیر", "bool")
            .Rows(list, w => new() { ["number"] = w.Number, ["item"] = w.Item?.Name, ["status"] = w.Status.Title(), ["planned"] = w.PlannedQty,
                ["good"] = w.GoodQty, ["scrap"] = w.ScrapQty, ["progress"] = w.ProgressPercent, ["start"] = Sh(w.PlannedStart), ["due"] = Sh(w.DueDate), ["late"] = w.IsLate })
            .Summary("تعداد", list.Count).Summary("تأخیری", list.Count(w => w.IsLate)).Build();
    }
}

public sealed class WorkOrderCostReport(IAppDbContext db) : ReportBase
{
    public override string Permission => Permissions.Inventory.ViewCost;
    public override ReportDefinitionDto Definition => new("work-order-cost", "بهای تمام‌شده و انحراف", "مالی تولید",
        "مقایسه بهای واقعی با استاندارد به تفکیک مواد، دستمزد، ماشین و سربار", "payments", "bar", [FromParam, ToParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var list = await db.WorkOrders.AsNoTracking().Include(w => w.Item)
            .Where(w => w.GoodQty > 0 && w.PlannedStart >= p.From.AddDays(-60) && w.PlannedStart < p.To).ToListAsync(ct);
        return New().Col("number", "دستور کار").Col("item", "محصول").Col("good", "تولید سالم", "number", "#,0", true)
            .Col("material", "مواد", "money", "#,0", true).Col("labor", "دستمزد", "money", "#,0", true).Col("machine", "ماشین", "money", "#,0", true)
            .Col("overhead", "سربار", "money", "#,0", true).Col("total", "جمع", "money", "#,0", true).Col("unit", "بهای واحد", "money", "#,0")
            .Col("std", "استاندارد واحد", "money", "#,0").Col("variance", "انحراف %", "percent")
            .Rows(list, w =>
            {
                var std = w.PlannedQty == 0 ? 0 : w.StandardCost / w.PlannedQty;
                return new() { ["number"] = w.Number, ["item"] = w.Item?.Name, ["good"] = w.GoodQty, ["material"] = w.MaterialCost, ["labor"] = w.LaborCost,
                    ["machine"] = w.MachineCost, ["overhead"] = w.OverheadCost, ["total"] = w.TotalCost, ["unit"] = w.UnitCost, ["std"] = Math.Round(std, 0),
                    ["variance"] = std == 0 ? 0 : Math.Round((w.UnitCost - std) * 100 / std, 1) };
            }).Chart("bar", "number", "material", "labor", "machine", "overhead").Build();
    }
}

public sealed class OperatorProductivityReport(IAppDbContext db) : ReportBase
{
    public override ReportDefinitionDto Definition => new("operator-productivity", "بهره‌وری اپراتورها", "نیروی انسانی", null, "badge", "bar", [FromParam, ToParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var emps = await db.Employees.AsNoTracking().ToDictionaryAsync(e => e.Id, e => e.FirstName + " " + e.LastName, ct);
        var data = await db.ProductionReports.AsNoTracking().Where(r => r.EmployeeId != null && r.EndTime >= p.From && r.EndTime < p.To)
            .Select(r => new { r.EmployeeId, r.GoodQty, r.ScrapQty, r.StartTime, r.EndTime }).ToListAsync(ct);
        var rows = data.GroupBy(r => r.EmployeeId!.Value).Select(g =>
        {
            var hours = g.Sum(x => (x.EndTime - x.StartTime).TotalHours);
            var good = g.Sum(x => x.GoodQty); var scrap = g.Sum(x => x.ScrapQty);
            return new Dictionary<string, object?>
            {
                ["employee"] = emps.GetValueOrDefault(g.Key, "?"), ["reports"] = g.Count(), ["hours"] = Math.Round(hours, 1), ["good"] = good, ["scrap"] = scrap,
                ["perHour"] = Math.Round((double)good / Math.Max(0.01, hours), 1), ["quality"] = good + scrap == 0 ? 0 : Math.Round(good * 100 / (good + scrap), 1)
            };
        }).OrderByDescending(r => r["good"]);
        return New().Col("employee", "اپراتور").Col("reports", "تعداد گزارش", "number").Col("hours", "ساعت", "number", "#,0.0", true)
            .Col("good", "سالم", "number", "#,0", true).Col("scrap", "ضایعات", "number", "#,0", true).Col("perHour", "تولید در ساعت", "number").Col("quality", "کیفیت", "percent")
            .Rows(rows, r => r).Chart("bar", "employee", "good").Build();
    }
}

// ================================================================ انبار
public sealed class InventoryValuationReport(IAppDbContext db) : ReportBase
{
    public override string Permission => Permissions.Inventory.ViewCost;
    public override ReportDefinitionDto Definition => new("inventory-valuation", "ارزش‌گذاری موجودی", "انبار", null, "warehouse", "pie", [WarehouseParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var wh = p.Guid("warehouseId");
        var list = await db.StockBalances.AsNoTracking().Include(b => b.Item).ThenInclude(i => i!.Category).Include(b => b.Warehouse)
            .Where(b => b.Quantity != 0 && (wh == null || b.WarehouseId == wh)).ToListAsync(ct);
        var rows = list.GroupBy(b => (b.Item!.Code, b.Item.Name, Type: b.Item.Type.Title(), Cat: b.Item.Category?.Name))
            .Select(g => new Dictionary<string, object?>
            {
                ["code"] = g.Key.Code, ["name"] = g.Key.Name, ["type"] = g.Key.Type, ["category"] = g.Key.Cat,
                ["qty"] = g.Sum(x => x.Quantity), ["avg"] = g.Sum(x => x.Quantity) == 0 ? 0 : Math.Round(g.Sum(x => x.Quantity * x.AverageCost) / g.Sum(x => x.Quantity), 0),
                ["value"] = Math.Round(g.Sum(x => x.Quantity * x.AverageCost), 0)
            }).OrderByDescending(r => r["value"]);
        return New().Col("code", "کد").Col("name", "نام کالا").Col("type", "نوع").Col("category", "گروه").Col("qty", "موجودی", "number", "#,0.##")
            .Col("avg", "بهای میانگین", "money", "#,0").Col("value", "ارزش", "money", "#,0", true).Rows(rows, r => r).Chart("pie", "type", "value").Build();
    }
}

public sealed class ReorderReport(IAppDbContext db) : ReportBase
{
    public override ReportDefinitionDto Definition => new("reorder", "کالاهای زیر نقطه سفارش", "انبار", "کالاهایی که موجودی آنها کمتر از نقطه سفارش یا موجودی اطمینان است", "production_quantity_limits", null, []);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var items = await db.Items.AsNoTracking().Include(i => i.Uom).Where(i => i.IsActive && (i.ReorderPoint > 0 || i.SafetyStock > 0)).ToListAsync(ct);
        var stock = await db.StockBalances.AsNoTracking().GroupBy(b => b.ItemId).Select(g => new { g.Key, Qty = g.Sum(x => x.Quantity) }).ToDictionaryAsync(x => x.Key, x => x.Qty, ct);
        var rows = items.Select(i => (i, qty: stock.GetValueOrDefault(i.Id))).Where(x => x.qty < Math.Max(x.i.ReorderPoint, x.i.SafetyStock))
            .OrderBy(x => x.qty - x.i.ReorderPoint);
        return New().Col("code", "کد").Col("name", "نام").Col("uom", "واحد").Col("onhand", "موجودی", "number", "#,0.##").Col("reorder", "نقطه سفارش", "number")
            .Col("safety", "موجودی اطمینان", "number").Col("suggest", "پیشنهاد سفارش", "number", "#,0.##").Col("lead", "زمان تأمین (روز)", "number")
            .Rows(rows, x => new() { ["code"] = x.i.Code, ["name"] = x.i.Name, ["uom"] = x.i.Uom?.Name, ["onhand"] = x.qty, ["reorder"] = x.i.ReorderPoint,
                ["safety"] = x.i.SafetyStock, ["suggest"] = MrpService.LotSize(x.i, Math.Max(x.i.ReorderPoint, x.i.SafetyStock) * 2 - x.qty), ["lead"] = x.i.LeadTimeDays }).Build();
    }
}

public sealed class InventoryMovementReport(IAppDbContext db) : ReportBase
{
    public override ReportDefinitionDto Definition => new("inventory-movements", "کاردکس و گردش کالا", "انبار", null, "sync_alt", null, [FromParam, ToParam, ItemParam, WarehouseParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var item = p.Guid("itemId"); var wh = p.Guid("warehouseId");
        var whs = await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Name, ct);
        var list = await db.InventoryTransactions.AsNoTracking().Include(t => t.Item)
            .Where(t => t.TransactionDate >= p.From && t.TransactionDate < p.To && (item == null || t.ItemId == item) && (wh == null || t.WarehouseId == wh))
            .OrderBy(t => t.TransactionDate).Take(20000).ToListAsync(ct);
        decimal running = 0;
        return New().Col("date", "تاریخ").Col("number", "شماره").Col("type", "نوع").Col("item", "کالا").Col("warehouse", "انبار")
            .Col("in", "وارده", "number", "#,0.##", true).Col("out", "صادره", "number", "#,0.##", true).Col("balance", "مانده", "number", "#,0.##")
            .Col("cost", "بها", "money", "#,0").Col("ref", "مرجع")
            .Rows(list, t =>
            {
                running += t.Quantity;
                return new() { ["date"] = ShDt(t.TransactionDate), ["number"] = t.Number, ["type"] = t.Type.Title(), ["item"] = t.Item?.Name,
                    ["warehouse"] = whs.GetValueOrDefault(t.WarehouseId), ["in"] = t.Quantity > 0 ? t.Quantity : 0, ["out"] = t.Quantity < 0 ? -t.Quantity : 0,
                    ["balance"] = item.HasValue ? running : null, ["cost"] = t.UnitCost, ["ref"] = t.ReferenceNumber };
            }).Build();
    }
}

public sealed class LotExpiryReport(IAppDbContext db) : ReportBase
{
    public override ReportDefinitionDto Definition => new("lot-expiry", "بچ‌های در آستانه انقضا", "انبار", null, "event_busy", null, [new("days", "روزهای آینده", "number", "60")]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var limit = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(p.Int("days", 60)));
        var list = await db.StockBalances.AsNoTracking().Include(b => b.Lot).Include(b => b.Item).Include(b => b.Warehouse)
            .Where(b => b.Quantity > 0 && b.Lot != null && b.Lot.ExpiryDate != null && b.Lot.ExpiryDate <= limit).ToListAsync(ct);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        return New().Col("lot", "بچ").Col("item", "کالا").Col("warehouse", "انبار").Col("qty", "مقدار", "number", "#,0.##", true)
            .Col("expiry", "تاریخ انقضا").Col("days", "روز باقیمانده", "number")
            .Rows(list.OrderBy(b => b.Lot!.ExpiryDate), b => new() { ["lot"] = b.Lot!.LotNumber, ["item"] = b.Item?.Name, ["warehouse"] = b.Warehouse?.Name,
                ["qty"] = b.Quantity, ["expiry"] = b.Lot.ExpiryDate.ToShamsi(), ["days"] = b.Lot.ExpiryDate!.Value.DayNumber - today.DayNumber }).Build();
    }
}

// ================================================================ کیفیت
public sealed class QualityPassRateReport(IAppDbContext db) : ReportBase
{
    public override ReportDefinitionDto Definition => new("quality-pass-rate", "نرخ قبولی بازرسی‌ها", "کیفیت", "First Pass Yield به تفکیک کالا و نوع بازرسی", "verified", "bar", [FromParam, ToParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var list = await db.Inspections.AsNoTracking().Include(i => i.Item).Where(i => i.DocumentDate >= p.From && i.DocumentDate < p.To).ToListAsync(ct);
        var rows = list.GroupBy(i => (i.Item?.Name ?? "?", i.Type.Title())).Select(g => new Dictionary<string, object?>
        {
            ["item"] = g.Key.Item1, ["type"] = g.Key.Item2, ["count"] = g.Count(), ["passed"] = g.Count(x => x.Result == InspectionResult.Passed),
            ["failed"] = g.Count(x => x.Result == InspectionResult.Failed), ["inspected"] = g.Sum(x => x.InspectedQty), ["rejected"] = g.Sum(x => x.RejectedQty),
            ["rate"] = Math.Round(g.Count(x => x.Result != InspectionResult.Failed) * 100.0 / g.Count(), 1)
        });
        return New().Col("item", "کالا").Col("type", "نوع بازرسی").Col("count", "تعداد", "number", null, true).Col("passed", "قبول", "number", null, true)
            .Col("failed", "رد", "number", null, true).Col("inspected", "مقدار بازرسی", "number", "#,0").Col("rejected", "مقدار مردود", "number", "#,0").Col("rate", "نرخ قبولی", "percent")
            .Rows(rows, r => r).Chart("bar", "item", "rate").Build();
    }
}

public sealed class NcrReport(IAppDbContext db) : ReportBase
{
    public override ReportDefinitionDto Definition => new("ncr-summary", "گزارش عدم انطباق‌ها", "کیفیت", null, "report_problem", "pie", [FromParam, ToParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var items = await db.Items.AsNoTracking().ToDictionaryAsync(i => i.Id, i => i.Name, ct);
        var list = await db.NonConformances.AsNoTracking().Where(n => n.DocumentDate >= p.From && n.DocumentDate < p.To).OrderByDescending(n => n.DocumentDate).ToListAsync(ct);
        return New().Col("number", "شماره").Col("date", "تاریخ").Col("title", "عنوان").Col("item", "کالا").Col("qty", "مقدار", "number", "#,0", true)
            .Col("severity", "شدت").Col("status", "وضعیت").Col("disposition", "تصمیم").Col("cost", "هزینه کیفیت", "money", "#,0", true)
            .Rows(list, n => new() { ["number"] = n.Number, ["date"] = Sh(n.DocumentDate), ["title"] = n.Title, ["item"] = n.ItemId.HasValue ? items.GetValueOrDefault(n.ItemId.Value) : null,
                ["qty"] = n.Quantity, ["severity"] = n.Severity.Title(), ["status"] = n.Status.Title(), ["disposition"] = n.Disposition.Title(), ["cost"] = n.CostOfQuality })
            .Chart("pie", "severity", "qty").Build();
    }
}

// ================================================================ نگهداری
public sealed class MaintenanceKpiReport(MaintenanceService service) : ReportBase
{
    public override ReportDefinitionDto Definition => new("maintenance-kpi", "شاخص‌های نت (MTBF / MTTR)", "نگهداری و تعمیرات", null, "build_circle", "bar", [FromParam, ToParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var list = await service.GetKpisAsync(p.From, p.To, ct);
        return New().Col("machine", "ماشین").Col("failures", "تعداد خرابی", "number", null, true).Col("mtbf", "MTBF (ساعت)", "number", "#,0.0")
            .Col("mttr", "MTTR (ساعت)", "number", "#,0.00").Col("availability", "دسترسی‌پذیری", "percent").Col("cost", "هزینه", "money", "#,0", true)
            .Col("open", "دستورات باز", "number", null, true).Col("overdue", "PM معوق", "number", null, true)
            .Rows(list, k => new() { ["machine"] = k.Machine, ["failures"] = k.Failures, ["mtbf"] = k.MtbfHours, ["mttr"] = k.MttrHours,
                ["availability"] = k.Availability, ["cost"] = k.TotalCost, ["open"] = k.OpenOrders, ["overdue"] = k.OverduePm })
            .Chart("bar", "machine", "mtbf", "mttr").Build();
    }
}

public sealed class MaintenanceOrdersReport(IAppDbContext db) : ReportBase
{
    public override ReportDefinitionDto Definition => new("maintenance-orders", "دستورات تعمیرات", "نگهداری و تعمیرات", null, "build", "pie", [FromParam, ToParam, MachineParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var m = p.Guid("machineId");
        var list = await db.MaintenanceOrders.AsNoTracking().Include(o => o.Machine)
            .Where(o => o.RequestedAt >= p.From && o.RequestedAt < p.To && (m == null || o.MachineId == m)).OrderByDescending(o => o.RequestedAt).ToListAsync(ct);
        return New().Col("number", "شماره").Col("title", "عنوان").Col("machine", "ماشین").Col("type", "نوع").Col("priority", "اولویت").Col("status", "وضعیت")
            .Col("requested", "زمان درخواست").Col("completed", "پایان").Col("downtime", "توقف (دقیقه)", "number", "#,0", true).Col("cost", "هزینه", "money", "#,0", true)
            .Rows(list, o => new() { ["number"] = o.Number, ["title"] = o.Title, ["machine"] = o.Machine?.Name, ["type"] = o.Type.Title(), ["priority"] = o.Priority.Title(),
                ["status"] = o.Status.Title(), ["requested"] = ShDt(o.RequestedAt), ["completed"] = ShDt(o.CompletedAt), ["downtime"] = Math.Round(o.DowntimeMinutes ?? 0, 0), ["cost"] = o.TotalCost })
            .Chart("pie", "type", "cost").Build();
    }
}

// ================================================================ انرژی و IIoT
public sealed class EnergyReport(IAppDbContext db) : ReportBase
{
    public override ReportDefinitionDto Definition => new("energy", "مصرف انرژی ماشین‌آلات", "انرژی", "مصرف kWh و شدت انرژی (kWh به ازای هر واحد تولید)", "electric_bolt", "bar", [FromParam, ToParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var tags = await db.DeviceTags.AsNoTracking().Include(t => t.Device).ThenInclude(d => d!.Machine)
            .Where(t => t.Purpose == TagPurpose.Energy).ToListAsync(ct);
        var ids = tags.Select(t => t.Id).ToList();
        var agg = await db.TagHourlyAggregates.AsNoTracking().Where(a => ids.Contains(a.TagId) && a.Hour >= p.From && a.Hour < p.To).ToListAsync(ct);
        var prod = await db.ProductionReports.AsNoTracking().Where(r => r.MachineId != null && r.EndTime >= p.From && r.EndTime < p.To)
            .GroupBy(r => r.MachineId!.Value).Select(g => new { g.Key, Qty = g.Sum(x => x.GoodQty) }).ToDictionaryAsync(x => x.Key, x => x.Qty, ct);
        var rows = tags.Select(t =>
        {
            var a = agg.Where(x => x.TagId == t.Id).ToList();
            var kwh = a.Count == 0 ? 0 : Math.Max(0, a.Max(x => x.Last) - a.Min(x => x.First));
            var machineId = t.Device?.MachineId;
            var qty = machineId.HasValue ? (double)prod.GetValueOrDefault(machineId.Value) : 0;
            return new Dictionary<string, object?>
            {
                ["machine"] = t.Device?.Machine?.Name ?? t.Device?.Name, ["kwh"] = Math.Round(kwh, 1), ["qty"] = qty,
                ["intensity"] = qty == 0 ? 0 : Math.Round(kwh / qty, 3), ["peak"] = a.Count == 0 ? 0 : Math.Round(a.Max(x => x.Max - x.Min), 1)
            };
        }).OrderByDescending(r => r["kwh"]);
        return New().Col("machine", "ماشین").Col("kwh", "مصرف (kWh)", "number", "#,0.0", true).Col("qty", "تولید", "number", "#,0", true)
            .Col("intensity", "kWh بر واحد", "number", "#,0.000").Col("peak", "بیشینه ساعتی", "number").Rows(rows, r => r).Chart("bar", "machine", "kwh").Build();
    }
}

public sealed class AlarmHistoryReport(IAppDbContext db) : ReportBase
{
    public override ReportDefinitionDto Definition => new("alarm-history", "تاریخچه آلارم‌ها", "اینترنت اشیا", null, "warning", "pie", [FromParam, ToParam, MachineParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var m = p.Guid("machineId");
        var machines = await db.Machines.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var list = await db.Alarms.AsNoTracking().Where(a => a.RaisedAt >= p.From && a.RaisedAt < p.To && (m == null || a.MachineId == m))
            .OrderByDescending(a => a.RaisedAt).Take(10000).ToListAsync(ct);
        return New().Col("time", "زمان").Col("machine", "ماشین").Col("message", "پیام").Col("severity", "شدت").Col("value", "مقدار", "number")
            .Col("ack", "تأیید توسط").Col("ackTime", "زمان تأیید").Col("duration", "مدت (دقیقه)", "number", "#,0.0")
            .Rows(list, a => new() { ["time"] = ShDt(a.RaisedAt), ["machine"] = a.MachineId.HasValue ? machines.GetValueOrDefault(a.MachineId.Value) : null,
                ["message"] = a.Message, ["severity"] = a.Severity.Title(), ["value"] = a.Value, ["ack"] = a.AcknowledgedBy, ["ackTime"] = ShDt(a.AcknowledgedAt),
                ["duration"] = Math.Round(((a.ClearedAt ?? DateTime.UtcNow) - a.RaisedAt).TotalMinutes, 1) })
            .Chart("pie", "severity", "duration").Build();
    }
}

public sealed class RemoteCommandAuditReport(IAppDbContext db) : ReportBase
{
    public override string Permission => Permissions.RemoteControl.View;
    public override ReportDefinitionDto Definition => new("remote-command-audit", "ممیزی فرمان‌های از راه دور", "کنترل از راه دور", null, "settings_remote", null, [FromParam, ToParam]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var devices = await db.Devices.AsNoTracking().ToDictionaryAsync(d => d.Id, d => d.Name, ct);
        var list = await db.RemoteCommandExecutions.AsNoTracking().Where(e => e.RequestedAt >= p.From && e.RequestedAt < p.To).OrderByDescending(e => e.RequestedAt).ToListAsync(ct);
        return New().Col("time", "زمان").Col("device", "دستگاه").Col("kind", "نوع").Col("value", "مقدار").Col("status", "وضعیت")
            .Col("by", "درخواست‌کننده").Col("approved", "تأییدکننده").Col("reason", "دلیل").Col("result", "نتیجه").Col("ip", "IP")
            .Rows(list, e => new() { ["time"] = ShDt(e.RequestedAt), ["device"] = devices.GetValueOrDefault(e.DeviceId), ["kind"] = e.Kind.Title(), ["value"] = e.Value,
                ["status"] = e.Status.Title(), ["by"] = e.RequestedBy, ["approved"] = e.ApprovedBy, ["reason"] = e.Reason, ["result"] = e.Result, ["ip"] = e.ClientInfo }).Build();
    }
}

// ================================================================ فروش، خرید و برنامه‌ریزی
public sealed class SalesBacklogReport(IAppDbContext db) : ReportBase
{
    public override ReportDefinitionDto Definition => new("sales-backlog", "سفارش‌های فروش باز", "فروش", "مانده سفارش‌ها و وضعیت تأمین از موجودی", "shopping_cart", null, []);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var lines = await db.SalesOrderLines.AsNoTracking().Include(l => l.SalesOrder).ThenInclude(s => s!.Customer).Include(l => l.Item)
            .Where(l => l.Quantity > l.DeliveredQty && l.SalesOrder!.Status != OrderStatus.Cancelled && l.SalesOrder.Status != OrderStatus.Closed).ToListAsync(ct);
        var stock = await db.StockBalances.AsNoTracking().GroupBy(b => b.ItemId).Select(g => new { g.Key, Qty = g.Sum(x => x.Quantity) }).ToDictionaryAsync(x => x.Key, x => x.Qty, ct);
        return New().Col("order", "سفارش").Col("customer", "مشتری").Col("item", "کالا").Col("qty", "مانده", "number", "#,0.##", true)
            .Col("due", "موعد").Col("stock", "موجودی", "number", "#,0.##").Col("amount", "مبلغ مانده", "money", "#,0", true).Col("late", "معوق", "bool")
            .Rows(lines.OrderBy(l => l.DueDate ?? l.SalesOrder!.DueDate), l => new() { ["order"] = l.SalesOrder!.Number, ["customer"] = l.SalesOrder.Customer?.Name,
                ["item"] = l.Item?.Name, ["qty"] = l.OpenQty, ["due"] = Sh(l.DueDate ?? l.SalesOrder.DueDate), ["stock"] = stock.GetValueOrDefault(l.ItemId),
                ["amount"] = Math.Round(l.OpenQty * l.UnitPrice * (1 - l.DiscountPercent / 100), 0), ["late"] = (l.DueDate ?? l.SalesOrder.DueDate) < DateTime.UtcNow }).Build();
    }
}

public sealed class PurchaseOpenReport(IAppDbContext db) : ReportBase
{
    public override ReportDefinitionDto Definition => new("purchase-open", "سفارش‌های خرید باز", "خرید", null, "receipt_long", null, []);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var lines = await db.PurchaseOrderLines.AsNoTracking().Include(l => l.PurchaseOrder).ThenInclude(s => s!.Supplier).Include(l => l.Item)
            .Where(l => l.Quantity > l.ReceivedQty && l.PurchaseOrder!.Status != OrderStatus.Cancelled && l.PurchaseOrder.Status != OrderStatus.Closed).ToListAsync(ct);
        return New().Col("order", "سفارش").Col("supplier", "تأمین‌کننده").Col("item", "کالا").Col("qty", "مانده", "number", "#,0.##", true)
            .Col("due", "موعد تحویل").Col("amount", "مبلغ", "money", "#,0", true).Col("late", "معوق", "bool")
            .Rows(lines, l => new() { ["order"] = l.PurchaseOrder!.Number, ["supplier"] = l.PurchaseOrder.Supplier?.Name, ["item"] = l.Item?.Name, ["qty"] = l.OpenQty,
                ["due"] = Sh(l.DueDate ?? l.PurchaseOrder.ExpectedDate), ["amount"] = l.OpenQty * l.UnitPrice, ["late"] = (l.DueDate ?? l.PurchaseOrder.ExpectedDate) < DateTime.UtcNow }).Build();
    }
}

public sealed class CapacityLoadReport(SchedulingService scheduling) : ReportBase
{
    public override ReportDefinitionDto Definition => new("capacity-load", "بار ظرفیت مراکز کاری", "برنامه‌ریزی", "مقایسه بار برنامه‌ریزی‌شده با ظرفیت در دسترس", "stacked_line_chart", "bar", [new("days", "افق (روز)", "number", "14")]);

    public override async Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct)
    {
        var list = await scheduling.CapacityLoadAsync(Math.Clamp(p.Int("days", 14), 1, 90), ct);
        return New().Col("wc", "مرکز کاری").Col("day", "روز").Col("available", "ظرفیت (دقیقه)", "number", "#,0").Col("load", "بار (دقیقه)", "number", "#,0")
            .Col("percent", "درصد بار", "percent")
            .Rows(list, c => new() { ["wc"] = c.WorkCenter, ["day"] = c.Day.ToShamsi(), ["available"] = c.AvailableMinutes, ["load"] = c.LoadMinutes, ["percent"] = c.LoadPercent })
            .Chart("bar", "day", "available", "load").Build();
    }
}
