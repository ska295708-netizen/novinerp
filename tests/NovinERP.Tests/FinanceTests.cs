using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Finance;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.Finance;
using NovinERP.Domain.Inventory;
using NovinERP.Domain.MasterData;
using NovinERP.Infrastructure.Persistence;

namespace NovinERP.Tests;

[Collection("app")]
public class FinanceTests(AppFixture app)
{
    private static async Task AssertLedgerBalancedAsync(AppDbContext db)
    {
        var lines = await db.JournalLines.Where(l => l.JournalEntry!.Status != JournalStatus.Draft).Select(l => new { l.JournalEntryId, l.Debit, l.Credit }).ToListAsync();
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
        Assert.All(lines.GroupBy(l => l.JournalEntryId), g => Assert.Equal(g.Sum(x => x.Debit), g.Sum(x => x.Credit)));
    }

    [Fact]
    public async Task Demo_ledger_is_balanced_and_matches_open_invoices()
    {
        await using var s = app.Scope();
        var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
        await AssertLedgerBalancedAsync(db);

        var ledger = s.ServiceProvider.GetRequiredService<LedgerService>();
        var ar = await ledger.AccountAsync(AccountKeys.Receivables);
        var balances = await ledger.BalancesAsync(null, null);
        var openSales = (await db.Invoices.Where(i => i.Type == InvoiceType.Sales && (i.Status == InvoiceStatus.Posted || i.Status == InvoiceStatus.PartiallyPaid)).ToListAsync())
            .Sum(i => i.OpenAmount);
        Assert.Equal(openSales, balances.GetValueOrDefault(ar.Id));
    }

    [Fact]
    public async Task Sales_invoice_issues_stock_and_posts_revenue_vat_and_cost()
    {
        await using var s = app.Scope();
        var sp = s.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        var customer = await db.Customers.FirstAsync();
        var stock = await db.StockBalances.Include(b => b.Item).Include(b => b.Warehouse)
            .Where(b => b.Quantity >= 5 && b.LotId == null && b.Item!.Type == ItemType.RawMaterial && !b.Warehouse!.IsScrapWarehouse).FirstAsync();
        var before = stock.Quantity;

        var invoice = await sp.GetRequiredService<InvoiceService>().CreateAsync(new CreateInvoiceRequest("Sales", customer.Id, null,
            [new InvoiceLineInput(stock.ItemId, null, 5, 1_000_000, 10, 9)], MoveInventory: true, WarehouseId: stock.WarehouseId, Post: true));

        Assert.Equal(InvoiceStatus.Posted, invoice.Status);
        Assert.Equal(5_000_000, invoice.SubTotal);
        Assert.Equal(500_000, invoice.DiscountAmount);
        Assert.Equal(405_000, invoice.TaxAmount); // ۹٪ از ۴٬۵۰۰٬۰۰۰
        Assert.Equal(4_905_000, invoice.Total);

        var lines = await db.JournalLines.Include(l => l.Account).Where(l => l.JournalEntryId == invoice.JournalEntryId).ToListAsync();
        Assert.Equal(invoice.Total, lines.Single(l => l.Account!.SystemKey == AccountKeys.Receivables).Debit);
        Assert.Equal(4_500_000, lines.Single(l => l.Account!.SystemKey == AccountKeys.Sales).Credit);
        Assert.Equal(405_000, lines.Single(l => l.Account!.SystemKey == AccountKeys.VatOut).Credit);
        var cogs = lines.Single(l => l.Account!.SystemKey == AccountKeys.Cogs).Debit;
        Assert.Equal(cogs, lines.Single(l => l.Account!.SystemKey == AccountKeys.InventoryMaterials).Credit);

        var tx = await db.InventoryTransactions.SingleAsync(t => t.ReferenceId == invoice.Id);
        Assert.Equal(InventoryTransactionType.SalesIssue, tx.Type);
        Assert.Equal(invoice.JournalEntryId, tx.JournalEntryId); // در سند انبار روزانه تکرار نمی‌شود
        Assert.Equal(LedgerService.Money(5 * tx.UnitCost), cogs);
        await db.Entry(stock).ReloadAsync();
        Assert.Equal(before - 5, stock.Quantity);
        await AssertLedgerBalancedAsync(db);
    }

    [Fact]
    public async Task Receipts_settle_oldest_invoices_and_a_bounced_cheque_reopens_them()
    {
        await using var s = app.Scope();
        var sp = s.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        var invoices = sp.GetRequiredService<InvoiceService>();
        var payments = sp.GetRequiredService<PaymentService>();
        var customer = new Customer { Code = "C-TST-PAY", Name = "مشتری آزمون تسویه" };
        db.Customers.Add(customer);
        await db.SaveChangesAsync();
        var first = await invoices.CreateAsync(new CreateInvoiceRequest("Sales", customer.Id, null, [new InvoiceLineInput(null, "خدمات نصب", 1, 1_000_000, 0, 0)],
            DueDate: DateTime.UtcNow.AddDays(-10), Post: true));
        var second = await invoices.CreateAsync(new CreateInvoiceRequest("Sales", customer.Id, null, [new InvoiceLineInput(null, "خدمات تعمیر", 1, 2_000_000, 0, 0)],
            DueDate: DateTime.UtcNow.AddDays(10), Post: true));

        await payments.CreateAsync(new CreatePaymentRequest("Receipt", customer.Id, null, 1_500_000, "Cash",
            await db.TreasuryAccounts.Where(t => t.Kind == TreasuryKind.Cash).Select(t => (Guid?)t.Id).FirstAsync(), Post: true));
        var cheque = await payments.CreateAsync(new CreatePaymentRequest("Receipt", customer.Id, null, 1_500_000, "Cheque",
            ChequeNumber: "123456", ChequeDueDate: DateTime.UtcNow.AddDays(30), Post: true));

        await db.Entry(first).ReloadAsync();
        await db.Entry(second).ReloadAsync();
        Assert.Equal(InvoiceStatus.Paid, first.Status);
        Assert.Equal(InvoiceStatus.Paid, second.Status);

        await payments.ChequeActionAsync(cheque.Id, new ChequeActionRequest("bounce"));
        await db.Entry(second).ReloadAsync();
        Assert.Equal(InvoiceStatus.PartiallyPaid, second.Status);
        Assert.Equal(1_500_000, second.OpenAmount);

        var ar = await sp.GetRequiredService<LedgerService>().AccountAsync(AccountKeys.Receivables);
        var partyBalance = await db.JournalLines.Where(l => l.AccountId == ar.Id && l.PartyId == customer.Id).SumAsync(l => (double)(l.Debit - l.Credit));
        Assert.Equal(1_500_000, partyBalance);
        await AssertLedgerBalancedAsync(db);
    }

    [Fact]
    public async Task Vouchers_are_validated()
    {
        await using var s = app.Scope();
        var ledger = s.ServiceProvider.GetRequiredService<LedgerService>();
        var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
        var bank = await ledger.AccountAsync(AccountKeys.Bank);
        var expense = await ledger.AccountAsync(AccountKeys.GeneralExpense);
        var group = await db.Accounts.FirstAsync(a => !a.IsPostable);

        await Assert.ThrowsAsync<BusinessException>(() => ledger.CreateAsync(DateTime.UtcNow, "ناتراز", JournalSource.Manual, null,
            [new(expense.Id, 100, 0), new(bank.Id, 0, 90)], true));
        await Assert.ThrowsAsync<BusinessException>(() => ledger.CreateAsync(DateTime.UtcNow, "حساب کل", JournalSource.Manual, null,
            [new(group.Id, 100, 0), new(bank.Id, 0, 100)], true));
        var receivables = await ledger.AccountAsync(AccountKeys.Receivables);
        await Assert.ThrowsAsync<BusinessException>(() => ledger.CreateAsync(DateTime.UtcNow, "بدون طرف حساب", JournalSource.Manual, null,
            [new(receivables.Id, 100, 0), new(bank.Id, 0, 100)], true));

        var ok = await ledger.CreateAsync(DateTime.UtcNow, "هزینه آزمون", JournalSource.Manual, null, [new(expense.Id, 250, 0), new(bank.Id, 0, 250)], true);
        var reversal = await ledger.ReverseAsync(ok.Id, null);
        Assert.Equal(JournalStatus.Reversed, (await db.JournalEntries.FindAsync(ok.Id))!.Status);
        Assert.Equal(250, reversal.TotalCredit);
    }

    [Fact]
    public async Task Posting_requires_permission()
    {
        await using var s = app.ScopeAs("clerk", Permissions.Finance.View, Permissions.Finance.Edit);
        var ledger = s.ServiceProvider.GetRequiredService<LedgerService>();
        var bank = await ledger.AccountAsync(AccountKeys.Bank);
        var expense = await ledger.AccountAsync(AccountKeys.GeneralExpense);
        var draft = await ledger.CreateAsync(DateTime.UtcNow, "پیش‌نویس کارمند", JournalSource.Manual, null, [new(expense.Id, 10, 0), new(bank.Id, 0, 10)], false);
        Assert.Equal(JournalStatus.Draft, draft.Status);
        await Assert.ThrowsAsync<ForbiddenException>(() => ledger.PostAsync(draft.Id));
        await Assert.ThrowsAsync<ForbiddenException>(() => ledger.CreateAsync(DateTime.UtcNow, "قطعی", JournalSource.Manual, null, [new(expense.Id, 10, 0), new(bank.Id, 0, 10)], true));
    }

    [Fact]
    public async Task Inventory_posting_is_balanced_and_not_repeated()
    {
        await using var s = app.Scope();
        var sp = s.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        var item = await db.Items.FirstAsync(i => i.Type == ItemType.RawMaterial);
        var wh = await db.Warehouses.FirstAsync(w => w.Code == "WH-RM");
        await sp.GetRequiredService<NovinERP.Application.Inventory.InventoryService>().PostAsync(
            new InventoryPostRequest("AdjustmentIn", item.Id, wh.Id, 3, 200_000));

        var posting = sp.GetRequiredService<InventoryPostingService>();
        var first = await posting.PostAsync(DateTime.UtcNow.AddMinutes(1));
        Assert.True(first.Transactions >= 1);
        Assert.Equal(0, (await posting.PostAsync(DateTime.UtcNow.AddMinutes(1))).Transactions);
        Assert.Equal(0, await posting.UnpostedCountAsync());
        await AssertLedgerBalancedAsync(db);
    }
}

/// <summary>بستن سال مالی روی پایگاه داده جداگانه (تا سایر آزمون‌ها تحت تأثیر قرار نگیرند).</summary>
public class FiscalYearCloseTests : IClassFixture<AppFixture>
{
    private readonly AppFixture _app;
    public FiscalYearCloseTests(AppFixture app) => _app = app;

    [Fact]
    public async Task Closing_moves_profit_to_retained_earnings_and_locks_the_year()
    {
        await using var s = _app.Scope();
        var sp = s.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        var ledger = sp.GetRequiredService<LedgerService>();
        foreach (var d in await db.JournalEntries.Where(j => j.Status == JournalStatus.Draft).ToListAsync()) await ledger.PostAsync(d.Id);
        var fy = await ledger.FiscalYearForAsync(DateTime.UtcNow);
        var pl = await db.Accounts.Where(a => a.Type == AccountType.Revenue || a.Type == AccountType.Expense).Select(a => a.Id).ToListAsync();
        var profit = -(await ledger.BalancesAsync(fy.StartDate, fy.EndDate)).Where(b => pl.Contains(b.Key)).Sum(b => b.Value);
        Assert.NotEqual(0, profit);

        await ledger.CloseFiscalYearAsync(fy.Id);

        var after = await ledger.BalancesAsync(fy.StartDate, fy.EndDate);
        Assert.All(pl, id => Assert.Equal(0, after.GetValueOrDefault(id)));
        var retained = await ledger.AccountAsync(AccountKeys.RetainedEarnings);
        Assert.Equal(-profit, after.GetValueOrDefault(retained.Id));
        var bank = await ledger.AccountAsync(AccountKeys.Bank);
        var expense = await ledger.AccountAsync(AccountKeys.GeneralExpense);
        await Assert.ThrowsAsync<BusinessException>(() => ledger.CreateAsync(fy.StartDate.AddDays(1), "دیرهنگام", JournalSource.Manual, null,
            [new(bank.Id, 1, 0), new(expense.Id, 0, 1)], true));
        Assert.True(await db.FiscalYears.AnyAsync(f => f.StartDate == fy.EndDate)); // سال بعد ایجاد شد
    }
}
