using System.ComponentModel.DataAnnotations;
using NovinERP.Domain.Common;

namespace NovinERP.Domain.Organization;

[EntityInfo("سایت / کارخانه", "سازمان", Route = "sites", Icon = "factory")]
public class Site : MasterEntity
{
    [MaxLength(300), Display(Name = "آدرس")]
    public string? Address { get; set; }

    [MaxLength(50), Display(Name = "منطقه زمانی")]
    public string TimeZone { get; set; } = "Asia/Tehran";

    [MaxLength(30), Display(Name = "تلفن")]
    public string? Phone { get; set; }
}

[EntityInfo("واحد سازمانی", "سازمان", Route = "departments", Icon = "account_tree")]
public class Department : MasterEntity, ISiteScoped
{
    [Display(Name = "سایت"), Lookup(typeof(Site))]
    public Guid? SiteId { get; set; }

    [Display(Name = "واحد بالادستی"), Lookup(typeof(Department))]
    public Guid? ParentId { get; set; }

    [Display(Name = "مرکز هزینه"), Lookup(typeof(CostCenter))]
    public Guid? CostCenterId { get; set; }
}

[EntityInfo("مرکز هزینه", "سازمان", Route = "cost-centers", Icon = "payments")]
public class CostCenter : MasterEntity
{
    [Display(Name = "نرخ سربار (ریال/ساعت)")]
    public decimal OverheadRatePerHour { get; set; }
}

[EntityInfo("تقویم کاری", "سازمان", Route = "calendars", Icon = "calendar_month")]
public class WorkCalendar : MasterEntity
{
    [Display(Name = "الگوی شیفت")]
    public ShiftPattern Pattern { get; set; } = ShiftPattern.Double;

    /// <summary>روزهای کاری هفته به صورت بیت‌فلگ (شنبه=۱ ... جمعه=۶۴).</summary>
    [Display(Name = "روزهای کاری (بیت)")]
    public int WorkingDaysMask { get; set; } = 0b0111111; // شنبه تا پنجشنبه

    public List<CalendarHoliday> Holidays { get; set; } = [];

    /// <summary>آیا روز داده‌شده روز کاری است؟ (شنبه = اولین روز هفته ایرانی)</summary>
    public bool IsWorkingDay(DateOnly date)
    {
        if (Holidays.Any(h => h.Date == date)) return false;
        var persianIndex = ((int)date.DayOfWeek + 1) % 7; // Saturday -> 0
        return (WorkingDaysMask & (1 << persianIndex)) != 0;
    }
}

[EntityInfo("تعطیلات", "سازمان", Route = "holidays", Icon = "event_busy")]
public class CalendarHoliday : AuditableEntity
{
    [Display(Name = "تقویم"), Lookup(typeof(WorkCalendar))]
    public Guid WorkCalendarId { get; set; }

    [Display(Name = "تاریخ")]
    public DateOnly Date { get; set; }

    [MaxLength(200), Display(Name = "عنوان")]
    public string Title { get; set; } = string.Empty;
}

[EntityInfo("شیفت کاری", "سازمان", Route = "shifts", Icon = "schedule")]
public class Shift : MasterEntity, ISiteScoped
{
    [Display(Name = "سایت"), Lookup(typeof(Site))]
    public Guid? SiteId { get; set; }

    [Display(Name = "ساعت شروع")]
    public TimeOnly StartTime { get; set; } = new(7, 0);

    [Display(Name = "ساعت پایان")]
    public TimeOnly EndTime { get; set; } = new(15, 0);

    [Display(Name = "استراحت (دقیقه)")]
    public int BreakMinutes { get; set; } = 30;

    [Display(Name = "ترتیب")]
    public int Sequence { get; set; }

    public double NetHours
    {
        get
        {
            var span = EndTime - StartTime; // TimeOnly wraps around midnight
            return Math.Max(0, span.TotalHours - BreakMinutes / 60.0);
        }
    }

    public bool Contains(TimeOnly t) =>
        StartTime <= EndTime ? t >= StartTime && t < EndTime : t >= StartTime || t < EndTime;
}
