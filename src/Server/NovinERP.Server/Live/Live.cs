using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using NovinERP.Application.Abstractions;
using NovinERP.Contracts;

namespace NovinERP.Server.Live;

/// <summary>هاب بلادرنگ برای کلاینت‌های دسکتاپ، اندروید و سیستم‌های SCADA/BI.</summary>
[Authorize]
public sealed class LiveHubEndpoint : Hub
{
    public Task SubscribeMachine(Guid machineId) => Groups.AddToGroupAsync(Context.ConnectionId, LiveHub.MachineGroup(machineId));
    public Task UnsubscribeMachine(Guid machineId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, LiveHub.MachineGroup(machineId));
    public Task SubscribeAllTelemetry() => Groups.AddToGroupAsync(Context.ConnectionId, LiveHub.TelemetryGroup);

    public override async Task OnConnectedAsync()
    {
        if (Context.UserIdentifier is { } uid) await Groups.AddToGroupAsync(Context.ConnectionId, "user:" + uid);
        await base.OnConnectedAsync();
    }
}

/// <summary>گذرگاه رویداد درون‌فرایندی برای مؤلفه‌های Blazor Server (بدون سربار شبکه).</summary>
public sealed class LiveEventBus
{
    public event Action<IReadOnlyList<TelemetryDto>>? Telemetry;
    public event Action<MachineStateChangedDto>? MachineState;
    public event Action<AlarmDto>? AlarmRaised;
    public event Action<AlarmDto>? AlarmChanged;
    public event Action<NotificationDto, Guid?>? Notification;
    public event Action<WorkOrderChangedDto>? WorkOrderChanged;
    public event Action<CommandStatusDto>? CommandStatus;
    public event Action<DeviceStatusDto>? DeviceStatus;

    public void OnTelemetry(IReadOnlyList<TelemetryDto> v) => Safe(() => Telemetry?.Invoke(v));
    public void OnMachineState(MachineStateChangedDto v) => Safe(() => MachineState?.Invoke(v));
    public void OnAlarmRaised(AlarmDto v) => Safe(() => AlarmRaised?.Invoke(v));
    public void OnAlarmChanged(AlarmDto v) => Safe(() => AlarmChanged?.Invoke(v));
    public void OnNotification(NotificationDto v, Guid? user) => Safe(() => Notification?.Invoke(v, user));
    public void OnWorkOrderChanged(WorkOrderChangedDto v) => Safe(() => WorkOrderChanged?.Invoke(v));
    public void OnCommandStatus(CommandStatusDto v) => Safe(() => CommandStatus?.Invoke(v));
    public void OnDeviceStatus(DeviceStatusDto v) => Safe(() => DeviceStatus?.Invoke(v));

    private static void Safe(Action a)
    {
        try { a(); } catch (Exception) { /* مشترک معیوب نباید سایرین را متوقف کند */ }
    }
}

public sealed class SignalRLiveNotifier(IHubContext<LiveHubEndpoint> hub, LiveEventBus bus) : ILiveNotifier
{
    public async Task TelemetryAsync(IReadOnlyList<TelemetryDto> values)
    {
        bus.OnTelemetry(values);
        await hub.Clients.Group(LiveHub.TelemetryGroup).SendAsync(LiveHub.Telemetry, values);
        foreach (var g in values.Where(v => v.MachineId.HasValue).GroupBy(v => v.MachineId!.Value))
            await hub.Clients.Group(LiveHub.MachineGroup(g.Key)).SendAsync(LiveHub.Telemetry, g.ToList());
    }

    public Task MachineStateAsync(MachineStateChangedDto dto)
    {
        bus.OnMachineState(dto);
        return hub.Clients.All.SendAsync(LiveHub.MachineState, dto);
    }

    public Task AlarmRaisedAsync(AlarmDto alarm)
    {
        bus.OnAlarmRaised(alarm);
        return hub.Clients.All.SendAsync(LiveHub.AlarmRaised, alarm);
    }

    public Task AlarmChangedAsync(AlarmDto alarm)
    {
        bus.OnAlarmChanged(alarm);
        return hub.Clients.All.SendAsync(LiveHub.AlarmChanged, alarm);
    }

    public Task NotificationAsync(NotificationDto notification, Guid? userId = null)
    {
        bus.OnNotification(notification, userId);
        return userId.HasValue
            ? hub.Clients.Group("user:" + userId).SendAsync(LiveHub.Notification, notification)
            : hub.Clients.All.SendAsync(LiveHub.Notification, notification);
    }

    public Task WorkOrderChangedAsync(WorkOrderChangedDto dto)
    {
        bus.OnWorkOrderChanged(dto);
        return hub.Clients.All.SendAsync(LiveHub.WorkOrderChanged, dto);
    }

    public Task CommandStatusAsync(CommandStatusDto dto)
    {
        bus.OnCommandStatus(dto);
        return hub.Clients.All.SendAsync(LiveHub.CommandStatus, dto);
    }

    public Task DeviceStatusAsync(DeviceStatusDto dto)
    {
        bus.OnDeviceStatus(dto);
        return hub.Clients.All.SendAsync(LiveHub.DeviceStatus, dto);
    }
}
