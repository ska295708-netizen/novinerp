using System.ComponentModel.DataAnnotations;
using NovinERP.Domain.Common;
using NovinERP.Domain.Organization;

namespace NovinERP.Domain.Resources;

[EntityInfo("مرکز کاری / خط تولید", "منابع تولید", Route = "work-centers", Icon = "precision_manufacturing")]
public class WorkCenter : MasterEntity, ISiteScoped
{
    [Display(Name = "سایت"), Lookup(typeof(Site))]
    public Guid? SiteId { get; set; }

    [Display(Name = "واحد"), Lookup(typeof(Department))]
    public Guid? DepartmentId { get; set; }

    [Display(Name = "تقویم کاری"), Lookup(typeof(WorkCalendar))]
    public Guid? CalendarId { get; set; }

    [Display(Name = "تعداد ایستگاه موازی")]
    public int ParallelCapacity { get; set; } = 1;

    [Display(Name = "ساعات کاری روزانه")]
    public decimal HoursPerDay { get; set; } = 16;

    [Display(Name = "راندمان (%)")]
    public decimal EfficiencyPercent { get; set; } = 90;

    [Display(Name = "نرخ ماشین (ریال/ساعت)")]
    public decimal MachineRatePerHour { get; set; }

    [Display(Name = "نرخ دستمزد (ریال/ساعت)")]
    public decimal LaborRatePerHour { get; set; }

    [Display(Name = "نرخ سربار (ریال/ساعت)")]
    public decimal OverheadRatePerHour { get; set; }

    [Display(Name = "انبار پای کار"), Lookup(typeof(MasterData.Warehouse))]
    public Guid? WipWarehouseId { get; set; }

    [Display(Name = "هدف OEE (%)")]
    public decimal OeeTarget { get; set; } = 85;

    [MaxLength(20), Display(Name = "رنگ نمایش")]
    public string? Color { get; set; }

    public List<Machine> Machines { get; set; } = [];

    /// <summary>ظرفیت مؤثر روزانه بر حسب دقیقه.</summary>
    public decimal EffectiveMinutesPerDay => HoursPerDay * 60 * ParallelCapacity * EfficiencyPercent / 100m;
}

[EntityInfo("ماشین / تجهیز", "منابع تولید", Route = "machines", Icon = "settings_suggest")]
public class Machine : MasterEntity, ISiteScoped
{
    [Display(Name = "سایت"), Lookup(typeof(Site))]
    public Guid? SiteId { get; set; }

    [Display(Name = "مرکز کاری"), Lookup(typeof(WorkCenter))]
    public Guid? WorkCenterId { get; set; }
    public WorkCenter? WorkCenter { get; set; }

    [MaxLength(100), Display(Name = "سازنده")]
    public string? Manufacturer { get; set; }

    [MaxLength(100), Display(Name = "مدل")]
    public string? Model { get; set; }

    [MaxLength(100), Display(Name = "شماره سریال")]
    public string? SerialNumber { get; set; }

    [Display(Name = "تاریخ نصب")]
    public DateOnly? InstallDate { get; set; }

    [MaxLength(64), Display(Name = "کد دارایی")]
    public string? AssetTag { get; set; }

    [Display(Name = "زمان سیکل ایده‌آل (ثانیه)")]
    public double IdealCycleTimeSeconds { get; set; } = 30;

    [Display(Name = "تعداد در هر سیکل")]
    public int UnitsPerCycle { get; set; } = 1;

    [Display(Name = "توان نامی (kW)")]
    public decimal? RatedPowerKw { get; set; }

    [Display(Name = "بحرانیت (A/B/C)"), MaxLength(1)]
    public string Criticality { get; set; } = "B";

    // -------- وضعیت زنده (از IIoT به‌روزرسانی می‌شود) --------
    [Display(Name = "وضعیت")]
    public MachineState State { get; set; } = MachineState.Unknown;

    [Display(Name = "زمان تغییر وضعیت"), HiddenInGrid]
    public DateTime? StateSince { get; set; }

    [Display(Name = "شمارنده کل"), HiddenInGrid]
    public long TotalCount { get; set; }

    [Display(Name = "ساعت کارکرد"), HiddenInGrid]
    public double RunHours { get; set; }

    [Display(Name = "تعداد سیکل"), HiddenInGrid]
    public long CycleCount { get; set; }

    [Display(Name = "دستور کار جاری"), HiddenInGrid]
    public Guid? CurrentWorkOrderOperationId { get; set; }
}

[EntityInfo("ابزار / قالب", "منابع تولید", Route = "tools", Icon = "handyman")]
public class Tool : MasterEntity
{
    [MaxLength(50), Display(Name = "نوع")]
    public string? ToolType { get; set; }

    [Display(Name = "تعداد حفره (Cavity)")]
    public int Cavities { get; set; } = 1;

    [Display(Name = "عمر مفید (ضرب/شات)")]
    public long LifeShots { get; set; }

    [Display(Name = "شات مصرف‌شده")]
    public long UsedShots { get; set; }

    [Display(Name = "ماشین فعلی"), Lookup(typeof(Machine))]
    public Guid? CurrentMachineId { get; set; }

    [Display(Name = "تاریخ کالیبراسیون بعدی")]
    public DateOnly? NextCalibrationDate { get; set; }

    public decimal LifeUsedPercent => LifeShots == 0 ? 0 : Math.Round(UsedShots * 100m / LifeShots, 1);
}
