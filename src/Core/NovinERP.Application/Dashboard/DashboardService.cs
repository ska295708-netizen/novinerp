using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Application.IIoT;
using NovinERP.Application.Production;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.IIoT;
using NovinERP.Domain.Resources;

namespace NovinERP.Application.Dashboard;

/// <summary>کش مقادیر زنده تگ‌ها (پیاده‌سازی در ماژول IIoT؛ در حافظه و بسیار سریع).</summary>
public interface ILiveTagCache
{
    (double? Value, string? Text, DateTime Timestamp, bool Good)? Get(Guid tagId);
}

public sealed class NullLiveTagCache : ILiveTagCache
{
    public (double? Value, string? Text, DateTime Timestamp, bool Good)? Get(Guid tagId) => null;
}

public sealed class MachineMonitorService(IAppDbContext db, OeeService oee, ILiveTagCache cache)
{
    public async Task<List<MachineStatusDto>> GetStatusesAsync(Guid? machineId = null, CancellationToken ct = default)
    {
        var machines = await db.Machines.AsNoTracking().Include(m => m.WorkCenter)
            .Where(m => m.IsActive && (machineId == null || m.Id == machineId)).OrderBy(m => m.Code).ToListAsync(ct);
        var ids = machines.Select(m => m.Id).ToList();

        var (shiftStart, now) = CurrentShiftWindow(await db.Shifts.AsNoTracking().Where(s => s.IsActive).ToListAsync(ct));
        var oeeMap = await oee.CalculateManyAsync(machines, shiftStart, now, ct);

        var devices = await db.Devices.AsNoTracking().Include(d => d.Tags)
            .Where(d => d.MachineId != null && ids.Contains(d.MachineId.Value)).ToListAsync(ct);
        var opIds = machines.Where(m => m.CurrentWorkOrderOperationId.HasValue).Select(m => m.CurrentWorkOrderOperationId!.Value).ToList();
        var ops = await db.WorkOrderOperations.AsNoTracking().Include(o => o.WorkOrder).ThenInclude(w => w!.Item)
            .Where(o => opIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, ct);
        var alarms = await db.Alarms.AsNoTracking().Where(a => a.MachineId != null && ids.Contains(a.MachineId.Value) && a.State != AlarmState.Cleared)
            .GroupBy(a => a.MachineId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var remote = await db.RemoteCommands.AsNoTracking().Where(c => c.IsEnabled).Select(c => c.DeviceId).Distinct().ToListAsync(ct);

        return machines.Select(m =>
        {
            var o = oeeMap[m.Id];
            var mDevices = devices.Where(d => d.MachineId == m.Id).ToList();
            var tags = mDevices.SelectMany(d => d.Tags).Where(t => t.Purpose is not TagPurpose.Command)
                .OrderBy(t => t.Purpose).Take(12).Select(ToTagDto).ToList();
            ops.TryGetValue(m.CurrentWorkOrderOperationId ?? Guid.Empty, out var op);
            return new MachineStatusDto(m.Id, m.Code, m.Name, m.WorkCenter?.Name, m.State.ToString(), m.State.Title(), m.StateSince,
                o.Oee, o.Availability, o.Performance, o.Quality,
                op?.WorkOrder?.Number, op?.WorkOrder?.Item?.Name, op?.WorkOrder is null ? null : (double)op.WorkOrder.ProgressPercent,
                m.TotalCount, tags, alarms.GetValueOrDefault(m.Id), mDevices.Count > 0,
                mDevices.Any(d => d.AllowRemoteControl && remote.Contains(d.Id)));
        }).ToList();
    }

    public TagValueDto ToTagDto(DeviceTag t)
    {
        var live = cache.Get(t.Id);
        return new TagValueDto(t.Id, t.Name, t.DisplayName, live?.Value ?? t.LastValue, live?.Text ?? t.LastStringValue, t.Unit,
            live?.Timestamp ?? t.LastValueAt, live?.Good ?? t.LastQualityGood, t.Purpose.ToString(), t.MinValue, t.MaxValue, t.IsWritable);
    }

    /// <summary>بازه شیفت جاری (یا از ابتدای روز اگر شیفتی تعریف نشده).</summary>
    public static (DateTime From, DateTime To) CurrentShiftWindow(IReadOnlyList<Domain.Organization.Shift> shifts)
    {
        var now = DateTime.UtcNow;
        var local = PersianDate.ToLocal(now);
        var t = TimeOnly.FromDateTime(local);
        var shift = shifts.FirstOrDefault(s => s.Contains(t));
        if (shift is null) return (PersianDate.ToUtc(local.Date), now);
        var start = local.Date + shift.StartTime.ToTimeSpan();
        if (start > local) start = start.AddDays(-1);
        return (PersianDate.ToUtc(start), now);
    }
}

public sealed class DashboardService(IAppDbContext db, OeeService oee, MachineMonitorService monitor, AlarmService alarms)
{
    public async Task<DashboardDto> GetAsync(CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var todayLocal = PersianDate.ToLocal(now).Date;
        var todayStart = PersianDate.ToUtc(todayLocal);
        var yesterdayStart = todayStart.AddDays(-1);
        var weekStart = todayStart.AddDays(-7);

        var machines = await monitor.GetStatusesAsync(ct: ct);
        var machineEntities = await db.Machines.AsNoTracking().Where(m => m.IsActive).ToListAsync(ct);
        var todayOee = await oee.CalculateManyAsync(machineEntities, todayStart, now, ct);
        var yesterdayOee = await oee.CalculateManyAsync(machineEntities, yesterdayStart, todayStart, ct);
        var plant = Aggregate("کل کارخانه", todayOee.Values);
        var plantYesterday = Aggregate("دیروز", yesterdayOee.Values);

        var reportsToday = await db.ProductionReports.AsNoTracking().Where(r => r.EndTime >= todayStart)
            .GroupBy(_ => 1).Select(g => new { Good = g.Sum(x => x.GoodQty), Scrap = g.Sum(x => x.ScrapQty) }).FirstOrDefaultAsync(ct);
        var reportsYesterday = await db.ProductionReports.AsNoTracking().Where(r => r.EndTime >= yesterdayStart && r.EndTime < todayStart)
            .SumAsync(r => (decimal?)r.GoodQty, ct) ?? 0;
        var good = reportsToday?.Good ?? 0;
        var scrap = reportsToday?.Scrap ?? 0;

        var activeStatuses = new[] { WorkOrderStatus.Released, WorkOrderStatus.InProgress, WorkOrderStatus.OnHold };
        var activeWos = await db.WorkOrders.AsNoTracking().Include(w => w.Item).Where(w => activeStatuses.Contains(w.Status))
            .OrderByDescending(w => w.Status == WorkOrderStatus.InProgress).ThenBy(w => w.DueDate).Take(200).ToListAsync(ct);
        var lateCount = activeWos.Count(w => w.IsLate) + await db.WorkOrders.CountAsync(w => w.Status == WorkOrderStatus.Planned && w.DueDate < now, ct);

        var completedWeek = await db.WorkOrders.AsNoTracking()
            .Where(w => (w.Status == WorkOrderStatus.Completed || w.Status == WorkOrderStatus.Closed) && w.ActualEnd >= weekStart)
            .Select(w => new { w.ActualEnd, w.DueDate }).ToListAsync(ct);
        var onTime = completedWeek.Count == 0 ? 100 : completedWeek.Count(w => w.DueDate == null || w.ActualEnd <= w.DueDate) * 100.0 / completedWeek.Count;

        var inventoryValue = await db.StockBalances.AsNoTracking().Where(b => b.Quantity > 0).SumAsync(b => (decimal?)(b.Quantity * b.AverageCost), ct) ?? 0;
        var openNcr = await db.NonConformances.CountAsync(n => n.Status == CaseStatus.Open || n.Status == CaseStatus.InProgress, ct);
        var openMaint = await db.MaintenanceOrders.CountAsync(n => n.Status == CaseStatus.Open || n.Status == CaseStatus.InProgress, ct);
        var activeAlarms = await alarms.ListAsync(true, take: 20, ct: ct);
        var downtimeToday = await db.DowntimeEvents.AsNoTracking().Where(d => d.EndTime == null || d.EndTime > todayStart).ToListAsync(ct);
        var downtimeMinutes = downtimeToday.Sum(d => ((d.EndTime ?? now) - (d.StartTime < todayStart ? todayStart : d.StartTime)).TotalMinutes);

        var energyTags = await db.DeviceTags.AsNoTracking().Where(t => t.Purpose == TagPurpose.Energy).Select(t => t.Id).ToListAsync(ct);
        var energyAgg = await db.TagHourlyAggregates.AsNoTracking().Where(a => energyTags.Contains(a.TagId) && a.Hour >= todayStart)
            .Select(a => new { a.TagId, a.First, a.Last }).ToListAsync(ct);
        var energyToday = energyAgg.GroupBy(a => a.TagId).Sum(g => Math.Max(0, g.Max(x => x.Last) - g.Min(x => x.First)));

        var running = machines.Count(m => m.State == nameof(MachineState.Running));
        var kpis = new List<KpiDto>
        {
            new("oee", "OEE امروز", plant.Oee, "%", 85, Math.Round(plant.Oee - plantYesterday.Oee, 1), "speed", "primary"),
            new("availability", "دسترسی‌پذیری", plant.Availability, "%", 90, null, "timer", "info"),
            new("performance", "عملکرد", plant.Performance, "%", 95, null, "bolt", "secondary"),
            new("quality", "کیفیت", plant.Quality, "%", 99, null, "verified", "success"),
            new("good", "تولید سالم امروز", (double)good, "عدد", null, reportsYesterday == 0 ? null : Math.Round((double)((good - reportsYesterday) * 100 / reportsYesterday), 1), "inventory_2", "success"),
            new("scrapRate", "نرخ ضایعات", good + scrap == 0 ? 0 : Math.Round((double)(scrap * 100 / (good + scrap)), 2), "%", 2, null, "delete_sweep", "error"),
            new("running", "ماشین‌های فعال", running, $"از {machines.Count}", machines.Count, null, "precision_manufacturing", "success"),
            new("activeWo", "دستور کار فعال", activeWos.Count, "عدد", null, null, "assignment", "primary"),
            new("lateWo", "دستور کار تأخیری", lateCount, "عدد", 0, null, "running_with_errors", "warning"),
            new("onTime", "تحویل به‌موقع (هفته)", Math.Round(onTime, 1), "%", 95, null, "local_shipping", "info"),
            new("downtime", "توقفات امروز", Math.Round(downtimeMinutes, 0), "دقیقه", null, null, "timer_off", "warning"),
            new("alarms", "آلارم‌های فعال", activeAlarms.Count(a => a.State != "Cleared"), "عدد", 0, null, "notifications_active", "error"),
            new("ncr", "عدم انطباق باز", openNcr, "عدد", 0, null, "report_problem", "warning"),
            new("maintenance", "تعمیرات باز", openMaint, "عدد", null, null, "build", "secondary"),
            new("inventory", "ارزش موجودی", (double)Math.Round(inventoryValue / 1_000_000, 1), "میلیون ریال", null, null, "warehouse", "info"),
            new("energy", "انرژی مصرفی امروز", Math.Round(energyToday, 1), "kWh", null, null, "electric_bolt", "warning"),
        };

        return new DashboardDto(kpis, machines,
            await ProductionTrendAsync(14, ct),
            await DowntimeParetoAsync(weekStart, now, ct),
            await ScrapParetoAsync(weekStart, now, ct),
            activeWos.Take(12).Select(w => WorkOrderService.ToDto(w)).ToList(),
            activeAlarms.Take(10).ToList(),
            plant);
    }

    public static OeeDto Aggregate(string name, IEnumerable<OeeDto> values)
    {
        var list = values.Where(v => v.PlannedMinutes > 0).ToList();
        if (list.Count == 0) return OeeDto.Empty(name);
        var planned = list.Sum(v => v.PlannedMinutes);
        var run = list.Sum(v => v.RunMinutes);
        var total = list.Sum(v => v.TotalCount);
        var goodCount = list.Sum(v => v.GoodCount);
        var ideal = list.Sum(v => v.IdealCycleSeconds * v.TotalCount / 60.0);
        var a = planned <= 0 ? 0 : run / planned;
        var p = run <= 0 || total <= 0 ? 0 : Math.Min(1, ideal / run);
        var q = total <= 0 ? 0 : goodCount / total;
        return new OeeDto(null, name, Math.Round(a * 100, 1), Math.Round(p * 100, 1), Math.Round(q * 100, 1), Math.Round(a * p * q * 100, 1),
            planned, run, list.Sum(v => v.DowntimeMinutes), 0, total, goodCount, list.Sum(v => v.ScrapCount));
    }

    public async Task<List<TrendPointDto>> ProductionTrendAsync(int days, CancellationToken ct)
    {
        var todayLocal = PersianDate.ToLocal(DateTime.UtcNow).Date;
        var from = PersianDate.ToUtc(todayLocal.AddDays(-(days - 1)));
        var reports = await db.ProductionReports.AsNoTracking().Where(r => r.EndTime >= from)
            .Select(r => new { r.EndTime, r.GoodQty, r.ScrapQty }).ToListAsync(ct);
        var grouped = reports.GroupBy(r => PersianDate.ToLocal(r.EndTime).Date).ToDictionary(g => g.Key, g => (Good: g.Sum(x => x.GoodQty), Scrap: g.Sum(x => x.ScrapQty)));
        var list = new List<TrendPointDto>();
        for (var i = days - 1; i >= 0; i--)
        {
            var d = todayLocal.AddDays(-i);
            var v = grouped.GetValueOrDefault(d);
            list.Add(new TrendPointDto(PersianDate.ToUtc(d), d.ToShamsi(false)[5..], (double)v.Good, (double)v.Scrap));
        }
        return list;
    }

    public async Task<List<ParetoItemDto>> DowntimeParetoAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var events = await db.DowntimeEvents.AsNoTracking().Include(d => d.Reason)
            .Where(d => d.StartTime < to && (d.EndTime == null || d.EndTime > from)).ToListAsync(ct);
        var items = events.GroupBy(e => e.Reason?.Name ?? "بدون دلیل")
            .Select(g => (Label: g.Key, Value: g.Sum(e => ((e.EndTime ?? to) - (e.StartTime < from ? from : e.StartTime)).TotalMinutes), Color: g.First().Reason?.Color))
            .OrderByDescending(x => x.Value).ToList();
        return ToPareto(items);
    }

    public async Task<List<ParetoItemDto>> ScrapParetoAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var reasons = await db.ScrapReasons.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        var reports = await db.ProductionReports.AsNoTracking().Where(r => r.ScrapQty > 0 && r.EndTime >= from && r.EndTime <= to)
            .Select(r => new { r.ScrapReasonId, r.ScrapQty }).ToListAsync(ct);
        var items = reports.GroupBy(r => r.ScrapReasonId.HasValue ? reasons.GetValueOrDefault(r.ScrapReasonId.Value, "نامشخص") : "نامشخص")
            .Select(g => (Label: g.Key, Value: (double)g.Sum(x => x.ScrapQty), Color: (string?)null))
            .OrderByDescending(x => x.Value).ToList();
        return ToPareto(items);
    }

    private static List<ParetoItemDto> ToPareto(List<(string Label, double Value, string? Color)> items)
    {
        var total = items.Sum(i => i.Value);
        double cum = 0;
        return items.Take(10).Select(i =>
        {
            cum += i.Value;
            return new ParetoItemDto(i.Label, Math.Round(i.Value, 1), total == 0 ? 0 : Math.Round(cum * 100 / total, 1), i.Color);
        }).ToList();
    }
}
