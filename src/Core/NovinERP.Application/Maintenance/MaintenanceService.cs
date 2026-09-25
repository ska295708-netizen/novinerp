using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.Maintenance;
using NovinERP.Domain.Production;

namespace NovinERP.Application.Maintenance;

/// <summary>
/// نگهداری و تعمیرات (CMMS): تولید خودکار PM بر اساس تقویم، ساعت کارکرد، تعداد سیکل یا وضعیت سنسور؛
/// ثبت خرابی، شاخص‌های MTBF/MTTR و هزینه.
/// </summary>
public sealed class MaintenanceService(IAppDbContext db, NumberingService numbering, ICurrentUser user,
    NotificationService notifications, IIntegrationEventPublisher events, ILiveNotifier live)
{
    public async Task<OperationResult> CreateRequestAsync(MaintenanceRequestDto r, CancellationToken ct = default)
    {
        var machine = await db.Machines.FindAsync([r.MachineId], ct) ?? throw new NotFoundException("ماشین", r.MachineId);
        var order = new MaintenanceOrder
        {
            Number = await numbering.NextAsync("Maintenance", ct),
            Title = r.Title,
            MachineId = machine.Id,
            Type = EnumExtensions.ParseEnum(r.Type, MaintenanceType.Corrective),
            Priority = EnumExtensions.ParseEnum(r.Priority, Priority.High),
            ProblemDescription = r.Description,
            MachineStopped = r.MachineStopped,
            ReportedBy = user.UserName,
            SiteId = machine.SiteId,
            CreatedBy = user.UserName
        };
        db.MaintenanceOrders.Add(order);

        if (r.MachineStopped)
        {
            machine.State = MachineState.Maintenance;
            machine.StateSince = DateTime.UtcNow;
            var reason = await db.DowntimeReasons.Where(d => d.Category == DowntimeCategory.Mechanical).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(ct);
            db.DowntimeEvents.Add(new DowntimeEvent
            {
                MachineId = machine.Id, StartTime = DateTime.UtcNow, ReasonId = reason, Source = "Maintenance",
                Remarks = $"دستور تعمیرات {order.Number}", SiteId = machine.SiteId
            });
        }
        await db.SaveChangesAsync(ct);
        await notifications.NotifyAsync($"درخواست تعمیر: {machine.Name}", r.Title, NotificationLevel.Warning, "/maintenance", role: SystemRoles.MaintenanceTech, ct: ct);
        await events.PublishAsync(nameof(WebhookEvent.MaintenanceCreated), new { order.Number, order.Title, Machine = machine.Code, Priority = order.Priority.ToString() }, ct);
        if (r.MachineStopped)
            await live.MachineStateAsync(new MachineStateChangedDto(machine.Id, machine.State.ToString(), machine.State.Title(), machine.StateSince!.Value, machine.TotalCount));
        return OperationResult.Ok($"دستور تعمیرات {order.Number} ثبت شد.", order.Id);
    }

    public async Task<OperationResult> ChangeStatusAsync(Guid id, string action, string? workPerformed = null, string? cause = null, CancellationToken ct = default)
    {
        var o = await db.MaintenanceOrders.FindAsync([id], ct) ?? throw new NotFoundException("دستور تعمیرات", id);
        var machine = await db.Machines.FindAsync([o.MachineId], ct);
        switch (action)
        {
            case "start":
                o.Status = CaseStatus.InProgress;
                o.StartedAt ??= DateTime.UtcNow;
                if (machine is not null && o.MachineStopped) { machine.State = MachineState.Maintenance; machine.StateSince = DateTime.UtcNow; }
                break;
            case "complete":
                o.Status = CaseStatus.Closed;
                o.StartedAt ??= o.RequestedAt;
                o.CompletedAt = DateTime.UtcNow;
                o.WorkPerformed = workPerformed ?? o.WorkPerformed;
                o.FailureCause = cause ?? o.FailureCause;
                var usage = await db.SparePartUsages.Where(s => s.MaintenanceOrderId == o.Id).ToListAsync(ct);
                o.PartsCost = usage.Sum(u => u.Quantity * u.UnitCost);
                if (o.PlanId.HasValue)
                {
                    var plan = await db.MaintenancePlans.FindAsync([o.PlanId.Value], ct);
                    if (plan is not null && machine is not null)
                    {
                        plan.LastPerformedAt = DateTime.UtcNow;
                        plan.LastPerformedCounter = plan.Trigger switch
                        {
                            MaintenanceTrigger.RunHours => machine.RunHours,
                            MaintenanceTrigger.Cycles => machine.CycleCount,
                            _ => 0
                        };
                        plan.NextDueAt = plan.Trigger == MaintenanceTrigger.Calendar ? DateTime.UtcNow.AddDays(plan.Interval) : null;
                    }
                }
                if (machine is not null)
                {
                    var open = await db.DowntimeEvents.Where(d => d.MachineId == machine.Id && d.EndTime == null).ToListAsync(ct);
                    foreach (var d in open) d.EndTime = DateTime.UtcNow;
                    if (machine.State is MachineState.Maintenance or MachineState.Down)
                    {
                        machine.State = MachineState.Idle;
                        machine.StateSince = DateTime.UtcNow;
                    }
                }
                break;
            case "cancel":
                o.Status = CaseStatus.Cancelled;
                break;
            default:
                throw new BusinessException("عملیات نامعتبر.");
        }
        o.ModifiedBy = user.UserName;
        await db.SaveChangesAsync(ct);
        if (machine is not null)
            await live.MachineStateAsync(new MachineStateChangedDto(machine.Id, machine.State.ToString(), machine.State.Title(), machine.StateSince ?? DateTime.UtcNow, machine.TotalCount));
        return OperationResult.Ok($"دستور تعمیرات {o.Number}: {o.Status.Title()}");
    }

    /// <summary>بررسی برنامه‌های PM و ایجاد دستور کار برای موارد سررسیدشده (اجرا توسط سرویس پس‌زمینه).</summary>
    public async Task<int> GeneratePreventiveOrdersAsync(CancellationToken ct = default)
    {
        var plans = await db.MaintenancePlans.Include(p => p.Machine).Where(p => p.IsActive).ToListAsync(ct);
        var openPlanIds = await db.MaintenanceOrders
            .Where(o => o.PlanId != null && (o.Status == CaseStatus.Open || o.Status == CaseStatus.InProgress))
            .Select(o => o.PlanId!.Value).ToListAsync(ct);
        var created = 0;
        foreach (var p in plans.Where(p => !openPlanIds.Contains(p.Id) && p.Machine is not null))
        {
            var due = p.Trigger switch
            {
                MaintenanceTrigger.Calendar => (p.NextDueAt ?? (p.LastPerformedAt ?? p.CreatedAt).AddDays(p.Interval)) <= DateTime.UtcNow.AddDays(p.LeadDays),
                MaintenanceTrigger.RunHours => p.Machine!.RunHours - p.LastPerformedCounter >= p.Interval * 0.95,
                MaintenanceTrigger.Cycles => p.Machine!.CycleCount - p.LastPerformedCounter >= p.Interval * 0.95,
                MaintenanceTrigger.Condition => p.ConditionTagId.HasValue && p.ConditionThreshold.HasValue &&
                    await db.DeviceTags.Where(t => t.Id == p.ConditionTagId).Select(t => t.LastValue).FirstOrDefaultAsync(ct) >= p.ConditionThreshold,
                _ => false
            };
            if (!due) continue;
            db.MaintenanceOrders.Add(new MaintenanceOrder
            {
                Number = await numbering.NextAsync("Maintenance", ct),
                Title = p.Name,
                MachineId = p.MachineId,
                PlanId = p.Id,
                Type = p.Type,
                Priority = p.Priority,
                ScheduledAt = p.NextDueAt ?? DateTime.UtcNow,
                Checklist = p.Checklist,
                ReportedBy = "سیستم PM",
                SiteId = p.Machine!.SiteId
            });
            p.NextDueAt ??= DateTime.UtcNow;
            created++;
        }
        if (created > 0)
        {
            await db.SaveChangesAsync(ct);
            await notifications.NotifyAsync("نگهداری پیشگیرانه", $"{created} دستور کار PM جدید ایجاد شد.", NotificationLevel.Info, "/maintenance", role: SystemRoles.MaintenanceTech, ct: ct);
        }
        return created;
    }

    public async Task<List<MaintenanceKpiDto>> GetKpisAsync(DateTime from, DateTime to, CancellationToken ct = default)
    {
        var machines = await db.Machines.AsNoTracking().Where(m => m.IsActive).ToListAsync(ct);
        var orders = await db.MaintenanceOrders.AsNoTracking().Where(o => o.RequestedAt >= from && o.RequestedAt <= to).ToListAsync(ct);
        var openOrders = await db.MaintenanceOrders.AsNoTracking().Where(o => o.Status == CaseStatus.Open || o.Status == CaseStatus.InProgress)
            .GroupBy(o => o.MachineId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var overdue = await db.MaintenancePlans.AsNoTracking().Where(p => p.IsActive && p.NextDueAt != null && p.NextDueAt < DateTime.UtcNow)
            .GroupBy(p => p.MachineId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var periodHours = Math.Max(1, (to - from).TotalHours);

        return machines.Select(m =>
        {
            var failures = orders.Where(o => o.MachineId == m.Id && o.Type is MaintenanceType.Corrective or MaintenanceType.Emergency).ToList();
            var repairHours = failures.Where(f => f.DowntimeMinutes.HasValue).Sum(f => f.DowntimeMinutes!.Value) / 60.0;
            var mtbf = failures.Count == 0 ? periodHours : (periodHours - repairHours) / failures.Count;
            var mttr = failures.Count == 0 ? 0 : repairHours / failures.Count;
            var availability = mtbf + mttr <= 0 ? 100 : mtbf / (mtbf + mttr) * 100;
            return new MaintenanceKpiDto(m.Id, m.Name, Math.Round(mtbf, 1), Math.Round(mttr, 2), failures.Count, Math.Round(availability, 1),
                orders.Where(o => o.MachineId == m.Id).Sum(o => o.LaborCost + o.PartsCost + o.ExternalCost),
                openOrders.GetValueOrDefault(m.Id), overdue.GetValueOrDefault(m.Id));
        }).OrderBy(k => k.MtbfHours).ToList();
    }
}
