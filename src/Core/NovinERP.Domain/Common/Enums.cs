using System.ComponentModel.DataAnnotations;

namespace NovinERP.Domain.Common;

public enum ItemType
{
    [Display(Name = "مواد اولیه")] RawMaterial,
    [Display(Name = "نیمه‌ساخته")] SemiFinished,
    [Display(Name = "محصول نهایی")] FinishedGood,
    [Display(Name = "بسته‌بندی")] Packaging,
    [Display(Name = "مصرفی")] Consumable,
    [Display(Name = "قطعه یدکی")] SparePart,
    [Display(Name = "ابزار")] Tooling,
    [Display(Name = "خدمات")] Service
}

public enum ProcurementType
{
    [Display(Name = "تولیدی")] Make,
    [Display(Name = "خریدنی")] Buy,
    [Display(Name = "پیمانکاری")] Subcontract
}

public enum ValuationMethod
{
    [Display(Name = "میانگین موزون")] WeightedAverage,
    [Display(Name = "FIFO")] Fifo,
    [Display(Name = "استاندارد")] Standard
}

public enum MachineState
{
    [Display(Name = "نامشخص")] Unknown,
    [Display(Name = "در حال کار")] Running,
    [Display(Name = "بیکار")] Idle,
    [Display(Name = "توقف")] Down,
    [Display(Name = "راه‌اندازی")] Setup,
    [Display(Name = "تعمیرات")] Maintenance,
    [Display(Name = "آفلاین")] Offline,
    [Display(Name = "آلارم")] Alarm
}

public enum WorkOrderStatus
{
    [Display(Name = "پیش‌نویس")] Draft,
    [Display(Name = "برنامه‌ریزی‌شده")] Planned,
    [Display(Name = "آزادشده")] Released,
    [Display(Name = "در حال تولید")] InProgress,
    [Display(Name = "متوقف")] OnHold,
    [Display(Name = "تکمیل‌شده")] Completed,
    [Display(Name = "بسته‌شده")] Closed,
    [Display(Name = "لغوشده")] Cancelled
}

public enum OperationStatus
{
    [Display(Name = "در انتظار")] Pending,
    [Display(Name = "آماده")] Ready,
    [Display(Name = "راه‌اندازی")] Setup,
    [Display(Name = "در حال اجرا")] Running,
    [Display(Name = "متوقف")] Paused,
    [Display(Name = "تکمیل")] Completed,
    [Display(Name = "رد شده")] Skipped
}

public enum Priority
{
    [Display(Name = "پایین")] Low,
    [Display(Name = "عادی")] Normal,
    [Display(Name = "بالا")] High,
    [Display(Name = "فوری")] Urgent,
    [Display(Name = "بحرانی")] Critical
}

public enum InventoryTransactionType
{
    [Display(Name = "رسید خرید")] PurchaseReceipt,
    [Display(Name = "حواله فروش")] SalesIssue,
    [Display(Name = "مصرف تولید")] ProductionIssue,
    [Display(Name = "رسید تولید")] ProductionReceipt,
    [Display(Name = "برگشت از تولید")] ProductionReturn,
    [Display(Name = "انتقال")] Transfer,
    [Display(Name = "تعدیل مثبت")] AdjustmentIn,
    [Display(Name = "تعدیل منفی")] AdjustmentOut,
    [Display(Name = "ضایعات")] Scrap,
    [Display(Name = "انبارگردانی")] CycleCount,
    [Display(Name = "برگشت از فروش")] SalesReturn,
    [Display(Name = "برگشت به تأمین‌کننده")] PurchaseReturn,
    [Display(Name = "مصرف تعمیرات")] MaintenanceIssue
}

public enum OrderStatus
{
    [Display(Name = "پیش‌نویس")] Draft,
    [Display(Name = "تأییدشده")] Confirmed,
    [Display(Name = "در حال انجام")] InProgress,
    [Display(Name = "بخشی تحویل")] PartiallyDelivered,
    [Display(Name = "تحویل کامل")] Delivered,
    [Display(Name = "بسته‌شده")] Closed,
    [Display(Name = "لغوشده")] Cancelled
}

public enum MrpSuggestionType
{
    [Display(Name = "تولید")] Produce,
    [Display(Name = "خرید")] Purchase,
    [Display(Name = "تسریع")] Expedite,
    [Display(Name = "تعویق")] Defer,
    [Display(Name = "لغو")] Cancel
}

public enum InspectionType
{
    [Display(Name = "ورودی")] Incoming,
    [Display(Name = "حین تولید")] InProcess,
    [Display(Name = "نهایی")] Final,
    [Display(Name = "نمونه اول")] FirstArticle,
    [Display(Name = "دوره‌ای")] Periodic
}

public enum InspectionResult
{
    [Display(Name = "در انتظار")] Pending,
    [Display(Name = "قبول")] Passed,
    [Display(Name = "رد")] Failed,
    [Display(Name = "قبول مشروط")] ConditionallyPassed
}

public enum CharacteristicType
{
    [Display(Name = "متغیر (اندازه‌گیری)")] Variable,
    [Display(Name = "وصفی (قبول/رد)")] Attribute
}

public enum NcrDisposition
{
    [Display(Name = "تعیین نشده")] Pending,
    [Display(Name = "دوباره‌کاری")] Rework,
    [Display(Name = "تعمیر")] Repair,
    [Display(Name = "ضایعات")] Scrap,
    [Display(Name = "استفاده با ارفاق")] UseAsIs,
    [Display(Name = "برگشت به تأمین‌کننده")] ReturnToSupplier,
    [Display(Name = "درجه‌بندی مجدد")] Regrade
}

public enum Severity
{
    [Display(Name = "اطلاعات")] Info,
    [Display(Name = "جزئی")] Minor,
    [Display(Name = "متوسط")] Major,
    [Display(Name = "بحرانی")] Critical
}

public enum CaseStatus
{
    [Display(Name = "باز")] Open,
    [Display(Name = "در حال بررسی")] InProgress,
    [Display(Name = "در انتظار تأیید")] PendingApproval,
    [Display(Name = "بسته")] Closed,
    [Display(Name = "لغو")] Cancelled
}

public enum MaintenanceType
{
    [Display(Name = "پیشگیرانه (PM)")] Preventive,
    [Display(Name = "اصلاحی")] Corrective,
    [Display(Name = "پیش‌بینانه (PdM)")] Predictive,
    [Display(Name = "اضطراری")] Emergency,
    [Display(Name = "بازرسی")] Inspection,
    [Display(Name = "کالیبراسیون")] Calibration
}

public enum MaintenanceTrigger
{
    [Display(Name = "زمانی (روز)")] Calendar,
    [Display(Name = "ساعت کارکرد")] RunHours,
    [Display(Name = "تعداد سیکل")] Cycles,
    [Display(Name = "وضعیت (سنسور)")] Condition
}

public enum DeviceProtocol
{
    [Display(Name = "شبیه‌ساز")] Simulator,
    [Display(Name = "Modbus TCP")] ModbusTcp,
    [Display(Name = "Modbus RTU (RS485)")] ModbusRtu,
    [Display(Name = "OPC UA")] OpcUa,
    [Display(Name = "MQTT")] Mqtt,
    [Display(Name = "Siemens S7")] SiemensS7,
    [Display(Name = "HTTP / REST")] Http,
    [Display(Name = "پورت سریال (ASCII)")] SerialAscii
}

public enum DeviceStatus
{
    [Display(Name = "قطع")] Disconnected,
    [Display(Name = "در حال اتصال")] Connecting,
    [Display(Name = "متصل")] Connected,
    [Display(Name = "خطا")] Faulted,
    [Display(Name = "غیرفعال")] Disabled
}

public enum TagDataType
{
    [Display(Name = "بولین")] Boolean,
    [Display(Name = "Int16")] Int16,
    [Display(Name = "UInt16")] UInt16,
    [Display(Name = "Int32")] Int32,
    [Display(Name = "UInt32")] UInt32,
    [Display(Name = "Float32")] Float32,
    [Display(Name = "Float64")] Float64,
    [Display(Name = "رشته")] String
}

/// <summary>کاربرد معنایی تگ؛ موتور MES بر اساس آن تولید، وضعیت و OEE را خودکار محاسبه می‌کند.</summary>
public enum TagPurpose
{
    [Display(Name = "عمومی")] General,
    [Display(Name = "شمارنده تولید")] GoodCounter,
    [Display(Name = "شمارنده ضایعات")] ScrapCounter,
    [Display(Name = "وضعیت اجرا")] RunningState,
    [Display(Name = "کد خطا")] FaultCode,
    [Display(Name = "دما")] Temperature,
    [Display(Name = "فشار")] Pressure,
    [Display(Name = "سرعت")] Speed,
    [Display(Name = "لرزش")] Vibration,
    [Display(Name = "جریان")] Current,
    [Display(Name = "توان")] Power,
    [Display(Name = "انرژی (kWh)")] Energy,
    [Display(Name = "زمان سیکل")] CycleTime,
    [Display(Name = "نقطه تنظیم (Setpoint)")] Setpoint,
    [Display(Name = "فرمان")] Command
}

public enum AlarmCondition
{
    [Display(Name = "بزرگ‌تر از")] GreaterThan,
    [Display(Name = "کوچک‌تر از")] LessThan,
    [Display(Name = "برابر")] Equal,
    [Display(Name = "نابرابر")] NotEqual,
    [Display(Name = "خارج از بازه")] OutOfRange,
    [Display(Name = "تغییر ناگهانی")] RateOfChange,
    [Display(Name = "بدون داده")] Stale
}

public enum AlarmState
{
    [Display(Name = "فعال")] Active,
    [Display(Name = "تأییدشده")] Acknowledged,
    [Display(Name = "برطرف‌شده")] Cleared
}

public enum RemoteCommandStatus
{
    [Display(Name = "در انتظار تأیید")] PendingApproval,
    [Display(Name = "تأییدشده")] Approved,
    [Display(Name = "در صف")] Queued,
    [Display(Name = "ارسال‌شده")] Sent,
    [Display(Name = "موفق")] Succeeded,
    [Display(Name = "ناموفق")] Failed,
    [Display(Name = "ردشده")] Rejected,
    [Display(Name = "منقضی")] Expired
}

public enum RemoteCommandKind
{
    [Display(Name = "نوشتن مقدار روی تگ")] WriteTag,
    [Display(Name = "شروع ماشین")] Start,
    [Display(Name = "توقف ماشین")] Stop,
    [Display(Name = "توقف اضطراری")] EmergencyStop,
    [Display(Name = "ریست خطا")] ResetFault,
    [Display(Name = "تغییر دستورالعمل (Recipe)")] LoadRecipe,
    [Display(Name = "پالس")] Pulse
}

public enum WebhookEvent
{
    [Display(Name = "ایجاد دستور کار")] WorkOrderCreated,
    [Display(Name = "تغییر وضعیت دستور کار")] WorkOrderStatusChanged,
    [Display(Name = "گزارش تولید")] ProductionReported,
    [Display(Name = "آلارم")] AlarmRaised,
    [Display(Name = "تراکنش انبار")] InventoryPosted,
    [Display(Name = "عدم انطباق")] NcrCreated,
    [Display(Name = "توقف ماشین")] MachineDown,
    [Display(Name = "تعمیرات")] MaintenanceCreated
}

public enum NotificationLevel
{
    [Display(Name = "اطلاع")] Info,
    [Display(Name = "موفق")] Success,
    [Display(Name = "هشدار")] Warning,
    [Display(Name = "خطا")] Error
}

public enum DowntimeCategory
{
    [Display(Name = "خرابی مکانیکی")] Mechanical,
    [Display(Name = "خرابی برقی")] Electrical,
    [Display(Name = "کمبود مواد")] MaterialShortage,
    [Display(Name = "راه‌اندازی/تعویض قالب")] Setup,
    [Display(Name = "کیفیت")] Quality,
    [Display(Name = "نیروی انسانی")] Labor,
    [Display(Name = "برنامه‌ریزی‌شده")] Planned,
    [Display(Name = "تأسیسات")] Utility,
    [Display(Name = "سایر")] Other
}

public enum ShiftPattern
{
    [Display(Name = "یک شیفت")] Single,
    [Display(Name = "دو شیفت")] Double,
    [Display(Name = "سه شیفت")] Triple,
    [Display(Name = "۲۴ ساعته")] Continuous
}
