using System.ComponentModel.DataAnnotations;
using NovinERP.Domain.Common;
using NovinERP.Domain.Engineering;
using NovinERP.Domain.HR;
using NovinERP.Domain.Inventory;
using NovinERP.Domain.MasterData;
using NovinERP.Domain.Resources;
using NovinERP.Domain.Sales;

namespace NovinERP.Domain.Production;

[EntityInfo("دستور کار تولید", "تولید", Route = "work-orders", Icon = "assignment")]
public class WorkOrder : DocumentEntity
{
    [Display(Name = "محصول"), Lookup(typeof(Item))]
    public Guid ItemId { get; set; }
    public Item? Item { get; set; }

    [Display(Name = "BOM"), Lookup(typeof(Bom))]
    public Guid? BomId { get; set; }

    [Display(Name = "مسیر تولید"), Lookup(typeof(Routing))]
    public Guid? RoutingId { get; set; }

    [Display(Name = "مقدار برنامه")]
    public decimal PlannedQty { get; set; }

    [Display(Name = "تولید سالم")]
    public decimal GoodQty { get; set; }

    [Display(Name = "ضایعات")]
    public decimal ScrapQty { get; set; }

    [Display(Name = "دوباره‌کاری")]
    public decimal ReworkQty { get; set; }

    [Display(Name = "وضعیت")]
    public WorkOrderStatus Status { get; set; } = WorkOrderStatus.Draft;

    [Display(Name = "اولویت")]
    public Priority Priority { get; set; } = Priority.Normal;

    [Display(Name = "شروع برنامه")]
    public DateTime PlannedStart { get; set; } = DateTime.UtcNow;

    [Display(Name = "پایان برنامه")]
    public DateTime PlannedEnd { get; set; } = DateTime.UtcNow.AddDays(1);

    [Display(Name = "شروع واقعی")]
    public DateTime? ActualStart { get; set; }

    [Display(Name = "پایان واقعی")]
    public DateTime? ActualEnd { get; set; }

    [Display(Name = "موعد تحویل")]
    public DateTime? DueDate { get; set; }

    [Display(Name = "سفارش فروش"), Lookup(typeof(SalesOrder))]
    public Guid? SalesOrderId { get; set; }

    [Display(Name = "دستور کار والد"), HiddenInGrid]
    public Guid? ParentWorkOrderId { get; set; }

    [Display(Name = "انبار مواد"), Lookup(typeof(Warehouse))]
    public Guid? SourceWarehouseId { get; set; }

    [Display(Name = "انبار محصول"), Lookup(typeof(Warehouse))]
    public Guid? TargetWarehouseId { get; set; }

    [MaxLength(60), Display(Name = "شماره بچ خروجی")]
    public string? OutputLotNumber { get; set; }

    // ---------- بهای تمام‌شده ----------
    [Display(Name = "بهای مواد")]
    public decimal MaterialCost { get; set; }

    [Display(Name = "بهای دستمزد")]
    public decimal LaborCost { get; set; }

    [Display(Name = "بهای ماشین")]
    public decimal MachineCost { get; set; }

    [Display(Name = "سربار")]
    public decimal OverheadCost { get; set; }

    [Display(Name = "بهای استاندارد")]
    public decimal StandardCost { get; set; }

    public List<WorkOrderOperation> Operations { get; set; } = [];
    public List<WorkOrderMaterial> Materials { get; set; } = [];

    public decimal TotalCost => MaterialCost + LaborCost + MachineCost + OverheadCost;
    public decimal UnitCost => GoodQty == 0 ? 0 : Math.Round(TotalCost / GoodQty, 2);
    public decimal ProgressPercent => PlannedQty == 0 ? 0 : Math.Min(100, Math.Round(GoodQty * 100 / PlannedQty, 1));
    public decimal RemainingQty => Math.Max(0, PlannedQty - GoodQty);
    public bool IsLate => Status is not (WorkOrderStatus.Completed or WorkOrderStatus.Closed or WorkOrderStatus.Cancelled)
                          && DueDate.HasValue && DueDate.Value < DateTime.UtcNow;
}

[EntityInfo("عملیات دستور کار", "تولید", Route = "work-order-operations", Icon = "view_timeline", AllowImport = false)]
public class WorkOrderOperation : AuditableEntity
{
    [Display(Name = "دستور کار"), Lookup(typeof(WorkOrder))]
    public Guid WorkOrderId { get; set; }
    public WorkOrder? WorkOrder { get; set; }

    [Display(Name = "ردیف")]
    public int Sequence { get; set; }

    [Required, MaxLength(200), Display(Name = "عملیات")]
    public string Name { get; set; } = string.Empty;

    [Display(Name = "مرکز کاری"), Lookup(typeof(WorkCenter))]
    public Guid WorkCenterId { get; set; }
    public WorkCenter? WorkCenter { get; set; }

    [Display(Name = "ماشین"), Lookup(typeof(Machine))]
    public Guid? MachineId { get; set; }
    public Machine? Machine { get; set; }

    [Display(Name = "وضعیت")]
    public OperationStatus Status { get; set; } = OperationStatus.Pending;

    [Display(Name = "زمان راه‌اندازی (دقیقه)")]
    public decimal SetupMinutes { get; set; }

    [Display(Name = "زمان اجرا/واحد (دقیقه)")]
    public decimal RunMinutesPerUnit { get; set; }

    [Display(Name = "شروع برنامه")]
    public DateTime? PlannedStart { get; set; }

    [Display(Name = "پایان برنامه")]
    public DateTime? PlannedEnd { get; set; }

    [Display(Name = "شروع واقعی")]
    public DateTime? ActualStart { get; set; }

    [Display(Name = "پایان واقعی")]
    public DateTime? ActualEnd { get; set; }

    [Display(Name = "تولید سالم")]
    public decimal GoodQty { get; set; }

    [Display(Name = "ضایعات")]
    public decimal ScrapQty { get; set; }

    [Display(Name = "دقایق کار ثبت‌شده")]
    public decimal ActualRunMinutes { get; set; }

    [Display(Name = "دقایق نیروی انسانی")]
    public decimal ActualLaborMinutes { get; set; }

    [Display(Name = "نیاز به بازرسی")]
    public bool RequiresInspection { get; set; }

    [MaxLength(2000), Display(Name = "دستورالعمل"), HiddenInGrid]
    public string? WorkInstructions { get; set; }

    public decimal PlannedMinutes(decimal qty) => SetupMinutes + RunMinutesPerUnit * qty;
}

[EntityInfo("مواد دستور کار", "تولید", Route = "work-order-materials", Icon = "inventory", AllowImport = false)]
public class WorkOrderMaterial : Entity
{
    [Display(Name = "دستور کار"), Lookup(typeof(WorkOrder))]
    public Guid WorkOrderId { get; set; }

    [Display(Name = "کالا"), Lookup(typeof(Item))]
    public Guid ItemId { get; set; }
    public Item? Item { get; set; }

    [Display(Name = "عملیات مصرف")]
    public int? OperationSeq { get; set; }

    [Display(Name = "مقدار لازم")]
    public decimal RequiredQty { get; set; }

    [Display(Name = "مقدار صادرشده")]
    public decimal IssuedQty { get; set; }

    [Display(Name = "کسر خودکار")]
    public bool Backflush { get; set; }

    [Display(Name = "بهای واحد")]
    public decimal UnitCost { get; set; }

    public decimal ShortageQty => Math.Max(0, RequiredQty - IssuedQty);
}

/// <summary>گزارش تولید / کارکرد اپراتور (Labor & Production reporting).</summary>
[EntityInfo("گزارش تولید", "تولید", Route = "production-reports", Icon = "fact_check", AllowImport = false)]
public class ProductionReport : AuditableEntity, ISiteScoped
{
    [Display(Name = "سایت"), HiddenInGrid]
    public Guid? SiteId { get; set; }

    [Display(Name = "دستور کار"), Lookup(typeof(WorkOrder))]
    public Guid WorkOrderId { get; set; }
    public WorkOrder? WorkOrder { get; set; }

    [Display(Name = "عملیات"), Lookup(typeof(WorkOrderOperation))]
    public Guid? OperationId { get; set; }

    [Display(Name = "ماشین"), Lookup(typeof(Machine))]
    public Guid? MachineId { get; set; }

    [Display(Name = "پرسنل"), Lookup(typeof(Employee))]
    public Guid? EmployeeId { get; set; }

    [Display(Name = "شیفت"), Lookup(typeof(Organization.Shift))]
    public Guid? ShiftId { get; set; }

    [Display(Name = "شروع")]
    public DateTime StartTime { get; set; }

    [Display(Name = "پایان")]
    public DateTime EndTime { get; set; }

    [Display(Name = "تعداد سالم")]
    public decimal GoodQty { get; set; }

    [Display(Name = "تعداد ضایعات")]
    public decimal ScrapQty { get; set; }

    [Display(Name = "دلیل ضایعات"), Lookup(typeof(ScrapReason))]
    public Guid? ScrapReasonId { get; set; }

    [Display(Name = "بچ خروجی"), Lookup(typeof(Lot))]
    public Guid? LotId { get; set; }

    [MaxLength(20), Display(Name = "منبع")]
    public string Source { get; set; } = "Manual"; // Manual | Sensor | Terminal | Mobile

    [MaxLength(500), Display(Name = "توضیحات")]
    public string? Remarks { get; set; }

    public double DurationMinutes => (EndTime - StartTime).TotalMinutes;
}

[EntityInfo("دلیل توقف", "تولید", Route = "downtime-reasons", Icon = "report")]
public class DowntimeReason : MasterEntity
{
    [Display(Name = "دسته")]
    public DowntimeCategory Category { get; set; }

    [Display(Name = "برنامه‌ریزی‌شده (خارج از OEE)")]
    public bool IsPlanned { get; set; }

    [Display(Name = "کد خطای PLC")]
    public int? PlcFaultCode { get; set; }

    [MaxLength(20), Display(Name = "رنگ")]
    public string? Color { get; set; }
}

[EntityInfo("دلیل ضایعات", "تولید", Route = "scrap-reasons", Icon = "delete_sweep")]
public class ScrapReason : MasterEntity
{
    [Display(Name = "قابل دوباره‌کاری")]
    public bool IsReworkable { get; set; }
}

[EntityInfo("رویداد توقف", "تولید", Route = "downtime-events", Icon = "timer_off")]
public class DowntimeEvent : AuditableEntity, ISiteScoped
{
    [Display(Name = "سایت"), HiddenInGrid]
    public Guid? SiteId { get; set; }

    [Display(Name = "ماشین"), Lookup(typeof(Machine))]
    public Guid MachineId { get; set; }
    public Machine? Machine { get; set; }

    [Display(Name = "شروع")]
    public DateTime StartTime { get; set; }

    [Display(Name = "پایان")]
    public DateTime? EndTime { get; set; }

    [Display(Name = "دلیل"), Lookup(typeof(DowntimeReason))]
    public Guid? ReasonId { get; set; }
    public DowntimeReason? Reason { get; set; }

    [Display(Name = "دستور کار"), Lookup(typeof(WorkOrder))]
    public Guid? WorkOrderId { get; set; }

    [Display(Name = "کد خطا")]
    public int? FaultCode { get; set; }

    [MaxLength(20), Display(Name = "منبع")]
    public string Source { get; set; } = "Manual";

    [MaxLength(500), Display(Name = "توضیحات")]
    public string? Remarks { get; set; }

    public double DurationMinutes => ((EndTime ?? DateTime.UtcNow) - StartTime).TotalMinutes;
}

/// <summary>پیوند ژنولوژی (Genealogy) برای ردیابی پیشرو/پسرو بچ‌ها.</summary>
[EntityInfo("ژنولوژی بچ", "تولید", Route = "lot-genealogy", Icon = "family_history", AllowImport = false)]
public class LotGenealogy : Entity
{
    [Display(Name = "بچ والد (محصول)"), Lookup(typeof(Lot))]
    public Guid ParentLotId { get; set; }

    [Display(Name = "بچ فرزند (مصرفی)"), Lookup(typeof(Lot))]
    public Guid ChildLotId { get; set; }

    [Display(Name = "مقدار مصرف")]
    public decimal Quantity { get; set; }

    [Display(Name = "دستور کار"), Lookup(typeof(WorkOrder))]
    public Guid? WorkOrderId { get; set; }

    [Display(Name = "زمان")]
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}
