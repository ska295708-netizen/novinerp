using System.ComponentModel.DataAnnotations;

namespace NovinERP.Domain.Common;

/// <summary>پایهٔ همهٔ موجودیت‌ها با شناسهٔ GUID ترتیبی (نسخه ۷) برای سازگاری با همگام‌سازی آفلاین و توزیع‌شده.</summary>
public abstract class Entity
{
    [Key]
    [Display(Name = "شناسه")]
    public Guid Id { get; set; } = Guid.CreateVersion7();
}

/// <summary>موجودیت دارای ردپای ممیزی، حذف منطقی و کنترل هم‌زمانی خوش‌بینانه.</summary>
public abstract class AuditableEntity : Entity, ISoftDelete
{
    [Display(Name = "تاریخ ایجاد")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [Display(Name = "ایجادکننده"), MaxLength(100)]
    public string? CreatedBy { get; set; }

    [Display(Name = "آخرین ویرایش")]
    public DateTime? ModifiedAt { get; set; }

    [Display(Name = "ویرایشگر"), MaxLength(100)]
    public string? ModifiedBy { get; set; }

    [ScaffoldColumn(false)]
    public bool IsDeleted { get; set; }

    /// <summary>توکن هم‌زمانی؛ در هر ذخیره تغییر می‌کند.</summary>
    [ConcurrencyCheck, ScaffoldColumn(false)]
    public Guid Version { get; set; } = Guid.NewGuid();
}

public interface ISoftDelete
{
    bool IsDeleted { get; set; }
}

/// <summary>موجودیتی که به یک سایت/کارخانه تعلق دارد (پشتیبانی چندکارخانه‌ای).</summary>
public interface ISiteScoped
{
    Guid? SiteId { get; set; }
}

/// <summary>موجودیت پایه‌ای که کد و نام دارد (اطلاعات پایه).</summary>
public abstract class MasterEntity : AuditableEntity
{
    [Required, MaxLength(50), Display(Name = "کد")]
    public string Code { get; set; } = string.Empty;

    [Required, MaxLength(200), Display(Name = "نام")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(1000), Display(Name = "توضیحات")]
    public string? Description { get; set; }

    [Display(Name = "فعال")]
    public bool IsActive { get; set; } = true;

    public override string ToString() => $"{Code} - {Name}";
}

/// <summary>سند دارای شماره و وضعیت (سفارش، دستور کار، ...).</summary>
public abstract class DocumentEntity : AuditableEntity, ISiteScoped
{
    [Required, MaxLength(40), Display(Name = "شماره")]
    public string Number { get; set; } = string.Empty;

    [Display(Name = "تاریخ سند")]
    public DateTime DocumentDate { get; set; } = DateTime.UtcNow;

    [MaxLength(2000), Display(Name = "یادداشت")]
    public string? Notes { get; set; }

    [Display(Name = "سایت")]
    public Guid? SiteId { get; set; }
}

/// <summary>برای جست‌وجوی سراسری و نمایش در لیست‌های کشویی.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class EntityInfoAttribute(string title, string module) : Attribute
{
    public string Title { get; } = title;
    public string Module { get; } = module;
    public string? Icon { get; init; }
    /// <summary>مسیر در API و UI، مثلاً items</summary>
    public string? Route { get; init; }
    public bool AllowImport { get; init; } = true;
}

/// <summary>مشخص می‌کند یک خاصیت Guid به کدام موجودیت ارجاع دارد (برای ساخت خودکار فرم و لیست کشویی).</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class LookupAttribute(Type target) : Attribute
{
    public Type Target { get; } = target;
}

/// <summary>ستون در جدول‌های عمومی نمایش داده نشود.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class HiddenInGridAttribute : Attribute;
