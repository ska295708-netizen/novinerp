using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Application.Inventory;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.Engineering;
using NovinERP.Domain.Inventory;
using NovinERP.Domain.MasterData;
using NovinERP.Domain.Production;

namespace NovinERP.Application.Production;

/// <summary>
/// هستهٔ MES: چرخه عمر دستور کار (ایجاد از BOM/Routing، آزادسازی، اجرا، گزارش تولید،
/// کسر خودکار مواد، رسید محصول، ژنولوژی بچ، بهای تمام‌شده و بستن).
/// </summary>
public sealed class WorkOrderService(
    IAppDbContext db, NumberingService numbering, InventoryService inventory, ICurrentUser user,
    ILiveNotifier live, IIntegrationEventPublisher events)
{
    // ------------------------------------------------------------------ Queries
    public async Task<PagedResult<WorkOrderDto>> ListAsync(string? status, string? search, int page, int pageSize, CancellationToken ct = default)
    {
        var q = db.WorkOrders.AsNoTracking().Include(w => w.Item).AsQueryable();
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (status == "active")
                q = q.Where(w => w.Status == WorkOrderStatus.Released || w.Status == WorkOrderStatus.InProgress || w.Status == WorkOrderStatus.OnHold || w.Status == WorkOrderStatus.Planned);
            else if (Enum.TryParse<WorkOrderStatus>(status, true, out var st))
                q = q.Where(w => w.Status == st);
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.NormalizePersian();
            q = q.Where(w => w.Number.Contains(s) || w.Item!.Name.Contains(s) || w.Item.Code.Contains(s));
        }
        var total = await q.CountAsync(ct);
        pageSize = Math.Clamp(pageSize, 1, 500);
        var items = await q.OrderBy(w => w.Status == WorkOrderStatus.InProgress ? 0 : 1)
            .ThenByDescending(w => w.Priority).ThenBy(w => w.PlannedStart)
            .Skip((Math.Max(page, 1) - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var soIds = items.Where(w => w.SalesOrderId.HasValue).Select(w => w.SalesOrderId!.Value).Distinct().ToList();
        var soNumbers = await db.SalesOrders.Where(s => soIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Number, ct);
        return new PagedResult<WorkOrderDto>(items.Select(w => ToDto(w, w.SalesOrderId.HasValue ? soNumbers.GetValueOrDefault(w.SalesOrderId.Value) : null)).ToList(), total, page, pageSize);
    }

    public static WorkOrderDto ToDto(WorkOrder w, string? soNumber = null) => new(
        w.Id, w.Number, w.ItemId, w.Item?.Code ?? "", w.Item?.Name ?? "", w.PlannedQty, w.GoodQty, w.ScrapQty,
        w.Status.ToString(), w.Status.Title(), w.Priority.ToString(), w.PlannedStart, w.PlannedEnd, w.DueDate,
        w.ActualStart, w.ActualEnd, w.ProgressPercent, w.IsLate, soNumber);

    public async Task<WorkOrderDetailDto> GetAsync(Guid id, CancellationToken ct = default)
    {
        var w = await db.WorkOrders.AsNoTracking().Include(x => x.Item)
            .Include(x => x.Operations).ThenInclude(o => o.WorkCenter)
            .Include(x => x.Operations).ThenInclude(o => o.Machine)
            .Include(x => x.Materials).ThenInclude(m => m.Item).ThenInclude(i => i!.Uom)
            .FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("دستور کار", id);

        var materialIds = w.Materials.Select(m => m.ItemId).ToList();
        var stock = await db.StockBalances.Where(b => materialIds.Contains(b.ItemId))
            .GroupBy(b => b.ItemId).Select(g => new { g.Key, Qty = g.Sum(x => x.Quantity) })
            .ToDictionaryAsync(x => x.Key, x => x.Qty, ct);

        var reports = await db.ProductionReports.AsNoTracking().Where(r => r.WorkOrderId == id)
            .OrderByDescending(r => r.StartTime).Take(200).ToListAsync(ct);
        var empIds = reports.Where(r => r.EmployeeId.HasValue).Select(r => r.EmployeeId!.Value).Distinct().ToList();
        var emps = await db.Employees.Where(e => empIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FirstName + " " + e.LastName, ct);
        var reasons = await db.ScrapReasons.ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        var machines = w.Operations.Where(o => o.Machine != null).Select(o => o.Machine!).DistinctBy(m => m.Id).ToDictionary(m => m.Id, m => m.Name);
        var ops = w.Operations.ToDictionary(o => o.Id, o => o.Name);

        var so = w.SalesOrderId.HasValue ? await db.SalesOrders.Where(s => s.Id == w.SalesOrderId).Select(s => s.Number).FirstOrDefaultAsync(ct) : null;
        var stdUnit = w.PlannedQty == 0 ? 0 : w.StandardCost / w.PlannedQty;
        var cost = new CostBreakdownDto(w.MaterialCost, w.LaborCost, w.MachineCost, w.OverheadCost, w.TotalCost, w.UnitCost,
            Math.Round(stdUnit, 2), stdUnit == 0 || w.UnitCost == 0 ? 0 : Math.Round((w.UnitCost - stdUnit) * 100 / stdUnit, 1));

        return new WorkOrderDetailDto(
            ToDto(w, so),
            w.Operations.OrderBy(o => o.Sequence).Select(o => new WorkOrderOperationDto(
                o.Id, o.Sequence, o.Name, o.WorkCenterId, o.WorkCenter?.Name ?? "", o.MachineId, o.Machine?.Name,
                o.Status.ToString(), o.Status.Title(), o.PlannedStart, o.PlannedEnd, o.ActualStart, o.ActualEnd,
                o.GoodQty, o.ScrapQty, o.PlannedMinutes(w.PlannedQty), o.ActualRunMinutes, o.WorkInstructions, o.RequiresInspection)).ToList(),
            w.Materials.Select(m => new WorkOrderMaterialDto(m.Id, m.ItemId, m.Item?.Code ?? "", m.Item?.Name ?? "", m.Item?.Uom?.Symbol,
                m.RequiredQty, m.IssuedQty, stock.GetValueOrDefault(m.ItemId), m.Backflush, m.OperationSeq)).ToList(),
            reports.Select(r => new ProductionReportDto(r.Id, r.StartTime, r.EndTime,
                r.OperationId.HasValue ? ops.GetValueOrDefault(r.OperationId.Value) : null,
                r.EmployeeId.HasValue ? emps.GetValueOrDefault(r.EmployeeId.Value) : null,
                r.MachineId.HasValue ? machines.GetValueOrDefault(r.MachineId.Value) : null,
                r.GoodQty, r.ScrapQty, r.ScrapReasonId.HasValue ? reasons.GetValueOrDefault(r.ScrapReasonId.Value) : null,
                r.Source, r.CreatedBy)).ToList(),
            cost, w.Notes);
    }

    // ------------------------------------------------------------------ Create
    public async Task<WorkOrder> CreateAsync(CreateWorkOrderRequest r, CancellationToken ct = default)
    {
        if (r.Quantity <= 0) throw new BusinessException("مقدار تولید باید بزرگ‌تر از صفر باشد.");
        var item = await db.Items.FindAsync([r.ItemId], ct) ?? throw new NotFoundException("کالا", r.ItemId);

        WorkOrder wo = null!;
        await db.ExecuteInTransactionAsync(async token =>
        {
            wo = await BuildAsync(item, r.Quantity, r.PlannedStart ?? DateTime.UtcNow, r.DueDate,
                EnumExtensions.ParseEnum(r.Priority, Priority.Normal), r.SalesOrderId, null, r.Notes, r.CreateChildOrders, 0, token);
            await db.SaveChangesAsync(token);
        }, ct);
        if (r.Release) await ChangeStatusAsync(wo.Id, "release", ct);
        await events.PublishAsync(nameof(WebhookEvent.WorkOrderCreated), new { wo.Id, wo.Number, ItemCode = item.Code, wo.PlannedQty, wo.DueDate }, ct);
        return wo;
    }

    private async Task<WorkOrder> BuildAsync(Item item, decimal qty, DateTime start, DateTime? due, Priority priority,
        Guid? salesOrderId, Guid? parentId, string? notes, bool createChildren, int depth, CancellationToken ct)
    {
        if (depth > 15) throw new BusinessException("ساختار BOM حلقوی است یا عمق آن بیش از حد مجاز است.");

        var bom = await db.Boms.Include(b => b.Lines).ThenInclude(l => l.Component)
            .Where(b => b.ItemId == item.Id && b.IsDefault).OrderByDescending(b => b.CreatedAt).FirstOrDefaultAsync(ct);
        var routing = await db.Routings.Include(x => x.Operations).ThenInclude(o => o.WorkCenter)
            .Where(x => x.ItemId == item.Id && x.IsDefault).OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);

        var defaultWh = item.DefaultWarehouseId ?? await db.Warehouses.Where(w => !w.IsScrapWarehouse && !w.IsQuarantine).Select(w => (Guid?)w.Id).FirstOrDefaultAsync(ct);
        var materialWh = await db.Warehouses.Where(w => !w.IsScrapWarehouse && !w.IsQuarantine && !w.IsWip).OrderBy(w => w.Code).Select(w => (Guid?)w.Id).FirstOrDefaultAsync(ct) ?? defaultWh;

        var wo = new WorkOrder
        {
            Number = await numbering.NextAsync("WorkOrder", ct),
            ItemId = item.Id,
            Item = item,
            BomId = bom?.Id,
            RoutingId = routing?.Id,
            PlannedQty = qty,
            PlannedStart = start,
            DueDate = due,
            Priority = priority,
            SalesOrderId = salesOrderId,
            ParentWorkOrderId = parentId,
            Status = WorkOrderStatus.Planned,
            SourceWarehouseId = materialWh,
            TargetWarehouseId = defaultWh,
            Notes = notes,
            SiteId = user.SiteId,
            CreatedBy = user.UserName
        };

        // عملیات
        var cursor = start;
        decimal stdConversion = 0;
        if (routing is not null)
        {
            foreach (var op in routing.Operations.OrderBy(o => o.Sequence))
            {
                var minutes = (double)op.TotalMinutes(qty);
                var woOp = new WorkOrderOperation
                {
                    WorkOrderId = wo.Id,
                    Sequence = op.Sequence,
                    Name = op.Name,
                    WorkCenterId = op.WorkCenterId,
                    MachineId = op.PreferredMachineId,
                    SetupMinutes = op.SetupMinutes,
                    RunMinutesPerUnit = op.RunMinutesPerUnit,
                    RequiresInspection = op.RequiresInspection,
                    WorkInstructions = op.WorkInstructions,
                    PlannedStart = cursor,
                    PlannedEnd = cursor.AddMinutes(minutes)
                };
                cursor = woOp.PlannedEnd.Value;
                wo.Operations.Add(woOp);
                if (op.WorkCenter is not null)
                {
                    var hrs = (op.SetupMinutes + op.RunMinutesPerUnit * qty) / 60m;
                    stdConversion += hrs * (op.WorkCenter.MachineRatePerHour + op.WorkCenter.LaborRatePerHour * op.Operators + op.WorkCenter.OverheadRatePerHour);
                }
            }
        }
        wo.PlannedEnd = routing is null ? start.AddHours(8) : cursor;
        if (wo.Operations.Count > 0) wo.Operations.OrderBy(o => o.Sequence).First().Status = OperationStatus.Ready;

        // مواد (با باز کردن فانتوم‌ها)
        decimal stdMaterial = 0;
        if (bom is not null)
        {
            var factor = qty / (bom.BaseQuantity == 0 ? 1 : bom.BaseQuantity);
            var lines = new List<(BomLine Line, decimal Qty)>();
            await ExplodeAsync(bom, factor, lines, 0, ct);
            foreach (var (line, need) in lines)
            {
                var existing = wo.Materials.FirstOrDefault(m => m.ItemId == line.ComponentId && m.OperationSeq == line.OperationSeq);
                if (existing is not null) { existing.RequiredQty += need; continue; }
                wo.Materials.Add(new WorkOrderMaterial
                {
                    WorkOrderId = wo.Id,
                    ItemId = line.ComponentId,
                    RequiredQty = Math.Round(need, 4),
                    OperationSeq = line.OperationSeq,
                    Backflush = line.Backflush,
                    UnitCost = line.Component?.StandardCost ?? 0
                });
                stdMaterial += need * (line.Component?.StandardCost ?? 0);
            }
        }
        wo.StandardCost = Math.Round(stdMaterial + stdConversion, 0);
        db.WorkOrders.Add(wo);

        // ایجاد خودکار دستور کار برای نیمه‌ساخته‌های کسری
        if (createChildren)
        {
            foreach (var m in wo.Materials.ToList())
            {
                var comp = await db.Items.FindAsync([m.ItemId], ct);
                if (comp is null || comp.Procurement != ProcurementType.Make) continue;
                var onHand = await inventory.GetOnHandAsync(comp.Id, null, ct);
                var shortage = m.RequiredQty - onHand;
                if (shortage <= 0) continue;
                var leadStart = start.AddDays(-Math.Max(1, comp.LeadTimeDays));
                await BuildAsync(comp, Math.Ceiling(shortage), leadStart, start, priority, salesOrderId, wo.Id,
                    $"زیرسفارش برای {wo.Number}", true, depth + 1, ct);
            }
        }
        return wo;
    }

    private async Task ExplodeAsync(Bom bom, decimal factor, List<(BomLine, decimal)> output, int depth, CancellationToken ct)
    {
        if (depth > 10) return;
        foreach (var line in bom.Lines.OrderBy(l => l.LineNo))
        {
            var need = line.GrossQuantity * factor;
            if (line.IsPhantom)
            {
                var sub = await db.Boms.Include(b => b.Lines).ThenInclude(l => l.Component)
                    .FirstOrDefaultAsync(b => b.ItemId == line.ComponentId && b.IsDefault, ct);
                if (sub is not null)
                {
                    await ExplodeAsync(sub, need / (sub.BaseQuantity == 0 ? 1 : sub.BaseQuantity), output, depth + 1, ct);
                    continue;
                }
            }
            output.Add((line, need));
        }
    }

    // ------------------------------------------------------------------ Status
    public async Task<OperationResult> ChangeStatusAsync(Guid id, string action, CancellationToken ct = default)
    {
        var wo = await db.WorkOrders.Include(w => w.Operations).Include(w => w.Materials).Include(w => w.Item)
            .FirstOrDefaultAsync(w => w.Id == id, ct) ?? throw new NotFoundException("دستور کار", id);
        var old = wo.Status;
        string? warning = null;

        switch (action.ToLowerInvariant())
        {
            case "plan":
                Require(wo, WorkOrderStatus.Draft);
                wo.Status = WorkOrderStatus.Planned;
                break;
            case "release":
                Require(wo, WorkOrderStatus.Draft, WorkOrderStatus.Planned);
                var shortages = new List<string>();
                foreach (var m in wo.Materials)
                {
                    var onHand = await inventory.GetOnHandAsync(m.ItemId, null, ct);
                    if (onHand < m.RequiredQty)
                    {
                        var name = await db.Items.Where(i => i.Id == m.ItemId).Select(i => i.Name).FirstAsync(ct);
                        shortages.Add($"{name} (کسری {m.RequiredQty - onHand:0.##})");
                    }
                }
                if (shortages.Count > 0) warning = "هشدار کسری مواد: " + string.Join("، ", shortages);
                wo.Status = WorkOrderStatus.Released;
                break;
            case "start":
                Require(wo, WorkOrderStatus.Released, WorkOrderStatus.OnHold);
                wo.Status = WorkOrderStatus.InProgress;
                wo.ActualStart ??= DateTime.UtcNow;
                break;
            case "hold":
                Require(wo, WorkOrderStatus.Released, WorkOrderStatus.InProgress);
                wo.Status = WorkOrderStatus.OnHold;
                foreach (var op in wo.Operations.Where(o => o.Status == OperationStatus.Running)) op.Status = OperationStatus.Paused;
                break;
            case "resume":
                Require(wo, WorkOrderStatus.OnHold);
                wo.Status = wo.ActualStart.HasValue ? WorkOrderStatus.InProgress : WorkOrderStatus.Released;
                break;
            case "complete":
                Require(wo, WorkOrderStatus.InProgress, WorkOrderStatus.Released, WorkOrderStatus.OnHold);
                wo.Status = WorkOrderStatus.Completed;
                wo.ActualEnd = DateTime.UtcNow;
                foreach (var op in wo.Operations.Where(o => o.Status is not (OperationStatus.Completed or OperationStatus.Skipped)))
                {
                    op.Status = OperationStatus.Completed;
                    op.ActualEnd ??= DateTime.UtcNow;
                }
                await ReleaseMachinesAsync(wo, ct);
                break;
            case "close":
                Require(wo, WorkOrderStatus.Completed);
                await RecalculateCostAsync(wo, ct);
                wo.Status = WorkOrderStatus.Closed;
                break;
            case "cancel":
                Require(wo, WorkOrderStatus.Draft, WorkOrderStatus.Planned, WorkOrderStatus.Released, WorkOrderStatus.OnHold);
                if (wo.GoodQty > 0) throw new BusinessException("دستور کاری که تولید داشته قابل لغو نیست؛ آن را تکمیل و ببندید.");
                wo.Status = WorkOrderStatus.Cancelled;
                await ReleaseMachinesAsync(wo, ct);
                break;
            default:
                throw new BusinessException($"عملیات «{action}» نامعتبر است.");
        }
        wo.ModifiedBy = user.UserName;
        await db.SaveChangesAsync(ct);
        await PublishChangedAsync(wo, ct);
        if (old != wo.Status)
            await events.PublishAsync(nameof(WebhookEvent.WorkOrderStatusChanged), new { wo.Id, wo.Number, From = old.ToString(), To = wo.Status.ToString() }, ct);
        return OperationResult.Ok(warning ?? $"وضعیت دستور کار {wo.Number} به «{wo.Status.Title()}» تغییر کرد.", wo.Id);
    }

    private static void Require(WorkOrder wo, params WorkOrderStatus[] allowed)
    {
        if (!allowed.Contains(wo.Status))
            throw new BusinessException($"این عملیات در وضعیت «{wo.Status.Title()}» مجاز نیست.");
    }

    private async Task ReleaseMachinesAsync(WorkOrder wo, CancellationToken ct)
    {
        var opIds = wo.Operations.Select(o => o.Id).ToList();
        var machines = await db.Machines.Where(m => m.CurrentWorkOrderOperationId != null && opIds.Contains(m.CurrentWorkOrderOperationId.Value)).ToListAsync(ct);
        foreach (var m in machines) m.CurrentWorkOrderOperationId = null;
    }

    // ------------------------------------------------------------------ Operations
    public async Task<OperationResult> OperationActionAsync(OperationActionRequest r, CancellationToken ct = default)
    {
        var op = await db.WorkOrderOperations.Include(o => o.WorkOrder).ThenInclude(w => w!.Item)
            .FirstOrDefaultAsync(o => o.Id == r.OperationId, ct) ?? throw new NotFoundException("عملیات", r.OperationId);
        var wo = op.WorkOrder!;
        if (wo.Status is WorkOrderStatus.Draft or WorkOrderStatus.Planned)
            throw new BusinessException("ابتدا دستور کار را آزاد کنید.");
        if (wo.Status is WorkOrderStatus.Closed or WorkOrderStatus.Cancelled or WorkOrderStatus.Completed)
            throw new BusinessException("دستور کار بسته شده است.");

        var at = EventTime(r.At);
        var machineId = r.MachineId ?? op.MachineId;
        Domain.Resources.Machine? machine = machineId.HasValue ? await db.Machines.FindAsync([machineId.Value], ct) : null;

        switch (r.Action.ToLowerInvariant())
        {
            case "setup":
                op.Status = OperationStatus.Setup;
                op.ActualStart ??= at;
                if (machine is not null) { machine.CurrentWorkOrderOperationId = op.Id; SetState(machine, MachineState.Setup, at); }
                break;
            case "start":
            case "resume":
                if (machine?.CurrentWorkOrderOperationId is { } busy && busy != op.Id)
                {
                    var busyOp = await db.WorkOrderOperations.Include(o => o.WorkOrder).FirstOrDefaultAsync(o => o.Id == busy, ct);
                    if (busyOp is not null && busyOp.Status == OperationStatus.Running)
                        throw new BusinessException($"ماشین «{machine.Name}» در حال اجرای دستور کار {busyOp.WorkOrder?.Number} است.");
                }
                op.Status = OperationStatus.Running;
                op.ActualStart ??= at;
                op.MachineId = machineId;
                if (wo.Status is WorkOrderStatus.Released or WorkOrderStatus.OnHold)
                {
                    wo.Status = WorkOrderStatus.InProgress;
                    wo.ActualStart ??= at;
                }
                if (machine is not null)
                {
                    machine.CurrentWorkOrderOperationId = op.Id;
                    if (!await db.Devices.AnyAsync(d => d.MachineId == machine.Id && d.IsEnabled, ct)) SetState(machine, MachineState.Running, at);
                }
                break;
            case "pause":
                op.Status = OperationStatus.Paused;
                if (machine is not null && !await db.Devices.AnyAsync(d => d.MachineId == machine.Id && d.IsEnabled, ct)) SetState(machine, MachineState.Idle, at);
                break;
            case "complete":
                op.Status = OperationStatus.Completed;
                op.ActualEnd = at;
                if (machine is not null && machine.CurrentWorkOrderOperationId == op.Id)
                {
                    machine.CurrentWorkOrderOperationId = null;
                    if (!await db.Devices.AnyAsync(d => d.MachineId == machine.Id && d.IsEnabled, ct)) SetState(machine, MachineState.Idle, at);
                }
                var next = await db.WorkOrderOperations.Where(o => o.WorkOrderId == wo.Id && o.Sequence > op.Sequence)
                    .OrderBy(o => o.Sequence).FirstOrDefaultAsync(ct);
                if (next is not null && next.Status == OperationStatus.Pending) next.Status = OperationStatus.Ready;
                break;
            default:
                throw new BusinessException("عملیات نامعتبر.");
        }
        await db.SaveChangesAsync(ct);
        if (machine is not null)
            await live.MachineStateAsync(new MachineStateChangedDto(machine.Id, machine.State.ToString(), machine.State.Title(), machine.StateSince ?? DateTime.UtcNow, machine.TotalCount));
        await PublishChangedAsync(wo, ct);
        return OperationResult.Ok($"عملیات «{op.Name}»: {op.Status.Title()}");
    }

    private static void SetState(Domain.Resources.Machine m, MachineState s, DateTime? at = null)
    {
        if (m.State == s) return;
        m.State = s;
        m.StateSince = at ?? DateTime.UtcNow;
    }

    /// <summary>
    /// زمان رویداد ارسالی از ترمینال‌ها (ممکن است آفلاین ثبت و بعداً ارسال شده باشد):
    /// زمان آینده به «اکنون» اصلاح می‌شود و زمان قدیمی‌تر از ۷ روز پذیرفته نمی‌شود.
    /// </summary>
    public static DateTime EventTime(DateTime? at)
    {
        var now = DateTime.UtcNow;
        if (at is null) return now;
        var t = at.Value.Kind == DateTimeKind.Local ? at.Value.ToUniversalTime() : DateTime.SpecifyKind(at.Value, DateTimeKind.Utc);
        if (t > now) return now;
        if (now - t > TimeSpan.FromDays(7)) throw new BusinessException("زمان رویداد بیش از ۷ روز گذشته است و قابل ثبت نیست.");
        return t;
    }

    // ------------------------------------------------------------------ Reporting
    public async Task<OperationResult> ReportProductionAsync(ProductionReportRequest r, CancellationToken ct = default)
    {
        if (r.GoodQty < 0 || r.ScrapQty < 0 || r.GoodQty + r.ScrapQty <= 0)
            throw new BusinessException("مقدار تولید یا ضایعات را وارد کنید.");

        OperationResult? result = null;
        await db.ExecuteInTransactionAsync(async token =>
        {
            result = await ReportCoreAsync(r, token);
        }, ct);
        return result!;
    }

    private async Task<OperationResult> ReportCoreAsync(ProductionReportRequest r, CancellationToken ct)
    {
        var wo = await db.WorkOrders.Include(w => w.Item).Include(w => w.Operations).ThenInclude(o => o.WorkCenter)
            .Include(w => w.Materials).ThenInclude(m => m.Item)
            .FirstOrDefaultAsync(w => w.Id == r.WorkOrderId, ct) ?? throw new NotFoundException("دستور کار", r.WorkOrderId);

        if (wo.Status is not (WorkOrderStatus.Released or WorkOrderStatus.InProgress or WorkOrderStatus.OnHold))
            throw new BusinessException($"ثبت تولید در وضعیت «{wo.Status.Title()}» مجاز نیست.");

        var ops = wo.Operations.OrderBy(o => o.Sequence).ToList();
        var op = r.OperationId.HasValue
            ? ops.FirstOrDefault(o => o.Id == r.OperationId) ?? throw new NotFoundException("عملیات", r.OperationId)
            : ops.FirstOrDefault(o => o.Status is OperationStatus.Running or OperationStatus.Setup or OperationStatus.Paused or OperationStatus.Ready)
              ?? ops.LastOrDefault();
        var isLastOp = op is null || op.Id == ops.Last().Id;

        var end = r.EndTime ?? DateTime.UtcNow;
        var start = r.StartTime ?? op?.ActualStart ?? end.AddMinutes(-(double)((op?.RunMinutesPerUnit ?? 1) * (r.GoodQty + r.ScrapQty)));
        if (start > end) (start, end) = (end, start);
        var minutes = (decimal)(end - start).TotalMinutes;

        var report = new ProductionReport
        {
            WorkOrderId = wo.Id,
            OperationId = op?.Id,
            MachineId = r.MachineId ?? op?.MachineId,
            EmployeeId = r.EmployeeId,
            StartTime = start,
            EndTime = end,
            GoodQty = r.GoodQty,
            ScrapQty = r.ScrapQty,
            ScrapReasonId = r.ScrapReasonId,
            Source = r.Source,
            Remarks = r.Remarks,
            SiteId = wo.SiteId,
            CreatedBy = user.UserName
        };
        var shift = await FindShiftAsync(end, ct);
        report.ShiftId = shift;
        db.ProductionReports.Add(report);

        if (op is not null)
        {
            op.GoodQty += r.GoodQty;
            op.ScrapQty += r.ScrapQty;
            op.ActualRunMinutes += minutes;
            op.ActualStart ??= start;
            if (op.Status is OperationStatus.Ready or OperationStatus.Pending or OperationStatus.Setup) op.Status = OperationStatus.Running;

            // هزینه تبدیل
            if (op.WorkCenter is not null)
            {
                decimal laborRate = op.WorkCenter.LaborRatePerHour;
                if (r.EmployeeId.HasValue)
                {
                    var emp = await db.Employees.FindAsync([r.EmployeeId.Value], ct);
                    if (emp is { HourlyRate: > 0 }) laborRate = emp.HourlyRate;
                    op.ActualLaborMinutes += minutes;
                }
                wo.LaborCost += Math.Round(minutes / 60m * laborRate, 0);
                wo.MachineCost += Math.Round(minutes / 60m * op.WorkCenter.MachineRatePerHour, 0);
                wo.OverheadCost += Math.Round(minutes / 60m * op.WorkCenter.OverheadRatePerHour, 0);
            }
        }

        if (wo.Status is WorkOrderStatus.Released or WorkOrderStatus.OnHold)
        {
            wo.Status = WorkOrderStatus.InProgress;
            wo.ActualStart ??= start;
        }

        // کسر خودکار مواد (Backflush)
        var consumedQty = r.GoodQty + r.ScrapQty;
        var consumedLots = new List<(Guid LotId, decimal Qty)>();
        var shortages = new List<string>();
        foreach (var m in wo.Materials.Where(m => m.Backflush))
        {
            var belongsHere = m.OperationSeq.HasValue ? op is not null && m.OperationSeq == op.Sequence : isLastOp;
            if (!belongsHere || m.Item is null) continue;
            var perUnit = wo.PlannedQty == 0 ? 0 : m.RequiredQty / wo.PlannedQty;
            var issue = Math.Round(perUnit * consumedQty, 4);
            if (issue <= 0) continue;
            var sourceWh = m.Item.DefaultWarehouseId ?? wo.SourceWarehouseId ?? throw new BusinessException("انبار مواد دستور کار مشخص نیست.");
            // کسر خودکار نباید ثبت تولید را متوقف کند؛ کسری به عنوان استثنا گزارش می‌شود
            var issued = await inventory.IssueFefoAsync(InventoryTransactionType.ProductionIssue, m.Item, sourceWh, issue,
                nameof(WorkOrder), wo.Id, wo.Number, ct, allowShortage: true);
            var issuedQty = issued.Sum(x => x.Qty);
            if (issuedQty < issue) shortages.Add($"{m.Item.Name}: {issue - issuedQty:0.##}");
            m.IssuedQty += issuedQty;
            var cost = issued.Sum(x => x.Qty * x.Cost);
            wo.MaterialCost += Math.Round(cost, 0);
            consumedLots.AddRange(issued.Where(x => x.LotId.HasValue).Select(x => (x.LotId!.Value, x.Qty)));
        }

        // رسید محصول در آخرین عملیات
        if (isLastOp)
        {
            wo.GoodQty += r.GoodQty;
            wo.ScrapQty += r.ScrapQty;
            if (r.GoodQty > 0 && wo.Item is not null && wo.TargetWarehouseId.HasValue)
            {
                Lot? lot = null;
                if (wo.Item.IsLotTracked)
                {
                    wo.OutputLotNumber ??= $"{wo.Number}-{PersianDate.ToLocal(DateTime.UtcNow):yyMMdd}";
                    lot = await inventory.GetOrCreateLotAsync(wo.Item, wo.OutputLotNumber, null, wo.Id, ct);
                    report.LotId = lot.Id;
                    foreach (var (childLot, qty) in consumedLots)
                        db.LotGenealogies.Add(new LotGenealogy { ParentLotId = lot.Id, ChildLotId = childLot, Quantity = qty, WorkOrderId = wo.Id });
                }
                var unitCost = wo.GoodQty == 0 ? wo.Item.StandardCost : Math.Round(wo.TotalCost / wo.GoodQty, 2);
                await inventory.StageAsync(InventoryTransactionType.ProductionReceipt, wo.Item, wo.TargetWarehouseId.Value, r.GoodQty,
                    unitCost > 0 ? unitCost : wo.Item.StandardCost, lot?.Id, nameof(WorkOrder), wo.Id, wo.Number, null, ct);
            }
        }

        if (r.CompleteOperation && op is not null)
        {
            op.Status = OperationStatus.Completed;
            op.ActualEnd = end;
            var next = ops.FirstOrDefault(o => o.Sequence > op.Sequence);
            if (next is { Status: OperationStatus.Pending }) next.Status = OperationStatus.Ready;
        }

        var autoCompleted = false;
        if (isLastOp && wo.GoodQty >= wo.PlannedQty && ops.All(o => o.Id == op?.Id || o.Status is OperationStatus.Completed or OperationStatus.Skipped))
        {
            wo.Status = WorkOrderStatus.Completed;
            wo.ActualEnd = end;
            if (op is not null) { op.Status = OperationStatus.Completed; op.ActualEnd ??= end; }
            await ReleaseMachinesAsync(wo, ct);
            autoCompleted = true;
        }

        await db.SaveChangesAsync(ct);
        await PublishChangedAsync(wo, ct);
        await events.PublishAsync(nameof(WebhookEvent.ProductionReported), new
        {
            WorkOrder = wo.Number, ItemCode = wo.Item?.Code, r.GoodQty, r.ScrapQty, Operation = op?.Name, r.Source, Time = end
        }, ct);

        var message = autoCompleted
            ? $"تولید ثبت شد و دستور کار {wo.Number} تکمیل گردید."
            : $"ثبت شد: {r.GoodQty:0.##} سالم، {r.ScrapQty:0.##} ضایعات.";
        if (shortages.Count > 0) message += " ⚠ کسری کسر خودکار: " + string.Join("، ", shortages);
        return OperationResult.Ok(message, report.Id);
    }

    private async Task<Guid?> FindShiftAsync(DateTime utc, CancellationToken ct)
    {
        var local = TimeOnly.FromDateTime(PersianDate.ToLocal(utc));
        var shifts = await db.Shifts.AsNoTracking().Where(s => s.IsActive).ToListAsync(ct);
        return shifts.FirstOrDefault(s => s.Contains(local))?.Id;
    }

    /// <summary>بازمحاسبه کامل بهای تمام‌شده از روی تراکنش‌ها و گزارش‌های کارکرد.</summary>
    public async Task RecalculateCostAsync(WorkOrder wo, CancellationToken ct)
    {
        var material = await db.InventoryTransactions
            .Where(t => t.ReferenceId == wo.Id && (t.Type == InventoryTransactionType.ProductionIssue || t.Type == InventoryTransactionType.ProductionReturn))
            .Select(t => new { t.Quantity, t.UnitCost }).ToListAsync(ct);
        wo.MaterialCost = Math.Round(-material.Sum(x => x.Quantity * x.UnitCost), 0);
    }

    private async Task PublishChangedAsync(WorkOrder wo, CancellationToken ct)
    {
        await live.WorkOrderChangedAsync(new WorkOrderChangedDto(wo.Id, wo.Number, wo.Status.ToString(), wo.GoodQty, wo.ScrapQty, wo.ProgressPercent));
    }

    // ------------------------------------------------------------------ Downtime
    public async Task<OperationResult> RecordDowntimeAsync(DowntimeRequest r, CancellationToken ct = default)
    {
        var machine = await db.Machines.FindAsync([r.MachineId], ct) ?? throw new NotFoundException("ماشین", r.MachineId);
        var open = await db.DowntimeEvents.Where(d => d.MachineId == r.MachineId && d.EndTime == null)
            .OrderByDescending(d => d.StartTime).FirstOrDefaultAsync(ct);

        if (open is not null && r.EndTime is null && r.StartTime is null)
        {
            // تخصیص دلیل به توقف باز جاری (مثلاً توقف خودکار ثبت‌شده توسط سنسور)
            open.ReasonId = r.ReasonId ?? open.ReasonId;
            open.Remarks = r.Remarks ?? open.Remarks;
            await db.SaveChangesAsync(ct);
            return OperationResult.Ok("دلیل توقف ثبت شد.", open.Id);
        }

        var ev = new DowntimeEvent
        {
            MachineId = machine.Id,
            StartTime = EventTime(r.StartTime),
            EndTime = r.EndTime,
            ReasonId = r.ReasonId,
            Remarks = r.Remarks,
            SiteId = machine.SiteId,
            Source = "Manual",
            CreatedBy = user.UserName
        };
        if (machine.CurrentWorkOrderOperationId.HasValue)
            ev.WorkOrderId = await db.WorkOrderOperations.Where(o => o.Id == machine.CurrentWorkOrderOperationId).Select(o => (Guid?)o.WorkOrderId).FirstOrDefaultAsync(ct);
        db.DowntimeEvents.Add(ev);
        if (ev.EndTime is null) SetState(machine, MachineState.Down, ev.StartTime);
        await db.SaveChangesAsync(ct);
        await live.MachineStateAsync(new MachineStateChangedDto(machine.Id, machine.State.ToString(), machine.State.Title(), machine.StateSince ?? DateTime.UtcNow, machine.TotalCount));
        return OperationResult.Ok("توقف ثبت شد.", ev.Id);
    }

    public async Task<OperationResult> EndDowntimeAsync(Guid machineId, CancellationToken ct = default, DateTime? at = null)
    {
        var end = EventTime(at);
        var machine = await db.Machines.FindAsync([machineId], ct) ?? throw new NotFoundException("ماشین", machineId);
        var open = await db.DowntimeEvents.Where(d => d.MachineId == machineId && d.EndTime == null).ToListAsync(ct);
        foreach (var d in open) d.EndTime = end < d.StartTime ? d.StartTime : end;
        SetState(machine, machine.CurrentWorkOrderOperationId.HasValue ? MachineState.Running : MachineState.Idle, end);
        await db.SaveChangesAsync(ct);
        await live.MachineStateAsync(new MachineStateChangedDto(machine.Id, machine.State.ToString(), machine.State.Title(), machine.StateSince ?? DateTime.UtcNow, machine.TotalCount));
        return OperationResult.Ok("توقف پایان یافت.");
    }

    public async Task<List<DowntimeDto>> GetDowntimesAsync(Guid? machineId, DateTime from, DateTime to, CancellationToken ct = default)
    {
        var q = db.DowntimeEvents.AsNoTracking().Include(d => d.Machine).Include(d => d.Reason)
            .Where(d => d.StartTime < to && (d.EndTime == null || d.EndTime > from));
        if (machineId.HasValue) q = q.Where(d => d.MachineId == machineId);
        var list = await q.OrderByDescending(d => d.StartTime).Take(1000).ToListAsync(ct);
        return list.Select(d => new DowntimeDto(d.Id, d.MachineId, d.Machine?.Name ?? "", d.StartTime, d.EndTime,
            Math.Round(d.DurationMinutes, 1), d.Reason?.Name, d.Reason?.Category.Title(), d.Source, d.Remarks)).ToList();
    }
}
