using System.ComponentModel.DataAnnotations;
using NovinERP.Domain.Common;
using NovinERP.Domain.MasterData;

namespace NovinERP.Domain.Inventory;

[EntityInfo("بچ / لات", "انبار", Route = "lots", Icon = "qr_code_2")]
public class Lot : AuditableEntity
{
    [Required, MaxLength(60), Display(Name = "شماره بچ/لات")]
    public string LotNumber { get; set; } = string.Empty;

    [Display(Name = "کالا"), Lookup(typeof(Item))]
    public Guid ItemId { get; set; }
    public Item? Item { get; set; }

    [Display(Name = "تاریخ تولید")]
    public DateOnly? ManufactureDate { get; set; }

    [Display(Name = "تاریخ انقضا")]
    public DateOnly? ExpiryDate { get; set; }

    [MaxLength(60), Display(Name = "بچ تأمین‌کننده")]
    public string? SupplierLot { get; set; }

    [Display(Name = "تأمین‌کننده"), Lookup(typeof(Supplier))]
    public Guid? SupplierId { get; set; }

    [Display(Name = "دستور کار تولیدکننده"), HiddenInGrid]
    public Guid? WorkOrderId { get; set; }

    [Display(Name = "وضعیت کیفی")]
    public InspectionResult QualityStatus { get; set; } = InspectionResult.Passed;

    [Display(Name = "مسدود")]
    public bool IsBlocked { get; set; }
}

[EntityInfo("شماره سریال", "انبار", Route = "serials", Icon = "pin")]
public class SerialNumber : AuditableEntity
{
    [Required, MaxLength(80), Display(Name = "شماره سریال")]
    public string Serial { get; set; } = string.Empty;

    [Display(Name = "کالا"), Lookup(typeof(Item))]
    public Guid ItemId { get; set; }

    [Display(Name = "بچ"), Lookup(typeof(Lot))]
    public Guid? LotId { get; set; }

    [Display(Name = "دستور کار"), HiddenInGrid]
    public Guid? WorkOrderId { get; set; }

    [Display(Name = "انبار فعلی"), Lookup(typeof(Warehouse))]
    public Guid? WarehouseId { get; set; }

    [MaxLength(40), Display(Name = "وضعیت")]
    public string Status { get; set; } = "InStock";
}

/// <summary>مانده موجودی (کلید: کالا + انبار + محل + بچ). با هر تراکنش به‌روز می‌شود.</summary>
[EntityInfo("موجودی انبار", "انبار", Route = "stock", Icon = "inventory", AllowImport = false)]
public class StockBalance : Entity
{
    [Display(Name = "کالا"), Lookup(typeof(Item))]
    public Guid ItemId { get; set; }
    public Item? Item { get; set; }

    [Display(Name = "انبار"), Lookup(typeof(Warehouse))]
    public Guid WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }

    [Display(Name = "محل"), Lookup(typeof(StorageLocation))]
    public Guid? LocationId { get; set; }

    [Display(Name = "بچ"), Lookup(typeof(Lot))]
    public Guid? LotId { get; set; }
    public Lot? Lot { get; set; }

    [Display(Name = "موجودی")]
    public decimal Quantity { get; set; }

    [Display(Name = "رزرو شده")]
    public decimal Reserved { get; set; }

    [Display(Name = "بهای میانگین")]
    public decimal AverageCost { get; set; }

    [Display(Name = "آخرین تراکنش")]
    public DateTime? LastMovementAt { get; set; }

    [ConcurrencyCheck, ScaffoldColumn(false)]
    public Guid Version { get; set; } = Guid.NewGuid();

    public decimal Available => Quantity - Reserved;
    public decimal Value => Quantity * AverageCost;
}

/// <summary>دفتر تراکنش‌های انبار (غیرقابل ویرایش؛ اصلاح فقط با تراکنش معکوس).</summary>
[EntityInfo("تراکنش انبار", "انبار", Route = "inventory-transactions", Icon = "sync_alt", AllowImport = false)]
public class InventoryTransaction : AuditableEntity
{
    [Required, MaxLength(40), Display(Name = "شماره")]
    public string Number { get; set; } = string.Empty;

    [Display(Name = "تاریخ")]
    public DateTime TransactionDate { get; set; } = DateTime.UtcNow;

    [Display(Name = "نوع")]
    public InventoryTransactionType Type { get; set; }

    [Display(Name = "کالا"), Lookup(typeof(Item))]
    public Guid ItemId { get; set; }
    public Item? Item { get; set; }

    [Display(Name = "انبار"), Lookup(typeof(Warehouse))]
    public Guid WarehouseId { get; set; }

    [Display(Name = "محل"), Lookup(typeof(StorageLocation))]
    public Guid? LocationId { get; set; }

    [Display(Name = "انبار مقصد"), Lookup(typeof(Warehouse))]
    public Guid? ToWarehouseId { get; set; }

    [Display(Name = "بچ"), Lookup(typeof(Lot))]
    public Guid? LotId { get; set; }

    /// <summary>مقدار با علامت: مثبت ورود، منفی خروج.</summary>
    [Display(Name = "مقدار")]
    public decimal Quantity { get; set; }

    [Display(Name = "بهای واحد")]
    public decimal UnitCost { get; set; }

    [MaxLength(40), Display(Name = "نوع مرجع")]
    public string? ReferenceType { get; set; }

    [Display(Name = "شناسه مرجع"), HiddenInGrid]
    public Guid? ReferenceId { get; set; }

    [MaxLength(60), Display(Name = "شماره مرجع")]
    public string? ReferenceNumber { get; set; }

    [MaxLength(500), Display(Name = "شرح")]
    public string? Remarks { get; set; }

    /// <summary>سند حسابداری که این تراکنش در آن ثبت شده است (خالی یعنی هنوز به حسابداری منتقل نشده).</summary>
    [Display(Name = "سند حسابداری"), HiddenInGrid]
    public Guid? JournalEntryId { get; set; }

    public decimal TotalCost => Quantity * UnitCost;
}

[EntityInfo("انبارگردانی", "انبار", Route = "stock-counts", Icon = "fact_check")]
public class StockCount : DocumentEntity
{
    [Display(Name = "انبار"), Lookup(typeof(Warehouse))]
    public Guid WarehouseId { get; set; }

    [Display(Name = "وضعیت")]
    public CaseStatus Status { get; set; } = CaseStatus.Open;

    public List<StockCountLine> Lines { get; set; } = [];
}

[EntityInfo("اقلام انبارگردانی", "انبار", Route = "stock-count-lines", Icon = "checklist")]
public class StockCountLine : Entity
{
    [Display(Name = "انبارگردانی"), Lookup(typeof(StockCount))]
    public Guid StockCountId { get; set; }

    [Display(Name = "کالا"), Lookup(typeof(Item))]
    public Guid ItemId { get; set; }

    [Display(Name = "بچ"), Lookup(typeof(Lot))]
    public Guid? LotId { get; set; }

    [Display(Name = "موجودی سیستم")]
    public decimal SystemQty { get; set; }

    [Display(Name = "شمارش")]
    public decimal? CountedQty { get; set; }

    [MaxLength(100), Display(Name = "شمارنده")]
    public string? CountedBy { get; set; }

    public decimal Difference => (CountedQty ?? SystemQty) - SystemQty;
}
