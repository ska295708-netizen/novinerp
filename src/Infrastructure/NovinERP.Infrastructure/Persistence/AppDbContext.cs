using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using NovinERP.Application.Abstractions;
using NovinERP.Domain.Common;
using NovinERP.Domain.Finance;
using NovinERP.Domain.Engineering;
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
using NovinERP.Infrastructure.Identity;

namespace NovinERP.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options, ICurrentUser? currentUser = null)
    : IdentityDbContext<AppUser, AppRole, Guid>(options), IAppDbContext
{
    /// <summary>برای به‌روزرسانی‌های پرتکرار (IIoT) ممیزی خاموش می‌شود.</summary>
    public bool AuditEnabled { get; set; } = true;

    private static readonly HashSet<Type> NotAudited =
    [
        typeof(AuditLog), typeof(IntegrationLog), typeof(TagSample), typeof(TagHourlyAggregate), typeof(Notification),
        typeof(StockBalance), typeof(NumberSequence), typeof(RefreshToken), typeof(Alarm)
    ];

    // parent → child relationships that cascade on delete (document lines)
    private static readonly HashSet<(Type Dependent, Type Principal)> CascadePairs =
    [
        (typeof(BomLine), typeof(Bom)), (typeof(RoutingOperation), typeof(Routing)),
        (typeof(SalesOrderLine), typeof(SalesOrder)), (typeof(PurchaseOrderLine), typeof(PurchaseOrder)),
        (typeof(WorkOrderOperation), typeof(WorkOrder)), (typeof(WorkOrderMaterial), typeof(WorkOrder)),
        (typeof(InspectionMeasurement), typeof(Inspection)), (typeof(QualityCharacteristic), typeof(InspectionPlan)),
        (typeof(DeviceTag), typeof(Device)), (typeof(RecipeParameter), typeof(Recipe)), (typeof(MrpSuggestion), typeof(MrpRun)),
        (typeof(CalendarHoliday), typeof(WorkCalendar)), (typeof(StockCountLine), typeof(StockCount)), (typeof(EmployeeSkill), typeof(Employee)),
        (typeof(JournalLine), typeof(JournalEntry)), (typeof(InvoiceLine), typeof(Invoice)), (typeof(PaymentAllocation), typeof(Payment))
    ];

    public DbSet<Site> Sites => Set<Site>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<CostCenter> CostCenters => Set<CostCenter>();
    public DbSet<WorkCalendar> WorkCalendars => Set<WorkCalendar>();
    public DbSet<CalendarHoliday> CalendarHolidays => Set<CalendarHoliday>();
    public DbSet<Shift> Shifts => Set<Shift>();
    public DbSet<UnitOfMeasure> Uoms => Set<UnitOfMeasure>();
    public DbSet<UomConversion> UomConversions => Set<UomConversion>();
    public DbSet<ItemCategory> ItemCategories => Set<ItemCategory>();
    public DbSet<Item> Items => Set<Item>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<StorageLocation> StorageLocations => Set<StorageLocation>();
    public DbSet<WorkCenter> WorkCenters => Set<WorkCenter>();
    public DbSet<Machine> Machines => Set<Machine>();
    public DbSet<Tool> Tools => Set<Tool>();
    public DbSet<Bom> Boms => Set<Bom>();
    public DbSet<BomLine> BomLines => Set<BomLine>();
    public DbSet<Routing> Routings => Set<Routing>();
    public DbSet<RoutingOperation> RoutingOperations => Set<RoutingOperation>();
    public DbSet<EngineeringChange> EngineeringChanges => Set<EngineeringChange>();
    public DbSet<Lot> Lots => Set<Lot>();
    public DbSet<SerialNumber> SerialNumbers => Set<SerialNumber>();
    public DbSet<StockBalance> StockBalances => Set<StockBalance>();
    public DbSet<InventoryTransaction> InventoryTransactions => Set<InventoryTransaction>();
    public DbSet<StockCount> StockCounts => Set<StockCount>();
    public DbSet<StockCountLine> StockCountLines => Set<StockCountLine>();
    public DbSet<SalesOrder> SalesOrders => Set<SalesOrder>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<FiscalYear> FiscalYears => Set<FiscalYear>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<JournalLine> JournalLines => Set<JournalLine>();
    public DbSet<TreasuryAccount> TreasuryAccounts => Set<TreasuryAccount>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceLine> InvoiceLines => Set<InvoiceLine>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<PaymentAllocation> PaymentAllocations => Set<PaymentAllocation>();
    public DbSet<SalesOrderLine> SalesOrderLines => Set<SalesOrderLine>();
    public DbSet<DemandForecast> DemandForecasts => Set<DemandForecast>();
    public DbSet<PurchaseRequest> PurchaseRequests => Set<PurchaseRequest>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PurchaseOrderLine> PurchaseOrderLines => Set<PurchaseOrderLine>();
    public DbSet<MrpRun> MrpRuns => Set<MrpRun>();
    public DbSet<MrpSuggestion> MrpSuggestions => Set<MrpSuggestion>();
    public DbSet<WorkOrder> WorkOrders => Set<WorkOrder>();
    public DbSet<WorkOrderOperation> WorkOrderOperations => Set<WorkOrderOperation>();
    public DbSet<WorkOrderMaterial> WorkOrderMaterials => Set<WorkOrderMaterial>();
    public DbSet<ProductionReport> ProductionReports => Set<ProductionReport>();
    public DbSet<DowntimeReason> DowntimeReasons => Set<DowntimeReason>();
    public DbSet<ScrapReason> ScrapReasons => Set<ScrapReason>();
    public DbSet<DowntimeEvent> DowntimeEvents => Set<DowntimeEvent>();
    public DbSet<LotGenealogy> LotGenealogies => Set<LotGenealogy>();
    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<Skill> Skills => Set<Skill>();
    public DbSet<EmployeeSkill> EmployeeSkills => Set<EmployeeSkill>();
    public DbSet<Attendance> Attendances => Set<Attendance>();
    public DbSet<InspectionPlan> InspectionPlans => Set<InspectionPlan>();
    public DbSet<QualityCharacteristic> QualityCharacteristics => Set<QualityCharacteristic>();
    public DbSet<Inspection> Inspections => Set<Inspection>();
    public DbSet<InspectionMeasurement> InspectionMeasurements => Set<InspectionMeasurement>();
    public DbSet<NonConformance> NonConformances => Set<NonConformance>();
    public DbSet<CorrectiveAction> CorrectiveActions => Set<CorrectiveAction>();
    public DbSet<MaintenancePlan> MaintenancePlans => Set<MaintenancePlan>();
    public DbSet<MaintenanceOrder> MaintenanceOrders => Set<MaintenanceOrder>();
    public DbSet<SparePartUsage> SparePartUsages => Set<SparePartUsage>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<DeviceTag> DeviceTags => Set<DeviceTag>();
    public DbSet<TagSample> TagSamples => Set<TagSample>();
    public DbSet<TagHourlyAggregate> TagHourlyAggregates => Set<TagHourlyAggregate>();
    public DbSet<AlarmRule> AlarmRules => Set<AlarmRule>();
    public DbSet<Alarm> Alarms => Set<Alarm>();
    public DbSet<RemoteCommand> RemoteCommands => Set<RemoteCommand>();
    public DbSet<RemoteCommandExecution> RemoteCommandExecutions => Set<RemoteCommandExecution>();
    public DbSet<Recipe> Recipes => Set<Recipe>();
    public DbSet<RecipeParameter> RecipeParameters => Set<RecipeParameter>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<Idempotency.IdempotencyRecord> IdempotencyRecords => Set<Idempotency.IdempotencyRecord>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<NumberSequence> NumberSequences => Set<NumberSequence>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<WebhookSubscription> WebhookSubscriptions => Set<WebhookSubscription>();
    public DbSet<IntegrationLog> IntegrationLogs => Set<IntegrationLog>();
    public DbSet<ScheduledReport> ScheduledReports => Set<ScheduledReport>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        builder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        builder.Properties<DateTime?>().HaveConversion<NullableUtcDateTimeConverter>();
        if (Database.IsSqlite())
        {
            // SQLite از decimal در تجمیع و مرتب‌سازی پشتیبانی نمی‌کند
            builder.Properties<decimal>().HaveConversion<double>();
            builder.Properties<decimal?>().HaveConversion<double?>();
        }
        else
        {
            builder.Properties<decimal>().HavePrecision(20, 4);
        }
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        b.Entity<Idempotency.IdempotencyRecord>(e =>
        {
            e.HasIndex(r => new { r.Key, r.UserName }).IsUnique();
            e.HasIndex(r => r.CreatedAt);
        });

        // ایندکس‌های کلیدی برای کارایی
        foreach (var et in b.Model.GetEntityTypes().Where(t => typeof(MasterEntity).IsAssignableFrom(t.ClrType)).ToList())
            b.Entity(et.ClrType).HasIndex(nameof(MasterEntity.Code));
        foreach (var et in b.Model.GetEntityTypes().Where(t => typeof(DocumentEntity).IsAssignableFrom(t.ClrType)).ToList())
            b.Entity(et.ClrType).HasIndex(nameof(DocumentEntity.Number));

        b.Entity<Item>().HasIndex(x => x.Barcode);
        b.Entity<WorkOrder>().HasIndex(x => new { x.Status, x.PlannedStart });
        b.Entity<WorkOrder>().HasIndex(x => x.ItemId);
        b.Entity<WorkOrderOperation>().HasIndex(x => new { x.WorkCenterId, x.Status });
        b.Entity<StockBalance>().HasIndex(x => new { x.ItemId, x.WarehouseId, x.LotId });
        b.Entity<InventoryTransaction>().HasIndex(x => new { x.ItemId, x.TransactionDate });
        b.Entity<InventoryTransaction>().HasIndex(x => x.ReferenceId);
        b.Entity<ProductionReport>().HasIndex(x => new { x.MachineId, x.EndTime });
        b.Entity<ProductionReport>().HasIndex(x => x.WorkOrderId);
        b.Entity<DowntimeEvent>().HasIndex(x => new { x.MachineId, x.StartTime });
        b.Entity<Lot>().HasIndex(x => x.LotNumber);
        b.Entity<LotGenealogy>().HasIndex(x => x.ParentLotId);
        b.Entity<LotGenealogy>().HasIndex(x => x.ChildLotId);
        b.Entity<TagSample>().HasIndex(x => new { x.TagId, x.Timestamp });
        b.Entity<TagHourlyAggregate>().HasIndex(x => new { x.TagId, x.Hour }).IsUnique();
        b.Entity<Alarm>().HasIndex(x => new { x.State, x.RaisedAt });
        b.Entity<AuditLog>().HasIndex(x => x.Timestamp);
        b.Entity<IntegrationLog>().HasIndex(x => x.Timestamp);
        b.Entity<Notification>().HasIndex(x => new { x.UserId, x.CreatedAt });
        b.Entity<NumberSequence>().HasIndex(x => x.DocumentType).IsUnique();
        b.Entity<AppSetting>().HasIndex(x => x.Key).IsUnique();
        b.Entity<ApiKey>().HasIndex(x => x.Prefix);
        b.Entity<RefreshToken>().HasIndex(x => x.TokenHash);
        b.Entity<InspectionMeasurement>().HasIndex(x => new { x.CharacteristicId, x.MeasuredAt });
        b.Entity<RemoteCommandExecution>().HasIndex(x => x.RequestedAt);
        b.Entity<MrpSuggestion>().HasIndex(x => x.MrpRunId);
        b.Entity<Account>().HasIndex(x => x.SystemKey);
        b.Entity<JournalEntry>().HasIndex(x => new { x.Status, x.DocumentDate });
        b.Entity<JournalEntry>().HasIndex(x => new { x.Source, x.SourceId });
        b.Entity<JournalLine>().HasIndex(x => new { x.AccountId, x.JournalEntryId });
        b.Entity<JournalLine>().HasIndex(x => new { x.PartyType, x.PartyId });
        b.Entity<Invoice>().HasIndex(x => new { x.Type, x.Status });
        b.Entity<Invoice>().HasIndex(x => x.CustomerId);
        b.Entity<Invoice>().HasIndex(x => x.SupplierId);
        b.Entity<InventoryTransaction>().HasIndex(x => new { x.JournalEntryId, x.TransactionDate });

        // خصوصیات محاسباتی نگاشت نشوند
        b.Entity<Shift>().Ignore(x => x.NetHours);
        b.Entity<WorkCenter>().Ignore(x => x.EffectiveMinutesPerDay);
        b.Entity<Tool>().Ignore(x => x.LifeUsedPercent);

        // حذف منطقی: فیلتر سراسری
        foreach (var et in b.Model.GetEntityTypes().Where(t => typeof(ISoftDelete).IsAssignableFrom(t.ClrType) && t.BaseType is null))
        {
            var p = Expression.Parameter(et.ClrType, "e");
            var body = Expression.Not(Expression.Property(p, nameof(ISoftDelete.IsDeleted)));
            b.Entity(et.ClrType).HasQueryFilter(Expression.Lambda(body, p));
        }

        // پیش‌فرض: حذف محدود (Restrict) برای جلوگیری از حذف زنجیره‌ای ناخواسته؛ فقط اقلام سند Cascade
        foreach (var fk in b.Model.GetEntityTypes().SelectMany(t => t.GetForeignKeys()))
        {
            var dep = fk.DeclaringEntityType.ClrType;
            if (dep.Namespace?.StartsWith("Microsoft.AspNetCore.Identity") == true) continue;
            if (typeof(IdentityDbContext<AppUser, AppRole, Guid>).Assembly == dep.Assembly) continue;
            fk.DeleteBehavior = CascadePairs.Contains((dep, fk.PrincipalEntityType.ClrType)) ? DeleteBehavior.Cascade : DeleteBehavior.Restrict;
        }
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var userName = currentUser?.UserName ?? "system";
        var audits = new List<AuditLog>();

        foreach (var entry in ChangeTracker.Entries().ToList())
        {
            if (entry.Entity is AuditableEntity a)
            {
                switch (entry.State)
                {
                    case EntityState.Added:
                        a.CreatedAt = a.CreatedAt == default ? now : a.CreatedAt;
                        a.CreatedBy ??= userName;
                        break;
                    case EntityState.Modified:
                        a.ModifiedAt = now;
                        a.ModifiedBy = userName;
                        a.Version = Guid.NewGuid();
                        break;
                }
            }
            if (entry.State == EntityState.Deleted && entry.Entity is ISoftDelete sd)
            {
                entry.State = EntityState.Modified;
                sd.IsDeleted = true;
                if (entry.Entity is AuditableEntity ad) { ad.ModifiedAt = now; ad.ModifiedBy = userName; }
            }

            if (AuditEnabled && !NotAudited.Contains(entry.Entity.GetType()) && entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            {
                var audit = BuildAudit(entry, userName, now);
                if (audit is not null) audits.Add(audit);
            }
        }

        if (audits.Count > 0) AuditLogs.AddRange(audits);
        return await base.SaveChangesAsync(cancellationToken);
    }

    private AuditLog? BuildAudit(EntityEntry entry, string userName, DateTime now)
    {
        var changes = new Dictionary<string, object?>();
        string action;
        if (entry.State == EntityState.Added)
        {
            action = "Create";
            foreach (var p in entry.Properties.Where(p => p.CurrentValue is not null && p.Metadata.Name is not ("Version" or "CreatedAt" or "CreatedBy")).Take(25))
                changes[p.Metadata.Name] = p.CurrentValue;
        }
        else if (entry.State == EntityState.Deleted || entry.Entity is ISoftDelete { IsDeleted: true } && entry.Property(nameof(ISoftDelete.IsDeleted)).IsModified)
        {
            action = "Delete";
        }
        else
        {
            action = "Update";
            foreach (var p in entry.Properties.Where(p => p.IsModified && p.Metadata.Name is not ("Version" or "ModifiedAt" or "ModifiedBy")))
            {
                if (Equals(p.OriginalValue, p.CurrentValue)) continue;
                changes[p.Metadata.Name] = new[] { p.OriginalValue, p.CurrentValue };
            }
            if (changes.Count == 0) return null;
        }
        var key = entry.Properties.FirstOrDefault(p => p.Metadata.IsPrimaryKey())?.CurrentValue?.ToString();
        return new AuditLog
        {
            Timestamp = now,
            UserName = userName,
            Action = action,
            EntityName = entry.Entity.GetType().Name,
            EntityId = key,
            IpAddress = currentUser?.IpAddress,
            Changes = changes.Count == 0 ? null : JsonSerializer.Serialize(changes, AuditJson)
        };
    }

    private static readonly JsonSerializerOptions AuditJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken ct = default)
    {
        if (Database.CurrentTransaction is not null)
        {
            await action(ct);
            return;
        }
        var strategy = Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async token =>
        {
            await using var tx = await Database.BeginTransactionAsync(token);
            try
            {
                await action(token);
                await tx.CommitAsync(token);
            }
            catch
            {
                await tx.RollbackAsync(CancellationToken.None);
                ChangeTracker.Clear();
                throw;
            }
        }, ct);
    }
}

public sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
    v => v.Kind == DateTimeKind.Utc ? v : v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : DateTime.SpecifyKind(v, DateTimeKind.Utc),
    v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

public sealed class NullableUtcDateTimeConverter() : ValueConverter<DateTime?, DateTime?>(
    v => v.HasValue ? (v.Value.Kind == DateTimeKind.Utc ? v : v.Value.Kind == DateTimeKind.Local ? v.Value.ToUniversalTime() : DateTime.SpecifyKind(v.Value, DateTimeKind.Utc)) : v,
    v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);
