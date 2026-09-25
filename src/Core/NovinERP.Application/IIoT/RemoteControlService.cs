using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.IIoT;
using NovinERP.Domain.Platform;

namespace NovinERP.Application.IIoT;

/// <summary>
/// کنترل از راه دور تجهیزات با لایه‌های ایمنی صنعتی:
/// مجوز نقش‌محور، محدوده مجاز مقدار، اینترلاک ایمنی مبتنی بر تگ، تأیید دو نفره (Four-eyes)،
/// انقضای درخواست، ثبت کامل ممیزی و بازخورد بلادرنگ وضعیت اجرا.
/// </summary>
public sealed class RemoteControlService(IAppDbContext db, ICurrentUser user, IDeviceGateway gateway, ILiveNotifier live,
    NotificationService notifications, ILogger<RemoteControlService> logger)
{
    private static readonly TimeSpan ApprovalTimeout = TimeSpan.FromMinutes(15);

    public async Task<List<RemoteCommandDto>> ListCommandsAsync(Guid? machineId, CancellationToken ct = default)
    {
        var q = from c in db.RemoteCommands.AsNoTracking()
                join d in db.Devices.AsNoTracking() on c.DeviceId equals d.Id
                where c.IsEnabled && d.AllowRemoteControl
                select new { c, d };
        if (machineId.HasValue) q = q.Where(x => x.d.MachineId == machineId);
        var list = await q.ToListAsync(ct);

        var tagIds = list.SelectMany(x => new[] { x.c.TagId, x.c.InterlockTagId }).Where(i => i.HasValue).Select(i => i!.Value).Distinct().ToList();
        var tags = await db.DeviceTags.AsNoTracking().Where(t => tagIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var machineIds = list.Where(x => x.d.MachineId.HasValue).Select(x => x.d.MachineId!.Value).Distinct().ToList();
        var machines = await db.Machines.AsNoTracking().Where(m => machineIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.Name, ct);

        return list.Where(x => x.c.RequiredPermission is null || user.HasPermission(x.c.RequiredPermission))
            .OrderBy(x => x.d.Name).ThenBy(x => x.c.Name)
            .Select(x =>
            {
                var (ok, msg) = CheckInterlock(x.c, x.c.InterlockTagId.HasValue ? tags.GetValueOrDefault(x.c.InterlockTagId.Value) : null);
                return new RemoteCommandDto(x.c.Id, x.c.Name, x.d.Id, x.d.Name, x.c.Kind.ToString(), x.c.Kind.Title(),
                    x.c.TagId, x.c.TagId.HasValue ? tags.GetValueOrDefault(x.c.TagId.Value)?.Name : null, x.c.Value,
                    x.c.MinValue, x.c.MaxValue, x.c.RequiresApproval, x.c.RequiresConfirmation, ok, msg, x.c.Icon, x.c.Color,
                    x.d.MachineId.HasValue ? machines.GetValueOrDefault(x.d.MachineId.Value) : null);
            }).ToList();
    }

    private static (bool Ok, string? Message) CheckInterlock(RemoteCommand c, DeviceTag? interlock)
    {
        if (c.InterlockTagId is null) return (true, null);
        if (interlock is null) return (false, "تگ اینترلاک یافت نشد");
        if (!interlock.LastQualityGood || interlock.LastValueAt is null || interlock.LastValueAt < DateTime.UtcNow.AddMinutes(-2))
            return (false, $"داده اینترلاک «{interlock.DisplayName ?? interlock.Name}» معتبر نیست");
        if (c.InterlockValue.HasValue && Math.Abs((interlock.LastValue ?? double.NaN) - c.InterlockValue.Value) > 1e-6)
            return (false, $"شرط ایمنی برقرار نیست: {interlock.DisplayName ?? interlock.Name} = {interlock.LastValue}");
        return (true, null);
    }

    public async Task<CommandExecutionDto> ExecuteAsync(ExecuteCommandRequest r, CancellationToken ct = default)
    {
        RemoteCommand? cmd = null;
        Device device;
        DeviceTag? tag;
        RemoteCommandKind kind;
        string? value;

        if (r.CommandId.HasValue)
        {
            cmd = await db.RemoteCommands.FirstOrDefaultAsync(c => c.Id == r.CommandId && c.IsEnabled, ct) ?? throw new NotFoundException("فرمان", r.CommandId);
            if (cmd.RequiredPermission is not null && !user.HasPermission(cmd.RequiredPermission)) throw new ForbiddenException();
            device = await db.Devices.FindAsync([cmd.DeviceId], ct) ?? throw new NotFoundException("دستگاه", cmd.DeviceId);
            tag = cmd.TagId.HasValue ? await db.DeviceTags.FindAsync([cmd.TagId.Value], ct) : null;
            kind = cmd.Kind;
            value = string.IsNullOrWhiteSpace(r.Value) ? cmd.Value : r.Value;
        }
        else
        {
            // نوشتن مستقیم روی تگ (نیازمند مجوز پیکربندی)
            if (!user.HasPermission(Permissions.RemoteControl.Configure)) throw new ForbiddenException("نوشتن مستقیم تگ فقط برای مهندسین کنترل مجاز است.");
            device = await db.Devices.FindAsync([r.DeviceId ?? Guid.Empty], ct) ?? throw new NotFoundException("دستگاه", r.DeviceId ?? Guid.Empty);
            tag = await db.DeviceTags.FirstOrDefaultAsync(t => t.Id == r.TagId && t.DeviceId == device.Id, ct) ?? throw new NotFoundException("تگ", r.TagId ?? Guid.Empty);
            kind = EnumExtensions.ParseEnum(r.Kind, RemoteCommandKind.WriteTag);
            value = r.Value;
        }

        // توقف اضطراری مجوز مستقل دارد تا اپراتورها بدون مجوز کامل اجرای فرمان هم بتوانند ماشین را متوقف کنند
        if (kind == RemoteCommandKind.EmergencyStop)
        {
            if (!user.HasPermission(Permissions.RemoteControl.EmergencyStop)) throw new ForbiddenException("مجوز توقف اضطراری را ندارید.");
        }
        else if (!user.HasPermission(Permissions.RemoteControl.Execute)) throw new ForbiddenException();
        if (!device.AllowRemoteControl) throw new BusinessException($"کنترل از راه دور برای دستگاه «{device.Name}» غیرفعال است.");
        if (tag is not null && !tag.IsWritable) throw new BusinessException($"تگ «{tag.Name}» قابل نوشتن نیست.");

        // اعتبارسنجی مقدار
        if (tag is not null && tag.DataType != TagDataType.String)
        {
            if (!double.TryParse((value ?? "").ToLatinDigits(), NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
                throw new BusinessException("مقدار عددی نامعتبر است.");
            var min = cmd?.MinValue ?? tag.MinValue;
            var max = cmd?.MaxValue ?? tag.MaxValue;
            if (min.HasValue && num < min || max.HasValue && num > max)
                throw new BusinessException($"مقدار {num} خارج از محدوده مجاز [{min} .. {max}] است.");
        }

        // اینترلاک ایمنی (توقف اضطراری هرگز مسدود نمی‌شود)
        if (cmd is not null && kind != RemoteCommandKind.EmergencyStop)
        {
            var interlock = cmd.InterlockTagId.HasValue ? await db.DeviceTags.FindAsync([cmd.InterlockTagId.Value], ct) : null;
            var (ok, msg) = CheckInterlock(cmd, interlock);
            if (!ok) throw new BusinessException("اجرای فرمان به دلیل اینترلاک ایمنی مسدود شد: " + msg);
        }

        var exec = new RemoteCommandExecution
        {
            CommandId = cmd?.Id,
            DeviceId = device.Id,
            TagId = tag?.Id,
            Kind = kind,
            Value = value,
            RequestedBy = user.UserName,
            ClientInfo = user.IpAddress,
            Reason = r.Reason,
            Status = cmd?.RequiresApproval == true && kind != RemoteCommandKind.EmergencyStop
                ? RemoteCommandStatus.PendingApproval
                : RemoteCommandStatus.Approved
        };
        db.RemoteCommandExecutions.Add(exec);
        db.AuditLogs.Add(new AuditLog
        {
            UserName = user.UserName, Action = "RemoteCommand", EntityName = nameof(Device), EntityId = device.Id.ToString(),
            Changes = $"{{\"command\":\"{cmd?.Name ?? kind.ToString()}\",\"value\":\"{value}\",\"reason\":\"{r.Reason}\"}}", IpAddress = user.IpAddress
        });
        await db.SaveChangesAsync(ct);

        if (exec.Status == RemoteCommandStatus.PendingApproval)
        {
            await notifications.NotifyAsync("فرمان در انتظار تأیید", $"{user.UserName}: {cmd!.Name} روی {device.Name} (مقدار {value})",
                NotificationLevel.Warning, "/remote", role: SystemRoles.Supervisor, ct: ct);
            return await ToDtoAsync(exec, ct);
        }

        await DispatchAsync(exec, device, tag, ct);
        return await ToDtoAsync(exec, ct);
    }

    public async Task<CommandExecutionDto> DecideAsync(Guid executionId, bool approve, CancellationToken ct = default)
    {
        if (!user.HasPermission(Permissions.RemoteControl.Approve)) throw new ForbiddenException();
        var exec = await db.RemoteCommandExecutions.FindAsync([executionId], ct) ?? throw new NotFoundException("درخواست فرمان", executionId);
        if (exec.Status != RemoteCommandStatus.PendingApproval) throw new BusinessException("این درخواست در انتظار تأیید نیست.");
        // درخواست‌کننده فقط می‌تواند درخواست خود را پس بگیرد (رد)، نه تأیید
        if (approve && string.Equals(exec.RequestedBy, user.UserName, StringComparison.OrdinalIgnoreCase))
            throw new BusinessException("درخواست‌کننده نمی‌تواند فرمان خود را تأیید کند (اصل چهار چشم).");
        if (DateTime.UtcNow - exec.RequestedAt > ApprovalTimeout)
        {
            exec.Status = RemoteCommandStatus.Expired;
            await db.SaveChangesAsync(ct);
            throw new BusinessException("مهلت تأیید این فرمان به پایان رسیده است.");
        }
        exec.ApprovedBy = user.UserName;
        exec.ApprovedAt = DateTime.UtcNow;
        exec.Status = approve ? RemoteCommandStatus.Approved : RemoteCommandStatus.Rejected;
        await db.SaveChangesAsync(ct);

        if (approve)
        {
            var device = await db.Devices.FindAsync([exec.DeviceId], ct) ?? throw new NotFoundException("دستگاه", exec.DeviceId);
            var tag = exec.TagId.HasValue ? await db.DeviceTags.FindAsync([exec.TagId.Value], ct) : null;
            await DispatchAsync(exec, device, tag, ct);
        }
        else
        {
            await live.CommandStatusAsync(new CommandStatusDto(exec.Id, exec.Status.ToString(), exec.Status.Title(), "رد شد"));
        }
        return await ToDtoAsync(exec, ct);
    }

    private async Task DispatchAsync(RemoteCommandExecution exec, Device device, DeviceTag? tag, CancellationToken ct)
    {
        exec.Status = RemoteCommandStatus.Sent;
        await live.CommandStatusAsync(new CommandStatusDto(exec.Id, exec.Status.ToString(), exec.Status.Title(), null));
        try
        {
            bool ok;
            if (tag is null)
            {
                // فرمان‌های بدون تگ: روی تگ فرمان دستگاه نوشته می‌شود
                var cmdTag = await db.DeviceTags.FirstOrDefaultAsync(t => t.DeviceId == device.Id && t.Purpose == TagPurpose.Command && t.IsWritable, ct)
                             ?? throw new BusinessException("تگ فرمان برای این دستگاه تعریف نشده است.");
                var code = exec.Kind switch
                {
                    RemoteCommandKind.Start => 1, RemoteCommandKind.Stop => 2, RemoteCommandKind.EmergencyStop => 99,
                    RemoteCommandKind.ResetFault => 3, _ => double.TryParse(exec.Value, CultureInfo.InvariantCulture, out var v) ? v : 0
                };
                ok = await gateway.WriteTagAsync(device.Id, cmdTag.Id, code, ct);
            }
            else if (exec.Kind == RemoteCommandKind.Pulse)
            {
                ok = await gateway.WriteTagAsync(device.Id, tag.Id, 1, ct);
                var pulse = exec.CommandId.HasValue ? await db.RemoteCommands.Where(c => c.Id == exec.CommandId).Select(c => c.PulseMs).FirstAsync(ct) : 500;
                await Task.Delay(Math.Clamp(pulse, 50, 10_000), ct);
                ok &= await gateway.WriteTagAsync(device.Id, tag.Id, 0, ct);
            }
            else if (exec.Kind == RemoteCommandKind.LoadRecipe)
            {
                var recipe = await db.Recipes.Include(x => x.Parameters).FirstOrDefaultAsync(x => x.DeviceId == device.Id && x.Code == exec.Value, ct)
                             ?? throw new BusinessException($"Recipe «{exec.Value}» یافت نشد.");
                ok = true;
                foreach (var p in recipe.Parameters) ok &= await gateway.WriteTagAsync(device.Id, p.TagId, p.Value, ct);
            }
            else if (tag.DataType == TagDataType.String)
            {
                ok = await gateway.WriteTagAsync(device.Id, tag.Id, exec.Value ?? "", ct);
            }
            else
            {
                var v = double.Parse((exec.Value ?? "0").ToLatinDigits(), CultureInfo.InvariantCulture);
                ok = await gateway.WriteTagAsync(device.Id, tag.Id, v, ct);
            }
            exec.Status = ok ? RemoteCommandStatus.Succeeded : RemoteCommandStatus.Failed;
            exec.Result = ok ? "با موفقیت اجرا شد" : "دستگاه فرمان را نپذیرفت یا در دسترس نیست";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Remote command {Id} failed", exec.Id);
            exec.Status = RemoteCommandStatus.Failed;
            exec.Result = ex.Message.Length > 480 ? ex.Message[..480] : ex.Message;
        }
        exec.ExecutedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await live.CommandStatusAsync(new CommandStatusDto(exec.Id, exec.Status.ToString(), exec.Status.Title(), exec.Result));
    }

    public async Task<List<CommandExecutionDto>> GetLogAsync(int take = 200, CancellationToken ct = default)
    {
        var list = await db.RemoteCommandExecutions.AsNoTracking().OrderByDescending(e => e.RequestedAt).Take(take).ToListAsync(ct);
        var result = new List<CommandExecutionDto>();
        var devices = await db.Devices.AsNoTracking().ToDictionaryAsync(d => d.Id, d => d.Name, ct);
        var cmds = await db.RemoteCommands.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        foreach (var e in list)
            result.Add(ToDto(e, e.CommandId.HasValue ? cmds.GetValueOrDefault(e.CommandId.Value) : null, devices.GetValueOrDefault(e.DeviceId) ?? ""));
        return result;
    }

    private async Task<CommandExecutionDto> ToDtoAsync(RemoteCommandExecution e, CancellationToken ct)
    {
        var device = await db.Devices.AsNoTracking().Where(d => d.Id == e.DeviceId).Select(d => d.Name).FirstOrDefaultAsync(ct) ?? "";
        var cmd = e.CommandId.HasValue ? await db.RemoteCommands.AsNoTracking().Where(c => c.Id == e.CommandId).Select(c => c.Name).FirstOrDefaultAsync(ct) : null;
        return ToDto(e, cmd, device);
    }

    private static CommandExecutionDto ToDto(RemoteCommandExecution e, string? cmd, string device) => new(
        e.Id, cmd, device, e.Kind.Title(), e.Value, e.Status.ToString(), e.Status.Title(), e.RequestedBy, e.RequestedAt,
        e.ApprovedBy, e.ExecutedAt, e.Result, e.Reason);
}
