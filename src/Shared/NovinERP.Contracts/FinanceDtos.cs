namespace NovinERP.Contracts;

// ======================= حسابداری و مالی =======================

public sealed record AccountDto(Guid Id, string Code, string Name, string Type, string TypeTitle, Guid? ParentId, int Level,
    bool IsPostable, string? SystemKey, bool IsActive);

public sealed record JournalLineInput(Guid AccountId, decimal Debit, decimal Credit, string? Description = null,
    string? PartyType = null, Guid? PartyId = null, Guid? CostCenterId = null);

public sealed record CreateJournalRequest(DateTime Date, string Description, IReadOnlyList<JournalLineInput> Lines, bool Post = false);

public sealed record JournalDto(Guid Id, string Number, DateTime Date, string Description, string Status, string StatusTitle,
    string Source, string SourceTitle, decimal TotalDebit, decimal TotalCredit, string? CreatedBy, string? PostedBy, Guid? ReversalOfId);

public sealed record JournalLineDto(int LineNo, Guid AccountId, string AccountCode, string AccountName, decimal Debit, decimal Credit,
    string? Description, string? PartyType, Guid? PartyId, string? Party, string? CostCenter);

public sealed record JournalDetailDto(JournalDto Header, IReadOnlyList<JournalLineDto> Lines);

public sealed record InvoiceLineInput(Guid? ItemId, string? Description, decimal Quantity, decimal UnitPrice, decimal DiscountPercent = 0,
    decimal? TaxPercent = null, Guid? SalesOrderLineId = null, Guid? PurchaseOrderLineId = null);

/// <param name="Type">Sales | Purchase | SalesReturn | PurchaseReturn</param>
public sealed record CreateInvoiceRequest(string Type, Guid? CustomerId, Guid? SupplierId, IReadOnlyList<InvoiceLineInput> Lines,
    DateTime? Date = null, DateTime? DueDate = null, string? ExternalNumber = null, bool MoveInventory = false, Guid? WarehouseId = null,
    string? Notes = null, Guid? SalesOrderId = null, Guid? PurchaseOrderId = null, bool Post = false);

/// <param name="Type">Sales (از سفارش فروش) | Purchase (از سفارش خرید)</param>
public sealed record InvoiceFromOrderRequest(Guid OrderId, string Type, bool MoveInventory = true, Guid? WarehouseId = null, bool Post = false);

public sealed record InvoiceDto(Guid Id, string Number, string Type, string TypeTitle, string Status, string StatusTitle, DateTime Date,
    DateTime DueDate, Guid? PartyId, string Party, decimal SubTotal, decimal Discount, decimal Tax, decimal Total, decimal Paid,
    decimal Open, bool Overdue, string? OrderNumber, string? ExternalNumber);

public sealed record InvoiceLineDto(int LineNo, Guid? ItemId, string? ItemCode, string Description, decimal Quantity, decimal UnitPrice,
    decimal DiscountPercent, decimal TaxPercent, decimal Net, decimal Tax, decimal Total);

public sealed record InvoiceDetailDto(InvoiceDto Header, IReadOnlyList<InvoiceLineDto> Lines, Guid? JournalEntryId, bool MoveInventory,
    Guid? WarehouseId, string? Warehouse, string? Notes);

public sealed record AllocationInput(Guid InvoiceId, decimal Amount);

/// <param name="Direction">Receipt | Payment</param>
/// <param name="Method">Cash | BankTransfer | Card | Cheque</param>
public sealed record CreatePaymentRequest(string Direction, Guid? CustomerId, Guid? SupplierId, decimal Amount, string Method,
    Guid? TreasuryAccountId = null, DateTime? Date = null, string? Reference = null, string? ChequeNumber = null,
    DateTime? ChequeDueDate = null, string? ChequeBank = null, string? Notes = null, IReadOnlyList<AllocationInput>? Allocations = null,
    bool Post = false);

public sealed record PaymentDto(Guid Id, string Number, string Direction, string DirectionTitle, string Status, string StatusTitle,
    DateTime Date, Guid? PartyId, string Party, decimal Amount, string Method, string MethodTitle, string? Treasury, string? Reference,
    string? ChequeNumber, DateTime? ChequeDueDate, string ChequeStatus, string ChequeStatusTitle, decimal Allocated);

public sealed record TreasuryBalanceDto(Guid Id, string Code, string Name, string Kind, string KindTitle, decimal Balance);

public sealed record FinanceSummaryDto(decimal Cash, decimal Bank, decimal Receivables, decimal Payables, decimal ChequesReceivable,
    decimal ChequesPayable, decimal RevenueMonth, decimal GrossProfitMonth, decimal NetProfitYear, decimal OverdueReceivables,
    int UnpostedInventory, int DraftJournals, IReadOnlyList<TrendPointDto> RevenueTrend, IReadOnlyList<TreasuryBalanceDto> Treasuries);

public sealed record FiscalYearDto(Guid Id, string Name, DateTime StartDate, DateTime EndDate, bool IsClosed, DateTime? ClosedAt);

public sealed record InventoryPostingResultDto(int Vouchers, int Transactions, decimal Amount);

public sealed record ChequeActionRequest(string Action, Guid? TreasuryAccountId = null, DateTime? Date = null);

// ======================= برچسب و بارکد =======================

/// <param name="Kind">item | lot | warehouse | location | workorder | machine</param>
/// <param name="Template">small (۵۰×۳۰) | medium (۷۰×۴۰) | large (۱۰۰×۶۰) | a4 (ورق ۲۴تایی)</param>
/// <param name="Symbology">qr | code128 | datamatrix</param>
public sealed record LabelRequest(string Kind, IReadOnlyList<Guid> Ids, string Template = "medium", string Symbology = "qr", int Copies = 1,
    string? Printer = null);

public sealed record LabelPrinterDto(string Name, string Address);
