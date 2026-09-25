using System.ComponentModel.DataAnnotations;
using NovinERP.Domain.Common;
using NovinERP.Domain.Organization;

namespace NovinERP.Domain.MasterData;

[EntityInfo("واحد اندازه‌گیری", "اطلاعات پایه", Route = "uoms", Icon = "straighten")]
public class UnitOfMeasure : MasterEntity
{
    [MaxLength(20), Display(Name = "نماد")]
    public string? Symbol { get; set; }

    [Display(Name = "تعداد اعشار")]
    public int DecimalPlaces { get; set; } = 2;
}

[EntityInfo("تبدیل واحد", "اطلاعات پایه", Route = "uom-conversions", Icon = "swap_horiz")]
public class UomConversion : AuditableEntity
{
    [Display(Name = "کالا (اختیاری)"), Lookup(typeof(Item))]
    public Guid? ItemId { get; set; }

    [Display(Name = "از واحد"), Lookup(typeof(UnitOfMeasure))]
    public Guid FromUomId { get; set; }

    [Display(Name = "به واحد"), Lookup(typeof(UnitOfMeasure))]
    public Guid ToUomId { get; set; }

    [Display(Name = "ضریب")]
    public decimal Factor { get; set; } = 1;
}

[EntityInfo("گروه کالا", "اطلاعات پایه", Route = "item-categories", Icon = "category")]
public class ItemCategory : MasterEntity
{
    [Display(Name = "گروه والد"), Lookup(typeof(ItemCategory))]
    public Guid? ParentId { get; set; }
}

[EntityInfo("کالا / محصول", "اطلاعات پایه", Route = "items", Icon = "inventory_2")]
public class Item : MasterEntity
{
    [Display(Name = "نوع کالا")]
    public ItemType Type { get; set; } = ItemType.RawMaterial;

    [Display(Name = "نحوه تأمین")]
    public ProcurementType Procurement { get; set; } = ProcurementType.Buy;

    [Display(Name = "گروه"), Lookup(typeof(ItemCategory))]
    public Guid? CategoryId { get; set; }
    public ItemCategory? Category { get; set; }

    [Display(Name = "واحد اصلی"), Lookup(typeof(UnitOfMeasure))]
    public Guid? UomId { get; set; }
    public UnitOfMeasure? Uom { get; set; }

    [MaxLength(64), Display(Name = "بارکد / GTIN")]
    public string? Barcode { get; set; }

    [MaxLength(100), Display(Name = "شماره فنی / نقشه")]
    public string? DrawingNumber { get; set; }

    [MaxLength(20), Display(Name = "ریویژن")]
    public string? Revision { get; set; }

    [Display(Name = "ردیابی بچ/لات")]
    public bool IsLotTracked { get; set; }

    [Display(Name = "ردیابی سریال")]
    public bool IsSerialTracked { get; set; }

    [Display(Name = "عمر مفید (روز)")]
    public int? ShelfLifeDays { get; set; }

    [Display(Name = "روش ارزش‌گذاری")]
    public ValuationMethod Valuation { get; set; } = ValuationMethod.WeightedAverage;

    [Display(Name = "بهای استاندارد")]
    public decimal StandardCost { get; set; }

    [Display(Name = "آخرین بهای خرید")]
    public decimal LastPurchasePrice { get; set; }

    [Display(Name = "قیمت فروش")]
    public decimal SalesPrice { get; set; }

    [Display(Name = "موجودی اطمینان")]
    public decimal SafetyStock { get; set; }

    [Display(Name = "نقطه سفارش")]
    public decimal ReorderPoint { get; set; }

    [Display(Name = "حداقل مقدار سفارش")]
    public decimal MinOrderQty { get; set; }

    [Display(Name = "مضرب سفارش")]
    public decimal OrderMultiple { get; set; }

    [Display(Name = "زمان تأمین (روز)")]
    public int LeadTimeDays { get; set; }

    [Display(Name = "وزن (کیلوگرم)")]
    public decimal? WeightKg { get; set; }

    [Display(Name = "تأمین‌کننده پیش‌فرض"), Lookup(typeof(Supplier))]
    public Guid? DefaultSupplierId { get; set; }

    [Display(Name = "انبار پیش‌فرض"), Lookup(typeof(Warehouse))]
    public Guid? DefaultWarehouseId { get; set; }

    [Display(Name = "نیاز به بازرسی ورودی")]
    public bool RequiresIncomingInspection { get; set; }

    [MaxLength(500), Display(Name = "تصویر"), HiddenInGrid]
    public string? ImageUrl { get; set; }
}

public abstract class BusinessPartner : MasterEntity
{
    [MaxLength(20), Display(Name = "شناسه ملی / کد اقتصادی")]
    public string? NationalId { get; set; }

    [MaxLength(30), Display(Name = "تلفن")]
    public string? Phone { get; set; }

    [MaxLength(30), Display(Name = "موبایل")]
    public string? Mobile { get; set; }

    [MaxLength(150), EmailAddress, Display(Name = "ایمیل")]
    public string? Email { get; set; }

    [MaxLength(100), Display(Name = "شهر")]
    public string? City { get; set; }

    [MaxLength(500), Display(Name = "آدرس")]
    public string? Address { get; set; }

    [MaxLength(150), Display(Name = "شخص رابط")]
    public string? ContactPerson { get; set; }

    [Display(Name = "امتیاز (۰ تا ۱۰۰)")]
    public int Rating { get; set; } = 80;
}

[EntityInfo("مشتری", "فروش", Route = "customers", Icon = "groups")]
public class Customer : BusinessPartner
{
    [Display(Name = "سقف اعتبار")]
    public decimal CreditLimit { get; set; }

    [Display(Name = "مهلت پرداخت (روز)")]
    public int PaymentTermDays { get; set; } = 30;
}

[EntityInfo("تأمین‌کننده", "خرید", Route = "suppliers", Icon = "local_shipping")]
public class Supplier : BusinessPartner
{
    [Display(Name = "میانگین زمان تحویل (روز)")]
    public int AvgLeadTimeDays { get; set; } = 7;

    [Display(Name = "درصد تحویل به‌موقع")]
    public decimal OnTimeDeliveryRate { get; set; } = 95;

    [Display(Name = "درصد کیفیت")]
    public decimal QualityRate { get; set; } = 98;
}

[EntityInfo("انبار", "انبار", Route = "warehouses", Icon = "warehouse")]
public class Warehouse : MasterEntity, ISiteScoped
{
    [Display(Name = "سایت"), Lookup(typeof(Site))]
    public Guid? SiteId { get; set; }

    [Display(Name = "انبار ضایعات")]
    public bool IsScrapWarehouse { get; set; }

    [Display(Name = "انبار قرنطینه")]
    public bool IsQuarantine { get; set; }

    [Display(Name = "انبار پای کار (WIP)")]
    public bool IsWip { get; set; }

    [Display(Name = "اجازه موجودی منفی")]
    public bool AllowNegative { get; set; }
}

[EntityInfo("محل نگهداری (قفسه)", "انبار", Route = "locations", Icon = "shelves")]
public class StorageLocation : MasterEntity
{
    [Display(Name = "انبار"), Lookup(typeof(Warehouse))]
    public Guid WarehouseId { get; set; }

    [MaxLength(20), Display(Name = "راهرو")]
    public string? Aisle { get; set; }

    [MaxLength(20), Display(Name = "ردیف")]
    public string? Rack { get; set; }

    [MaxLength(20), Display(Name = "طبقه")]
    public string? Level { get; set; }

    [Display(Name = "ظرفیت")]
    public decimal? Capacity { get; set; }
}
