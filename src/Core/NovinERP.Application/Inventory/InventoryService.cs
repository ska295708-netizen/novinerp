using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.Inventory;
using NovinERP.Domain.MasterData;

namespace NovinERP.Application.Inventory;

/// <summary>
/// موتور انبار: ثبت تراکنش، به‌روزرسانی مانده به روش میانگین موزون، کنترل موجودی منفی،
/// مدیریت بچ و انتقال بین انبارها. همهٔ عملیات تولید و خرید از این سرویس استفاده می‌کنند.
/// </summary>
public sealed class InventoryService(IAppDbContext db, NumberingService numbering, ICurrentUser user, IIntegrationEventPublisher events)
{
    public static bool IsInbound(InventoryTransactionType t) => t is
        InventoryTransactionType.PurchaseReceipt or InventoryTransactionType.ProductionReceipt or
        InventoryTransactionType.ProductionReturn or InventoryTransactionType.AdjustmentIn or
        InventoryTransactionType.SalesReturn;

    public async Task<OperationResult> PostAsync(InventoryPostRequest r, CancellationToken ct = default)
    {
        if (!Enum.TryParse<InventoryTransactionType>(r.Type, true, out var type))
            return OperationResult.Fail("نوع تراکنش نامعتبر است.");
        if (r.Quantity <= 0) return OperationResult.Fail("مقدار باید بزرگ‌تر از صفر باشد.");

        var item = await db.Items.FindAsync([r.ItemId], ct) ?? throw new NotFoundException("کالا", r.ItemId);
        Lot? lot = null;
        if (!string.IsNullOrWhiteSpace(r.LotNumber))
            lot = await GetOrCreateLotAsync(item, r.LotNumber!, r.ExpiryDate, null, ct);
        else if (item.IsLotTracked && IsInbound(type))
            lot = await GetOrCreateLotAsync(item, await numbering.NextAsync("Lot", ct), r.ExpiryDate, null, ct);

        InventoryTransaction tx;
        if (type == InventoryTransactionType.Transfer)
        {
            if (r.ToWarehouseId is null) return OperationResult.Fail("انبار مقصد مشخص نشده است.");
            tx = await TransferAsync(item, r.WarehouseId, r.ToWarehouseId.Value, r.Quantity, lot?.Id, r.Remarks, ct);
        }
        else
        {
            tx = await StageAsync(type, item, r.WarehouseId, r.Quantity, r.UnitCost, lot?.Id,
                r.ReferenceType, r.ReferenceId, r.ReferenceNumber, r.Remarks, ct);
        }
        await db.SaveChangesAsync(ct);
        await events.PublishAsync(nameof(WebhookEvent.InventoryPosted), new
        {
            tx.Number, Type = type.ToString(), ItemCode = item.Code, tx.Quantity, tx.WarehouseId, Lot = lot?.LotNumber
        }, ct);
        return OperationResult.Ok($"تراکنش {tx.Number} ثبت شد.", tx.Id);
    }

    public async Task<Lot> GetOrCreateLotAsync(Item item, string lotNumber, DateOnly? expiry, Guid? workOrderId, CancellationToken ct)
    {
        var lot = db.Lots.Local.FirstOrDefault(l => l.ItemId == item.Id && l.LotNumber == lotNumber)
                  ?? await db.Lots.FirstOrDefaultAsync(l => l.ItemId == item.Id && l.LotNumber == lotNumber, ct);
        if (lot is not null) return lot;
        lot = new Lot
        {
            ItemId = item.Id,
            LotNumber = lotNumber,
            ManufactureDate = DateOnly.FromDateTime(DateTime.UtcNow),
            ExpiryDate = expiry ?? (item.ShelfLifeDays is > 0 ? DateOnly.FromDateTime(DateTime.UtcNow.AddDays(item.ShelfLifeDays.Value)) : null),
            WorkOrderId = workOrderId
        };
        db.Lots.Add(lot);
        return lot;
    }

    /// <summary>ثبت تراکنش (بدون ذخیره) — برای استفاده در تراکنش‌های ترکیبی مثل گزارش تولید.</summary>
    public async Task<InventoryTransaction> StageAsync(InventoryTransactionType type, Item item, Guid warehouseId, decimal quantity,
        decimal? unitCost, Guid? lotId, string? refType, Guid? refId, string? refNumber, string? remarks, CancellationToken ct)
    {
        var inbound = IsInbound(type);
        var signed = inbound ? Math.Abs(quantity) : -Math.Abs(quantity);
        var balance = await GetBalanceAsync(item.Id, warehouseId, lotId, ct);

        if (!inbound)
        {
            var wh = await db.Warehouses.FindAsync([warehouseId], ct) ?? throw new NotFoundException("انبار", warehouseId);
            if (!wh.AllowNegative && balance.Quantity + signed < 0)
                throw new BusinessException($"موجودی کالای «{item.Name}» در انبار «{wh.Name}» کافی نیست. موجودی: {balance.Quantity:0.##}، درخواست: {Math.Abs(signed):0.##}");
        }

        var cost = unitCost ?? (balance.AverageCost > 0 ? balance.AverageCost : item.StandardCost);
        if (inbound && signed > 0)
        {
            var newQty = balance.Quantity + signed;
            balance.AverageCost = newQty <= 0 ? cost : Math.Round((balance.Quantity * balance.AverageCost + signed * cost) / newQty, 4);
            if (type == InventoryTransactionType.PurchaseReceipt) item.LastPurchasePrice = cost;
        }
        else
        {
            cost = balance.AverageCost > 0 ? balance.AverageCost : cost;
        }

        balance.Quantity += signed;
        balance.LastMovementAt = DateTime.UtcNow;
        balance.Version = Guid.NewGuid();

        var tx = new InventoryTransaction
        {
            Number = await numbering.NextAsync("Inventory", ct),
            Type = type,
            ItemId = item.Id,
            WarehouseId = warehouseId,
            LotId = lotId,
            Quantity = signed,
            UnitCost = cost,
            ReferenceType = refType,
            ReferenceId = refId,
            ReferenceNumber = refNumber,
            Remarks = remarks,
            CreatedBy = user.UserName
        };
        db.InventoryTransactions.Add(tx);
        return tx;
    }

    public async Task<InventoryTransaction> TransferAsync(Item item, Guid from, Guid to, decimal qty, Guid? lotId, string? remarks, CancellationToken ct)
    {
        if (from == to) throw new BusinessException("انبار مبدأ و مقصد یکسان است.");
        var source = await GetBalanceAsync(item.Id, from, lotId, ct);
        var wh = await db.Warehouses.FindAsync([from], ct) ?? throw new NotFoundException("انبار", from);
        if (!wh.AllowNegative && source.Quantity < qty)
            throw new BusinessException($"موجودی «{item.Name}» در انبار مبدأ کافی نیست ({source.Quantity:0.##}).");

        var cost = source.AverageCost;
        source.Quantity -= qty;
        source.LastMovementAt = DateTime.UtcNow;

        var target = await GetBalanceAsync(item.Id, to, lotId, ct);
        var newQty = target.Quantity + qty;
        target.AverageCost = newQty <= 0 ? cost : Math.Round((target.Quantity * target.AverageCost + qty * cost) / newQty, 4);
        target.Quantity = newQty;
        target.LastMovementAt = DateTime.UtcNow;

        var tx = new InventoryTransaction
        {
            Number = await numbering.NextAsync("Inventory", ct),
            Type = InventoryTransactionType.Transfer,
            ItemId = item.Id,
            WarehouseId = from,
            ToWarehouseId = to,
            LotId = lotId,
            Quantity = qty,
            UnitCost = cost,
            Remarks = remarks,
            CreatedBy = user.UserName
        };
        db.InventoryTransactions.Add(tx);
        return tx;
    }

    public async Task<StockBalance> GetBalanceAsync(Guid itemId, Guid warehouseId, Guid? lotId, CancellationToken ct)
    {
        var balance = db.StockBalances.Local.FirstOrDefault(b => b.ItemId == itemId && b.WarehouseId == warehouseId && b.LotId == lotId)
                      ?? await db.StockBalances.FirstOrDefaultAsync(b => b.ItemId == itemId && b.WarehouseId == warehouseId && b.LotId == lotId, ct);
        if (balance is null)
        {
            balance = new StockBalance { ItemId = itemId, WarehouseId = warehouseId, LotId = lotId };
            db.StockBalances.Add(balance);
        }
        return balance;
    }

    /// <summary>برداشت از موجودی با اولویت FEFO/FIFO بین بچ‌ها. خروجی: لیست (بچ، مقدار، بها).</summary>
    public async Task<List<(Guid? LotId, decimal Qty, decimal Cost)>> IssueFefoAsync(InventoryTransactionType type, Item item, Guid warehouseId,
        decimal qty, string? refType, Guid? refId, string? refNumber, CancellationToken ct, bool allowShortage = false)
    {
        var result = new List<(Guid?, decimal, decimal)>();
        var balances = await db.StockBalances.Include(b => b.Lot)
            .Where(b => b.ItemId == item.Id && b.WarehouseId == warehouseId && b.Quantity > 0)
            .ToListAsync(ct);
        balances = balances
            .Where(b => b.Lot is null || !b.Lot.IsBlocked)
            .OrderBy(b => b.Lot?.ExpiryDate ?? DateOnly.MaxValue)
            .ThenBy(b => b.Lot?.CreatedAt ?? DateTime.MinValue)
            .ToList();

        var remaining = qty;
        foreach (var b in balances)
        {
            if (remaining <= 0) break;
            var take = Math.Min(b.Quantity, remaining);
            var tx = await StageAsync(type, item, warehouseId, take, null, b.LotId, refType, refId, refNumber, null, ct);
            result.Add((b.LotId, take, tx.UnitCost));
            remaining -= take;
        }
        if (remaining > 0 && allowShortage)
        {
            var wh = await db.Warehouses.FindAsync([warehouseId], ct);
            if (wh is not { AllowNegative: true }) return result; // کسری به صورت استثنا گزارش می‌شود
        }
        if (remaining > 0)
        {
            // اگر انبار اجازه منفی بدهد، باقی‌مانده بدون بچ ثبت می‌شود؛ در غیر این صورت خطا می‌دهد.
            var tx = await StageAsync(type, item, warehouseId, remaining, null, null, refType, refId, refNumber, null, ct);
            result.Add((null, remaining, tx.UnitCost));
        }
        return result;
    }

    public async Task<List<StockBalanceDto>> GetStockAsync(string? search, Guid? warehouseId = null, bool onlyPositive = true, CancellationToken ct = default)
    {
        var q = db.StockBalances.AsNoTracking()
            .Include(b => b.Item).ThenInclude(i => i!.Uom)
            .Include(b => b.Warehouse).Include(b => b.Lot)
            .AsQueryable();
        if (onlyPositive) q = q.Where(b => b.Quantity != 0);
        if (warehouseId.HasValue) q = q.Where(b => b.WarehouseId == warehouseId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.NormalizePersian();
            q = q.Where(b => b.Item!.Code.Contains(s) || b.Item.Name.Contains(s) || (b.Item.Barcode != null && b.Item.Barcode == s)
                             || (b.Lot != null && b.Lot.LotNumber.Contains(s)));
        }
        var list = await q.ToListAsync(ct);
        return list.OrderBy(b => b.Item!.Code).Select(ToDto).ToList();
    }

    public static StockBalanceDto ToDto(StockBalance b) => new(
        b.ItemId, b.Item?.Code ?? "", b.Item?.Name ?? "", b.Item?.Uom?.Symbol ?? b.Item?.Uom?.Name,
        b.WarehouseId, b.Warehouse?.Name ?? "", b.Lot?.LotNumber, b.Lot?.ExpiryDate,
        b.Quantity, b.Reserved, b.Quantity - b.Reserved, b.AverageCost, Math.Round(b.Quantity * b.AverageCost, 0),
        b.Item?.ReorderPoint ?? 0, b.Item is not null && b.Item.ReorderPoint > 0 && b.Quantity < b.Item.ReorderPoint);

    public async Task<ItemScanDto?> ScanAsync(string code, CancellationToken ct = default)
    {
        code = code.Trim().ToLatinDigits();
        var item = await db.Items.AsNoTracking().Include(i => i.Uom)
            .FirstOrDefaultAsync(i => i.Code == code || i.Barcode == code, ct);
        if (item is null)
        {
            var lot = await db.Lots.AsNoTracking().FirstOrDefaultAsync(l => l.LotNumber == code, ct);
            if (lot is not null) item = await db.Items.AsNoTracking().Include(i => i.Uom).FirstOrDefaultAsync(i => i.Id == lot.ItemId, ct);
        }
        if (item is null) return null;
        var balances = await db.StockBalances.AsNoTracking().Include(b => b.Warehouse).Include(b => b.Lot)
            .Where(b => b.ItemId == item.Id && b.Quantity != 0).ToListAsync(ct);
        foreach (var b in balances) b.Item = item;
        return new ItemScanDto(item.Id, item.Code, item.Name, item.Barcode, item.Uom?.Name, item.Type.Title(),
            balances.Sum(b => b.Quantity), balances.Select(ToDto).ToList());
    }

    public async Task<decimal> GetOnHandAsync(Guid itemId, Guid? warehouseId = null, CancellationToken ct = default)
    {
        var q = db.StockBalances.Where(b => b.ItemId == itemId);
        if (warehouseId.HasValue) q = q.Where(b => b.WarehouseId == warehouseId);
        return await q.SumAsync(b => (decimal?)b.Quantity, ct) ?? 0;
    }
}
