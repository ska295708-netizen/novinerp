using System.ComponentModel.DataAnnotations;
using System.Reflection;
using NovinERP.Application.Common;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.Engineering;
using NovinERP.Domain.IIoT;
using NovinERP.Domain.Inventory;
using NovinERP.Domain.Planning;
using NovinERP.Domain.Platform;
using NovinERP.Domain.Production;

namespace NovinERP.Application.Data;

public sealed class FieldDescriptor
{
    public required PropertyInfo Property { get; init; }
    public string Name => Property.Name;
    public required string Title { get; init; }
    public required string Kind { get; init; } // string,int,long,decimal,double,bool,date,datetime,time,enum,guid,lookup
    public bool Required { get; init; }
    public bool ReadOnly { get; init; }
    public bool ShowInGrid { get; init; }
    public int? MaxLength { get; init; }
    public Type? LookupType { get; init; }
    public Type? EnumType { get; init; }
    public Type ClrType => Nullable.GetUnderlyingType(Property.PropertyType) ?? Property.PropertyType;
    public bool IsNullable => !Property.PropertyType.IsValueType || Nullable.GetUnderlyingType(Property.PropertyType) is not null;
}

public sealed class EntityDescriptor
{
    public required Type Type { get; init; }
    public required string Route { get; init; }
    public required string Title { get; init; }
    public required string Module { get; init; }
    public string? Icon { get; init; }
    public bool AllowImport { get; init; }
    public bool CanCreate { get; init; } = true;
    public bool CanEdit { get; init; } = true;
    public bool CanDelete { get; init; } = true;
    public required string ViewPermission { get; init; }
    public required string EditPermission { get; init; }
    public required IReadOnlyList<FieldDescriptor> Fields { get; init; }
    public PropertyInfo? KeyProperty => Type.GetProperty("Id");
    public PropertyInfo? UniqueProperty { get; init; }

    public FieldDescriptor? Field(string name) => Fields.FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public string DisplayText(object entity)
    {
        string? Get(string p) => Type.GetProperty(p)?.GetValue(entity)?.ToString();
        var code = Get("Code");
        var name = Get("Name") ?? Get("Title");
        if (Type.GetProperty("FirstName") is not null) return $"{code} - {Get("FirstName")} {Get("LastName")}";
        if (code is not null && name is not null) return $"{code} - {name}";
        if (Get("Number") is { } number) return name is null ? number : $"{number} - {name}";
        if (name is not null) return name;
        if (Get("LotNumber") is { } lot) return lot;
        if (Get("Serial") is { } serial) return serial;
        if (Get("Version") is { } version) return $"نسخه {version}";
        return Get("Id") ?? "";
    }

    public EntityMetadataDto ToDto(Func<Type, string?> routeOf) => new(Route, Title, Module, Icon, AllowImport,
        Fields.Select(f => new EntityFieldDto(f.Name, f.Title, f.Kind, f.Required, f.ReadOnly, f.ShowInGrid, f.MaxLength,
            f.LookupType is null ? null : routeOf(f.LookupType),
            f.EnumType is null ? null : Enum.GetValues(f.EnumType).Cast<Enum>().Select(e => new LookupItem(Guid.Empty, e.ToString() + "|" + e.Title())).ToList()))
        .ToList());
}

/// <summary>
/// رجیستری متادیتای موجودیت‌ها: از روی ویژگی‌های [EntityInfo]، [Display]، [Lookup] و DataAnnotations
/// به صورت خودکار فرم، جدول، API، ورود/خروج داده و مجوزها را برای ده‌ها موجودیت فراهم می‌کند.
/// </summary>
public sealed class EntityRegistry
{
    private static readonly Dictionary<string, (string View, string Edit)> ModulePermissions = new()
    {
        ["سازمان"] = (Permissions.MasterData.View, Permissions.MasterData.Edit),
        ["اطلاعات پایه"] = (Permissions.MasterData.View, Permissions.MasterData.Edit),
        ["منابع تولید"] = (Permissions.MasterData.View, Permissions.MasterData.Edit),
        ["مهندسی"] = (Permissions.Engineering.View, Permissions.Engineering.Edit),
        ["انبار"] = (Permissions.Inventory.View, Permissions.Inventory.Post),
        ["فروش"] = (Permissions.Sales.View, Permissions.Sales.Edit),
        ["خرید"] = (Permissions.Purchasing.View, Permissions.Purchasing.Edit),
        ["برنامه‌ریزی"] = (Permissions.Planning.View, Permissions.Planning.RunMrp),
        ["تولید"] = (Permissions.Production.View, Permissions.Production.Create),
        ["نیروی انسانی"] = (Permissions.HR.View, Permissions.HR.Edit),
        ["کیفیت"] = (Permissions.Quality.View, Permissions.Quality.Inspect),
        ["نگهداری و تعمیرات"] = (Permissions.Maintenance.View, Permissions.Maintenance.Plan),
        ["اینترنت اشیای صنعتی"] = (Permissions.IIoT.View, Permissions.IIoT.Configure),
        ["کنترل از راه دور"] = (Permissions.RemoteControl.View, Permissions.RemoteControl.Configure),
        ["سیستم"] = (Permissions.Administration.Audit, Permissions.Administration.Settings),
        ["یکپارچه‌سازی"] = (Permissions.Integration.View, Permissions.Integration.Manage),
        ["گزارش‌ها"] = (Permissions.Reports.View, Permissions.Reports.Schedule),
    };

    // موجودیت‌هایی که فقط از طریق فرایندهای کسب‌وکار تغییر می‌کنند (یکپارچگی داده)
    private static readonly HashSet<Type> ReadOnlyTypes =
    [
        typeof(StockBalance), typeof(InventoryTransaction), typeof(AuditLog), typeof(IntegrationLog),
        typeof(RemoteCommandExecution), typeof(MrpRun), typeof(MrpSuggestion), typeof(LotGenealogy),
        typeof(ProductionReport), typeof(Alarm), typeof(Notification), typeof(Attachment)
    ];

    private static readonly HashSet<Type> NoCreateTypes = [typeof(WorkOrder), typeof(WorkOrderOperation), typeof(WorkOrderMaterial)];

    private static readonly HashSet<string> AuditFields = ["CreatedAt", "CreatedBy", "ModifiedAt", "ModifiedBy"];

    private readonly Dictionary<string, EntityDescriptor> _byRoute = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Type, EntityDescriptor> _byType = new();

    public EntityRegistry()
    {
        var types = typeof(Entity).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && t.GetCustomAttribute<EntityInfoAttribute>() is not null);
        foreach (var t in types)
        {
            var info = t.GetCustomAttribute<EntityInfoAttribute>()!;
            var route = info.Route ?? t.Name.ToLowerInvariant();
            var perms = ModulePermissions.GetValueOrDefault(info.Module, (Permissions.MasterData.View, Permissions.MasterData.Edit));
            var readOnly = ReadOnlyTypes.Contains(t);
            var d = new EntityDescriptor
            {
                Type = t, Route = route, Title = info.Title, Module = info.Module, Icon = info.Icon,
                AllowImport = info.AllowImport && !readOnly,
                CanCreate = !readOnly && !NoCreateTypes.Contains(t),
                CanEdit = !readOnly,
                CanDelete = !readOnly && t != typeof(WorkOrderOperation),
                ViewPermission = perms.Item1, EditPermission = perms.Item2,
                Fields = BuildFields(t),
                UniqueProperty = t.GetProperty("Code") ?? t.GetProperty("Number")
            };
            _byRoute[route] = d;
            _byType[t] = d;
        }
    }

    public IReadOnlyCollection<EntityDescriptor> All => _byType.Values;
    public EntityDescriptor? ByRoute(string route) => _byRoute.GetValueOrDefault(route);
    public EntityDescriptor? ByType(Type t) => _byType.GetValueOrDefault(t);
    public string? RouteOf(Type t) => _byType.GetValueOrDefault(t)?.Route;

    public IEnumerable<IGrouping<string, EntityDescriptor>> ByModule() =>
        _byType.Values.OrderBy(d => d.Title).GroupBy(d => d.Module);

    private static IReadOnlyList<FieldDescriptor> BuildFields(Type t)
    {
        var list = new List<FieldDescriptor>();
        // ترتیب: ابتدا خصوصیات خود کلاس سپس کلاس‌های پایه (Code/Name بالاتر)
        var props = t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p is { CanRead: true, CanWrite: true } && p.GetIndexParameters().Length == 0)
            .OrderBy(p => p.Name is "Code" or "Number" ? 0 : p.Name is "Name" or "Title" or "FirstName" or "LastName" ? 1 : p.DeclaringType == typeof(AuditableEntity) || p.DeclaringType == typeof(Entity) ? 9 : 5)
            .ThenBy(p => p.MetadataToken);

        foreach (var p in props)
        {
            if (p.GetCustomAttribute<ScaffoldColumnAttribute>() is { Scaffold: false }) continue;
            var type = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
            string kind;
            Type? lookup = p.GetCustomAttribute<LookupAttribute>()?.Target;
            Type? enumType = null;
            if (lookup is not null) kind = "lookup";
            else if (type == typeof(string)) kind = "string";
            else if (type == typeof(int) || type == typeof(short)) kind = "int";
            else if (type == typeof(long)) kind = "long";
            else if (type == typeof(decimal)) kind = "decimal";
            else if (type == typeof(double) || type == typeof(float)) kind = "double";
            else if (type == typeof(bool)) kind = "bool";
            else if (type == typeof(DateTime)) kind = "datetime";
            else if (type == typeof(DateOnly)) kind = "date";
            else if (type == typeof(TimeOnly)) kind = "time";
            else if (type == typeof(Guid)) kind = "guid";
            else if (type.IsEnum) { kind = "enum"; enumType = type; }
            else continue; // ناوبری‌ها و مجموعه‌ها

            var display = p.GetCustomAttribute<DisplayAttribute>();
            var isKey = p.Name == "Id";
            var isAudit = AuditFields.Contains(p.Name);
            list.Add(new FieldDescriptor
            {
                Property = p,
                Title = display?.GetName() ?? p.Name,
                Kind = kind,
                Required = p.GetCustomAttribute<RequiredAttribute>() is not null || (lookup is not null && !IsNullableType(p.PropertyType)),
                ReadOnly = isKey || isAudit,
                ShowInGrid = !isKey && p.GetCustomAttribute<HiddenInGridAttribute>() is null && p.Name is not ("Description" or "Notes" or "ModifiedBy" or "ModifiedAt" or "CreatedBy")
                             && !(kind == "guid" && lookup is null),
                MaxLength = p.GetCustomAttribute<MaxLengthAttribute>()?.Length,
                LookupType = lookup,
                EnumType = enumType
            });
        }
        return list;
    }

    private static bool IsNullableType(Type t) => !t.IsValueType || Nullable.GetUnderlyingType(t) is not null;

    public static string EnumTitle(Type enumType, object value) => value is Enum e ? e.Title() : Enum.ToObject(enumType, value).ToString() ?? "";
}
