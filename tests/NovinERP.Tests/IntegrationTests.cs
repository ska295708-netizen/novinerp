using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NovinERP.Application;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Data;
using NovinERP.Application.Inventory;
using NovinERP.Application.Planning;
using NovinERP.Application.Production;
using NovinERP.Application.Reports;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Infrastructure;
using NovinERP.Infrastructure.Identity;
using NovinERP.Infrastructure.Persistence;

namespace NovinERP.Tests;

/// <summary>پایگاه داده SQLite درون‌حافظه‌ای با داده نمایشی کامل برای تست‌های یکپارچه.</summary>
public sealed class AppFixture : IAsyncLifetime
{
    private readonly SqliteConnection _keepAlive;
    private readonly string _cs;
    public ServiceProvider Services { get; }

    public AppFixture()
    {
        _cs = $"Data Source=file:novin-{Guid.NewGuid():N}?mode=memory&cache=shared";
        _keepAlive = new SqliteConnection(_cs);
        _keepAlive.Open();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:Provider"] = "Sqlite",
            ["Database:ConnectionString"] = _cs,
            ["Database:SeedDemoData"] = "true",
            ["Jwt:SigningKey"] = "test-signing-key-test-signing-key-123456"
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddSingleton<IConfiguration>(config);
        services.AddApplication();
        services.AddInfrastructure(config);
        services.AddSingleton<ILiveNotifier, NullLiveNotifier>();
        services.AddSingleton<IDeviceGateway, FakeGateway>();
        Services = services.BuildServiceProvider();
    }

    public async Task InitializeAsync() => await Services.InitializeDatabaseAsync();

    public Task DisposeAsync()
    {
        Services.Dispose();
        _keepAlive.Dispose();
        return Task.CompletedTask;
    }

    public AsyncServiceScope Scope(string user = "tester")
    {
        var scope = Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<UserContext>().SetSystem(user);
        return scope;
    }

    /// <summary>دامنه با کاربری که فقط مجوزهای مشخص‌شده را دارد.</summary>
    public AsyncServiceScope ScopeAs(string user, params string[] permissions)
    {
        var scope = Services.CreateAsyncScope();
        var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Name, user)], "test"));
        scope.ServiceProvider.GetRequiredService<UserContext>().Set(principal, permissions);
        return scope;
    }
}

public sealed class NullLiveNotifier : ILiveNotifier
{
    public Task TelemetryAsync(IReadOnlyList<TelemetryDto> values) => Task.CompletedTask;
    public Task MachineStateAsync(MachineStateChangedDto dto) => Task.CompletedTask;
    public Task AlarmRaisedAsync(AlarmDto alarm) => Task.CompletedTask;
    public Task AlarmChangedAsync(AlarmDto alarm) => Task.CompletedTask;
    public Task NotificationAsync(NotificationDto notification, Guid? userId = null) => Task.CompletedTask;
    public Task WorkOrderChangedAsync(WorkOrderChangedDto dto) => Task.CompletedTask;
    public Task CommandStatusAsync(CommandStatusDto dto) => Task.CompletedTask;
    public Task DeviceStatusAsync(DeviceStatusDto dto) => Task.CompletedTask;
}

public sealed class FakeGateway : IDeviceGateway
{
    public List<(Guid Device, Guid Tag, string Value)> Writes { get; } = [];
    public Task<bool> WriteTagAsync(Guid deviceId, Guid tagId, double value, CancellationToken ct = default) { Writes.Add((deviceId, tagId, value.ToString(System.Globalization.CultureInfo.InvariantCulture))); return Task.FromResult(true); }
    public Task<bool> WriteTagAsync(Guid deviceId, Guid tagId, string value, CancellationToken ct = default) { Writes.Add((deviceId, tagId, value)); return Task.FromResult(true); }
    public Task<DeviceTestResult> TestAsync(Guid deviceId, CancellationToken ct = default) => Task.FromResult(new DeviceTestResult(true, "ok", 1, []));
    public Task RestartDeviceAsync(Guid deviceId, CancellationToken ct = default) => Task.CompletedTask;
    public bool IsConnected(Guid deviceId) => true;
}

[CollectionDefinition("app")]
public sealed class AppCollection : ICollectionFixture<AppFixture>;

[Collection("app")]
public class ManufacturingFlowTests(AppFixture app)
{
    [Fact]
    public async Task Demo_data_is_seeded()
    {
        await using var s = app.Scope();
        var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True(await db.Items.CountAsync() >= 19);
        Assert.Equal(6, await db.Machines.CountAsync());
        Assert.True(await db.ProductionReports.CountAsync() > 50);
        Assert.True(await db.Users.CountAsync() >= 8);
        Assert.True(await db.RoleClaims.AnyAsync(c => c.ClaimType == Permissions.ClaimType));
    }

    [Fact]
    public async Task Work_order_is_exploded_from_bom_and_routing()
    {
        await using var s = app.Scope();
        var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
        var fan = await db.Items.FirstAsync(i => i.Code == "FG-FAN-40");
        var wo = await s.ServiceProvider.GetRequiredService<WorkOrderService>().CreateAsync(new CreateWorkOrderRequest(fan.Id, 50, null, DateTime.UtcNow.AddDays(5), "High", null));
        var detail = await s.ServiceProvider.GetRequiredService<WorkOrderService>().GetAsync(wo.Id);
        Assert.Equal(2, detail.Operations.Count);
        Assert.Equal(10, detail.Materials.Count);
        var screws = detail.Materials.Single(m => m.ItemCode == "PT-SCR-M4");
        Assert.Equal(50 * 12 * 1.01m, screws.RequiredQty);
        Assert.StartsWith("WO-", detail.Header.Number);
        Assert.True(wo.StandardCost > 0);
    }

    [Fact]
    public async Task Production_report_backflushes_materials_and_receives_finished_goods()
    {
        await using var s = app.Scope();
        var sp = s.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        var inventory = sp.GetRequiredService<InventoryService>();
        var service = sp.GetRequiredService<WorkOrderService>();
        var fan = await db.Items.FirstAsync(i => i.Code == "FG-FAN-40");
        var motor = await db.Items.FirstAsync(i => i.Code == "PT-MOT-40");
        var box = await db.Items.FirstAsync(i => i.Code == "PK-BOX-01");

        var wo = await service.CreateAsync(new CreateWorkOrderRequest(fan.Id, 10, null, null, "Normal", null, Release: true));
        var ops = await db.WorkOrderOperations.Where(o => o.WorkOrderId == wo.Id).OrderBy(o => o.Sequence).ToListAsync();
        var motorBefore = await inventory.GetOnHandAsync(motor.Id);
        var boxBefore = await inventory.GetOnHandAsync(box.Id);
        var fanBefore = await inventory.GetOnHandAsync(fan.Id);

        // عملیات اول (مونتاژ): مصرف اقلام بدون ردیف عملیات فقط در آخرین عملیات است
        await service.ReportProductionAsync(new ProductionReportRequest(wo.Id, ops[0].Id, 10, 0, null, null, null, null, null, null, CompleteOperation: true));
        Assert.Equal(motorBefore, await inventory.GetOnHandAsync(motor.Id));

        // عملیات آخر (بسته‌بندی): ۸ سالم + ۲ ضایعات
        var result = await service.ReportProductionAsync(new ProductionReportRequest(wo.Id, ops[1].Id, 8, 2, null, null, null, null, null, null));
        Assert.True(result.Success);
        Assert.Equal(motorBefore - 10, await inventory.GetOnHandAsync(motor.Id));
        Assert.True(await inventory.GetOnHandAsync(box.Id) < boxBefore);
        Assert.Equal(fanBefore + 8, await inventory.GetOnHandAsync(fan.Id));

        db.ChangeTracker.Clear();
        var reloaded = await db.WorkOrders.FindAsync(wo.Id);
        Assert.Equal(8, reloaded!.GoodQty);
        Assert.Equal(2, reloaded.ScrapQty);
        Assert.Equal(WorkOrderStatus.InProgress, reloaded.Status);
        Assert.True(reloaded.MaterialCost > 0);
        Assert.NotNull(reloaded.OutputLotNumber); // محصول نهایی ردیابی بچ دارد

        // تکمیل و بستن
        await service.ReportProductionAsync(new ProductionReportRequest(wo.Id, ops[1].Id, 2, 0, null, null, null, null, null, null));
        db.ChangeTracker.Clear();
        Assert.Equal(WorkOrderStatus.Completed, (await db.WorkOrders.FindAsync(wo.Id))!.Status);
        var close = await service.ChangeStatusAsync(wo.Id, "close");
        Assert.True(close.Success);
    }

    [Fact]
    public async Task Lot_genealogy_links_output_lot_to_consumed_raw_material_lots()
    {
        await using var s = app.Scope();
        var sp = s.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        var service = sp.GetRequiredService<WorkOrderService>();
        var trace = sp.GetRequiredService<TraceabilityService>();
        var housing = await db.Items.FirstAsync(i => i.Code == "SF-HSG-01");
        housing.IsLotTracked = true;
        await db.SaveChangesAsync();

        var wo = await service.CreateAsync(new CreateWorkOrderRequest(housing.Id, 20, null, null, "Normal", null, Release: true));
        await service.ReportProductionAsync(new ProductionReportRequest(wo.Id, null, 20, 0, null, null, null, null, null, null));
        db.ChangeTracker.Clear();
        var lotNumber = (await db.WorkOrders.FindAsync(wo.Id))!.OutputLotNumber!;
        var tree = await trace.TraceAsync(lotNumber, backward: true);
        Assert.NotNull(tree);
        Assert.NotEmpty(tree!.Children);
        Assert.All(tree.Children, c => Assert.StartsWith("PP-", c.LotNumber)); // FEFO از بچ‌های گرانول
        var forward = await trace.TraceAsync(tree.Children[0].LotNumber, backward: false);
        Assert.Contains(forward!.Children, c => c.LotNumber == lotNumber);
    }

    [Fact]
    public async Task Inventory_uses_weighted_average_and_blocks_negative_stock()
    {
        await using var s = app.Scope();
        var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
        var inv = s.ServiceProvider.GetRequiredService<InventoryService>();
        var wh = await db.Warehouses.FirstAsync(w => w.Code == "WH-SP");
        var item = new NovinERP.Domain.MasterData.Item { Code = "T-AVG", Name = "تست میانگین", UomId = (await db.Uoms.FirstAsync()).Id };
        db.Items.Add(item);
        await db.SaveChangesAsync();

        await inv.PostAsync(new InventoryPostRequest("PurchaseReceipt", item.Id, wh.Id, 10, 100));
        await inv.PostAsync(new InventoryPostRequest("PurchaseReceipt", item.Id, wh.Id, 10, 200));
        var bal = await db.StockBalances.AsNoTracking().SingleAsync(b => b.ItemId == item.Id);
        Assert.Equal(20, bal.Quantity);
        Assert.Equal(150, bal.AverageCost);

        await Assert.ThrowsAsync<BusinessException>(() => inv.PostAsync(new InventoryPostRequest("SalesIssue", item.Id, wh.Id, 25)));
        var ok = await inv.PostAsync(new InventoryPostRequest("SalesIssue", item.Id, wh.Id, 5));
        Assert.True(ok.Success);
    }

    [Fact]
    public async Task Mrp_and_scheduling_produce_plans()
    {
        await using var s = app.Scope();
        var mrp = await s.ServiceProvider.GetRequiredService<MrpService>().RunAsync(new MrpRunRequest(60));
        Assert.NotEmpty(mrp.Suggestions);
        Assert.Contains(mrp.Suggestions, x => x.Type == "Produce");
        Assert.Contains(mrp.Suggestions, x => x.Type == "Purchase");

        var schedule = await s.ServiceProvider.GetRequiredService<SchedulingService>().ScheduleAsync(new ScheduleRequest(), apply: false);
        Assert.NotEmpty(schedule.Bars);
        // عملیات یک دستور کار نباید هم‌پوشانی زمانی داشته باشند
        foreach (var g in schedule.Bars.GroupBy(b => b.WorkOrderId))
        {
            var ordered = g.OrderBy(b => b.Start).ToList();
            for (var i = 1; i < ordered.Count; i++) Assert.True(ordered[i].Start >= ordered[i - 1].End.AddSeconds(-1));
        }
    }

    [Fact]
    public async Task All_reports_run()
    {
        await using var s = app.Scope();
        var reports = s.ServiceProvider.GetRequiredService<ReportService>();
        var defs = reports.List();
        Assert.True(defs.Count >= 24);
        foreach (var d in defs)
        {
            var r = await reports.RunAsync(new ReportRunRequest(d.Key, []));
            Assert.NotEmpty(r.Columns);
        }
        var (pdf, _, _) = await reports.ExportAsync(new ReportRunRequest("oee-by-machine", []), "pdf");
        Assert.True(pdf.Length > 1000 && pdf[0] == '%');
        var (xlsx, _, _) = await reports.ExportAsync(new ReportRunRequest("downtime-pareto", []), "xlsx");
        Assert.True(xlsx.Length > 1000);
    }

    [Fact]
    public async Task Generic_crud_validates_and_resolves_lookups_by_code()
    {
        await using var s = app.Scope();
        var crud = s.ServiceProvider.GetRequiredService<EntityCrudService>();
        var d = crud.Describe("items");
        var created = await crud.CreateAsync(d, new Dictionary<string, object?>
        {
            ["Code"] = "NEW-01", ["Name"] = "کالای جدید", ["Type"] = "نیمه‌ساخته", ["UomId"] = "KG", ["StandardCost"] = "1,250", ["IsLotTracked"] = "بله"
        });
        var item = Assert.IsType<NovinERP.Domain.MasterData.Item>(created);
        Assert.Equal(ItemType.SemiFinished, item.Type);
        Assert.Equal(1250, item.StandardCost);
        Assert.True(item.IsLotTracked);
        Assert.NotNull(item.UomId);

        var dup = await Assert.ThrowsAsync<BusinessException>(() => crud.CreateAsync(d, new Dictionary<string, object?> { ["Code"] = "NEW-01", ["Name"] = "x" }));
        Assert.Contains("تکراری", dup.Message);
        var missing = await Assert.ThrowsAsync<BusinessException>(() => crud.CreateAsync(d, new Dictionary<string, object?> { ["Code"] = "NEW-02" }));
        Assert.Contains("الزامی", missing.Message);

        var page = await crud.QueryAsync(d, new QueryRequest { Search = "کالای جدید" });
        Assert.Equal(1, page.Total);
        Assert.Equal("کیلوگرم", page.Items[0]["UomId__text"]!.ToString()!.Split(" - ")[1]);
    }

    [Fact]
    public async Task Export_import_roundtrip()
    {
        await using var s = app.Scope();
        var transfer = s.ServiceProvider.GetRequiredService<DataTransferService>();
        foreach (var format in new[] { "xlsx", "csv", "json", "xml" })
        {
            var (bytes, _, name) = await transfer.ExportAsync("suppliers", format, null, null);
            Assert.NotEmpty(bytes);
            var result = await transfer.ImportAsync("suppliers", new MemoryStream(bytes), name);
            Assert.Equal(0, result.Failed);
            Assert.Equal(0, result.Inserted);
            Assert.True(result.Updated >= 5, $"{format}: {string.Join(";", result.Errors)}");
        }
    }

    [Fact]
    public async Task Remote_command_requires_second_person_approval()
    {
        Guid execId;
        await using (var s = app.Scope("operator1"))
        {
            var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
            var cmd = await db.RemoteCommands.FirstAsync(c => c.RequiresApproval && c.Kind == RemoteCommandKind.LoadRecipe);
            var remote = s.ServiceProvider.GetRequiredService<NovinERP.Application.IIoT.RemoteControlService>();
            var exec = await remote.ExecuteAsync(new ExecuteCommandRequest(cmd.Id, null, null, null, "تغییر محصول"));
            Assert.Equal("PendingApproval", exec.Status);
            execId = exec.Id;
            await Assert.ThrowsAsync<BusinessException>(() => remote.DecideAsync(execId, true)); // اصل چهار چشم
        }
        await using (var s = app.Scope("supervisor1"))
        {
            var remote = s.ServiceProvider.GetRequiredService<NovinERP.Application.IIoT.RemoteControlService>();
            var decided = await remote.DecideAsync(execId, true);
            Assert.Equal("Succeeded", decided.Status);
            Assert.NotEmpty(((FakeGateway)app.Services.GetRequiredService<IDeviceGateway>()).Writes);
        }
    }

    [Fact]
    public async Task Emergency_stop_needs_only_its_own_permission()
    {
        await using var s = app.ScopeAs("estop-operator", Permissions.RemoteControl.View, Permissions.RemoteControl.EmergencyStop);
        var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
        var remote = s.ServiceProvider.GetRequiredService<NovinERP.Application.IIoT.RemoteControlService>();
        var estop = await db.RemoteCommands.FirstAsync(c => c.Kind == RemoteCommandKind.EmergencyStop && c.IsEnabled);
        var start = await db.RemoteCommands.FirstAsync(c => c.Kind == RemoteCommandKind.Start && c.IsEnabled);

        var result = await remote.ExecuteAsync(new ExecuteCommandRequest(estop.Id, null, null, null, "خطر"));
        Assert.Equal("Succeeded", result.Status);
        await Assert.ThrowsAsync<ForbiddenException>(() => remote.ExecuteAsync(new ExecuteCommandRequest(start.Id, null, null, null, null)));
    }

    [Fact]
    public async Task Requester_can_withdraw_but_not_approve_own_request()
    {
        await using var s = app.ScopeAs("requester", Permissions.RemoteControl.View, Permissions.RemoteControl.Execute, Permissions.RemoteControl.Approve);
        var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
        var remote = s.ServiceProvider.GetRequiredService<NovinERP.Application.IIoT.RemoteControlService>();
        var cmd = await db.RemoteCommands.FirstAsync(c => c.RequiresApproval && c.Kind == RemoteCommandKind.LoadRecipe);

        var exec = await remote.ExecuteAsync(new ExecuteCommandRequest(cmd.Id, null, null, null, "آزمایش"));
        await Assert.ThrowsAsync<BusinessException>(() => remote.DecideAsync(exec.Id, true));
        var withdrawn = await remote.DecideAsync(exec.Id, false);
        Assert.Equal("Rejected", withdrawn.Status);
    }

    [Fact]
    public async Task Jwt_login_flow_issues_tokens_with_permissions()
    {
        await using var s = app.Scope();
        var users = s.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<AppUser>>();
        var tokens = s.ServiceProvider.GetRequiredService<TokenService>();
        var op = await users.FindByNameAsync("operator");
        Assert.NotNull(op);
        Assert.True(await users.CheckPasswordAsync(op!, "Operator@123"));
        var login = await tokens.IssueAsync(op!, "test", "127.0.0.1");
        Assert.Contains(Permissions.Production.Report, login.User.Permissions);
        Assert.False(Permissions.Has(login.User.Permissions, Permissions.Administration.Users));
        var refreshed = await tokens.RefreshAsync(login.RefreshToken, null);
        Assert.NotNull(refreshed);
        Assert.Null(await tokens.RefreshAsync(login.RefreshToken, null)); // توکن چرخشی یک‌بار مصرف
    }
}
