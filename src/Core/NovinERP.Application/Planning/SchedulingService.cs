using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.Production;
using NovinERP.Domain.Resources;

namespace NovinERP.Application.Planning;

/// <summary>
/// زمان‌بندی پیشرو با ظرفیت محدود (Finite Capacity Scheduling / APS سبک):
/// رعایت ترتیب عملیات، ظرفیت موازی مراکز کاری، ساعات کاری روزانه، راندمان و قواعد اولویت
/// (EDD، اولویت، کوتاه‌ترین زمان پردازش SPT، FIFO، کمترین لقی).
/// </summary>
public sealed class SchedulingService(IAppDbContext db)
{
    private static readonly string[] Palette = ["#1e88e5", "#43a047", "#8e24aa", "#fb8c00", "#00acc1", "#5e35b1", "#7cb342", "#f4511e", "#3949ab", "#00897b"];

    public async Task<ScheduleResultDto> ScheduleAsync(ScheduleRequest request, bool apply, CancellationToken ct = default)
    {
        var from = request.From ?? DateTime.UtcNow;
        var workCenters = await db.WorkCenters.Where(w => w.IsActive).ToDictionaryAsync(w => w.Id, ct);
        var orders = await db.WorkOrders.Include(w => w.Item).Include(w => w.Operations)
            .Where(w => w.Status == WorkOrderStatus.Planned || w.Status == WorkOrderStatus.Released || w.Status == WorkOrderStatus.InProgress || w.Status == WorkOrderStatus.OnHold)
            .ToListAsync(ct);

        orders = (request.Strategy.ToUpperInvariant() switch
        {
            "PRIORITY" => orders.OrderByDescending(o => o.Status == WorkOrderStatus.InProgress).ThenByDescending(o => o.Priority).ThenBy(o => o.DueDate ?? DateTime.MaxValue),
            "SPT" => orders.OrderByDescending(o => o.Status == WorkOrderStatus.InProgress).ThenBy(o => o.Operations.Sum(p => p.PlannedMinutes(o.RemainingQty))),
            "FIFO" => orders.OrderByDescending(o => o.Status == WorkOrderStatus.InProgress).ThenBy(o => o.CreatedAt),
            "SLACK" => orders.OrderByDescending(o => o.Status == WorkOrderStatus.InProgress)
                .ThenBy(o => ((o.DueDate ?? from.AddDays(30)) - from).TotalMinutes - (double)o.Operations.Sum(p => p.PlannedMinutes(o.RemainingQty))),
            _ => orders.OrderByDescending(o => o.Status == WorkOrderStatus.InProgress).ThenBy(o => o.DueDate ?? DateTime.MaxValue).ThenByDescending(o => o.Priority)
        }).ToList();

        var lanes = workCenters.Values.ToDictionary(w => w.Id, w => Enumerable.Repeat(from, Math.Max(1, w.ParallelCapacity)).ToArray());
        var load = workCenters.Keys.ToDictionary(k => k, _ => 0.0);
        var bars = new List<GanttBarDto>();
        var late = 0;
        var horizon = from;
        var colorIndex = 0;

        foreach (var wo in orders)
        {
            var color = Palette[colorIndex++ % Palette.Length];
            var prevEnd = from;
            DateTime? woStart = null;
            foreach (var op in wo.Operations.Where(o => o.Status is not (OperationStatus.Completed or OperationStatus.Skipped)).OrderBy(o => o.Sequence))
            {
                if (!workCenters.TryGetValue(op.WorkCenterId, out var wc)) continue;
                var remainingQty = Math.Max(0, wo.PlannedQty - op.GoodQty);
                var minutes = (double)((op.Status == OperationStatus.Running ? 0 : op.SetupMinutes) + op.RunMinutesPerUnit * remainingQty);
                minutes /= Math.Max(0.1, (double)wc.EfficiencyPercent / 100);
                minutes = Math.Max(minutes, 1);

                var laneArr = request.FiniteCapacity ? lanes[wc.Id] : [from];
                var laneIdx = 0;
                for (var i = 1; i < laneArr.Length; i++) if (laneArr[i] < laneArr[laneIdx]) laneIdx = i;

                var start = NextWorkingTime(Max(laneArr[laneIdx], prevEnd), wc);
                if (op.Status == OperationStatus.Running && op.ActualStart.HasValue && op.ActualStart < start) start = Max(from, start);
                var end = AddWorkingMinutes(start, minutes, wc);
                if (request.FiniteCapacity) laneArr[laneIdx] = end;
                load[wc.Id] += minutes;
                prevEnd = end;
                woStart ??= start;
                if (end > horizon) horizon = end;

                if (apply)
                {
                    op.PlannedStart = start;
                    op.PlannedEnd = end;
                }
                var isLate = wo.DueDate.HasValue && end > wo.DueDate.Value;
                bars.Add(new GanttBarDto(op.Id, wo.Id, wo.Number, $"{wo.Number} · {op.Name} · {wo.Item?.Name}", wc.Id, wc.Name,
                    start, end, op.Status.ToString(),
                    wo.PlannedQty == 0 ? 0 : Math.Round((double)(op.GoodQty / wo.PlannedQty) * 100, 1),
                    isLate ? "#e53935" : color, isLate));
            }
            if (woStart.HasValue)
            {
                if (wo.DueDate.HasValue && prevEnd > wo.DueDate) late++;
                if (apply)
                {
                    if (wo.Status is WorkOrderStatus.Planned or WorkOrderStatus.Released) wo.PlannedStart = woStart.Value;
                    wo.PlannedEnd = prevEnd;
                }
            }
        }

        if (apply) await db.SaveChangesAsync(ct);

        var totalDays = Math.Max(1, (horizon - from).TotalDays);
        var resources = workCenters.Values.OrderBy(w => w.Code).Select(w =>
        {
            var available = totalDays * (double)w.HoursPerDay * 60 * Math.Max(1, w.ParallelCapacity) * 6 / 7;
            return new GanttResourceDto(w.Id, w.Name, available <= 0 ? 0 : Math.Round(Math.Min(999, load[w.Id] * 100 / available), 1));
        }).ToList();

        return new ScheduleResultDto(resources, bars.OrderBy(b => b.Start).ToList(), late, horizon);
    }

    /// <summary>بار ظرفیت روزانه هر مرکز کاری (برای نمودار Load vs Capacity).</summary>
    public async Task<List<CapacityLoadDto>> CapacityLoadAsync(int days, CancellationToken ct = default)
    {
        var wcs = await db.WorkCenters.AsNoTracking().Where(w => w.IsActive).ToListAsync(ct);
        var from = DateTime.UtcNow.Date;
        var to = from.AddDays(days);
        var ops = await db.WorkOrderOperations.AsNoTracking().Include(o => o.WorkOrder)
            .Where(o => o.PlannedStart != null && o.PlannedStart < to && o.PlannedEnd > from
                        && o.Status != OperationStatus.Completed && o.Status != OperationStatus.Skipped
                        && o.WorkOrder!.Status != WorkOrderStatus.Cancelled && o.WorkOrder.Status != WorkOrderStatus.Closed && o.WorkOrder.Status != WorkOrderStatus.Completed)
            .ToListAsync(ct);

        var result = new List<CapacityLoadDto>();
        foreach (var wc in wcs)
        {
            for (var d = from; d < to; d = d.AddDays(1))
            {
                var dayEnd = d.AddDays(1);
                var local = PersianDate.ToLocal(d);
                var available = local.DayOfWeek == DayOfWeek.Friday ? 0 : (double)wc.EffectiveMinutesPerDay;
                var loadMinutes = ops.Where(o => o.WorkCenterId == wc.Id).Sum(o =>
                {
                    var s = o.PlannedStart!.Value < d ? d : o.PlannedStart.Value;
                    var e = o.PlannedEnd!.Value > dayEnd ? dayEnd : o.PlannedEnd.Value;
                    if (e <= s) return 0;
                    var span = (o.PlannedEnd.Value - o.PlannedStart.Value).TotalMinutes;
                    var work = (double)o.PlannedMinutes(Math.Max(0, (o.WorkOrder?.PlannedQty ?? 0) - o.GoodQty));
                    return span <= 0 ? 0 : work * (e - s).TotalMinutes / span;
                });
                result.Add(new CapacityLoadDto(wc.Id, wc.Name, d, available, Math.Round(loadMinutes, 1)));
            }
        }
        return result;
    }

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    // تقویم ساده: هر روز (به جز جمعه) از ساعت ۷ صبح به وقت تهران به اندازه HoursPerDay
    private static (DateTime Start, DateTime End) Window(DateTime utc, WorkCenter wc)
    {
        var local = PersianDate.ToLocal(utc).Date;
        var start = PersianDate.ToUtc(local.AddHours(7));
        return (start, start.AddHours((double)Math.Clamp(wc.HoursPerDay, 1, 24)));
    }

    public static DateTime NextWorkingTime(DateTime t, WorkCenter wc)
    {
        for (var guard = 0; guard < 400; guard++)
        {
            var (s, e) = Window(t, wc);
            var local = PersianDate.ToLocal(s);
            if (local.DayOfWeek != DayOfWeek.Friday)
            {
                if (t < s) return s;
                if (t < e) return t;
            }
            t = PersianDate.ToUtc(PersianDate.ToLocal(t).Date.AddDays(1));
        }
        return t;
    }

    public static DateTime AddWorkingMinutes(DateTime start, double minutes, WorkCenter wc)
    {
        var t = NextWorkingTime(start, wc);
        var remaining = minutes;
        for (var guard = 0; guard < 2000 && remaining > 0; guard++)
        {
            var (_, e) = Window(t, wc);
            var available = (e - t).TotalMinutes;
            if (available >= remaining) return t.AddMinutes(remaining);
            remaining -= Math.Max(0, available);
            t = NextWorkingTime(e.AddSeconds(1), wc);
        }
        return t;
    }
}
