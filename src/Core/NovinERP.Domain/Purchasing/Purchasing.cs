using System.ComponentModel.DataAnnotations;
using NovinERP.Domain.Common;
using NovinERP.Domain.MasterData;

namespace NovinERP.Domain.Purchasing;

[EntityInfo("درخواست خرید", "خرید", Route = "purchase-requests", Icon = "request_quote")]
public class PurchaseRequest : DocumentEntity
{
    [Display(Name = "کالا"), Lookup(typeof(Item))]
    public Guid ItemId { get; set; }
    public Item? Item { get; set; }

    [Display(Name = "مقدار")]
    public decimal Quantity { get; set; }

    [Display(Name = "تاریخ نیاز")]
    public DateTime NeedDate { get; set; }

    [Display(Name = "وضعیت")]
    public CaseStatus Status { get; set; } = CaseStatus.Open;

    [MaxLength(100), Display(Name = "درخواست‌کننده")]
    public string? RequestedBy { get; set; }

    [MaxLength(40), Display(Name = "منبع")]
    public string Source { get; set; } = "Manual";

    [Display(Name = "سفارش خرید"), Lookup(typeof(PurchaseOrder))]
    public Guid? PurchaseOrderId { get; set; }
}

[EntityInfo("سفارش خرید", "خرید", Route = "purchase-orders", Icon = "receipt_long")]
public class PurchaseOrder : DocumentEntity
{
    [Display(Name = "تأمین‌کننده"), Lookup(typeof(Supplier))]
    public Guid SupplierId { get; set; }
    public Supplier? Supplier { get; set; }

    [Display(Name = "تاریخ تحویل مورد انتظار")]
    public DateTime ExpectedDate { get; set; } = DateTime.UtcNow.AddDays(7);

    [Display(Name = "وضعیت")]
    public OrderStatus Status { get; set; } = OrderStatus.Draft;

    [Display(Name = "مبلغ کل")]
    public decimal TotalAmount { get; set; }

    public List<PurchaseOrderLine> Lines { get; set; } = [];
}

[EntityInfo("اقلام سفارش خرید", "خرید", Route = "purchase-order-lines", Icon = "list_alt")]
public class PurchaseOrderLine : Entity
{
    [Display(Name = "سفارش خرید"), Lookup(typeof(PurchaseOrder))]
    public Guid PurchaseOrderId { get; set; }
    public PurchaseOrder? PurchaseOrder { get; set; }

    [Display(Name = "ردیف")]
    public int LineNo { get; set; }

    [Display(Name = "کالا"), Lookup(typeof(Item))]
    public Guid ItemId { get; set; }
    public Item? Item { get; set; }

    [Display(Name = "مقدار")]
    public decimal Quantity { get; set; }

    [Display(Name = "دریافت‌شده")]
    public decimal ReceivedQty { get; set; }

    [Display(Name = "قیمت واحد")]
    public decimal UnitPrice { get; set; }

    [Display(Name = "تاریخ تحویل")]
    public DateTime? DueDate { get; set; }

    public decimal Amount => Quantity * UnitPrice;
    public decimal OpenQty => Math.Max(0, Quantity - ReceivedQty);
}
