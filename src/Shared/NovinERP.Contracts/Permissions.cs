using System.Reflection;

namespace NovinERP.Contracts;

/// <summary>
/// فهرست کامل مجوزهای سیستم. هر مجوز به صورت "ماژول.منبع.عمل" تعریف می‌شود و
/// می‌تواند به نقش‌ها یا مستقیماً به کاربر داده شود. کلاینت‌ها (وب، دسکتاپ، اندروید)
/// از همین فهرست برای نمایش/مخفی‌سازی امکانات استفاده می‌کنند.
/// </summary>
public static class Permissions
{
    public const string ClaimType = "permission";
    public const string All = "*";

    public static class Dashboard
    {
        public const string View = "Dashboard.View";
        public const string Executive = "Dashboard.Executive";
    }

    public static class MasterData
    {
        public const string View = "MasterData.View";
        public const string Edit = "MasterData.Edit";
        public const string Delete = "MasterData.Delete";
    }

    public static class Engineering
    {
        public const string View = "Engineering.View";
        public const string Edit = "Engineering.Edit";
        public const string Approve = "Engineering.Approve";
    }

    public static class Production
    {
        public const string View = "Production.View";
        public const string Create = "Production.Create";
        public const string Release = "Production.Release";
        public const string Report = "Production.Report";
        public const string Close = "Production.Close";
        public const string Terminal = "Production.Terminal";
    }

    public static class Planning
    {
        public const string View = "Planning.View";
        public const string RunMrp = "Planning.RunMrp";
        public const string Schedule = "Planning.Schedule";
    }

    public static class Inventory
    {
        public const string View = "Inventory.View";
        public const string Post = "Inventory.Post";
        public const string Count = "Inventory.Count";
        public const string ViewCost = "Inventory.ViewCost";
    }

    public static class Sales
    {
        public const string View = "Sales.View";
        public const string Edit = "Sales.Edit";
    }

    public static class Purchasing
    {
        public const string View = "Purchasing.View";
        public const string Edit = "Purchasing.Edit";
        public const string Approve = "Purchasing.Approve";
    }

    public static class Quality
    {
        public const string View = "Quality.View";
        public const string Inspect = "Quality.Inspect";
        public const string Ncr = "Quality.Ncr";
        public const string Release = "Quality.Release";
    }

    public static class Maintenance
    {
        public const string View = "Maintenance.View";
        public const string Request = "Maintenance.Request";
        public const string Execute = "Maintenance.Execute";
        public const string Plan = "Maintenance.Plan";
    }

    public static class IIoT
    {
        public const string View = "IIoT.View";
        public const string Configure = "IIoT.Configure";
        public const string AckAlarms = "IIoT.AckAlarms";
    }

    public static class RemoteControl
    {
        public const string View = "RemoteControl.View";
        public const string Execute = "RemoteControl.Execute";
        public const string Approve = "RemoteControl.Approve";
        public const string EmergencyStop = "RemoteControl.EmergencyStop";
        public const string Configure = "RemoteControl.Configure";
    }

    public static class Finance
    {
        public const string View = "Finance.View";
        public const string Edit = "Finance.Edit";
        public const string Post = "Finance.Post";
        public const string Close = "Finance.Close";
    }

    public static class Reports
    {
        public const string View = "Reports.View";
        public const string Export = "Reports.Export";
        public const string Schedule = "Reports.Schedule";
    }

    public static class HR
    {
        public const string View = "HR.View";
        public const string Edit = "HR.Edit";
    }

    public static class Integration
    {
        public const string View = "Integration.View";
        public const string Manage = "Integration.Manage";
        public const string Import = "Integration.Import";
        public const string Export = "Integration.Export";
    }

    public static class Administration
    {
        public const string Users = "Admin.Users";
        public const string Roles = "Admin.Roles";
        public const string Settings = "Admin.Settings";
        public const string Audit = "Admin.Audit";
        public const string Backup = "Admin.Backup";
        public const string Restore = "Admin.Restore";
    }

    private static readonly Dictionary<string, string> Titles = new()
    {
        ["Dashboard"] = "داشبورد", ["MasterData"] = "اطلاعات پایه", ["Engineering"] = "مهندسی محصول",
        ["Production"] = "تولید", ["Planning"] = "برنامه‌ریزی", ["Inventory"] = "انبار",
        ["Sales"] = "فروش", ["Purchasing"] = "خرید", ["Quality"] = "کیفیت",
        ["Maintenance"] = "نگهداری و تعمیرات", ["IIoT"] = "اینترنت اشیای صنعتی",
        ["RemoteControl"] = "کنترل از راه دور", ["Reports"] = "گزارش‌ها", ["HR"] = "نیروی انسانی",
        ["Integration"] = "یکپارچه‌سازی", ["Admin"] = "مدیریت سیستم", ["Finance"] = "حسابداری و مالی",

        ["View"] = "مشاهده", ["Edit"] = "ویرایش", ["Delete"] = "حذف", ["Create"] = "ایجاد",
        ["Approve"] = "تأیید", ["Release"] = "آزادسازی", ["Report"] = "ثبت گزارش", ["Close"] = "بستن",
        ["Terminal"] = "ترمینال اپراتور", ["RunMrp"] = "اجرای MRP", ["Schedule"] = "زمان‌بندی",
        ["Post"] = "ثبت تراکنش", ["Count"] = "انبارگردانی", ["ViewCost"] = "مشاهده بها",
        ["Inspect"] = "بازرسی", ["Ncr"] = "عدم انطباق", ["Request"] = "درخواست", ["Execute"] = "اجرا",
        ["Plan"] = "برنامه PM", ["Configure"] = "پیکربندی", ["AckAlarms"] = "تأیید آلارم",
        ["EmergencyStop"] = "توقف اضطراری", ["Export"] = "خروجی", ["Manage"] = "مدیریت",
        ["Import"] = "ورود داده", ["Users"] = "کاربران", ["Roles"] = "نقش‌ها", ["Settings"] = "تنظیمات",
        ["Audit"] = "ممیزی", ["Backup"] = "پشتیبان‌گیری", ["Restore"] = "بازیابی پشتیبان", ["Executive"] = "داشبورد مدیریتی"
    };

    /// <summary>همهٔ مجوزها به همراه عنوان فارسی، گروه‌بندی‌شده بر اساس ماژول.</summary>
    public static IReadOnlyList<PermissionInfo> GetAll()
    {
        var list = new List<PermissionInfo>();
        foreach (var nested in typeof(Permissions).GetNestedTypes(BindingFlags.Public | BindingFlags.Static))
        {
            foreach (var f in nested.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
                         .Where(f => f.IsLiteral && f.FieldType == typeof(string)))
            {
                var value = (string)f.GetRawConstantValue()!;
                var parts = value.Split('.');
                list.Add(new PermissionInfo(value,
                    Titles.GetValueOrDefault(parts[0], parts[0]),
                    Titles.GetValueOrDefault(parts[^1], parts[^1])));
            }
        }
        return list;
    }

    public static bool Has(IEnumerable<string> granted, string required)
    {
        foreach (var g in granted)
        {
            if (g == All || g == required) return true;
            if (g.EndsWith(".*") && required.StartsWith(g[..^1], StringComparison.Ordinal)) return true;
        }
        return false;
    }
}

public sealed record PermissionInfo(string Value, string Module, string Title);

/// <summary>نقش‌های پیش‌فرض سیستم.</summary>
public static class SystemRoles
{
    public const string Administrator = "مدیر سیستم";
    public const string PlantManager = "مدیر کارخانه";
    public const string Planner = "برنامه‌ریز تولید";
    public const string Supervisor = "سرپرست تولید";
    public const string Operator = "اپراتور";
    public const string QualityInspector = "بازرس کیفیت";
    public const string MaintenanceTech = "تکنسین تعمیرات";
    public const string Warehouse = "انباردار";
    public const string Accountant = "حسابدار";
    public const string Viewer = "بیننده";
}
