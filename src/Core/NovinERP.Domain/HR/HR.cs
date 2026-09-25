using System.ComponentModel.DataAnnotations;
using NovinERP.Domain.Common;
using NovinERP.Domain.Organization;

namespace NovinERP.Domain.HR;

[EntityInfo("پرسنل", "نیروی انسانی", Route = "employees", Icon = "badge")]
public class Employee : AuditableEntity, ISiteScoped
{
    [Required, MaxLength(30), Display(Name = "کد پرسنلی")]
    public string Code { get; set; } = string.Empty;

    [Required, MaxLength(80), Display(Name = "نام")]
    public string FirstName { get; set; } = string.Empty;

    [Required, MaxLength(80), Display(Name = "نام خانوادگی")]
    public string LastName { get; set; } = string.Empty;

    [MaxLength(10), Display(Name = "کد ملی")]
    public string? NationalCode { get; set; }

    [MaxLength(30), Display(Name = "موبایل")]
    public string? Mobile { get; set; }

    [MaxLength(100), Display(Name = "سمت")]
    public string? JobTitle { get; set; }

    [Display(Name = "سایت"), Lookup(typeof(Site))]
    public Guid? SiteId { get; set; }

    [Display(Name = "واحد"), Lookup(typeof(Department))]
    public Guid? DepartmentId { get; set; }

    [Display(Name = "شیفت پیش‌فرض"), Lookup(typeof(Shift))]
    public Guid? DefaultShiftId { get; set; }

    [Display(Name = "نرخ ساعتی")]
    public decimal HourlyRate { get; set; }

    [MaxLength(64), Display(Name = "کارت RFID/بارکد")]
    public string? BadgeNumber { get; set; }

    [Display(Name = "تاریخ استخدام")]
    public DateOnly? HireDate { get; set; }

    [Display(Name = "فعال")]
    public bool IsActive { get; set; } = true;

    [Display(Name = "کاربر سیستم"), HiddenInGrid]
    public Guid? UserId { get; set; }

    public List<EmployeeSkill> Skills { get; set; } = [];

    public string FullName => $"{FirstName} {LastName}";
    public override string ToString() => $"{Code} - {FullName}";
}

[EntityInfo("مهارت", "نیروی انسانی", Route = "skills", Icon = "workspace_premium")]
public class Skill : MasterEntity
{
    [Display(Name = "نیاز به گواهی")]
    public bool RequiresCertificate { get; set; }
}

[EntityInfo("ماتریس مهارت", "نیروی انسانی", Route = "employee-skills", Icon = "grid_on")]
public class EmployeeSkill : Entity
{
    [Display(Name = "پرسنل"), Lookup(typeof(Employee))]
    public Guid EmployeeId { get; set; }

    [Display(Name = "مهارت"), Lookup(typeof(Skill))]
    public Guid SkillId { get; set; }

    /// <summary>سطح ۱ (آموزش‌دیده) تا ۴ (مربی)</summary>
    [Range(1, 4), Display(Name = "سطح (۱ تا ۴)")]
    public int Level { get; set; } = 1;

    [Display(Name = "انقضای گواهی")]
    public DateOnly? CertificateExpiry { get; set; }
}

[EntityInfo("حضور و غیاب", "نیروی انسانی", Route = "attendance", Icon = "how_to_reg")]
public class Attendance : Entity
{
    [Display(Name = "پرسنل"), Lookup(typeof(Employee))]
    public Guid EmployeeId { get; set; }

    [Display(Name = "ورود")]
    public DateTime CheckIn { get; set; }

    [Display(Name = "خروج")]
    public DateTime? CheckOut { get; set; }

    [Display(Name = "شیفت"), Lookup(typeof(Shift))]
    public Guid? ShiftId { get; set; }

    [MaxLength(20), Display(Name = "منبع")]
    public string Source { get; set; } = "Terminal";
}
