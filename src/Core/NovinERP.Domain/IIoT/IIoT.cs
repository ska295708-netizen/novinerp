using System.ComponentModel.DataAnnotations;
using NovinERP.Domain.Common;
using NovinERP.Domain.MasterData;
using NovinERP.Domain.Resources;

namespace NovinERP.Domain.IIoT;

[EntityInfo("دستگاه / PLC / گیت‌وی", "اینترنت اشیای صنعتی", Route = "devices", Icon = "router")]
public class Device : MasterEntity, ISiteScoped
{
    [Display(Name = "سایت"), HiddenInGrid]
    public Guid? SiteId { get; set; }

    [Display(Name = "پروتکل")]
    public DeviceProtocol Protocol { get; set; } = DeviceProtocol.Simulator;

    /// <summary>
    /// آدرس اتصال بسته به پروتکل:
    /// ModbusTcp: 192.168.1.10:502 | ModbusRtu: COM3 | OpcUa: opc.tcp://host:4840 |
    /// Mqtt: mqtt://broker:1883 | S7: 192.168.0.1 | Http: https://host/api/values | SerialAscii: /dev/ttyUSB0
    /// </summary>
    [Required, MaxLength(300), Display(Name = "آدرس اتصال")]
    public string Endpoint { get; set; } = "sim://default";

    /// <summary>تنظیمات تکمیلی به صورت key=value;... (مثلاً unitId=1;baud=9600;parity=None;rack=0;slot=1;user=..;topic=..)</summary>
    [MaxLength(1000), Display(Name = "تنظیمات تکمیلی")]
    public string? Options { get; set; }

    [Display(Name = "دوره نمونه‌برداری (ms)")]
    public int PollingIntervalMs { get; set; } = 1000;

    [Display(Name = "ماشین مرتبط"), Lookup(typeof(Machine))]
    public Guid? MachineId { get; set; }
    public Machine? Machine { get; set; }

    [Display(Name = "فعال‌سازی جمع‌آوری")]
    public bool IsEnabled { get; set; } = true;

    [Display(Name = "اجازه فرمان از راه دور")]
    public bool AllowRemoteControl { get; set; }

    [Display(Name = "وضعیت اتصال")]
    public DeviceStatus Status { get; set; } = DeviceStatus.Disconnected;

    [Display(Name = "آخرین ارتباط")]
    public DateTime? LastSeenAt { get; set; }

    [MaxLength(500), Display(Name = "آخرین خطا")]
    public string? LastError { get; set; }

    public List<DeviceTag> Tags { get; set; } = [];

    public Dictionary<string, string> ParseOptions() =>
        (Options ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2)
            .GroupBy(p => p[0].Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last()[1].Trim(), StringComparer.OrdinalIgnoreCase);
}

[EntityInfo("تگ / سنسور", "اینترنت اشیای صنعتی", Route = "tags", Icon = "sensors")]
public class DeviceTag : AuditableEntity
{
    [Display(Name = "دستگاه"), Lookup(typeof(Device))]
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }

    [Required, MaxLength(100), Display(Name = "نام تگ")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(200), Display(Name = "عنوان نمایشی")]
    public string? DisplayName { get; set; }

    /// <summary>
    /// آدرس بسته به پروتکل: Modbus: HR:40001 / IR:30001 / CO:1 / DI:10001 |
    /// OPC UA: ns=2;s=Machine1.Counter | MQTT: factory/line1/temp (+ $.json.path) | S7: DB1.DBD0 | Http: $.path
    /// </summary>
    [Required, MaxLength(300), Display(Name = "آدرس")]
    public string Address { get; set; } = string.Empty;

    [Display(Name = "نوع داده")]
    public TagDataType DataType { get; set; } = TagDataType.Float32;

    [Display(Name = "کاربرد")]
    public TagPurpose Purpose { get; set; } = TagPurpose.General;

    [MaxLength(20), Display(Name = "واحد")]
    public string? Unit { get; set; }

    [Display(Name = "ضریب مقیاس")]
    public double Scale { get; set; } = 1;

    [Display(Name = "افست")]
    public double Offset { get; set; }

    [Display(Name = "حداقل مجاز")]
    public double? MinValue { get; set; }

    [Display(Name = "حداکثر مجاز")]
    public double? MaxValue { get; set; }

    [Display(Name = "قابل نوشتن")]
    public bool IsWritable { get; set; }

    [Display(Name = "ثبت تاریخچه")]
    public bool Historize { get; set; } = true;

    /// <summary>فقط وقتی تغییر بیشتر از این مقدار باشد ذخیره شود (Deadband).</summary>
    [Display(Name = "باند مرده (Deadband)")]
    public double Deadband { get; set; }

    // ------ آخرین مقدار (کش) ------
    [Display(Name = "آخرین مقدار")]
    public double? LastValue { get; set; }

    [MaxLength(200), Display(Name = "آخرین مقدار متنی"), HiddenInGrid]
    public string? LastStringValue { get; set; }

    [Display(Name = "زمان آخرین مقدار")]
    public DateTime? LastValueAt { get; set; }

    [Display(Name = "کیفیت داده خوب")]
    public bool LastQualityGood { get; set; }

    public double ApplyScaling(double raw) => raw * Scale + Offset;
    public double RemoveScaling(double engineering) => Scale == 0 ? engineering : (engineering - Offset) / Scale;
}

/// <summary>نمونهٔ سری زمانی (Historian). برای حجم بالا از TimescaleDB یا جدول پارتیشن‌بندی‌شده استفاده شود.</summary>
public class TagSample
{
    public long Id { get; set; }
    public Guid TagId { get; set; }
    public DateTime Timestamp { get; set; }
    public double Value { get; set; }
    public bool QualityGood { get; set; } = true;
}

/// <summary>داده تجمیعی ساعتی (برای گزارش‌های بلندمدت و انرژی).</summary>
public class TagHourlyAggregate
{
    public long Id { get; set; }
    public Guid TagId { get; set; }
    public DateTime Hour { get; set; }
    public double Min { get; set; }
    public double Max { get; set; }
    public double Avg { get; set; }
    public double First { get; set; }
    public double Last { get; set; }
    public int Count { get; set; }
}

[EntityInfo("قانون آلارم", "اینترنت اشیای صنعتی", Route = "alarm-rules", Icon = "notification_important")]
public class AlarmRule : AuditableEntity
{
    [Required, MaxLength(150), Display(Name = "عنوان")]
    public string Name { get; set; } = string.Empty;

    [Display(Name = "تگ"), Lookup(typeof(DeviceTag))]
    public Guid TagId { get; set; }
    public DeviceTag? Tag { get; set; }

    [Display(Name = "شرط")]
    public AlarmCondition Condition { get; set; } = AlarmCondition.GreaterThan;

    [Display(Name = "آستانه ۱")]
    public double Threshold { get; set; }

    [Display(Name = "آستانه ۲ (برای بازه)")]
    public double? Threshold2 { get; set; }

    [Display(Name = "هیسترزیس")]
    public double Hysteresis { get; set; }

    [Display(Name = "تأخیر فعال‌سازی (ثانیه)")]
    public int DelaySeconds { get; set; }

    [Display(Name = "شدت")]
    public Severity Severity { get; set; } = Severity.Major;

    [MaxLength(500), Display(Name = "پیام")]
    public string? Message { get; set; }

    [Display(Name = "فعال")]
    public bool IsEnabled { get; set; } = true;

    [Display(Name = "ایجاد خودکار دستور تعمیرات")]
    public bool CreateMaintenanceOrder { get; set; }

    [Display(Name = "ثبت توقف ماشین")]
    public bool MarkMachineDown { get; set; }

    [Display(Name = "اعلان پیامکی/ایمیل")]
    public bool NotifyExternal { get; set; }

    [MaxLength(300), Display(Name = "گیرندگان (نقش‌ها/کاربران)")]
    public string? Recipients { get; set; }

    public bool Evaluate(double value, double? previous = null, double seconds = 1) => Condition switch
    {
        AlarmCondition.GreaterThan => value > Threshold,
        AlarmCondition.LessThan => value < Threshold,
        AlarmCondition.Equal => Math.Abs(value - Threshold) < 1e-9,
        AlarmCondition.NotEqual => Math.Abs(value - Threshold) >= 1e-9,
        AlarmCondition.OutOfRange => value < Threshold || value > (Threshold2 ?? double.MaxValue),
        AlarmCondition.RateOfChange => previous.HasValue && seconds > 0 && Math.Abs(value - previous.Value) / seconds > Threshold,
        _ => false
    };

    /// <summary>آیا با احتساب هیسترزیس، شرط برطرف شده است؟</summary>
    public bool IsCleared(double value) => Condition switch
    {
        AlarmCondition.GreaterThan => value <= Threshold - Hysteresis,
        AlarmCondition.LessThan => value >= Threshold + Hysteresis,
        AlarmCondition.OutOfRange => value >= Threshold + Hysteresis && value <= (Threshold2 ?? double.MaxValue) - Hysteresis,
        _ => !Evaluate(value)
    };
}

[EntityInfo("آلارم", "اینترنت اشیای صنعتی", Route = "alarms", Icon = "warning", AllowImport = false)]
public class Alarm : Entity
{
    [Display(Name = "قانون"), Lookup(typeof(AlarmRule))]
    public Guid? RuleId { get; set; }

    [Display(Name = "تگ"), Lookup(typeof(DeviceTag))]
    public Guid? TagId { get; set; }

    [Display(Name = "ماشین"), Lookup(typeof(Machine))]
    public Guid? MachineId { get; set; }

    [Required, MaxLength(500), Display(Name = "پیام")]
    public string Message { get; set; } = string.Empty;

    [Display(Name = "شدت")]
    public Severity Severity { get; set; }

    [Display(Name = "وضعیت")]
    public AlarmState State { get; set; } = AlarmState.Active;

    [Display(Name = "مقدار")]
    public double? Value { get; set; }

    [Display(Name = "زمان وقوع")]
    public DateTime RaisedAt { get; set; } = DateTime.UtcNow;

    [Display(Name = "زمان تأیید")]
    public DateTime? AcknowledgedAt { get; set; }

    [MaxLength(100), Display(Name = "تأییدکننده")]
    public string? AcknowledgedBy { get; set; }

    [Display(Name = "زمان رفع")]
    public DateTime? ClearedAt { get; set; }

    [MaxLength(500), Display(Name = "یادداشت")]
    public string? Comment { get; set; }
}

[EntityInfo("فرمان از راه دور (تعریف)", "کنترل از راه دور", Route = "remote-commands", Icon = "settings_remote")]
public class RemoteCommand : AuditableEntity
{
    [Required, MaxLength(150), Display(Name = "عنوان فرمان")]
    public string Name { get; set; } = string.Empty;

    [Display(Name = "دستگاه"), Lookup(typeof(Device))]
    public Guid DeviceId { get; set; }

    [Display(Name = "نوع فرمان")]
    public RemoteCommandKind Kind { get; set; } = RemoteCommandKind.WriteTag;

    [Display(Name = "تگ هدف"), Lookup(typeof(DeviceTag))]
    public Guid? TagId { get; set; }

    /// <summary>مقدار ثابت؛ اگر خالی باشد کاربر هنگام اجرا وارد می‌کند.</summary>
    [MaxLength(100), Display(Name = "مقدار پیش‌فرض")]
    public string? Value { get; set; }

    [Display(Name = "حداقل مقدار مجاز")]
    public double? MinValue { get; set; }

    [Display(Name = "حداکثر مقدار مجاز")]
    public double? MaxValue { get; set; }

    [Display(Name = "مدت پالس (ms)")]
    public int PulseMs { get; set; } = 500;

    [Display(Name = "نیاز به تأیید دوم (دو نفره)")]
    public bool RequiresApproval { get; set; }

    [Display(Name = "نیاز به تأیید مجدد کاربر")]
    public bool RequiresConfirmation { get; set; } = true;

    /// <summary>شرط ایمنی: فرمان فقط وقتی مجاز است که این تگ مقدار مشخص داشته باشد.</summary>
    [Display(Name = "تگ اینترلاک ایمنی"), Lookup(typeof(DeviceTag))]
    public Guid? InterlockTagId { get; set; }

    [Display(Name = "مقدار لازم اینترلاک")]
    public double? InterlockValue { get; set; }

    [MaxLength(100), Display(Name = "مجوز لازم")]
    public string? RequiredPermission { get; set; }

    [MaxLength(40), Display(Name = "آیکن")]
    public string? Icon { get; set; }

    [MaxLength(20), Display(Name = "رنگ")]
    public string? Color { get; set; }

    [Display(Name = "فعال")]
    public bool IsEnabled { get; set; } = true;
}

[EntityInfo("سوابق فرمان‌های از راه دور", "کنترل از راه دور", Route = "remote-command-log", Icon = "history", AllowImport = false)]
public class RemoteCommandExecution : Entity
{
    [Display(Name = "فرمان"), Lookup(typeof(RemoteCommand))]
    public Guid? CommandId { get; set; }

    [Display(Name = "دستگاه"), Lookup(typeof(Device))]
    public Guid DeviceId { get; set; }

    [Display(Name = "تگ"), Lookup(typeof(DeviceTag))]
    public Guid? TagId { get; set; }

    [Display(Name = "نوع")]
    public RemoteCommandKind Kind { get; set; }

    [MaxLength(100), Display(Name = "مقدار")]
    public string? Value { get; set; }

    [Display(Name = "وضعیت")]
    public RemoteCommandStatus Status { get; set; }

    [MaxLength(100), Display(Name = "درخواست‌کننده")]
    public string RequestedBy { get; set; } = string.Empty;

    [Display(Name = "زمان درخواست")]
    public DateTime RequestedAt { get; set; } = DateTime.UtcNow;

    [MaxLength(100), Display(Name = "تأییدکننده")]
    public string? ApprovedBy { get; set; }

    [Display(Name = "زمان تأیید")]
    public DateTime? ApprovedAt { get; set; }

    [Display(Name = "زمان اجرا")]
    public DateTime? ExecutedAt { get; set; }

    [MaxLength(500), Display(Name = "نتیجه/خطا")]
    public string? Result { get; set; }

    [MaxLength(64), Display(Name = "IP / کلاینت")]
    public string? ClientInfo { get; set; }

    [MaxLength(300), Display(Name = "دلیل")]
    public string? Reason { get; set; }
}

[EntityInfo("دستورالعمل تولید (Recipe)", "کنترل از راه دور", Route = "recipes", Icon = "menu_book")]
public class Recipe : MasterEntity
{
    [Display(Name = "کالا"), Lookup(typeof(Item))]
    public Guid? ItemId { get; set; }

    [Display(Name = "دستگاه"), Lookup(typeof(Device))]
    public Guid DeviceId { get; set; }

    [MaxLength(20), Display(Name = "نسخه")]
    public string Version { get; set; } = "1";

    public List<RecipeParameter> Parameters { get; set; } = [];
}

[EntityInfo("پارامترهای Recipe", "کنترل از راه دور", Route = "recipe-parameters", Icon = "tune")]
public class RecipeParameter : Entity
{
    [Display(Name = "Recipe"), Lookup(typeof(Recipe))]
    public Guid RecipeId { get; set; }

    [Display(Name = "تگ"), Lookup(typeof(DeviceTag))]
    public Guid TagId { get; set; }

    [Display(Name = "مقدار")]
    public double Value { get; set; }
}
