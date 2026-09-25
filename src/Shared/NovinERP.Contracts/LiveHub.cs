namespace NovinERP.Contracts;

/// <summary>نام متدها و گروه‌های SignalR (مشترک بین سرور، دسکتاپ و اندروید).</summary>
public static class LiveHub
{
    public const string Path = "/hubs/live";

    // سرور → کلاینت
    public const string Telemetry = "telemetry";
    public const string MachineState = "machineState";
    public const string AlarmRaised = "alarmRaised";
    public const string AlarmChanged = "alarmChanged";
    public const string Notification = "notification";
    public const string WorkOrderChanged = "workOrderChanged";
    public const string CommandStatus = "commandStatus";
    public const string DeviceStatus = "deviceStatus";

    // کلاینت → سرور
    public const string SubscribeMachine = "SubscribeMachine";
    public const string UnsubscribeMachine = "UnsubscribeMachine";
    public const string SubscribeAllTelemetry = "SubscribeAllTelemetry";

    public static string MachineGroup(Guid id) => $"machine:{id}";
    public const string TelemetryGroup = "telemetry:all";
}

public sealed record MachineStateChangedDto(Guid MachineId, string State, string StateTitle, DateTime Since, long TotalCount);

public sealed record WorkOrderChangedDto(Guid WorkOrderId, string Number, string Status, decimal GoodQty, decimal ScrapQty, decimal ProgressPercent);

public sealed record CommandStatusDto(Guid ExecutionId, string Status, string StatusTitle, string? Result);
