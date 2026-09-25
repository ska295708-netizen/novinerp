using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.IIoT;

namespace NovinERP.Application.IIoT;

public sealed class AlarmService(IAppDbContext db, ICurrentUser user, ILiveNotifier live)
{
    public async Task<List<AlarmDto>> ListAsync(bool activeOnly, Guid? machineId = null, int take = 200, CancellationToken ct = default)
    {
        var q = db.Alarms.AsNoTracking().AsQueryable();
        if (activeOnly) q = q.Where(a => a.State != AlarmState.Cleared || a.AcknowledgedAt == null);
        if (machineId.HasValue) q = q.Where(a => a.MachineId == machineId);
        var list = await q.OrderByDescending(a => a.RaisedAt).Take(take).ToListAsync(ct);
        return await ToDtosAsync(list, ct);
    }

    public async Task<List<AlarmDto>> ToDtosAsync(IReadOnlyList<Alarm> list, CancellationToken ct = default)
    {
        var machineIds = list.Where(a => a.MachineId.HasValue).Select(a => a.MachineId!.Value).Distinct().ToList();
        var tagIds = list.Where(a => a.TagId.HasValue).Select(a => a.TagId!.Value).Distinct().ToList();
        var machines = await db.Machines.AsNoTracking().Where(m => machineIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.Name, ct);
        var tags = await db.DeviceTags.AsNoTracking().Where(t => tagIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.DisplayName ?? t.Name, ct);
        return list.Select(a => ToDto(a, a.MachineId.HasValue ? machines.GetValueOrDefault(a.MachineId.Value) : null,
            a.TagId.HasValue ? tags.GetValueOrDefault(a.TagId.Value) : null)).ToList();
    }

    public static AlarmDto ToDto(Alarm a, string? machine, string? tag) => new(a.Id, a.Message, a.Severity.ToString(), a.Severity.Title(),
        a.State.ToString(), a.RaisedAt, a.AcknowledgedAt, a.AcknowledgedBy, a.ClearedAt, a.Value, a.MachineId, machine, tag);

    public async Task AcknowledgeAsync(Guid id, string? comment, CancellationToken ct = default)
    {
        var a = await db.Alarms.FindAsync([id], ct) ?? throw new NotFoundException("آلارم", id);
        if (a.AcknowledgedAt.HasValue) return;
        a.AcknowledgedAt = DateTime.UtcNow;
        a.AcknowledgedBy = user.UserName;
        a.Comment = comment;
        if (a.State == AlarmState.Active) a.State = AlarmState.Acknowledged;
        await db.SaveChangesAsync(ct);
        await live.AlarmChangedAsync((await ToDtosAsync([a], ct))[0]);
    }

    public async Task<int> AcknowledgeAllAsync(CancellationToken ct = default)
    {
        var list = await db.Alarms.Where(a => a.AcknowledgedAt == null).ToListAsync(ct);
        foreach (var a in list)
        {
            a.AcknowledgedAt = DateTime.UtcNow;
            a.AcknowledgedBy = user.UserName;
            if (a.State == AlarmState.Active) a.State = AlarmState.Acknowledged;
        }
        await db.SaveChangesAsync(ct);
        return list.Count;
    }
}
