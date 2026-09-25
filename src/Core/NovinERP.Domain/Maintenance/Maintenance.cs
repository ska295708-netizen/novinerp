using System.ComponentModel.DataAnnotations;
using NovinERP.Domain.Common;
using NovinERP.Domain.HR;
using NovinERP.Domain.MasterData;
using NovinERP.Domain.Resources;

namespace NovinERP.Domain.Maintenance;

[EntityInfo("برنامه نگهداری (PM)", "نگهداری و تعمیرات", Route = "maintenance-plans", Icon = "event_repeat")]
public class MaintenancePlan : MasterEntity
{
    [Display(Name = "ماشین"), Lookup(typeof(Machine))]
    public Guid MachineId { get; set; }
    public Machine? Machine { get; set; }

    [Display(Name = "نوع")]
    public MaintenanceType Type { get; set; } = MaintenanceType.Preventive;

    [Display(Name = "مبنای تکرار")]
    public MaintenanceTrigger Trigger { get; set; } = MaintenanceTrigger.Calendar;

    [Display(Name = "فاصله (روز / ساعت / سیکل)")]
    public double Interval { get; set; } = 30;

    [Display(Name = "آخرین اجرا")]
    public DateTime? LastPerformedAt { get; set; }

    [Display(Name = "مقدار شمارنده در آخرین اجرا")]
    public double LastPerformedCounter { get; set; }

    [Display(Name = "سررسید بعدی")]
    public DateTime? NextDueAt { get; set; }

    [Display(Name = "مدت تخمینی (دقیقه)")]
    public int EstimatedMinutes { get; set; } = 60;

    [Display(Name = "اولویت")]
    public Priority Priority { get; set; } = Priority.Normal;

    [MaxLength(4000), Display(Name = "چک‌لیست (هر خط یک مورد)")]
    public string? Checklist { get; set; }

    [Display(Name = "تگ شرطی"), HiddenInGrid]
    public Guid? ConditionTagId { get; set; }

    [Display(Name = "آستانه شرطی")]
    public double? ConditionThreshold { get; set; }

    [Display(Name = "هشدار پیش از سررسید (روز)")]
    public int LeadDays { get; set; } = 3;
}

[EntityInfo("دستور کار تعمیرات", "نگهداری و تعمیرات", Route = "maintenance-orders", Icon = "build")]
public class MaintenanceOrder : DocumentEntity
{
    [Required, MaxLength(200), Display(Name = "عنوان")]
    public string Title { get; set; } = string.Empty;

    [Display(Name = "ماشین"), Lookup(typeof(Machine))]
    public Guid MachineId { get; set; }
    public Machine? Machine { get; set; }

    [Display(Name = "برنامه PM"), Lookup(typeof(MaintenancePlan))]
    public Guid? PlanId { get; set; }

    [Display(Name = "نوع")]
    public MaintenanceType Type { get; set; } = MaintenanceType.Corrective;

    [Display(Name = "اولویت")]
    public Priority Priority { get; set; } = Priority.Normal;

    [Display(Name = "وضعیت")]
    public CaseStatus Status { get; set; } = CaseStatus.Open;

    [MaxLength(100), Display(Name = "گزارش‌دهنده")]
    public string? ReportedBy { get; set; }

    [Display(Name = "تکنسین"), Lookup(typeof(Employee))]
    public Guid? AssignedToId { get; set; }

    [Display(Name = "زمان خرابی/درخواست")]
    public DateTime RequestedAt { get; set; } = DateTime.UtcNow;

    [Display(Name = "زمان برنامه")]
    public DateTime? ScheduledAt { get; set; }

    [Display(Name = "شروع کار")]
    public DateTime? StartedAt { get; set; }

    [Display(Name = "پایان کار")]
    public DateTime? CompletedAt { get; set; }

    [Display(Name = "ماشین متوقف شد")]
    public bool MachineStopped { get; set; }

    [MaxLength(2000), Display(Name = "شرح مشکل")]
    public string? ProblemDescription { get; set; }

    [MaxLength(2000), Display(Name = "اقدام انجام‌شده")]
    public string? WorkPerformed { get; set; }

    [MaxLength(200), Display(Name = "علت خرابی")]
    public string? FailureCause { get; set; }

    [Display(Name = "هزینه نیروی کار")]
    public decimal LaborCost { get; set; }

    [Display(Name = "هزینه قطعات")]
    public decimal PartsCost { get; set; }

    [Display(Name = "هزینه پیمانکار")]
    public decimal ExternalCost { get; set; }

    [MaxLength(4000), Display(Name = "چک‌لیست"), HiddenInGrid]
    public string? Checklist { get; set; }

    [Display(Name = "آلارم منشأ"), HiddenInGrid]
    public Guid? SourceAlarmId { get; set; }

    public decimal TotalCost => LaborCost + PartsCost + ExternalCost;
    public double? RepairMinutes => StartedAt.HasValue && CompletedAt.HasValue ? (CompletedAt.Value - StartedAt.Value).TotalMinutes : null;
    public double? DowntimeMinutes => CompletedAt.HasValue ? (CompletedAt.Value - RequestedAt).TotalMinutes : null;
}

[EntityInfo("مصرف قطعات یدکی", "نگهداری و تعمیرات", Route = "spare-part-usages", Icon = "hardware")]
public class SparePartUsage : Entity
{
    [Display(Name = "دستور تعمیرات"), Lookup(typeof(MaintenanceOrder))]
    public Guid MaintenanceOrderId { get; set; }

    [Display(Name = "قطعه"), Lookup(typeof(Item))]
    public Guid ItemId { get; set; }

    [Display(Name = "انبار"), Lookup(typeof(Warehouse))]
    public Guid? WarehouseId { get; set; }

    [Display(Name = "مقدار")]
    public decimal Quantity { get; set; }

    [Display(Name = "بهای واحد")]
    public decimal UnitCost { get; set; }
}
