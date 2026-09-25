using System.ComponentModel.DataAnnotations;
using NovinERP.Domain.Common;
using NovinERP.Domain.MasterData;

namespace NovinERP.Domain.Sales;

[EntityInfo("سفارش فروش", "فروش", Route = "sales-orders", Icon = "shopping_cart")]
public class SalesOrder : DocumentEntity
{
    [Display(Name = "مشتری"), Lookup(typeof(Customer))]
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }

    [Display(Name = "تاریخ تحویل")]
    public DateTime DueDate { get; set; } = DateTime.UtcNow.AddDays(14);

    [Display(Name = "وضعیت")]
    public OrderStatus Status { get; set; } = OrderStatus.Draft;

    [Display(Name = "اولویت")]
    public Priority Priority { get; set; } = Priority.Normal;

    [MaxLength(60), Display(Name = "شماره سفارش مشتری")]
    public string? CustomerReference { get; set; }

    [Display(Name = "مبلغ کل")]
    public decimal TotalAmount { get; set; }

    public List<SalesOrderLine> Lines { get; set; } = [];
}

[EntityInfo("اقلام سفارش فروش", "فروش", Route = "sales-order-lines", Icon = "list_alt")]
public class SalesOrderLine : Entity
{
    [Display(Name = "سفارش"), Lookup(typeof(SalesOrder))]
    public Guid SalesOrderId { get; set; }
    public SalesOrder? SalesOrder { get; set; }

    [Display(Name = "ردیف")]
    public int LineNo { get; set; }

    [Display(Name = "کالا"), Lookup(typeof(Item))]
    public Guid ItemId { get; set; }
    public Item? Item { get; set; }

    [Display(Name = "مقدار")]
    public decimal Quantity { get; set; }

    [Display(Name = "تحویل‌شده")]
    public decimal DeliveredQty { get; set; }

    [Display(Name = "قیمت واحد")]
    public decimal UnitPrice { get; set; }

    [Display(Name = "تخفیف (%)")]
    public decimal DiscountPercent { get; set; }

    [Display(Name = "تاریخ تحویل")]
    public DateTime? DueDate { get; set; }

    public decimal Amount => Quantity * UnitPrice * (1 - DiscountPercent / 100m);
    public decimal OpenQty => Math.Max(0, Quantity - DeliveredQty);
}

[EntityInfo("پیش‌بینی تقاضا", "برنامه‌ریزی", Route = "forecasts", Icon = "insights")]
public class DemandForecast : AuditableEntity
{
    [Display(Name = "کالا"), Lookup(typeof(Item))]
    public Guid ItemId { get; set; }

    [Display(Name = "تاریخ دوره")]
    public DateTime PeriodStart { get; set; }

    [Display(Name = "مقدار پیش‌بینی")]
    public decimal Quantity { get; set; }

    [MaxLength(50), Display(Name = "روش")]
    public string Method { get; set; } = "Manual";
}
