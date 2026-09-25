using System.ComponentModel.DataAnnotations;
using NovinERP.Domain.Common;
using NovinERP.Domain.MasterData;
using NovinERP.Domain.Organization;
using NovinERP.Domain.Purchasing;
using NovinERP.Domain.Sales;

namespace NovinERP.Domain.Finance;

public enum AccountType
{
    [Display(Name = "دارایی")] Asset,
    [Display(Name = "بدهی")] Liability,
    [Display(Name = "حقوق صاحبان سهام")] Equity,
    [Display(Name = "درآمد")] Revenue,
    [Display(Name = "هزینه")] Expense
}

public enum JournalStatus
{
    [Display(Name = "پیش‌نویس")] Draft,
    [Display(Name = "قطعی")] Posted,
    [Display(Name = "برگشت‌خورده")] Reversed
}

public enum JournalSource
{
    [Display(Name = "دستی")] Manual,
    [Display(Name = "فاکتور فروش")] SalesInvoice,
    [Display(Name = "فاکتور خرید")] PurchaseInvoice,
    [Display(Name = "دریافت")] Receipt,
    [Display(Name = "پرداخت")] Payment,
    [Display(Name = "چک")] Cheque,
    [Display(Name = "انبار")] Inventory,
    [Display(Name = "برگشت سند")] Reversal,
    [Display(Name = "اختتامیه")] Closing,
    [Display(Name = "افتتاحیه")] Opening
}

public enum PartyType
{
    [Display(Name = "-")] None,
    [Display(Name = "مشتری")] Customer,
    [Display(Name = "تأمین‌کننده")] Supplier
}

public enum InvoiceType
{
    [Display(Name = "فروش")] Sales,
    [Display(Name = "خرید")] Purchase,
    [Display(Name = "برگشت از فروش")] SalesReturn,
    [Display(Name = "برگشت از خرید")] PurchaseReturn
}

public enum InvoiceStatus
{
    [Display(Name = "پیش‌نویس")] Draft,
    [Display(Name = "قطعی")] Posted,
    [Display(Name = "تسویه جزئی")] PartiallyPaid,
    [Display(Name = "تسویه‌شده")] Paid,
    [Display(Name = "باطل")] Cancelled
}

public enum PaymentDirection
{
    [Display(Name = "دریافت")] Receipt,
    [Display(Name = "پرداخت")] Payment
}

public enum PaymentMethod
{
    [Display(Name = "نقد")] Cash,
    [Display(Name = "انتقال بانکی")] BankTransfer,
    [Display(Name = "کارت")] Card,
    [Display(Name = "چک")] Cheque
}

public enum ChequeStatus
{
    [Display(Name = "-")] None,
    [Display(Name = "در جریان")] Pending,
    [Display(Name = "وصول/پاس‌شده")] Cleared,
    [Display(Name = "برگشتی")] Bounced
}

public enum TreasuryKind
{
    [Display(Name = "صندوق")] Cash,
    [Display(Name = "بانک")] Bank
}

/// <summary>کدینگ حساب‌ها (گروه ← کل ← معین). فقط حساب‌های معین (قابل ثبت) در اسناد استفاده می‌شوند.</summary>
[EntityInfo("حساب (کدینگ)", "حسابداری", Route = "accounts", Icon = "account_tree")]
public class Account : MasterEntity
{
    [Display(Name = "نوع")]
    public AccountType Type { get; set; }

    [Display(Name = "حساب بالادست"), Lookup(typeof(Account))]
    public Guid? ParentId { get; set; }
    public Account? Parent { get; set; }

    [Display(Name = "سطح")]
    public int Level { get; set; } = 3;

    [Display(Name = "قابل ثبت در سند")]
    public bool IsPostable { get; set; } = true;

    /// <summary>کاربرد سیستمی حساب (مثلاً AR، Sales، VatOut) برای ثبت خودکار اسناد.</summary>
    [MaxLength(40), Display(Name = "کاربرد سیستمی")]
    public string? SystemKey { get; set; }

    [Display(Name = "نیازمند طرف حساب")]
    public bool RequiresParty { get; set; }
}

[EntityInfo("سال مالی", "حسابداری", Route = "fiscal-years", Icon = "date_range")]
public class FiscalYear : AuditableEntity
{
    [Required, MaxLength(40), Display(Name = "عنوان")]
    public string Name { get; set; } = string.Empty;

    [Display(Name = "شروع")]
    public DateTime StartDate { get; set; }

    /// <summary>پایان (انحصاری): اولین لحظه سال بعد.</summary>
    [Display(Name = "پایان")]
    public DateTime EndDate { get; set; }

    [Display(Name = "بسته‌شده")]
    public bool IsClosed { get; set; }

    [Display(Name = "تاریخ بستن")]
    public DateTime? ClosedAt { get; set; }

    [Display(Name = "سند اختتامیه"), HiddenInGrid]
    public Guid? ClosingEntryId { get; set; }

    public bool Contains(DateTime utc) => utc >= StartDate && utc < EndDate;
}

[EntityInfo("سند حسابداری", "حسابداری", Route = "journal-entries", Icon = "receipt_long", AllowImport = false)]
public class JournalEntry : DocumentEntity
{
    [Required, MaxLength(500), Display(Name = "شرح")]
    public string Description { get; set; } = string.Empty;

    [Display(Name = "وضعیت")]
    public JournalStatus Status { get; set; } = JournalStatus.Draft;

    [Display(Name = "منبع")]
    public JournalSource Source { get; set; } = JournalSource.Manual;

    [Display(Name = "شناسه منبع"), HiddenInGrid]
    public Guid? SourceId { get; set; }

    [Display(Name = "سال مالی"), Lookup(typeof(FiscalYear))]
    public Guid FiscalYearId { get; set; }

    [Display(Name = "جمع بدهکار")]
    public decimal TotalDebit { get; set; }

    [Display(Name = "جمع بستانکار")]
    public decimal TotalCredit { get; set; }

    [Display(Name = "تاریخ قطعی")]
    public DateTime? PostedAt { get; set; }

    [MaxLength(100), Display(Name = "قطعی‌کننده")]
    public string? PostedBy { get; set; }

    [Display(Name = "برگشت سند"), HiddenInGrid]
    public Guid? ReversalOfId { get; set; }

    public List<JournalLine> Lines { get; set; } = [];
}

[EntityInfo("اقلام سند حسابداری", "حسابداری", Route = "journal-lines", Icon = "list", AllowImport = false)]
public class JournalLine : Entity
{
    [Display(Name = "سند"), Lookup(typeof(JournalEntry))]
    public Guid JournalEntryId { get; set; }
    public JournalEntry? JournalEntry { get; set; }

    [Display(Name = "ردیف")]
    public int LineNo { get; set; }

    [Display(Name = "حساب"), Lookup(typeof(Account))]
    public Guid AccountId { get; set; }
    public Account? Account { get; set; }

    [Display(Name = "بدهکار")]
    public decimal Debit { get; set; }

    [Display(Name = "بستانکار")]
    public decimal Credit { get; set; }

    [MaxLength(500), Display(Name = "شرح")]
    public string? Description { get; set; }

    [Display(Name = "نوع طرف حساب")]
    public PartyType PartyType { get; set; }

    [Display(Name = "طرف حساب"), HiddenInGrid]
    public Guid? PartyId { get; set; }

    [Display(Name = "مرکز هزینه"), Lookup(typeof(CostCenter))]
    public Guid? CostCenterId { get; set; }
}

[EntityInfo("صندوق و حساب بانکی", "حسابداری", Route = "treasury-accounts", Icon = "account_balance")]
public class TreasuryAccount : MasterEntity
{
    [Display(Name = "نوع")]
    public TreasuryKind Kind { get; set; } = TreasuryKind.Bank;

    [Display(Name = "حساب معین"), Lookup(typeof(Account))]
    public Guid AccountId { get; set; }
    public Account? Account { get; set; }

    [MaxLength(100), Display(Name = "نام بانک")]
    public string? BankName { get; set; }

    [MaxLength(40), Display(Name = "شماره حساب")]
    public string? AccountNumber { get; set; }

    [MaxLength(34), Display(Name = "شماره شبا")]
    public string? Iban { get; set; }
}

[EntityInfo("فاکتور", "حسابداری", Route = "invoices", Icon = "request_quote", AllowImport = false)]
public class Invoice : DocumentEntity
{
    [Display(Name = "نوع")]
    public InvoiceType Type { get; set; }

    [Display(Name = "وضعیت")]
    public InvoiceStatus Status { get; set; } = InvoiceStatus.Draft;

    [Display(Name = "مشتری"), Lookup(typeof(Customer))]
    public Guid? CustomerId { get; set; }
    public Customer? Customer { get; set; }

    [Display(Name = "تأمین‌کننده"), Lookup(typeof(Supplier))]
    public Guid? SupplierId { get; set; }
    public Supplier? Supplier { get; set; }

    [Display(Name = "سررسید")]
    public DateTime DueDate { get; set; } = DateTime.UtcNow.AddDays(30);

    [Display(Name = "سفارش فروش"), Lookup(typeof(SalesOrder))]
    public Guid? SalesOrderId { get; set; }

    [Display(Name = "سفارش خرید"), Lookup(typeof(PurchaseOrder))]
    public Guid? PurchaseOrderId { get; set; }

    [MaxLength(60), Display(Name = "شماره فاکتور طرف مقابل")]
    public string? ExternalNumber { get; set; }

    /// <summary>ثبت حواله/رسید انبار همراه با قطعی کردن فاکتور.</summary>
    [Display(Name = "حواله/رسید انبار")]
    public bool MoveInventory { get; set; }

    [Display(Name = "انبار"), Lookup(typeof(Warehouse))]
    public Guid? WarehouseId { get; set; }

    [Display(Name = "جمع اقلام")]
    public decimal SubTotal { get; set; }

    [Display(Name = "تخفیف")]
    public decimal DiscountAmount { get; set; }

    [Display(Name = "مالیات و عوارض")]
    public decimal TaxAmount { get; set; }

    [Display(Name = "مبلغ کل")]
    public decimal Total { get; set; }

    [Display(Name = "پرداخت‌شده")]
    public decimal PaidAmount { get; set; }

    [Display(Name = "سند حسابداری"), HiddenInGrid]
    public Guid? JournalEntryId { get; set; }

    public List<InvoiceLine> Lines { get; set; } = [];

    public decimal OpenAmount => Math.Max(0, Total - PaidAmount);
    public bool IsSalesSide => Type is InvoiceType.Sales or InvoiceType.SalesReturn;
    public bool IsReturn => Type is InvoiceType.SalesReturn or InvoiceType.PurchaseReturn;
    public Guid? PartyId => IsSalesSide ? CustomerId : SupplierId;
}

[EntityInfo("اقلام فاکتور", "حسابداری", Route = "invoice-lines", Icon = "list", AllowImport = false)]
public class InvoiceLine : Entity
{
    [Display(Name = "فاکتور"), Lookup(typeof(Invoice))]
    public Guid InvoiceId { get; set; }
    public Invoice? Invoice { get; set; }

    [Display(Name = "ردیف")]
    public int LineNo { get; set; }

    [Display(Name = "کالا/خدمت"), Lookup(typeof(Item))]
    public Guid? ItemId { get; set; }
    public Item? Item { get; set; }

    [MaxLength(300), Display(Name = "شرح")]
    public string? Description { get; set; }

    [Display(Name = "مقدار")]
    public decimal Quantity { get; set; }

    [Display(Name = "فی")]
    public decimal UnitPrice { get; set; }

    [Display(Name = "تخفیف (%)")]
    public decimal DiscountPercent { get; set; }

    [Display(Name = "مالیات (%)")]
    public decimal TaxPercent { get; set; }

    [Display(Name = "ردیف سفارش فروش"), HiddenInGrid]
    public Guid? SalesOrderLineId { get; set; }

    [Display(Name = "ردیف سفارش خرید"), HiddenInGrid]
    public Guid? PurchaseOrderLineId { get; set; }

    public decimal Gross => Quantity * UnitPrice;
    public decimal Discount => Math.Round(Gross * DiscountPercent / 100m, 0);
    public decimal Net => Gross - Discount;
    public decimal Tax => Math.Round(Net * TaxPercent / 100m, 0);
    public decimal LineTotal => Net + Tax;
}

[EntityInfo("دریافت و پرداخت", "حسابداری", Route = "payments", Icon = "payments", AllowImport = false)]
public class Payment : DocumentEntity
{
    [Display(Name = "نوع")]
    public PaymentDirection Direction { get; set; }

    [Display(Name = "وضعیت")]
    public InvoiceStatus Status { get; set; } = InvoiceStatus.Draft;

    [Display(Name = "مشتری"), Lookup(typeof(Customer))]
    public Guid? CustomerId { get; set; }
    public Customer? Customer { get; set; }

    [Display(Name = "تأمین‌کننده"), Lookup(typeof(Supplier))]
    public Guid? SupplierId { get; set; }
    public Supplier? Supplier { get; set; }

    [Display(Name = "مبلغ")]
    public decimal Amount { get; set; }

    [Display(Name = "روش")]
    public PaymentMethod Method { get; set; } = PaymentMethod.BankTransfer;

    [Display(Name = "صندوق/بانک"), Lookup(typeof(TreasuryAccount))]
    public Guid? TreasuryAccountId { get; set; }

    [MaxLength(60), Display(Name = "شماره پیگیری/مرجع")]
    public string? Reference { get; set; }

    [MaxLength(40), Display(Name = "شماره چک")]
    public string? ChequeNumber { get; set; }

    [Display(Name = "سررسید چک")]
    public DateTime? ChequeDueDate { get; set; }

    [MaxLength(100), Display(Name = "بانک چک")]
    public string? ChequeBank { get; set; }

    [Display(Name = "وضعیت چک")]
    public ChequeStatus ChequeStatus { get; set; }

    [Display(Name = "سند حسابداری"), HiddenInGrid]
    public Guid? JournalEntryId { get; set; }

    public List<PaymentAllocation> Allocations { get; set; } = [];

    public Guid? PartyId => Direction == PaymentDirection.Receipt ? CustomerId : SupplierId;
}

[EntityInfo("تسویه فاکتورها", "حسابداری", Route = "payment-allocations", Icon = "link", AllowImport = false)]
public class PaymentAllocation : Entity
{
    [Display(Name = "دریافت/پرداخت"), Lookup(typeof(Payment))]
    public Guid PaymentId { get; set; }
    public Payment? Payment { get; set; }

    [Display(Name = "فاکتور"), Lookup(typeof(Invoice))]
    public Guid InvoiceId { get; set; }
    public Invoice? Invoice { get; set; }

    [Display(Name = "مبلغ")]
    public decimal Amount { get; set; }
}
