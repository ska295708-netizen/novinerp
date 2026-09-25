using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Application.Inventory;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.Finance;
using NovinERP.Domain.Inventory;
using NovinERP.Domain.MasterData;

namespace NovinERP.Application.Finance;

/// <summary>
/// فاکتورهای فروش/خرید و برگشتی‌ها: محاسبه تخفیف و مالیات بر ارزش افزوده، صدور از روی سفارش،
/// ثبت حواله/رسید انبار همزمان و صدور خودکار سند حسابداری.
/// </summary>
public sealed class InvoiceService(IAppDbContext db, LedgerService ledger, NumberingService numbering, InventoryService inventory, ICurrentUser user)
{
    private static string NumberType(InvoiceType t) => t switch
    {
        InvoiceType.Sales => "SalesInvoice", InvoiceType.Purchase => "PurchaseInvoice",
        InvoiceType.SalesReturn => "SalesReturn", _ => "PurchaseReturn"
    };

    public static string InventoryAccountKey(ItemType t) =>
        t is ItemType.FinishedGood or ItemType.SemiFinished ? AccountKeys.InventoryProducts : AccountKeys.InventoryMaterials;

    public async Task<Invoice> CreateAsync(CreateInvoiceRequest r, CancellationToken ct = default)
    {
        if (!r.Post) return await CreateCoreAsync(r, ct);
        // ایجاد و قطعی کردن به صورت اتمیک: اگر قطعی کردن شکست بخورد پیش‌نویس هم باقی نمی‌ماند
        Invoice? result = null;
        await db.ExecuteInTransactionAsync(async token =>
        {
            result = await CreateCoreAsync(r with { Post = false }, token);
            result = await PostAsync(result.Id, token);
        }, ct);
        return result!;
    }

    private async Task<Invoice> CreateCoreAsync(CreateInvoiceRequest r, CancellationToken ct)
    {
        LedgerService.Require(user, Permissions.Finance.Edit);
        if (!Enum.TryParse<InvoiceType>(r.Type, true, out var type)) throw new BusinessException("نوع فاکتور نامعتبر است.");
        var sales = type is InvoiceType.Sales or InvoiceType.SalesReturn;
        if (sales && (r.CustomerId is null || !await db.Customers.AnyAsync(c => c.Id == r.CustomerId, ct)))
            throw new BusinessException("مشتری را انتخاب کنید.");
        if (!sales && (r.SupplierId is null || !await db.Suppliers.AnyAsync(s => s.Id == r.SupplierId, ct)))
            throw new BusinessException("تأمین‌کننده را انتخاب کنید.");
        if (r.Lines.Count == 0) throw new BusinessException("فاکتور باید حداقل یک ردیف داشته باشد.");
        if (r.MoveInventory && r.WarehouseId is null) throw new BusinessException("برای ثبت حواله/رسید انبار، انبار را انتخاب کنید.");

        var vat = await FinanceSettings.VatRateAsync(db, ct);
        var date = r.Date ?? DateTime.UtcNow;
        var terms = sales && r.CustomerId is { } cid ? await db.Customers.Where(c => c.Id == cid).Select(c => c.PaymentTermDays).FirstOrDefaultAsync(ct) : 30;
        var invoice = new Invoice
        {
            Number = await numbering.NextAsync(NumberType(type), ct),
            Type = type,
            DocumentDate = date,
            DueDate = r.DueDate ?? date.AddDays(terms > 0 ? terms : 30),
            CustomerId = sales ? r.CustomerId : null,
            SupplierId = sales ? null : r.SupplierId,
            ExternalNumber = r.ExternalNumber,
            MoveInventory = r.MoveInventory,
            WarehouseId = r.WarehouseId,
            Notes = r.Notes,
            SalesOrderId = r.SalesOrderId,
            PurchaseOrderId = r.PurchaseOrderId,
            CreatedBy = user.UserName
        };
        var itemIds = r.Lines.Where(l => l.ItemId.HasValue).Select(l => l.ItemId!.Value).Distinct().ToList();
        var items = await db.Items.Where(i => itemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var no = 0;
        foreach (var l in r.Lines)
        {
            if (l.Quantity <= 0) throw new BusinessException("مقدار هر ردیف باید بیشتر از صفر باشد.");
            if (l.UnitPrice < 0) throw new BusinessException("قیمت واحد نمی‌تواند منفی باشد.");
            if (l.DiscountPercent is < 0 or > 100) throw new BusinessException("درصد تخفیف باید بین ۰ و ۱۰۰ باشد.");
            Item? item = null;
            if (l.ItemId is { } iid && !items.TryGetValue(iid, out item)) throw new NotFoundException("کالا", iid);
            if (item is null && string.IsNullOrWhiteSpace(l.Description)) throw new BusinessException("برای ردیف بدون کالا، شرح خدمت را وارد کنید.");
            invoice.Lines.Add(new InvoiceLine
            {
                LineNo = ++no, ItemId = item?.Id, Description = l.Description ?? item?.Name, Quantity = l.Quantity,
                UnitPrice = l.UnitPrice, DiscountPercent = l.DiscountPercent, TaxPercent = l.TaxPercent ?? vat,
                SalesOrderLineId = l.SalesOrderLineId, PurchaseOrderLineId = l.PurchaseOrderLineId
            });
        }
        Recalculate(invoice);
        db.Invoices.Add(invoice);
        await db.SaveChangesAsync(ct);
        return invoice;
    }

    private static void Recalculate(Invoice i)
    {
        i.SubTotal = i.Lines.Sum(l => l.Gross);
        i.DiscountAmount = i.Lines.Sum(l => l.Discount);
        i.TaxAmount = i.Lines.Sum(l => l.Tax);
        i.Total = i.Lines.Sum(l => l.LineTotal);
    }

    /// <summary>صدور فاکتور از روی مانده سفارش فروش یا خرید (مقادیری که هنوز فاکتور نشده‌اند).</summary>
    public async Task<Invoice> FromOrderAsync(InvoiceFromOrderRequest r, CancellationToken ct = default)
    {
        var lines = new List<InvoiceLineInput>();
        if (r.Type.Equals("Sales", StringComparison.OrdinalIgnoreCase))
        {
            var so = await db.SalesOrders.Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == r.OrderId, ct) ?? throw new NotFoundException("سفارش فروش", r.OrderId);
            var invoiced = await InvoicedQtyAsync(so.Lines.Select(l => l.Id).ToList(), true, ct);
            foreach (var l in so.Lines.OrderBy(l => l.LineNo))
            {
                var open = l.Quantity - invoiced.GetValueOrDefault(l.Id);
                if (open > 0) lines.Add(new InvoiceLineInput(l.ItemId, null, open, l.UnitPrice, l.DiscountPercent, SalesOrderLineId: l.Id));
            }
            if (lines.Count == 0) throw new BusinessException($"همه اقلام سفارش {so.Number} فاکتور شده‌اند.");
            return await CreateAsync(new CreateInvoiceRequest("Sales", so.CustomerId, null, lines, MoveInventory: r.MoveInventory,
                WarehouseId: r.WarehouseId, SalesOrderId: so.Id, Notes: $"صادره از سفارش فروش {so.Number}", Post: r.Post), ct);
        }
        var po = await db.PurchaseOrders.Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == r.OrderId, ct) ?? throw new NotFoundException("سفارش خرید", r.OrderId);
        var invoicedP = await InvoicedQtyAsync(po.Lines.Select(l => l.Id).ToList(), false, ct);
        foreach (var l in po.Lines.OrderBy(l => l.LineNo))
        {
            var open = l.Quantity - invoicedP.GetValueOrDefault(l.Id);
            if (open > 0) lines.Add(new InvoiceLineInput(l.ItemId, null, open, l.UnitPrice, PurchaseOrderLineId: l.Id));
        }
        if (lines.Count == 0) throw new BusinessException($"همه اقلام سفارش {po.Number} فاکتور شده‌اند.");
        return await CreateAsync(new CreateInvoiceRequest("Purchase", null, po.SupplierId, lines, MoveInventory: r.MoveInventory,
            WarehouseId: r.WarehouseId, PurchaseOrderId: po.Id, Notes: $"صادره از سفارش خرید {po.Number}", Post: r.Post), ct);
    }

    private async Task<Dictionary<Guid, decimal>> InvoicedQtyAsync(List<Guid> orderLineIds, bool sales, CancellationToken ct)
    {
        var rows = await db.InvoiceLines.Where(l => l.Invoice!.Status != InvoiceStatus.Cancelled && !l.Invoice.IsDeleted
                && (sales ? l.SalesOrderLineId != null && orderLineIds.Contains(l.SalesOrderLineId.Value)
                          : l.PurchaseOrderLineId != null && orderLineIds.Contains(l.PurchaseOrderLineId.Value)))
            .Select(l => new { Key = sales ? l.SalesOrderLineId!.Value : l.PurchaseOrderLineId!.Value, l.Quantity, l.Invoice!.Type })
            .ToListAsync(ct);
        return rows.GroupBy(r => r.Key).ToDictionary(g => g.Key,
            g => g.Sum(x => x.Type is InvoiceType.SalesReturn or InvoiceType.PurchaseReturn ? -x.Quantity : x.Quantity));
    }

    /// <summary>قطعی کردن فاکتور: حواله/رسید انبار (در صورت انتخاب) و صدور سند حسابداری در یک تراکنش.</summary>
    public async Task<Invoice> PostAsync(Guid id, CancellationToken ct = default)
    {
        LedgerService.Require(user, Permissions.Finance.Post);
        Invoice? result = null;
        await db.ExecuteInTransactionAsync(async token =>
        {
            var inv = await db.Invoices.Include(i => i.Lines).ThenInclude(l => l.Item).FirstOrDefaultAsync(i => i.Id == id, token)
                      ?? throw new NotFoundException("فاکتور", id);
            if (inv.Status != InvoiceStatus.Draft) throw new BusinessException("فقط فاکتور پیش‌نویس قابل قطعی شدن است.");
            Recalculate(inv);
            if (inv.Total <= 0) throw new BusinessException("مبلغ فاکتور صفر است.");

            var lines = new List<LineSpec>();
            var moved = new List<InventoryTransaction>();
            var party = inv.IsSalesSide ? PartyType.Customer : PartyType.Supplier;
            var net = inv.SubTotal - inv.DiscountAmount;
            var desc = $"{inv.Type.Title()} {inv.Number}";

            // ---- حرکت انبار و بهای تمام‌شده
            var costByAccount = new Dictionary<string, decimal>();
            if (inv.MoveInventory && inv.WarehouseId is { } wh)
            {
                foreach (var l in inv.Lines.Where(l => l.Item is { Type: not ItemType.Service }))
                {
                    var item = l.Item!;
                    var key = InventoryAccountKey(item.Type);
                    decimal cost;
                    switch (inv.Type)
                    {
                        case InvoiceType.Sales:
                        case InvoiceType.PurchaseReturn:
                            var txType = inv.Type == InvoiceType.Sales ? InventoryTransactionType.SalesIssue : InventoryTransactionType.PurchaseReturn;
                            var issued = await inventory.IssueFefoAsync(txType, item, wh, l.Quantity, nameof(Invoice), inv.Id, inv.Number, token);
                            cost = issued.Sum(x => x.Qty * x.Cost);
                            break;
                        default:
                            var inType = inv.Type == InvoiceType.Purchase ? InventoryTransactionType.PurchaseReceipt : InventoryTransactionType.SalesReturn;
                            decimal? unitCost = inv.Type == InvoiceType.Purchase ? Math.Round(l.Net / l.Quantity, 4) : null;
                            var tx = await inventory.StageAsync(inType, item, wh, l.Quantity, unitCost, null, nameof(Invoice), inv.Id, inv.Number, null, token);
                            cost = inv.Type == InvoiceType.Purchase ? l.Net : Math.Abs(tx.Quantity * tx.UnitCost);
                            break;
                    }
                    costByAccount[key] = costByAccount.GetValueOrDefault(key) + LedgerService.Money(cost);
                    await UpdateOrderLineAsync(inv, l, token);
                }
                moved.AddRange(db.InventoryTransactions.Local.Where(t => t.ReferenceId == inv.Id && t.JournalEntryId == null));
            }
            var inventoryCost = costByAccount.Values.Sum();

            async Task<Guid> A(string key) => (await ledger.AccountAsync(key, token)).Id;
            switch (inv.Type)
            {
                case InvoiceType.Sales:
                    lines.Add(new(await A(AccountKeys.Receivables), inv.Total, 0, desc, party, inv.CustomerId));
                    lines.Add(new(await A(AccountKeys.Sales), 0, net, desc));
                    lines.Add(new(await A(AccountKeys.VatOut), 0, inv.TaxAmount, "مالیات و عوارض ارزش افزوده"));
                    if (inventoryCost > 0)
                    {
                        lines.Add(new(await A(AccountKeys.Cogs), inventoryCost, 0, "بهای تمام‌شده " + inv.Number));
                        foreach (var (k, v) in costByAccount) lines.Add(new(await A(k), 0, v, "حواله فروش " + inv.Number));
                    }
                    break;
                case InvoiceType.SalesReturn:
                    lines.Add(new(await A(AccountKeys.SalesReturns), net, 0, desc));
                    lines.Add(new(await A(AccountKeys.VatOut), inv.TaxAmount, 0, "برگشت مالیات ارزش افزوده"));
                    lines.Add(new(await A(AccountKeys.Receivables), 0, inv.Total, desc, party, inv.CustomerId));
                    if (inventoryCost > 0)
                    {
                        foreach (var (k, v) in costByAccount) lines.Add(new(await A(k), v, 0, "رسید برگشت از فروش " + inv.Number));
                        lines.Add(new(await A(AccountKeys.Cogs), 0, inventoryCost, "برگشت بهای تمام‌شده " + inv.Number));
                    }
                    break;
                case InvoiceType.Purchase:
                    foreach (var l in inv.Lines)
                    {
                        var key = l.Item is null || l.Item.Type == ItemType.Service ? AccountKeys.GeneralExpense
                            : inv.MoveInventory ? InventoryAccountKey(l.Item.Type) : AccountKeys.Grni;
                        lines.Add(new(await A(key), l.Net, 0, l.Description ?? desc));
                    }
                    lines.Add(new(await A(AccountKeys.VatIn), inv.TaxAmount, 0, "مالیات و عوارض ارزش افزوده خرید"));
                    lines.Add(new(await A(AccountKeys.Payables), 0, inv.Total, desc, party, inv.SupplierId));
                    break;
                case InvoiceType.PurchaseReturn:
                    lines.Add(new(await A(AccountKeys.Payables), inv.Total, 0, desc, party, inv.SupplierId));
                    lines.Add(new(await A(AccountKeys.VatIn), 0, inv.TaxAmount, "برگشت مالیات ارزش افزوده خرید"));
                    if (inventoryCost > 0)
                    {
                        foreach (var (k, v) in costByAccount) lines.Add(new(await A(k), 0, v, "حواله برگشت از خرید " + inv.Number));
                        var variance = net - inventoryCost; // تفاوت قیمت برگشتی با بهای موجودی
                        if (variance != 0) lines.Add(new(await A(AccountKeys.InventoryAdjustment), variance < 0 ? -variance : 0, variance > 0 ? variance : 0, "تفاوت بهای برگشت از خرید"));
                    }
                    else
                    {
                        foreach (var l in inv.Lines)
                        {
                            var key = l.Item is null || l.Item.Type == ItemType.Service ? AccountKeys.GeneralExpense : AccountKeys.Grni;
                            lines.Add(new(await A(key), 0, l.Net, l.Description ?? desc));
                        }
                    }
                    break;
            }
            var source = inv.IsSalesSide ? JournalSource.SalesInvoice : JournalSource.PurchaseInvoice;
            var party2 = inv.IsSalesSide
                ? await db.Customers.Where(c => c.Id == inv.CustomerId).Select(c => c.Name).FirstOrDefaultAsync(token)
                : await db.Suppliers.Where(s => s.Id == inv.SupplierId).Select(s => s.Name).FirstOrDefaultAsync(token);
            var entry = await ledger.CreateAsync(inv.DocumentDate, $"{desc} — {party2}", source, inv.Id, lines, true, token);
            foreach (var t in moved) t.JournalEntryId = entry.Id;
            inv.JournalEntryId = entry.Id;
            inv.Status = InvoiceStatus.Posted;
            await db.SaveChangesAsync(token);
            result = inv;
        }, ct);
        return result!;
    }

    private async Task UpdateOrderLineAsync(Invoice inv, InvoiceLine l, CancellationToken ct)
    {
        var sign = inv.IsReturn ? -1 : 1;
        if (l.SalesOrderLineId is { } sl && await db.SalesOrderLines.FindAsync([sl], ct) is { } sol)
        {
            sol.DeliveredQty = Math.Max(0, sol.DeliveredQty + sign * l.Quantity);
            var order = await db.SalesOrders.Include(o => o.Lines).FirstAsync(o => o.Id == sol.SalesOrderId, ct);
            if (order.Status is not (OrderStatus.Closed or OrderStatus.Cancelled))
                order.Status = order.Lines.All(x => x.DeliveredQty >= x.Quantity) ? OrderStatus.Delivered
                    : order.Lines.Any(x => x.DeliveredQty > 0) ? OrderStatus.PartiallyDelivered : order.Status;
        }
        if (l.PurchaseOrderLineId is { } pl && await db.PurchaseOrderLines.FindAsync([pl], ct) is { } pol)
        {
            pol.ReceivedQty = Math.Max(0, pol.ReceivedQty + sign * l.Quantity);
            var order = await db.PurchaseOrders.Include(o => o.Lines).FirstAsync(o => o.Id == pol.PurchaseOrderId, ct);
            if (order.Status is not (OrderStatus.Closed or OrderStatus.Cancelled))
                order.Status = order.Lines.All(x => x.ReceivedQty >= x.Quantity) ? OrderStatus.Delivered
                    : order.Lines.Any(x => x.ReceivedQty > 0) ? OrderStatus.PartiallyDelivered : order.Status;
        }
    }

    public async Task CancelAsync(Guid id, CancellationToken ct = default)
    {
        LedgerService.Require(user, Permissions.Finance.Edit);
        var inv = await db.Invoices.FirstOrDefaultAsync(i => i.Id == id, ct) ?? throw new NotFoundException("فاکتور", id);
        if (inv.Status != InvoiceStatus.Draft)
            throw new BusinessException("فاکتور قطعی باطل نمی‌شود؛ برای اصلاح آن فاکتور برگشتی صادر کنید.");
        inv.Status = InvoiceStatus.Cancelled;
        await db.SaveChangesAsync(ct);
    }

    // ------------------------------------------------------------------ نمایش
    public async Task<List<InvoiceDto>> ListAsync(string? type, string? status, Guid? partyId, bool openOnly, CancellationToken ct = default)
    {
        var q = db.Invoices.AsNoTracking().Include(i => i.Customer).Include(i => i.Supplier).AsQueryable();
        if (Enum.TryParse<InvoiceType>(type, true, out var t)) q = q.Where(i => i.Type == t);
        if (Enum.TryParse<InvoiceStatus>(status, true, out var s)) q = q.Where(i => i.Status == s);
        if (partyId is { } p) q = q.Where(i => i.CustomerId == p || i.SupplierId == p);
        if (openOnly) q = q.Where(i => i.Status == InvoiceStatus.Posted || i.Status == InvoiceStatus.PartiallyPaid);
        var list = await q.OrderByDescending(i => i.DocumentDate).Take(500).ToListAsync(ct);
        var orders = await OrderNumbersAsync(list, ct);
        return list.Select(i => ToDto(i, orders)).ToList();
    }

    public async Task<InvoiceDetailDto> GetAsync(Guid id, CancellationToken ct = default)
    {
        var i = await db.Invoices.AsNoTracking().Include(x => x.Customer).Include(x => x.Supplier).Include(x => x.Lines).ThenInclude(l => l.Item)
            .FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("فاکتور", id);
        var wh = i.WarehouseId is { } w ? await db.Warehouses.Where(x => x.Id == w).Select(x => x.Name).FirstOrDefaultAsync(ct) : null;
        return new InvoiceDetailDto(ToDto(i, await OrderNumbersAsync([i], ct)),
            i.Lines.OrderBy(l => l.LineNo).Select(l => new InvoiceLineDto(l.LineNo, l.ItemId, l.Item?.Code, l.Description ?? l.Item?.Name ?? "",
                l.Quantity, l.UnitPrice, l.DiscountPercent, l.TaxPercent, l.Net, l.Tax, l.LineTotal)).ToList(),
            i.JournalEntryId, i.MoveInventory, i.WarehouseId, wh, i.Notes);
    }

    private async Task<Dictionary<Guid, string>> OrderNumbersAsync(IReadOnlyCollection<Invoice> list, CancellationToken ct)
    {
        var so = list.Where(i => i.SalesOrderId.HasValue).Select(i => i.SalesOrderId!.Value).Distinct().ToList();
        var po = list.Where(i => i.PurchaseOrderId.HasValue).Select(i => i.PurchaseOrderId!.Value).Distinct().ToList();
        var d = await db.SalesOrders.Where(o => so.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.Number, ct);
        foreach (var (k, v) in await db.PurchaseOrders.Where(o => po.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.Number, ct)) d[k] = v;
        return d;
    }

    private static InvoiceDto ToDto(Invoice i, Dictionary<Guid, string> orders)
    {
        var open = i.Status is InvoiceStatus.Posted or InvoiceStatus.PartiallyPaid ? i.OpenAmount : 0;
        return new InvoiceDto(i.Id, i.Number, i.Type.ToString(), i.Type.Title(), i.Status.ToString(), i.Status.Title(), i.DocumentDate, i.DueDate,
            i.PartyId, i.Customer?.Name ?? i.Supplier?.Name ?? "", i.SubTotal, i.DiscountAmount, i.TaxAmount, i.Total, i.PaidAmount, open,
            open > 0 && i.DueDate < DateTime.UtcNow && !i.IsReturn,
            (i.SalesOrderId ?? i.PurchaseOrderId) is { } oid ? orders.GetValueOrDefault(oid) : null, i.ExternalNumber);
    }
}

/// <summary>دریافت از مشتری و پرداخت به تأمین‌کننده (نقد، بانک، کارت و چک) با تسویه خودکار فاکتورها.</summary>
public sealed class PaymentService(IAppDbContext db, LedgerService ledger, NumberingService numbering, ICurrentUser user)
{
    public async Task<Payment> CreateAsync(CreatePaymentRequest r, CancellationToken ct = default)
    {
        if (!r.Post) return await CreateCoreAsync(r, ct);
        Payment? result = null;
        await db.ExecuteInTransactionAsync(async token =>
        {
            result = await CreateCoreAsync(r with { Post = false }, token);
            result = await PostAsync(result.Id, token);
        }, ct);
        return result!;
    }

    private async Task<Payment> CreateCoreAsync(CreatePaymentRequest r, CancellationToken ct)
    {
        LedgerService.Require(user, Permissions.Finance.Edit);
        if (!Enum.TryParse<PaymentDirection>(r.Direction, true, out var dir)) throw new BusinessException("نوع (دریافت/پرداخت) نامعتبر است.");
        if (!Enum.TryParse<PaymentMethod>(r.Method, true, out var method)) throw new BusinessException("روش پرداخت نامعتبر است.");
        if (r.Amount <= 0) throw new BusinessException("مبلغ باید بیشتر از صفر باشد.");
        if (dir == PaymentDirection.Receipt && (r.CustomerId is null || !await db.Customers.AnyAsync(c => c.Id == r.CustomerId, ct)))
            throw new BusinessException("مشتری را انتخاب کنید.");
        if (dir == PaymentDirection.Payment && (r.SupplierId is null || !await db.Suppliers.AnyAsync(s => s.Id == r.SupplierId, ct)))
            throw new BusinessException("تأمین‌کننده را انتخاب کنید.");
        if (method == PaymentMethod.Cheque)
        {
            if (string.IsNullOrWhiteSpace(r.ChequeNumber) || r.ChequeDueDate is null) throw new BusinessException("شماره و تاریخ سررسید چک را وارد کنید.");
        }
        else if (r.TreasuryAccountId is null || !await db.TreasuryAccounts.AnyAsync(t => t.Id == r.TreasuryAccountId, ct))
            throw new BusinessException("صندوق یا حساب بانکی را انتخاب کنید.");

        var p = new Payment
        {
            Number = await numbering.NextAsync(dir == PaymentDirection.Receipt ? "Receipt" : "Payment", ct),
            Direction = dir, Method = method, Amount = LedgerService.Money(r.Amount), DocumentDate = r.Date ?? DateTime.UtcNow,
            CustomerId = dir == PaymentDirection.Receipt ? r.CustomerId : null, SupplierId = dir == PaymentDirection.Payment ? r.SupplierId : null,
            TreasuryAccountId = r.TreasuryAccountId, Reference = r.Reference, Notes = r.Notes, ChequeNumber = r.ChequeNumber,
            ChequeDueDate = r.ChequeDueDate, ChequeBank = r.ChequeBank, ChequeStatus = method == PaymentMethod.Cheque ? ChequeStatus.Pending : ChequeStatus.None,
            CreatedBy = user.UserName
        };
        foreach (var a in r.Allocations ?? []) if (a.Amount > 0) p.Allocations.Add(new PaymentAllocation { InvoiceId = a.InvoiceId, Amount = LedgerService.Money(a.Amount) });
        if (p.Allocations.Sum(a => a.Amount) > p.Amount) throw new BusinessException("جمع تسویه فاکتورها از مبلغ بیشتر است.");
        db.Payments.Add(p);
        await db.SaveChangesAsync(ct);
        return p;
    }

    public async Task<Payment> PostAsync(Guid id, CancellationToken ct = default)
    {
        LedgerService.Require(user, Permissions.Finance.Post);
        Payment? result = null;
        await db.ExecuteInTransactionAsync(async token =>
        {
            var p = await db.Payments.Include(x => x.Allocations).FirstOrDefaultAsync(x => x.Id == id, token) ?? throw new NotFoundException("دریافت/پرداخت", id);
            if (p.Status != InvoiceStatus.Draft) throw new BusinessException("فقط سند پیش‌نویس قابل قطعی شدن است.");
            var partyType = p.Direction == PaymentDirection.Receipt ? PartyType.Customer : PartyType.Supplier;
            var partyAccount = await ledger.AccountAsync(p.Direction == PaymentDirection.Receipt ? AccountKeys.Receivables : AccountKeys.Payables, token);
            var money = p.Method == PaymentMethod.Cheque
                ? await ledger.AccountAsync(p.Direction == PaymentDirection.Receipt ? AccountKeys.ChequesReceivable : AccountKeys.ChequesPayable, token)
                : await TreasuryAccountAsync(p.TreasuryAccountId, token);
            var party = p.Direction == PaymentDirection.Receipt
                ? await db.Customers.Where(c => c.Id == p.CustomerId).Select(c => c.Name).FirstOrDefaultAsync(token)
                : await db.Suppliers.Where(s => s.Id == p.SupplierId).Select(s => s.Name).FirstOrDefaultAsync(token);
            var desc = $"{p.Direction.Title()} {p.Number} — {party}" + (p.ChequeNumber is { } cn ? $" (چک {cn})" : "");
            LineSpec[] lines = p.Direction == PaymentDirection.Receipt
                ? [new(money.Id, p.Amount, 0, desc), new(partyAccount.Id, 0, p.Amount, desc, partyType, p.CustomerId)]
                : [new(partyAccount.Id, p.Amount, 0, desc, partyType, p.SupplierId), new(money.Id, 0, p.Amount, desc)];
            var entry = await ledger.CreateAsync(p.DocumentDate, desc, p.Direction == PaymentDirection.Receipt ? JournalSource.Receipt : JournalSource.Payment,
                p.Id, lines, true, token);
            p.JournalEntryId = entry.Id;
            p.Status = InvoiceStatus.Posted;
            await AllocateAsync(p, token);
            await db.SaveChangesAsync(token);
            result = p;
        }, ct);
        return result!;
    }

    private async Task<Account> TreasuryAccountAsync(Guid? treasuryId, CancellationToken ct)
    {
        var t = await db.TreasuryAccounts.Include(x => x.Account).FirstOrDefaultAsync(x => x.Id == treasuryId, ct)
                ?? throw new BusinessException("صندوق یا حساب بانکی را انتخاب کنید.");
        return t.Account ?? throw new BusinessException($"برای «{t.Name}» حساب معین تعریف نشده است.");
    }

    /// <summary>تسویه فاکتورها: تخصیص‌های تعیین‌شده، و مانده به ترتیب قدیمی‌ترین سررسید.</summary>
    private async Task AllocateAsync(Payment p, CancellationToken ct)
    {
        var type = p.Direction == PaymentDirection.Receipt ? InvoiceType.Sales : InvoiceType.Purchase;
        var partyId = p.PartyId;
        var open = await db.Invoices.Where(i => i.Type == type && (i.Status == InvoiceStatus.Posted || i.Status == InvoiceStatus.PartiallyPaid)
                && (type == InvoiceType.Sales ? i.CustomerId == partyId : i.SupplierId == partyId))
            .OrderBy(i => i.DueDate).ToListAsync(ct);
        foreach (var a in p.Allocations)
        {
            var inv = open.FirstOrDefault(i => i.Id == a.InvoiceId) ?? throw new BusinessException("فاکتور انتخاب‌شده متعلق به این طرف حساب نیست یا باز نیست.");
            if (a.Amount > inv.OpenAmount) throw new BusinessException($"مبلغ تسویه فاکتور {inv.Number} از مانده آن ({inv.OpenAmount:#,0}) بیشتر است.");
            Apply(inv, a.Amount);
        }
        var remaining = p.Amount - p.Allocations.Sum(a => a.Amount);
        foreach (var inv in open.Where(i => i.OpenAmount > 0))
        {
            if (remaining <= 0) break;
            var amount = Math.Min(remaining, inv.OpenAmount);
            // افزودن صریح: شناسه سمت کلاینت تولید می‌شود و EF در غیر این صورت آن را رکورد موجود فرض می‌کند
            db.PaymentAllocations.Add(new PaymentAllocation { PaymentId = p.Id, Payment = p, InvoiceId = inv.Id, Amount = amount });
            Apply(inv, amount);
            remaining -= amount;
        }
    }

    private static void Apply(Invoice inv, decimal amount)
    {
        inv.PaidAmount += amount;
        inv.Status = inv.PaidAmount >= inv.Total ? InvoiceStatus.Paid : inv.PaidAmount > 0 ? InvoiceStatus.PartiallyPaid : InvoiceStatus.Posted;
    }

    private async Task UndoAllocationsAsync(Payment p, CancellationToken ct)
    {
        var ids = p.Allocations.Select(a => a.InvoiceId).ToList();
        var invoices = await db.Invoices.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        foreach (var a in p.Allocations) if (invoices.TryGetValue(a.InvoiceId, out var inv)) Apply(inv, -a.Amount);
        db.PaymentAllocations.RemoveRange(p.Allocations);
    }

    /// <summary>وصول/پاس شدن یا برگشت خوردن چک.</summary>
    public async Task<Payment> ChequeActionAsync(Guid id, ChequeActionRequest r, CancellationToken ct = default)
    {
        LedgerService.Require(user, Permissions.Finance.Post);
        Payment? result = null;
        await db.ExecuteInTransactionAsync(async token =>
        {
            var p = await db.Payments.Include(x => x.Allocations).FirstOrDefaultAsync(x => x.Id == id, token) ?? throw new NotFoundException("چک", id);
            if (p.Method != PaymentMethod.Cheque || p.Status == InvoiceStatus.Draft || p.Status == InvoiceStatus.Cancelled)
                throw new BusinessException("این سند چک قطعی نیست.");
            if (p.ChequeStatus != ChequeStatus.Pending) throw new BusinessException($"وضعیت چک «{p.ChequeStatus.Title()}» است.");
            var receipt = p.Direction == PaymentDirection.Receipt;
            var cheques = await ledger.AccountAsync(receipt ? AccountKeys.ChequesReceivable : AccountKeys.ChequesPayable, token);
            var date = r.Date ?? DateTime.UtcNow;
            LineSpec[] lines;
            string desc;
            if (r.Action.Equals("clear", StringComparison.OrdinalIgnoreCase))
            {
                var bank = await TreasuryAccountAsync(r.TreasuryAccountId ?? p.TreasuryAccountId, token);
                p.TreasuryAccountId = r.TreasuryAccountId ?? p.TreasuryAccountId;
                desc = (receipt ? "وصول چک " : "پاس شدن چک ") + p.ChequeNumber;
                lines = receipt ? [new(bank.Id, p.Amount, 0, desc), new(cheques.Id, 0, p.Amount, desc)]
                    : [new(cheques.Id, p.Amount, 0, desc), new(bank.Id, 0, p.Amount, desc)];
                p.ChequeStatus = ChequeStatus.Cleared;
            }
            else if (r.Action.Equals("bounce", StringComparison.OrdinalIgnoreCase))
            {
                var partyAccount = await ledger.AccountAsync(receipt ? AccountKeys.Receivables : AccountKeys.Payables, token);
                desc = "برگشت چک " + p.ChequeNumber;
                lines = receipt
                    ? [new(partyAccount.Id, p.Amount, 0, desc, PartyType.Customer, p.CustomerId), new(cheques.Id, 0, p.Amount, desc)]
                    : [new(cheques.Id, p.Amount, 0, desc), new(partyAccount.Id, 0, p.Amount, desc, PartyType.Supplier, p.SupplierId)];
                p.ChequeStatus = ChequeStatus.Bounced;
                await UndoAllocationsAsync(p, token);
            }
            else throw new BusinessException("عملیات چک نامعتبر است (clear | bounce).");
            await ledger.CreateAsync(date, desc, JournalSource.Cheque, p.Id, lines, true, token);
            await db.SaveChangesAsync(token);
            result = p;
        }, ct);
        return result!;
    }

    /// <summary>ابطال: پیش‌نویس حذف منطقی؛ سند قطعی (غیر چک) با سند معکوس ابطال و تسویه‌ها برگردانده می‌شود.</summary>
    public async Task CancelAsync(Guid id, CancellationToken ct = default)
    {
        LedgerService.Require(user, Permissions.Finance.Post);
        await db.ExecuteInTransactionAsync(async token =>
        {
            var p = await db.Payments.Include(x => x.Allocations).FirstOrDefaultAsync(x => x.Id == id, token) ?? throw new NotFoundException("دریافت/پرداخت", id);
            if (p.Status == InvoiceStatus.Cancelled) return;
            if (p.Status != InvoiceStatus.Draft)
            {
                if (p.Method == PaymentMethod.Cheque && p.ChequeStatus != ChequeStatus.Pending)
                    throw new BusinessException("چک وصول‌شده یا برگشتی قابل ابطال نیست.");
                var entry = await db.JournalEntries.FirstAsync(j => j.Id == p.JournalEntryId, token);
                await ledger.ReverseCoreAsync(entry, DateTime.UtcNow, $"ابطال {p.Direction.Title()} {p.Number}", token);
                await UndoAllocationsAsync(p, token);
            }
            p.Status = InvoiceStatus.Cancelled;
            await db.SaveChangesAsync(token);
        }, ct);
    }

    public async Task<List<PaymentDto>> ListAsync(string? direction, bool chequesOnly, CancellationToken ct = default)
    {
        var q = db.Payments.AsNoTracking().Include(p => p.Customer).Include(p => p.Supplier).Include(p => p.Allocations).AsQueryable();
        if (Enum.TryParse<PaymentDirection>(direction, true, out var d)) q = q.Where(p => p.Direction == d);
        if (chequesOnly) q = q.Where(p => p.Method == PaymentMethod.Cheque);
        var list = await q.OrderByDescending(p => p.DocumentDate).Take(500).ToListAsync(ct);
        var treasuries = await db.TreasuryAccounts.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        return list.Select(p => new PaymentDto(p.Id, p.Number, p.Direction.ToString(), p.Direction.Title(), p.Status.ToString(), p.Status.Title(),
            p.DocumentDate, p.PartyId, p.Customer?.Name ?? p.Supplier?.Name ?? "", p.Amount, p.Method.ToString(), p.Method.Title(),
            p.TreasuryAccountId is { } t ? treasuries.GetValueOrDefault(t) : null, p.Reference, p.ChequeNumber, p.ChequeDueDate,
            p.ChequeStatus.ToString(), p.ChequeStatus.Title(), p.Allocations.Sum(a => a.Amount))).ToList();
    }
}
