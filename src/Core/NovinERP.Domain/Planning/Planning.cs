using System.ComponentModel.DataAnnotations;
using NovinERP.Domain.Common;
using NovinERP.Domain.MasterData;

namespace NovinERP.Domain.Planning;

[EntityInfo("اجرای MRP", "برنامه‌ریزی", Route = "mrp-runs", Icon = "calculate", AllowImport = false)]
public class MrpRun : AuditableEntity
{
    [Display(Name = "زمان اجرا")]
    public DateTime RunAt { get; set; } = DateTime.UtcNow;

    [Display(Name = "افق برنامه‌ریزی (روز)")]
    public int HorizonDays { get; set; } = 90;

    [Display(Name = "شامل پیش‌بینی")]
    public bool IncludeForecast { get; set; } = true;

    [Display(Name = "لحاظ موجودی اطمینان")]
    public bool RespectSafetyStock { get; set; } = true;

    [Display(Name = "تعداد پیشنهاد")]
    public int SuggestionCount { get; set; }

    [Display(Name = "مدت اجرا (ms)")]
    public long DurationMs { get; set; }

    [MaxLength(40), Display(Name = "وضعیت")]
    public string Status { get; set; } = "Completed";

    public List<MrpSuggestion> Suggestions { get; set; } = [];
}

[EntityInfo("پیشنهاد MRP", "برنامه‌ریزی", Route = "mrp-suggestions", Icon = "lightbulb", AllowImport = false)]
public class MrpSuggestion : Entity
{
    [Display(Name = "اجرای MRP"), Lookup(typeof(MrpRun))]
    public Guid MrpRunId { get; set; }

    [Display(Name = "نوع")]
    public MrpSuggestionType Type { get; set; }

    [Display(Name = "کالا"), Lookup(typeof(Item))]
    public Guid ItemId { get; set; }
    public Item? Item { get; set; }

    [Display(Name = "سطح BOM")]
    public int BomLevel { get; set; }

    [Display(Name = "مقدار")]
    public decimal Quantity { get; set; }

    [Display(Name = "تاریخ نیاز")]
    public DateTime NeedDate { get; set; }

    [Display(Name = "تاریخ صدور سفارش")]
    public DateTime ReleaseDate { get; set; }

    [Display(Name = "نیاز ناخالص")]
    public decimal GrossRequirement { get; set; }

    [Display(Name = "موجودی در دسترس")]
    public decimal ProjectedOnHand { get; set; }

    [MaxLength(500), Display(Name = "منشأ تقاضا (Pegging)")]
    public string? Pegging { get; set; }

    [Display(Name = "اجراشده")]
    public bool IsFirmed { get; set; }

    [Display(Name = "سند ایجادشده"), HiddenInGrid]
    public Guid? CreatedDocumentId { get; set; }

    public bool IsLate => ReleaseDate < DateTime.UtcNow.Date;
}
