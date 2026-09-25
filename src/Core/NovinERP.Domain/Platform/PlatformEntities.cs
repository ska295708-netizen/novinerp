using System.ComponentModel.DataAnnotations;
using NovinERP.Domain.Common;

namespace NovinERP.Domain.Platform;

/// <summary>ردپای ممیزی تمام تغییرات (چه کسی، چه زمانی، چه چیزی را تغییر داد).</summary>
[EntityInfo("گزارش ممیزی", "سیستم", Route = "audit-logs", Icon = "policy", AllowImport = false)]
public class AuditLog
{
    public long Id { get; set; }

    [Display(Name = "زمان")]
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;

    [MaxLength(100), Display(Name = "کاربر")]
    public string? UserName { get; set; }

    [MaxLength(20), Display(Name = "عملیات")]
    public string Action { get; set; } = string.Empty; // Create/Update/Delete/Login/Command/Export...

    [MaxLength(100), Display(Name = "موجودیت")]
    public string EntityName { get; set; } = string.Empty;

    [MaxLength(64), Display(Name = "شناسه")]
    public string? EntityId { get; set; }

    [Display(Name = "تغییرات (JSON)")]
    public string? Changes { get; set; }

    [MaxLength(64), Display(Name = "IP")]
    public string? IpAddress { get; set; }
}

[EntityInfo("اعلان", "سیستم", Route = "notifications", Icon = "notifications", AllowImport = false)]
public class Notification : Entity
{
    [Display(Name = "کاربر (خالی = همه)")]
    public Guid? UserId { get; set; }

    [MaxLength(100), Display(Name = "نقش هدف")]
    public string? Role { get; set; }

    [Required, MaxLength(200), Display(Name = "عنوان")]
    public string Title { get; set; } = string.Empty;

    [MaxLength(1000), Display(Name = "متن")]
    public string? Body { get; set; }

    [Display(Name = "سطح")]
    public NotificationLevel Level { get; set; }

    [MaxLength(300), Display(Name = "لینک")]
    public string? Link { get; set; }

    [Display(Name = "زمان")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [Display(Name = "خوانده‌شده")]
    public bool IsRead { get; set; }
}

[EntityInfo("پیوست", "سیستم", Route = "attachments", Icon = "attach_file", AllowImport = false)]
public class Attachment : AuditableEntity
{
    [MaxLength(100), Display(Name = "موجودیت")]
    public string EntityName { get; set; } = string.Empty;

    [Display(Name = "شناسه موجودیت")]
    public Guid EntityId { get; set; }

    [Required, MaxLength(260), Display(Name = "نام فایل")]
    public string FileName { get; set; } = string.Empty;

    [MaxLength(100), Display(Name = "نوع")]
    public string ContentType { get; set; } = "application/octet-stream";

    [Display(Name = "حجم (بایت)")]
    public long Size { get; set; }

    [MaxLength(500), Display(Name = "مسیر ذخیره"), HiddenInGrid]
    public string StoragePath { get; set; } = string.Empty;
}

/// <summary>شماره‌گذاری خودکار اسناد (مثلاً WO-1403-00001).</summary>
[EntityInfo("شماره‌گذاری اسناد", "سیستم", Route = "number-sequences", Icon = "tag")]
public class NumberSequence : Entity
{
    [Required, MaxLength(60), Display(Name = "نوع سند")]
    public string DocumentType { get; set; } = string.Empty;

    [MaxLength(20), Display(Name = "پیشوند")]
    public string Prefix { get; set; } = string.Empty;

    [Display(Name = "شامل سال شمسی")]
    public bool IncludeYear { get; set; } = true;

    [Display(Name = "تعداد ارقام")]
    public int Padding { get; set; } = 5;

    [Display(Name = "سال جاری")]
    public int CurrentYear { get; set; }

    [Display(Name = "آخرین شماره")]
    public long LastNumber { get; set; }

    [ConcurrencyCheck, ScaffoldColumn(false)]
    public Guid Version { get; set; } = Guid.NewGuid();
}

[EntityInfo("تنظیمات", "سیستم", Route = "settings", Icon = "tune", AllowImport = false)]
public class AppSetting : Entity
{
    [Required, MaxLength(100), Display(Name = "کلید")]
    public string Key { get; set; } = string.Empty;

    [MaxLength(4000), Display(Name = "مقدار")]
    public string? Value { get; set; }

    [MaxLength(60), Display(Name = "گروه")]
    public string Group { get; set; } = "General";
}

/// <summary>کلید API برای سیستم‌های خارجی (ERP, BI, SCADA ...).</summary>
[EntityInfo("کلید API", "یکپارچه‌سازی", Route = "api-keys", Icon = "key", AllowImport = false)]
public class ApiKey : AuditableEntity
{
    [Required, MaxLength(100), Display(Name = "نام سیستم/کلاینت")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(12), Display(Name = "پیشوند کلید")]
    public string Prefix { get; set; } = string.Empty;

    [MaxLength(128), ScaffoldColumn(false)]
    public string KeyHash { get; set; } = string.Empty;

    /// <summary>مجوزهای جداشده با کاما</summary>
    [MaxLength(2000), Display(Name = "مجوزها")]
    public string Permissions { get; set; } = string.Empty;

    [Display(Name = "انقضا")]
    public DateTime? ExpiresAt { get; set; }

    [Display(Name = "آخرین استفاده")]
    public DateTime? LastUsedAt { get; set; }

    [MaxLength(500), Display(Name = "IPهای مجاز")]
    public string? AllowedIps { get; set; }

    [Display(Name = "فعال")]
    public bool IsActive { get; set; } = true;
}

[EntityInfo("وب‌هوک", "یکپارچه‌سازی", Route = "webhooks", Icon = "webhook")]
public class WebhookSubscription : AuditableEntity
{
    [Required, MaxLength(100), Display(Name = "نام")]
    public string Name { get; set; } = string.Empty;

    [Required, MaxLength(500), Url, Display(Name = "آدرس مقصد")]
    public string Url { get; set; } = string.Empty;

    /// <summary>رویدادها جداشده با کاما؛ * یعنی همه.</summary>
    [MaxLength(1000), Display(Name = "رویدادها")]
    public string Events { get; set; } = "*";

    [MaxLength(200), Display(Name = "کلید امضا (HMAC)"), HiddenInGrid]
    public string? Secret { get; set; }

    [Display(Name = "فعال")]
    public bool IsActive { get; set; } = true;

    [Display(Name = "تعداد خطای پیاپی")]
    public int FailureCount { get; set; }

    public bool Handles(string evt) =>
        Events == "*" || Events.Split(',', StringSplitOptions.TrimEntries).Contains(evt, StringComparer.OrdinalIgnoreCase);
}

[EntityInfo("لاگ یکپارچه‌سازی", "یکپارچه‌سازی", Route = "integration-logs", Icon = "receipt", AllowImport = false)]
public class IntegrationLog
{
    public long Id { get; set; }

    [Display(Name = "زمان")]
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;

    [MaxLength(40), Display(Name = "جهت")]
    public string Direction { get; set; } = "Outbound";

    [MaxLength(100), Display(Name = "کانال")]
    public string Channel { get; set; } = string.Empty;

    [MaxLength(100), Display(Name = "رویداد")]
    public string? Event { get; set; }

    [MaxLength(500), Display(Name = "مقصد")]
    public string? Target { get; set; }

    [Display(Name = "موفق")]
    public bool Success { get; set; }

    [Display(Name = "کد وضعیت")]
    public int? StatusCode { get; set; }

    [Display(Name = "مدت (ms)")]
    public long DurationMs { get; set; }

    [Display(Name = "محتوا")]
    public string? Payload { get; set; }

    [MaxLength(1000), Display(Name = "خطا")]
    public string? Error { get; set; }
}

/// <summary>گزارش زمان‌بندی‌شده که به صورت خودکار تولید و ارسال می‌شود.</summary>
[EntityInfo("گزارش زمان‌بندی‌شده", "گزارش‌ها", Route = "scheduled-reports", Icon = "schedule_send")]
public class ScheduledReport : AuditableEntity
{
    [Required, MaxLength(100), Display(Name = "کد گزارش")]
    public string ReportKey { get; set; } = string.Empty;

    [MaxLength(200), Display(Name = "عنوان")]
    public string? Title { get; set; }

    [MaxLength(10), Display(Name = "قالب (xlsx/pdf/csv)")]
    public string Format { get; set; } = "xlsx";

    [Display(Name = "هر چند ساعت")]
    public int IntervalHours { get; set; } = 24;

    [Display(Name = "بازه گزارش (روز)")]
    public int RangeDays { get; set; } = 1;

    [MaxLength(500), Display(Name = "گیرندگان ایمیل")]
    public string? Recipients { get; set; }

    [MaxLength(500), Display(Name = "پوشه خروجی")]
    public string? OutputFolder { get; set; }

    [Display(Name = "آخرین اجرا")]
    public DateTime? LastRunAt { get; set; }

    [Display(Name = "فعال")]
    public bool IsActive { get; set; } = true;
}
