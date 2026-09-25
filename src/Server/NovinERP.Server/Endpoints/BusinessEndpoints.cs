using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Application.IIoT;
using NovinERP.Application.Inventory;
using NovinERP.Application.Maintenance;
using NovinERP.Application.Planning;
using NovinERP.Application.Production;
using NovinERP.Application.Quality;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.IIoT.Runtime;

namespace NovinERP.Server.Endpoints;

public static class BusinessEndpoints
{
    public static RouteGroupBuilder MapProductionEndpoints(this RouteGroupBuilder api)
    {
        var wo = api.MapGroup("/work-orders").WithTags("تولید - دستور کار");
        wo.MapGet("/", (string? status, string? search, int? page, int? pageSize, WorkOrderService s, CancellationToken ct) =>
            s.ListAsync(status, search, page ?? 1, pageSize ?? 50, ct)).RequireAuthorization(Permissions.Production.View);
        wo.MapGet("/{id:guid}", (Guid id, WorkOrderService s, CancellationToken ct) => s.GetAsync(id, ct)).RequireAuthorization(Permissions.Production.View);
        wo.MapPost("/", async ([FromBody] CreateWorkOrderRequest r, WorkOrderService s, CancellationToken ct) =>
        {
            var w = await s.CreateAsync(r, ct);
            return Results.Ok(OperationResult.Ok($"دستور کار {w.Number} ایجاد شد.", w.Id));
        }).RequireAuthorization(Permissions.Production.Create).WithSummary("ایجاد دستور کار با انفجار خودکار BOM و Routing");
        wo.MapPost("/{id:guid}/{action}", (Guid id, string action, WorkOrderService s, IServiceProvider sp, CancellationToken ct) =>
        {
            var user = sp.GetRequiredService<ICurrentUser>();
            var needed = action switch { "close" => Permissions.Production.Close, "release" or "plan" => Permissions.Production.Release, _ => Permissions.Production.Report };
            if (!user.HasPermission(needed)) throw new ForbiddenException();
            return s.ChangeStatusAsync(id, action, ct);
        }).RequireAuthorization(Permissions.Production.View).WithSummary("plan | release | start | hold | resume | complete | close | cancel");

        var p = api.MapGroup("/production").WithTags("تولید - اجرا (MES)");
        p.MapPost("/report", ([FromBody] ProductionReportRequest r, WorkOrderService s, CancellationToken ct) => s.ReportProductionAsync(r, ct))
            .RequireAuthorization(Permissions.Production.Report).WithSummary("ثبت تولید/ضایعات با کسر خودکار مواد و رسید محصول");
        p.MapPost("/operation-action", ([FromBody] OperationActionRequest r, WorkOrderService s, CancellationToken ct) => s.OperationActionAsync(r, ct))
            .RequireAuthorization(Permissions.Production.Report).WithSummary("setup | start | pause | resume | complete");
        p.MapPost("/downtime", ([FromBody] DowntimeRequest r, WorkOrderService s, CancellationToken ct) => s.RecordDowntimeAsync(r, ct))
            .RequireAuthorization(Permissions.Production.Report);
        p.MapPost("/downtime/{machineId:guid}/end", (Guid machineId, DateTime? at, WorkOrderService s, CancellationToken ct) => s.EndDowntimeAsync(machineId, ct, at))
            .RequireAuthorization(Permissions.Production.Report);
        p.MapGet("/downtime", (Guid? machineId, DateTime? from, DateTime? to, WorkOrderService s, CancellationToken ct) =>
            s.GetDowntimesAsync(machineId, from ?? DateTime.UtcNow.AddDays(-7), to ?? DateTime.UtcNow, ct)).RequireAuthorization(Permissions.Production.View);
        p.MapGet("/downtime-reasons", async (IAppDbContext db, CancellationToken ct) =>
            (await db.DowntimeReasons.AsNoTracking().Where(r => r.IsActive).OrderBy(r => r.Category).ToListAsync(ct))
                .Select(r => new { r.Id, r.Code, r.Name, Category = r.Category.Title(), r.IsPlanned, r.Color })).RequireAuthorization(Permissions.Production.View);
        p.MapGet("/scrap-reasons", async (IAppDbContext db, CancellationToken ct) =>
            (await db.ScrapReasons.AsNoTracking().Where(r => r.IsActive).ToListAsync(ct)).Select(r => new LookupItem(r.Id, r.Name))).RequireAuthorization(Permissions.Production.View);
        p.MapGet("/operators", async (IAppDbContext db, CancellationToken ct) =>
            (await db.Employees.AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.Code).ToListAsync(ct)).Select(e => new LookupItem(e.Id, $"{e.Code} - {e.FirstName} {e.LastName}")))
            .RequireAuthorization(Permissions.Production.View);
        p.MapGet("/machine/{machineId:guid}/queue", async (Guid machineId, IAppDbContext db, CancellationToken ct) =>
        {
            var machine = await db.Machines.AsNoTracking().FirstOrDefaultAsync(m => m.Id == machineId, ct) ?? throw new NotFoundException("ماشین", machineId);
            var ops = await db.WorkOrderOperations.AsNoTracking().Include(o => o.WorkOrder).ThenInclude(w => w!.Item)
                .Where(o => (o.MachineId == machineId || o.MachineId == null && o.WorkCenterId == machine.WorkCenterId)
                            && o.Status != OperationStatus.Completed && o.Status != OperationStatus.Skipped
                            && (o.WorkOrder!.Status == WorkOrderStatus.Released || o.WorkOrder.Status == WorkOrderStatus.InProgress || o.WorkOrder.Status == WorkOrderStatus.OnHold))
                .OrderBy(o => o.Id == machine.CurrentWorkOrderOperationId ? 0 : 1).ThenBy(o => o.PlannedStart).Take(30).ToListAsync(ct);
            return ops.Select(o => new
            {
                o.Id, o.WorkOrderId, WorkOrder = o.WorkOrder!.Number, Item = o.WorkOrder.Item!.Name, o.Name, o.Sequence, Status = o.Status.ToString(), StatusTitle = o.Status.Title(),
                o.WorkOrder.PlannedQty, o.GoodQty, o.ScrapQty, IsCurrent = o.Id == machine.CurrentWorkOrderOperationId, o.WorkInstructions, o.PlannedStart
            });
        }).RequireAuthorization(Permissions.Production.View).WithSummary("صف کار ماشین برای ترمینال اپراتور");
        return api;
    }

    public static RouteGroupBuilder MapPlanningEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/planning").WithTags("برنامه‌ریزی (MRP / APS)");
        g.MapPost("/mrp", ([FromBody] MrpRunRequest r, MrpService s, CancellationToken ct) => s.RunAsync(r, ct)).RequireAuthorization(Permissions.Planning.RunMrp);
        g.MapGet("/mrp/latest", async (MrpService s, CancellationToken ct) => await s.GetLatestAsync(ct) is { } r ? Results.Ok(r) : Results.NoContent())
            .RequireAuthorization(Permissions.Planning.View);
        g.MapPost("/mrp/suggestions/{id:guid}/firm", (Guid id, MrpService s, CancellationToken ct) => s.FirmAsync(id, ct)).RequireAuthorization(Permissions.Planning.RunMrp);
        g.MapPost("/mrp/{runId:guid}/firm-all", async (Guid runId, MrpService s, CancellationToken ct) => OperationResult.Ok($"{await s.FirmAllAsync(runId, ct)} پیشنهاد اجرا شد."))
            .RequireAuthorization(Permissions.Planning.RunMrp);
        g.MapPost("/schedule", ([FromBody] ScheduleRequest r, bool? apply, SchedulingService s, ICurrentUser user, CancellationToken ct) =>
        {
            if (apply == true && !user.HasPermission(Permissions.Planning.Schedule)) throw new ForbiddenException();
            return s.ScheduleAsync(r, apply == true, ct);
        }).RequireAuthorization(Permissions.Planning.View).WithSummary("زمان‌بندی با ظرفیت محدود (EDD, PRIORITY, SPT, FIFO, SLACK)");
        g.MapGet("/capacity", (int? days, SchedulingService s, CancellationToken ct) => s.CapacityLoadAsync(days ?? 14, ct)).RequireAuthorization(Permissions.Planning.View);
        return api;
    }

    public static RouteGroupBuilder MapInventoryEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/inventory").WithTags("انبار");
        g.MapGet("/stock", (string? search, Guid? warehouseId, InventoryService s, CancellationToken ct) => s.GetStockAsync(search, warehouseId, true, ct))
            .RequireAuthorization(Permissions.Inventory.View);
        g.MapPost("/transactions", ([FromBody] InventoryPostRequest r, InventoryService s, CancellationToken ct) => s.PostAsync(r, ct))
            .RequireAuthorization(Permissions.Inventory.Post);
        g.MapGet("/scan/{code}", async (string code, InventoryService s, CancellationToken ct) => await s.ScanAsync(code, ct) is { } r ? Results.Ok(r) : Results.NotFound())
            .RequireAuthorization(Permissions.Inventory.View).WithSummary("جست‌وجو با بارکد کالا، کد کالا یا شماره بچ");
        g.MapGet("/trace/{lotNumber}", async (string lotNumber, bool? forward, TraceabilityService s, CancellationToken ct) =>
            await s.TraceAsync(lotNumber, forward != true, ct) is { } r ? Results.Ok(r) : Results.NotFound())
            .RequireAuthorization(Permissions.Inventory.View).WithSummary("ردیابی پسرو/پیشرو بچ");
        return api;
    }

    public static RouteGroupBuilder MapQualityMaintenanceEndpoints(this RouteGroupBuilder api)
    {
        var q = api.MapGroup("/quality").WithTags("کیفیت");
        q.MapGet("/spc/{characteristicId:guid}", (Guid characteristicId, int? subgroups, QualityService s, CancellationToken ct) => s.GetSpcAsync(characteristicId, subgroups ?? 50, null, ct))
            .RequireAuthorization(Permissions.Quality.View).WithSummary("نمودار کنترل X̄-R و شاخص‌های قابلیت فرایند");
        q.MapPost("/inspections", ([FromBody] RecordInspectionRequest r, QualityService s, CancellationToken ct) => s.RecordInspectionAsync(r, ct))
            .RequireAuthorization(Permissions.Quality.Inspect);
        q.MapGet("/characteristics", async (Guid? itemId, IAppDbContext db, CancellationToken ct) =>
        {
            var list = await db.QualityCharacteristics.AsNoTracking().Join(db.InspectionPlans, c => c.InspectionPlanId, p => p.Id, (c, p) => new { c, p })
                .Where(x => itemId == null || x.p.ItemId == itemId).ToListAsync(ct);
            return list.Select(x => new { x.c.Id, x.c.Name, Plan = x.p.Name, x.p.ItemId, x.c.Nominal, x.c.Lsl, x.c.Usl, x.c.Unit, Type = x.c.Type.ToString(), x.c.IsCritical, PlanType = x.p.Type.Title() });
        }).RequireAuthorization(Permissions.Quality.View);

        var m = api.MapGroup("/maintenance").WithTags("نگهداری و تعمیرات");
        m.MapGet("/kpis", (DateTime? from, DateTime? to, MaintenanceService s, CancellationToken ct) => s.GetKpisAsync(from ?? DateTime.UtcNow.AddDays(-30), to ?? DateTime.UtcNow, ct))
            .RequireAuthorization(Permissions.Maintenance.View);
        m.MapPost("/requests", ([FromBody] MaintenanceRequestDto r, MaintenanceService s, CancellationToken ct) => s.CreateRequestAsync(r, ct))
            .RequireAuthorization(Permissions.Maintenance.Request).WithSummary("ثبت درخواست تعمیر/خرابی");
        m.MapPost("/orders/{id:guid}/{action}", (Guid id, string action, [FromBody] MaintenanceActionBody? body, MaintenanceService s, CancellationToken ct) =>
            s.ChangeStatusAsync(id, action, body?.WorkPerformed, body?.FailureCause, ct)).RequireAuthorization(Permissions.Maintenance.Execute);
        m.MapGet("/orders", async (bool? openOnly, IAppDbContext db, CancellationToken ct) =>
        {
            var q2 = db.MaintenanceOrders.AsNoTracking().Include(o => o.Machine).AsQueryable();
            if (openOnly == true) q2 = q2.Where(o => o.Status == CaseStatus.Open || o.Status == CaseStatus.InProgress);
            var list = await q2.OrderByDescending(o => o.RequestedAt).Take(300).ToListAsync(ct);
            return list.Select(o => new
            {
                o.Id, o.Number, o.Title, Machine = o.Machine?.Name, o.MachineId, Type = o.Type.Title(), Priority = o.Priority.Title(), PriorityValue = (int)o.Priority,
                Status = o.Status.ToString(), StatusTitle = o.Status.Title(), o.RequestedAt, o.StartedAt, o.CompletedAt, o.ProblemDescription, o.WorkPerformed, o.Checklist, o.ReportedBy, o.MachineStopped
            });
        }).RequireAuthorization(Permissions.Maintenance.View);
        return api;
    }

    public static RouteGroupBuilder MapIIoTEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/iiot").WithTags("اینترنت اشیای صنعتی");
        g.MapGet("/devices", async (IAppDbContext db, CancellationToken ct) =>
        {
            var list = await db.Devices.AsNoTracking().Include(d => d.Machine).Include(d => d.Tags).OrderBy(d => d.Code).ToListAsync(ct);
            return list.Select(d => new DeviceStatusDto(d.Id, d.Code, d.Name, d.Protocol.Title(), d.Endpoint, d.IsEnabled ? d.Status.Title() : "غیرفعال",
                d.LastSeenAt, d.LastError, d.Tags.Count, d.Machine?.Name, d.AllowRemoteControl));
        }).RequireAuthorization(Permissions.IIoT.View);
        g.MapGet("/devices/{id:guid}/tags", async (Guid id, IAppDbContext db, Application.Dashboard.MachineMonitorService monitor, CancellationToken ct) =>
            (await db.DeviceTags.AsNoTracking().Where(t => t.DeviceId == id).OrderBy(t => t.Purpose).ToListAsync(ct)).Select(monitor.ToTagDto))
            .RequireAuthorization(Permissions.IIoT.View);
        g.MapPost("/devices/{id:guid}/test", (Guid id, IDeviceGateway gw, CancellationToken ct) => gw.TestAsync(id, ct)).RequireAuthorization(Permissions.IIoT.Configure);
        g.MapPost("/devices/{id:guid}/restart", async (Guid id, IDeviceGateway gw, CancellationToken ct) => { await gw.RestartDeviceAsync(id, ct); return OperationResult.Ok("دستگاه مجدداً راه‌اندازی شد."); })
            .RequireAuthorization(Permissions.IIoT.Configure);
        g.MapGet("/tags/{id:guid}/history", async (Guid id, DateTime? from, DateTime? to, IAppDbContext db, CancellationToken ct) =>
        {
            var f = from ?? DateTime.UtcNow.AddHours(-2);
            var t = to ?? DateTime.UtcNow;
            if ((t - f).TotalDays > 3)
                return (await db.TagHourlyAggregates.AsNoTracking().Where(a => a.TagId == id && a.Hour >= f && a.Hour <= t).OrderBy(a => a.Hour).ToListAsync(ct))
                    .Select(a => new TagHistoryPointDto(a.Hour, Math.Round(a.Avg, 3), a.Min, a.Max)).ToList();
            var samples = await db.TagSamples.AsNoTracking().Where(s => s.TagId == id && s.Timestamp >= f && s.Timestamp <= t).OrderBy(s => s.Timestamp).Take(5000).ToListAsync(ct);
            return samples.Select(s => new TagHistoryPointDto(s.Timestamp, s.Value)).ToList();
        }).RequireAuthorization(Permissions.IIoT.View).WithSummary("تاریخچه تگ (خام تا ۳ روز، تجمیع ساعتی برای بازه‌های بلندتر)");
        g.MapGet("/alarms", (bool? activeOnly, Guid? machineId, AlarmService s, CancellationToken ct) => s.ListAsync(activeOnly ?? true, machineId, 300, ct))
            .RequireAuthorization(Permissions.IIoT.View);
        g.MapPost("/alarms/{id:guid}/ack", async (Guid id, [FromBody] AckBody? body, AlarmService s, CancellationToken ct) => { await s.AcknowledgeAsync(id, body?.Comment, ct); return Results.Ok(); })
            .RequireAuthorization(Permissions.IIoT.AckAlarms);
        g.MapPost("/alarms/ack-all", async (AlarmService s, CancellationToken ct) => OperationResult.Ok($"{await s.AcknowledgeAllAsync(ct)} آلارم تأیید شد."))
            .RequireAuthorization(Permissions.IIoT.AckAlarms);
        g.MapPost("/ingest", async ([FromBody] IngestRequest r, ITelemetryIngestion ingestion, CancellationToken ct) =>
            Results.Ok(new { accepted = await ingestion.IngestAsync(r.Values.Select(v => (r.Device, v.Tag, v.Value, v.Text, v.Timestamp)), ct) }))
            .RequireAuthorization(Permissions.IIoT.Configure).RequireRateLimiting("ingest")
            .WithSummary("دریافت داده از گیت‌وی‌ها، Edge و اسکریپت‌های خارجی (Push)");

        var r = api.MapGroup("/remote").WithTags("کنترل از راه دور");
        r.MapGet("/commands", (Guid? machineId, RemoteControlService s, CancellationToken ct) => s.ListCommandsAsync(machineId, ct)).RequireAuthorization(Permissions.RemoteControl.View);
        r.MapPost("/execute", ([FromBody] ExecuteCommandRequest req, RemoteControlService s, CancellationToken ct) => s.ExecuteAsync(req, ct))
            .RequireAuthorization(Permissions.RemoteControl.View).RequireRateLimiting("commands");
        r.MapPost("/executions/{id:guid}/approve", (Guid id, RemoteControlService s, CancellationToken ct) => s.DecideAsync(id, true, ct)).RequireAuthorization(Permissions.RemoteControl.Approve);
        r.MapPost("/executions/{id:guid}/reject", (Guid id, RemoteControlService s, CancellationToken ct) => s.DecideAsync(id, false, ct)).RequireAuthorization(Permissions.RemoteControl.Approve);
        r.MapGet("/executions", (RemoteControlService s, CancellationToken ct) => s.GetLogAsync(200, ct)).RequireAuthorization(Permissions.RemoteControl.View);
        return api;
    }
}

public sealed record MaintenanceActionBody(string? WorkPerformed, string? FailureCause);
public sealed record AckBody(string? Comment);
public sealed record IngestValue(string Tag, double? Value, string? Text, DateTime? Timestamp);
public sealed record IngestRequest(string Device, IReadOnlyList<IngestValue> Values);
