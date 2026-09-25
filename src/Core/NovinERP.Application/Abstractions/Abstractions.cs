using Microsoft.EntityFrameworkCore;
using NovinERP.Contracts;
using NovinERP.Domain.Engineering;
using NovinERP.Domain.Finance;
using NovinERP.Domain.HR;
using NovinERP.Domain.IIoT;
using NovinERP.Domain.Inventory;
using NovinERP.Domain.Maintenance;
using NovinERP.Domain.MasterData;
using NovinERP.Domain.Organization;
using NovinERP.Domain.Planning;
using NovinERP.Domain.Platform;
using NovinERP.Domain.Production;
using NovinERP.Domain.Purchasing;
using NovinERP.Domain.Quality;
using NovinERP.Domain.Resources;
using NovinERP.Domain.Sales;

namespace NovinERP.Application.Abstractions;

/// <summary>دسترسی لایهٔ کاربرد به پایگاه داده (پیاده‌سازی با EF Core در لایه زیرساخت).</summary>
public interface IAppDbContext
{
    DbSet<Site> Sites { get; }
    DbSet<Department> Departments { get; }
    DbSet<CostCenter> CostCenters { get; }
    DbSet<WorkCalendar> WorkCalendars { get; }
    DbSet<CalendarHoliday> CalendarHolidays { get; }
    DbSet<Shift> Shifts { get; }

    DbSet<UnitOfMeasure> Uoms { get; }
    DbSet<UomConversion> UomConversions { get; }
    DbSet<ItemCategory> ItemCategories { get; }
    DbSet<Item> Items { get; }
    DbSet<Customer> Customers { get; }
    DbSet<Supplier> Suppliers { get; }
    DbSet<Warehouse> Warehouses { get; }
    DbSet<StorageLocation> StorageLocations { get; }

    DbSet<WorkCenter> WorkCenters { get; }
    DbSet<Machine> Machines { get; }
    DbSet<Tool> Tools { get; }

    DbSet<Bom> Boms { get; }
    DbSet<BomLine> BomLines { get; }
    DbSet<Routing> Routings { get; }
    DbSet<RoutingOperation> RoutingOperations { get; }
    DbSet<EngineeringChange> EngineeringChanges { get; }

    DbSet<Lot> Lots { get; }
    DbSet<SerialNumber> SerialNumbers { get; }
    DbSet<StockBalance> StockBalances { get; }
    DbSet<InventoryTransaction> InventoryTransactions { get; }
    DbSet<StockCount> StockCounts { get; }
    DbSet<StockCountLine> StockCountLines { get; }

    DbSet<SalesOrder> SalesOrders { get; }
    DbSet<Account> Accounts { get; }
    DbSet<FiscalYear> FiscalYears { get; }
    DbSet<JournalEntry> JournalEntries { get; }
    DbSet<JournalLine> JournalLines { get; }
    DbSet<TreasuryAccount> TreasuryAccounts { get; }
    DbSet<Invoice> Invoices { get; }
    DbSet<InvoiceLine> InvoiceLines { get; }
    DbSet<Payment> Payments { get; }
    DbSet<PaymentAllocation> PaymentAllocations { get; }
    DbSet<SalesOrderLine> SalesOrderLines { get; }
    DbSet<DemandForecast> DemandForecasts { get; }
    DbSet<PurchaseRequest> PurchaseRequests { get; }
    DbSet<PurchaseOrder> PurchaseOrders { get; }
    DbSet<PurchaseOrderLine> PurchaseOrderLines { get; }

    DbSet<MrpRun> MrpRuns { get; }
    DbSet<MrpSuggestion> MrpSuggestions { get; }

    DbSet<WorkOrder> WorkOrders { get; }
    DbSet<WorkOrderOperation> WorkOrderOperations { get; }
    DbSet<WorkOrderMaterial> WorkOrderMaterials { get; }
    DbSet<ProductionReport> ProductionReports { get; }
    DbSet<DowntimeReason> DowntimeReasons { get; }
    DbSet<ScrapReason> ScrapReasons { get; }
    DbSet<DowntimeEvent> DowntimeEvents { get; }
    DbSet<LotGenealogy> LotGenealogies { get; }

    DbSet<Employee> Employees { get; }
    DbSet<Skill> Skills { get; }
    DbSet<EmployeeSkill> EmployeeSkills { get; }
    DbSet<Attendance> Attendances { get; }

    DbSet<InspectionPlan> InspectionPlans { get; }
    DbSet<QualityCharacteristic> QualityCharacteristics { get; }
    DbSet<Inspection> Inspections { get; }
    DbSet<InspectionMeasurement> InspectionMeasurements { get; }
    DbSet<NonConformance> NonConformances { get; }
    DbSet<CorrectiveAction> CorrectiveActions { get; }

    DbSet<MaintenancePlan> MaintenancePlans { get; }
    DbSet<MaintenanceOrder> MaintenanceOrders { get; }
    DbSet<SparePartUsage> SparePartUsages { get; }

    DbSet<Device> Devices { get; }
    DbSet<DeviceTag> DeviceTags { get; }
    DbSet<TagSample> TagSamples { get; }
    DbSet<TagHourlyAggregate> TagHourlyAggregates { get; }
    DbSet<AlarmRule> AlarmRules { get; }
    DbSet<Alarm> Alarms { get; }
    DbSet<RemoteCommand> RemoteCommands { get; }
    DbSet<RemoteCommandExecution> RemoteCommandExecutions { get; }
    DbSet<Recipe> Recipes { get; }
    DbSet<RecipeParameter> RecipeParameters { get; }

    DbSet<AuditLog> AuditLogs { get; }
    DbSet<Notification> Notifications { get; }
    DbSet<Attachment> Attachments { get; }
    DbSet<NumberSequence> NumberSequences { get; }
    DbSet<AppSetting> AppSettings { get; }
    DbSet<ApiKey> ApiKeys { get; }
    DbSet<WebhookSubscription> WebhookSubscriptions { get; }
    DbSet<IntegrationLog> IntegrationLogs { get; }
    DbSet<ScheduledReport> ScheduledReports { get; }

    /// <summary>برای به‌روزرسانی‌های پرتکرار (مانند IIoT) ثبت ممیزی را خاموش می‌کند.</summary>
    bool AuditEnabled { get; set; }

    DbSet<TEntity> Set<TEntity>() where TEntity : class;
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
    Task ExecuteInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken ct = default);
}

public interface ICurrentUser
{
    Guid? UserId { get; }
    string UserName { get; }
    bool IsAuthenticated { get; }
    Guid? SiteId { get; }
    string? IpAddress { get; }
    bool HasPermission(string permission);
}

/// <summary>تعیین هویت سیستمی برای Scopeهای پس‌زمینه (زمان‌بند، IIoT، ...).</summary>
public interface ISystemIdentityScope
{
    void SetSystem(string name = "system");
}

/// <summary>انتشار رویدادهای بلادرنگ به کلاینت‌ها (SignalR) و مؤلفه‌های داخلی (Blazor).</summary>
public interface ILiveNotifier
{
    Task TelemetryAsync(IReadOnlyList<TelemetryDto> values);
    Task MachineStateAsync(MachineStateChangedDto dto);
    Task AlarmRaisedAsync(AlarmDto alarm);
    Task AlarmChangedAsync(AlarmDto alarm);
    Task NotificationAsync(NotificationDto notification, Guid? userId = null);
    Task WorkOrderChangedAsync(WorkOrderChangedDto dto);
    Task CommandStatusAsync(CommandStatusDto dto);
    Task DeviceStatusAsync(DeviceStatusDto dto);
}

/// <summary>درگاه ارتباط با تجهیزات (پیاده‌سازی در ماژول IIoT).</summary>
public interface IDeviceGateway
{
    Task<bool> WriteTagAsync(Guid deviceId, Guid tagId, double value, CancellationToken ct = default);
    Task<bool> WriteTagAsync(Guid deviceId, Guid tagId, string value, CancellationToken ct = default);
    Task<DeviceTestResult> TestAsync(Guid deviceId, CancellationToken ct = default);
    Task RestartDeviceAsync(Guid deviceId, CancellationToken ct = default);
    bool IsConnected(Guid deviceId);
}

/// <summary>انتشار رویدادهای یکپارچه‌سازی به سیستم‌های بیرونی (Webhook و ...).</summary>
public interface IIntegrationEventPublisher
{
    Task PublishAsync(string eventName, object payload, CancellationToken ct = default);
}

/// <summary>تولید فایل‌های خروجی جدولی (Excel/CSV/JSON/XML/PDF).</summary>
public interface ITabularExporter
{
    byte[] Export(string title, IReadOnlyList<ReportColumnDto> columns, IReadOnlyList<Dictionary<string, object?>> rows, string format,
        IReadOnlyDictionary<string, string>? summary = null);
}

/// <summary>خواندن فایل‌های ورودی جدولی به صورت ردیف‌های کلید/مقدار.</summary>
public interface ITabularImporter
{
    IReadOnlyList<Dictionary<string, string?>> Read(Stream stream, string fileName);
}

public interface IFileStorage
{
    Task<string> SaveAsync(Stream content, string fileName, CancellationToken ct = default);
    Task<Stream> OpenAsync(string path, CancellationToken ct = default);
    Task DeleteAsync(string path, CancellationToken ct = default);
}

/// <summary>ارسال پیامک/ایمیل برای اعلان‌های خارجی.</summary>
public interface IExternalNotifier
{
    Task SendAsync(string recipients, string subject, string body, CancellationToken ct = default);
}

public sealed class BusinessException(string message) : Exception(message);

public sealed class NotFoundException(string entity, object key) : Exception($"{entity} با شناسه «{key}» یافت نشد.");

public sealed class ForbiddenException(string message = "شما مجوز انجام این عملیات را ندارید.") : Exception(message);
