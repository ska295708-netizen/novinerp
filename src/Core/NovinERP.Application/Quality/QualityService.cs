using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.Quality;

namespace NovinERP.Application.Quality;

/// <summary>
/// مدیریت کیفیت: ثبت بازرسی و اندازه‌گیری، تصمیم خودکار قبول/رد، ایجاد NCR،
/// و کنترل آماری فرایند (SPC) شامل نمودار X̄-R / I-MR، شاخص‌های Cp/Cpk/Pp/Ppk و قواعد Western Electric.
/// </summary>
public sealed class QualityService(IAppDbContext db, NumberingService numbering, ICurrentUser user, NotificationService notifications, IIntegrationEventPublisher events)
{
    // ضرایب نمودار کنترل برای اندازه زیرگروه n = 2..10
    private static readonly double[] A2 = [0, 0, 1.880, 1.023, 0.729, 0.577, 0.483, 0.419, 0.373, 0.337, 0.308];
    private static readonly double[] D3 = [0, 0, 0, 0, 0, 0, 0, 0.076, 0.136, 0.184, 0.223];
    private static readonly double[] D4 = [0, 0, 3.267, 2.574, 2.282, 2.114, 2.004, 1.924, 1.864, 1.816, 1.777];
    private static readonly double[] D2 = [0, 0, 1.128, 1.693, 2.059, 2.326, 2.534, 2.704, 2.847, 2.970, 3.078];

    public async Task<OperationResult> RecordInspectionAsync(RecordInspectionRequest r, CancellationToken ct = default)
    {
        var chars = await db.QualityCharacteristics.AsNoTracking()
            .Where(c => r.Measurements.Select(m => m.CharacteristicId).Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);

        Inspection insp;
        if (r.InspectionId.HasValue)
        {
            insp = await db.Inspections.FindAsync([r.InspectionId.Value], ct) ?? throw new NotFoundException("بازرسی", r.InspectionId);
        }
        else
        {
            insp = new Inspection
            {
                Number = await numbering.NextAsync("Inspection", ct),
                InspectionPlanId = r.InspectionPlanId,
                Type = EnumExtensions.ParseEnum(r.Type, InspectionType.InProcess),
                ItemId = r.ItemId,
                WorkOrderId = r.WorkOrderId,
                LotId = r.LotId,
                Inspector = user.UserName,
                Notes = r.Notes,
                SiteId = user.SiteId,
                CreatedBy = user.UserName
            };
            db.Inspections.Add(insp);
        }
        insp.InspectedQty += r.InspectedQty;

        var lastSubgroup = await db.InspectionMeasurements.Where(m => m.InspectionId == insp.Id).MaxAsync(m => (int?)m.Subgroup, ct) ?? 0;
        var subgroup = lastSubgroup + 1;
        var failed = 0;
        var sample = 0;
        foreach (var m in r.Measurements)
        {
            chars.TryGetValue(m.CharacteristicId, out var ch);
            var passed = m.Passed ?? (m.Value.HasValue && ch is not null ? ch.IsInSpec(m.Value.Value) : true);
            if (!passed) failed++;
            db.InspectionMeasurements.Add(new InspectionMeasurement
            {
                InspectionId = insp.Id, CharacteristicId = m.CharacteristicId, Value = m.Value, Passed = passed,
                SampleNo = ++sample, Subgroup = subgroup, MachineId = r.MachineId
            });
        }

        if (failed > 0)
        {
            insp.RejectedQty += Math.Min(r.InspectedQty, failed);
            insp.Result = InspectionResult.Failed;
        }
        else if (insp.Result == InspectionResult.Pending)
        {
            insp.Result = InspectionResult.Passed;
        }

        // بلوکه کردن بچ مردود و ایجاد NCR
        string message = insp.Result == InspectionResult.Failed ? "بازرسی مردود شد" : "بازرسی قبول شد";
        if (insp.Result == InspectionResult.Failed)
        {
            if (r.LotId.HasValue)
            {
                var lot = await db.Lots.FindAsync([r.LotId.Value], ct);
                if (lot is not null) { lot.IsBlocked = true; lot.QualityStatus = InspectionResult.Failed; }
            }
            var failedNames = r.Measurements.Where(m => chars.ContainsKey(m.CharacteristicId) && m.Value.HasValue && !chars[m.CharacteristicId].IsInSpec(m.Value.Value))
                .Select(m => $"{chars[m.CharacteristicId].Name}={m.Value}").ToList();
            var ncr = new NonConformance
            {
                Number = await numbering.NextAsync("Ncr", ct),
                Title = $"عدم انطباق در بازرسی {insp.Number}",
                ItemId = r.ItemId, LotId = r.LotId, WorkOrderId = r.WorkOrderId, InspectionId = insp.Id,
                Quantity = insp.RejectedQty,
                Severity = chars.Values.Any(c => c.IsCritical) ? Severity.Critical : Severity.Major,
                DefectDescription = failedNames.Count > 0 ? "خارج از حدود: " + string.Join("، ", failedNames) : "مشخصه وصفی مردود",
                CreatedBy = user.UserName, SiteId = user.SiteId
            };
            db.NonConformances.Add(ncr);
            message += $" و گزارش عدم انطباق {ncr.Number} ایجاد شد.";
            await db.SaveChangesAsync(ct);
            await notifications.NotifyAsync("عدم انطباق کیفی", ncr.DefectDescription, NotificationLevel.Warning, $"/data/ncrs", role: SystemRoles.QualityInspector, ct: ct);
            await events.PublishAsync(nameof(WebhookEvent.NcrCreated), new { ncr.Number, ncr.Title, ncr.Quantity, Severity = ncr.Severity.ToString() }, ct);
        }
        else
        {
            await db.SaveChangesAsync(ct);
        }
        return new OperationResult(true, message, insp.Id);
    }

    public async Task<SpcResultDto> GetSpcAsync(Guid characteristicId, int maxSubgroups = 50, DateTime? from = null, CancellationToken ct = default)
    {
        var ch = await db.QualityCharacteristics.AsNoTracking().FirstOrDefaultAsync(c => c.Id == characteristicId, ct)
                 ?? throw new NotFoundException("مشخصه کیفی", characteristicId);
        var q = db.InspectionMeasurements.AsNoTracking().Where(m => m.CharacteristicId == characteristicId && m.Value != null);
        if (from.HasValue) q = q.Where(m => m.MeasuredAt >= from);
        var data = await q.OrderByDescending(m => m.MeasuredAt).Take(maxSubgroups * 10).ToListAsync(ct);
        data.Reverse();

        var groups = data.GroupBy(m => (m.InspectionId, m.Subgroup))
            .Select(g => (Time: g.Min(x => x.MeasuredAt), Values: g.Select(x => x.Value!.Value).ToList()))
            .OrderBy(g => g.Time).TakeLast(maxSubgroups).ToList();

        return Compute(ch, groups);
    }

    public static SpcResultDto Compute(QualityCharacteristic ch, IReadOnlyList<(DateTime Time, List<double> Values)> groups)
    {
        var all = groups.SelectMany(g => g.Values).ToList();
        if (all.Count == 0)
            return new SpcResultDto(ch.Id, ch.Name, ch.Unit, ch.Lsl, ch.Usl, ch.Nominal, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, [], []);

        var n = (int)Math.Round(groups.Average(g => g.Values.Count));
        var individuals = n <= 1;
        List<(DateTime Time, double Mean, double Range)> pts;
        if (individuals)
        {
            // نمودار I-MR: دامنه متحرک بین مقادیر متوالی
            pts = [];
            for (var i = 0; i < groups.Count; i++)
            {
                var v = groups[i].Values[0];
                var mr = i == 0 ? 0 : Math.Abs(v - groups[i - 1].Values[0]);
                pts.Add((groups[i].Time, v, mr));
            }
            n = 2;
        }
        else
        {
            n = Math.Clamp(n, 2, 10);
            pts = groups.Select(g => (g.Time, g.Values.Average(), g.Values.Max() - g.Values.Min())).ToList();
        }

        var grandMean = pts.Average(p => p.Mean);
        var rBar = individuals ? (pts.Count > 1 ? pts.Skip(1).Average(p => p.Range) : 0) : pts.Average(p => p.Range);
        var sigmaWithin = rBar / D2[n];
        double ucl, lcl;
        if (individuals)
        {
            ucl = grandMean + 2.66 * rBar;
            lcl = grandMean - 2.66 * rBar;
        }
        else
        {
            ucl = grandMean + A2[n] * rBar;
            lcl = grandMean - A2[n] * rBar;
        }
        var uclR = D4[n] * rBar;
        var lclR = D3[n] * rBar;

        var mean = all.Average();
        var stdOverall = all.Count > 1 ? Math.Sqrt(all.Sum(v => (v - mean) * (v - mean)) / (all.Count - 1)) : 0;

        double Cp(double sigma) => ch.Usl.HasValue && ch.Lsl.HasValue && sigma > 0 ? (ch.Usl.Value - ch.Lsl.Value) / (6 * sigma) : 0;
        double Cpk(double sigma, double mu)
        {
            if (sigma <= 0) return 0;
            var list = new List<double>();
            if (ch.Usl.HasValue) list.Add((ch.Usl.Value - mu) / (3 * sigma));
            if (ch.Lsl.HasValue) list.Add((mu - ch.Lsl.Value) / (3 * sigma));
            return list.Count == 0 ? 0 : list.Min();
        }

        // قواعد Western Electric / Nelson
        var points = new List<SpcPointDto>();
        var sigmaMean = individuals ? sigmaWithin : sigmaWithin / Math.Sqrt(n);
        for (var i = 0; i < pts.Count; i++)
        {
            string? rule = null;
            var p = pts[i];
            if (p.Mean > ucl || p.Mean < lcl) rule = "۱: خارج از حدود کنترل";
            else if (i >= 8 && Enumerable.Range(i - 8, 9).All(k => pts[k].Mean > grandMean)) rule = "۲: ۹ نقطه متوالی بالای خط مرکزی";
            else if (i >= 8 && Enumerable.Range(i - 8, 9).All(k => pts[k].Mean < grandMean)) rule = "۲: ۹ نقطه متوالی پایین خط مرکزی";
            else if (i >= 5 && Enumerable.Range(i - 4, 5).All(k => pts[k].Mean > pts[k - 1].Mean)) rule = "۳: ۶ نقطه صعودی";
            else if (i >= 5 && Enumerable.Range(i - 4, 5).All(k => pts[k].Mean < pts[k - 1].Mean)) rule = "۳: ۶ نقطه نزولی";
            else if (i >= 2 && sigmaMean > 0 && Enumerable.Range(i - 2, 3).Count(k => Math.Abs(pts[k].Mean - grandMean) > 2 * sigmaMean) >= 2)
                rule = "۵: ۲ از ۳ نقطه فراتر از ۲σ";
            if (!individuals && (p.Range > uclR || p.Range < lclR) && rule is null) rule = "دامنه خارج از کنترل";
            points.Add(new SpcPointDto(i + 1, p.Time, Math.Round(p.Mean, 4), Math.Round(p.Range, 4), rule is not null, rule));
        }

        // هیستوگرام
        var bins = new List<HistogramBinDto>();
        var min = all.Min();
        var max = all.Max();
        if (ch.Lsl.HasValue) min = Math.Min(min, ch.Lsl.Value);
        if (ch.Usl.HasValue) max = Math.Max(max, ch.Usl.Value);
        const int binCount = 12;
        var width = (max - min) / binCount;
        if (width <= 0) width = 1;
        for (var b = 0; b < binCount; b++)
        {
            var lo = min + b * width;
            var hi = lo + width;
            bins.Add(new HistogramBinDto(Math.Round(lo, 4), Math.Round(hi, 4),
                all.Count(v => v >= lo && (b == binCount - 1 ? v <= hi : v < hi))));
        }

        return new SpcResultDto(ch.Id, ch.Name, ch.Unit, ch.Lsl, ch.Usl, ch.Nominal,
            Math.Round(grandMean, 4), Math.Round(rBar, 4), Math.Round(stdOverall, 5),
            Math.Round(ucl, 4), Math.Round(lcl, 4), Math.Round(uclR, 4), Math.Round(lclR, 4),
            Math.Round(Cp(sigmaWithin), 3), Math.Round(Cpk(sigmaWithin, grandMean), 3),
            Math.Round(Cp(stdOverall), 3), Math.Round(Cpk(stdOverall, mean), 3),
            all.Count, points, bins);
    }
}
