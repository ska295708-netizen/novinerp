using System.ComponentModel.DataAnnotations;
using NovinERP.Domain.Common;
using NovinERP.Domain.MasterData;
using NovinERP.Domain.Resources;

namespace NovinERP.Domain.Engineering;

[EntityInfo("فهرست مواد (BOM)", "مهندسی", Route = "boms", Icon = "account_tree")]
public class Bom : AuditableEntity
{
    [Display(Name = "محصول"), Lookup(typeof(Item))]
    public Guid ItemId { get; set; }
    public Item? Item { get; set; }

    [MaxLength(20), Display(Name = "نسخه")]
    public string Version { get; set; } = "1";

    [Display(Name = "مقدار پایه")]
    public decimal BaseQuantity { get; set; } = 1;

    [Display(Name = "پیش‌فرض")]
    public bool IsDefault { get; set; } = true;

    [Display(Name = "تأییدشده")]
    public bool IsApproved { get; set; }

    [Display(Name = "معتبر از")]
    public DateOnly? ValidFrom { get; set; }

    [Display(Name = "معتبر تا")]
    public DateOnly? ValidTo { get; set; }

    [MaxLength(500), Display(Name = "توضیحات")]
    public string? Description { get; set; }

    public List<BomLine> Lines { get; set; } = [];
}

[EntityInfo("اقلام BOM", "مهندسی", Route = "bom-lines", Icon = "list")]
public class BomLine : AuditableEntity
{
    [Display(Name = "BOM"), Lookup(typeof(Bom))]
    public Guid BomId { get; set; }

    [Display(Name = "ردیف")]
    public int LineNo { get; set; }

    [Display(Name = "جزء"), Lookup(typeof(Item))]
    public Guid ComponentId { get; set; }
    public Item? Component { get; set; }

    [Display(Name = "مقدار")]
    public decimal Quantity { get; set; }

    [Display(Name = "درصد ضایعات")]
    public decimal ScrapPercent { get; set; }

    [Display(Name = "مصرف در عملیات (ردیف)")]
    public int? OperationSeq { get; set; }

    [Display(Name = "کسر خودکار (Backflush)")]
    public bool Backflush { get; set; } = true;

    [Display(Name = "فانتوم")]
    public bool IsPhantom { get; set; }

    [MaxLength(200), Display(Name = "محل نصب / یادداشت")]
    public string? Reference { get; set; }

    public decimal GrossQuantity => Quantity * (1 + ScrapPercent / 100m);
}

[EntityInfo("مسیر تولید (Routing)", "مهندسی", Route = "routings", Icon = "route")]
public class Routing : AuditableEntity
{
    [Display(Name = "محصول"), Lookup(typeof(Item))]
    public Guid ItemId { get; set; }
    public Item? Item { get; set; }

    [MaxLength(20), Display(Name = "نسخه")]
    public string Version { get; set; } = "1";

    [Display(Name = "پیش‌فرض")]
    public bool IsDefault { get; set; } = true;

    [MaxLength(500), Display(Name = "توضیحات")]
    public string? Description { get; set; }

    public List<RoutingOperation> Operations { get; set; } = [];
}

[EntityInfo("عملیات مسیر تولید", "مهندسی", Route = "routing-operations", Icon = "linear_scale")]
public class RoutingOperation : AuditableEntity
{
    [Display(Name = "مسیر"), Lookup(typeof(Routing))]
    public Guid RoutingId { get; set; }

    [Display(Name = "ردیف عملیات")]
    public int Sequence { get; set; } = 10;

    [Required, MaxLength(200), Display(Name = "شرح عملیات")]
    public string Name { get; set; } = string.Empty;

    [Display(Name = "مرکز کاری"), Lookup(typeof(WorkCenter))]
    public Guid WorkCenterId { get; set; }
    public WorkCenter? WorkCenter { get; set; }

    [Display(Name = "ماشین ترجیحی"), Lookup(typeof(Machine))]
    public Guid? PreferredMachineId { get; set; }

    [Display(Name = "زمان راه‌اندازی (دقیقه)")]
    public decimal SetupMinutes { get; set; }

    [Display(Name = "زمان اجرا برای هر واحد (دقیقه)")]
    public decimal RunMinutesPerUnit { get; set; }

    [Display(Name = "زمان انتظار/صف (دقیقه)")]
    public decimal QueueMinutes { get; set; }

    [Display(Name = "زمان جابجایی (دقیقه)")]
    public decimal MoveMinutes { get; set; }

    [Display(Name = "تعداد اپراتور")]
    public decimal Operators { get; set; } = 1;

    [Display(Name = "نیاز به بازرسی")]
    public bool RequiresInspection { get; set; }

    [Display(Name = "پیمانکاری")]
    public bool IsSubcontracted { get; set; }

    [MaxLength(2000), Display(Name = "دستورالعمل کار (SOP)")]
    public string? WorkInstructions { get; set; }

    public decimal TotalMinutes(decimal qty) => SetupMinutes + RunMinutesPerUnit * qty + QueueMinutes + MoveMinutes;
}

[EntityInfo("درخواست تغییر مهندسی (ECO)", "مهندسی", Route = "engineering-changes", Icon = "published_with_changes")]
public class EngineeringChange : DocumentEntity
{
    [Required, MaxLength(200), Display(Name = "عنوان")]
    public string Title { get; set; } = string.Empty;

    [Display(Name = "کالا"), Lookup(typeof(Item))]
    public Guid? ItemId { get; set; }

    [MaxLength(2000), Display(Name = "دلیل تغییر")]
    public string? Reason { get; set; }

    [MaxLength(2000), Display(Name = "شرح تغییر")]
    public string? ChangeDescription { get; set; }

    [Display(Name = "وضعیت")]
    public CaseStatus Status { get; set; } = CaseStatus.Open;

    [Display(Name = "تاریخ اجرا")]
    public DateOnly? EffectiveDate { get; set; }

    [MaxLength(100), Display(Name = "تأییدکننده")]
    public string? ApprovedBy { get; set; }
}
