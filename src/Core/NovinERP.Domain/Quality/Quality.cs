using System.ComponentModel.DataAnnotations;
using NovinERP.Domain.Common;
using NovinERP.Domain.Inventory;
using NovinERP.Domain.MasterData;
using NovinERP.Domain.Production;
using NovinERP.Domain.Resources;

namespace NovinERP.Domain.Quality;

[EntityInfo("طرح کنترل کیفیت", "کیفیت", Route = "inspection-plans", Icon = "rule")]
public class InspectionPlan : MasterEntity
{
    [Display(Name = "کالا"), Lookup(typeof(Item))]
    public Guid? ItemId { get; set; }

    [Display(Name = "نوع بازرسی")]
    public InspectionType Type { get; set; } = InspectionType.InProcess;

    [Display(Name = "ردیف عملیات")]
    public int? OperationSeq { get; set; }

    [Display(Name = "اندازه نمونه")]
    public int SampleSize { get; set; } = 5;

    [Display(Name = "تناوب (هر n قطعه)")]
    public int FrequencyUnits { get; set; } = 100;

    [MaxLength(40), Display(Name = "سطح AQL")]
    public string? Aql { get; set; } = "1.0";

    public List<QualityCharacteristic> Characteristics { get; set; } = [];
}

[EntityInfo("مشخصه کیفی", "کیفیت", Route = "characteristics", Icon = "straighten")]
public class QualityCharacteristic : AuditableEntity
{
    [Display(Name = "طرح کنترل"), Lookup(typeof(InspectionPlan))]
    public Guid InspectionPlanId { get; set; }

    [Required, MaxLength(150), Display(Name = "نام مشخصه")]
    public string Name { get; set; } = string.Empty;

    [Display(Name = "نوع")]
    public CharacteristicType Type { get; set; } = CharacteristicType.Variable;

    [Display(Name = "مقدار اسمی")]
    public double? Nominal { get; set; }

    [Display(Name = "حد پایین (LSL)")]
    public double? Lsl { get; set; }

    [Display(Name = "حد بالا (USL)")]
    public double? Usl { get; set; }

    [MaxLength(20), Display(Name = "واحد")]
    public string? Unit { get; set; }

    [Display(Name = "بحرانی (CTQ)")]
    public bool IsCritical { get; set; }

    [Display(Name = "تگ سنسور مرتبط"), HiddenInGrid]
    public Guid? DeviceTagId { get; set; }

    [MaxLength(100), Display(Name = "ابزار اندازه‌گیری")]
    public string? Gauge { get; set; }

    public bool IsInSpec(double value) => (Lsl is null || value >= Lsl) && (Usl is null || value <= Usl);
}

[EntityInfo("بازرسی", "کیفیت", Route = "inspections", Icon = "search_check")]
public class Inspection : DocumentEntity
{
    [Display(Name = "طرح کنترل"), Lookup(typeof(InspectionPlan))]
    public Guid? InspectionPlanId { get; set; }

    [Display(Name = "نوع")]
    public InspectionType Type { get; set; }

    [Display(Name = "کالا"), Lookup(typeof(Item))]
    public Guid ItemId { get; set; }
    public Item? Item { get; set; }

    [Display(Name = "دستور کار"), Lookup(typeof(WorkOrder))]
    public Guid? WorkOrderId { get; set; }

    [Display(Name = "بچ"), Lookup(typeof(Lot))]
    public Guid? LotId { get; set; }

    [Display(Name = "تأمین‌کننده"), Lookup(typeof(Supplier))]
    public Guid? SupplierId { get; set; }

    [Display(Name = "مقدار بازرسی")]
    public decimal InspectedQty { get; set; }

    [Display(Name = "مقدار مردود")]
    public decimal RejectedQty { get; set; }

    [Display(Name = "نتیجه")]
    public InspectionResult Result { get; set; } = InspectionResult.Pending;

    [MaxLength(100), Display(Name = "بازرس")]
    public string? Inspector { get; set; }

    public List<InspectionMeasurement> Measurements { get; set; } = [];
}

[EntityInfo("نتایج اندازه‌گیری", "کیفیت", Route = "measurements", Icon = "monitoring")]
public class InspectionMeasurement : Entity
{
    [Display(Name = "بازرسی"), Lookup(typeof(Inspection))]
    public Guid InspectionId { get; set; }

    [Display(Name = "مشخصه"), Lookup(typeof(QualityCharacteristic))]
    public Guid CharacteristicId { get; set; }
    public QualityCharacteristic? Characteristic { get; set; }

    [Display(Name = "شماره نمونه")]
    public int SampleNo { get; set; }

    [Display(Name = "زیرگروه")]
    public int Subgroup { get; set; }

    [Display(Name = "مقدار اندازه‌گیری")]
    public double? Value { get; set; }

    [Display(Name = "قبول")]
    public bool Passed { get; set; }

    [Display(Name = "زمان")]
    public DateTime MeasuredAt { get; set; } = DateTime.UtcNow;

    [Display(Name = "ماشین"), Lookup(typeof(Machine))]
    public Guid? MachineId { get; set; }
}

[EntityInfo("گزارش عدم انطباق (NCR)", "کیفیت", Route = "ncrs", Icon = "report_problem")]
public class NonConformance : DocumentEntity
{
    [Required, MaxLength(200), Display(Name = "عنوان")]
    public string Title { get; set; } = string.Empty;

    [Display(Name = "کالا"), Lookup(typeof(Item))]
    public Guid? ItemId { get; set; }

    [Display(Name = "بچ"), Lookup(typeof(Lot))]
    public Guid? LotId { get; set; }

    [Display(Name = "دستور کار"), Lookup(typeof(WorkOrder))]
    public Guid? WorkOrderId { get; set; }

    [Display(Name = "بازرسی"), Lookup(typeof(Inspection))]
    public Guid? InspectionId { get; set; }

    [Display(Name = "تأمین‌کننده"), Lookup(typeof(Supplier))]
    public Guid? SupplierId { get; set; }

    [Display(Name = "مقدار معیوب")]
    public decimal Quantity { get; set; }

    [Display(Name = "شدت")]
    public Severity Severity { get; set; } = Severity.Major;

    [Display(Name = "وضعیت")]
    public CaseStatus Status { get; set; } = CaseStatus.Open;

    [Display(Name = "تصمیم (Disposition)")]
    public NcrDisposition Disposition { get; set; } = NcrDisposition.Pending;

    [MaxLength(2000), Display(Name = "شرح عیب")]
    public string? DefectDescription { get; set; }

    [MaxLength(2000), Display(Name = "علت ریشه‌ای")]
    public string? RootCause { get; set; }

    [Display(Name = "هزینه کیفیت")]
    public decimal CostOfQuality { get; set; }
}

[EntityInfo("اقدام اصلاحی/پیشگیرانه (CAPA)", "کیفیت", Route = "capas", Icon = "healing")]
public class CorrectiveAction : DocumentEntity
{
    [Required, MaxLength(200), Display(Name = "عنوان")]
    public string Title { get; set; } = string.Empty;

    [Display(Name = "NCR مرتبط"), Lookup(typeof(NonConformance))]
    public Guid? NonConformanceId { get; set; }

    [Display(Name = "پیشگیرانه")]
    public bool IsPreventive { get; set; }

    [MaxLength(2000), Display(Name = "تحلیل ۵ چرا / ایشیکاوا")]
    public string? Analysis { get; set; }

    [MaxLength(2000), Display(Name = "اقدام")]
    public string? Action { get; set; }

    [MaxLength(100), Display(Name = "مسئول")]
    public string? Owner { get; set; }

    [Display(Name = "مهلت")]
    public DateTime? DueDate { get; set; }

    [Display(Name = "وضعیت")]
    public CaseStatus Status { get; set; } = CaseStatus.Open;

    [MaxLength(1000), Display(Name = "بررسی اثربخشی")]
    public string? EffectivenessCheck { get; set; }
}
