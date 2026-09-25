using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Contracts;
using NovinERP.Domain.Organization;
using NovinERP.Domain.Production;
using NovinERP.Domain.Resources;

namespace NovinERP.Application.Production;

/// <summary>
/// محاسبه OEE استاندارد (Availability × Performance × Quality) بر اساس شیفت‌ها،
/// توقفات (برنامه‌ریزی‌شده/نشده)، شمارش تولید و زمان سیکل ایده‌آل.
/// </summary>
public sealed class OeeService(IAppDbContext db)
{
    public async Task<OeeDto> CalculateAsync(Guid machineId, DateTime from, DateTime to, CancellationToken ct = default)
    {
        var machine = await db.Machines.AsNoTracking().FirstOrDefaultAsync(m => m.Id == machineId, ct)
                      ?? throw new NotFoundException("ماشین", machineId);
        var result = await CalculateManyAsync([machine], from, to, ct);
        return result[machineId];
    }

    public async Task<Dictionary<Guid, OeeDto>> CalculateManyAsync(IReadOnlyList<Machine> machines, DateTime from, DateTime to, CancellationToken ct = default)
    {
        if (to > DateTime.UtcNow) to = DateTime.UtcNow;
        var ids = machines.Select(m => m.Id).ToList();
        var shifts = await db.Shifts.AsNoTracking().Where(s => s.IsActive).ToListAsync(ct);

        var reports = await db.ProductionReports.AsNoTracking()
            .Where(r => r.MachineId != null && ids.Contains(r.MachineId.Value) && r.EndTime > from && r.EndTime <= to)
            .Select(r => new { MachineId = r.MachineId!.Value, r.GoodQty, r.ScrapQty })
            .ToListAsync(ct);

        var downtimes = await db.DowntimeEvents.AsNoTracking().Include(d => d.Reason)
            .Where(d => ids.Contains(d.MachineId) && d.StartTime < to && (d.EndTime == null || d.EndTime > from))
            .ToListAsync(ct);

        var plannedBase = PlannedMinutes(shifts, from, to);
        // تولید در روز تعطیل (اضافه‌کاری): زمان شیفت‌ها به عنوان زمان برنامه‌ریزی‌شده منظور می‌شود
        var overtimeBase = PlannedMinutes(shifts, from, to, includeHolidays: true);
        var result = new Dictionary<Guid, OeeDto>();
        foreach (var m in machines)
        {
            var dts = downtimes.Where(d => d.MachineId == m.Id).ToList();
            double Overlap(DowntimeEvent d)
            {
                var s = d.StartTime < from ? from : d.StartTime;
                var e = (d.EndTime ?? to) > to ? to : d.EndTime ?? to;
                return Math.Max(0, (e - s).TotalMinutes);
            }
            var plannedStops = dts.Where(d => d.Reason?.IsPlanned == true).Sum(Overlap);
            var unplanned = dts.Where(d => d.Reason?.IsPlanned != true).Sum(Overlap);

            var hasOutput = reports.Any(r => r.MachineId == m.Id);
            var planned = Math.Max(0, (plannedBase <= 0 && hasOutput ? overtimeBase : plannedBase) - plannedStops);
            var run = Math.Max(0, planned - unplanned);
            var good = (double)reports.Where(r => r.MachineId == m.Id).Sum(r => r.GoodQty);
            var scrap = (double)reports.Where(r => r.MachineId == m.Id).Sum(r => r.ScrapQty);
            var total = good + scrap;

            var availability = planned <= 0 ? 0 : run / planned;
            var idealMinutes = m.IdealCycleTimeSeconds * total / Math.Max(1, m.UnitsPerCycle) / 60.0;
            var performance = run <= 0 ? 0 : Math.Min(1, idealMinutes / run);
            var quality = total <= 0 ? 0 : good / total;
            if (total <= 0) performance = 0;

            result[m.Id] = new OeeDto(m.Id, m.Name,
                Round(availability), Round(performance), Round(quality), Round(availability * performance * quality),
                Math.Round(planned, 1), Math.Round(run, 1), Math.Round(unplanned, 1), m.IdealCycleTimeSeconds, total, good, scrap);
        }
        return result;
    }

    private static double Round(double v) => Math.Round(v * 100, 1);

    /// <summary>دقایق برنامه‌ریزی‌شده تولید در بازه بر اساس شیفت‌های فعال (به وقت محلی).</summary>
    public static double PlannedMinutes(IReadOnlyList<Shift> shifts, DateTime fromUtc, DateTime toUtc, bool includeHolidays = false)
    {
        if (toUtc <= fromUtc) return 0;
        if (shifts.Count == 0) return (toUtc - fromUtc).TotalMinutes;

        var from = PersianDate.ToLocal(fromUtc);
        var to = PersianDate.ToLocal(toUtc);
        double total = 0;
        for (var day = from.Date.AddDays(-1); day <= to.Date; day = day.AddDays(1))
        {
            if (day.DayOfWeek == DayOfWeek.Friday && !includeHolidays) continue; // تعطیل رسمی هفتگی
            foreach (var s in shifts)
            {
                var start = day + s.StartTime.ToTimeSpan();
                var end = day + s.EndTime.ToTimeSpan();
                if (end <= start) end = end.AddDays(1);
                var os = start < from ? from : start;
                var oe = end > to ? to : end;
                if (oe <= os) continue;
                var shiftMinutes = (end - start).TotalMinutes;
                var overlap = (oe - os).TotalMinutes;
                var net = shiftMinutes <= 0 ? 0 : overlap * Math.Max(0, shiftMinutes - s.BreakMinutes) / shiftMinutes;
                total += net;
            }
        }
        return total;
    }

    /// <summary>روند OEE روزانه برای نمودار.</summary>
    public async Task<List<TrendPointDto>> DailyTrendAsync(Guid? machineId, int days, CancellationToken ct = default)
    {
        var machines = await db.Machines.AsNoTracking().Where(m => m.IsActive && (machineId == null || m.Id == machineId)).ToListAsync(ct);
        var points = new List<TrendPointDto>();
        var todayLocal = PersianDate.ToLocal(DateTime.UtcNow).Date;
        for (var i = days - 1; i >= 0; i--)
        {
            var dayLocal = todayLocal.AddDays(-i);
            var from = PersianDate.ToUtc(dayLocal);
            var to = PersianDate.ToUtc(dayLocal.AddDays(1));
            var oee = await CalculateManyAsync(machines, from, to, ct);
            var withData = oee.Values.Where(o => o.PlannedMinutes > 0 && o.TotalCount > 0).ToList();
            var avg = withData.Count == 0 ? 0 : Math.Round(withData.Average(o => o.Oee), 1);
            points.Add(new TrendPointDto(from, dayLocal.ToShamsi(false)[5..], avg, null, 85));
        }
        return points;
    }
}
