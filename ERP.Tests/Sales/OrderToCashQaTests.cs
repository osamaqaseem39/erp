using ERP.Application.CRM;
using ERP.Application.Finance;
using ERP.Application.Inventory;
using ERP.Application.Sales;
using ERP.Domain.CRM;
using ERP.Domain.Finance;
using ERP.Domain.SCM;
using ERP.Infrastructure.Database;
using ERP.Infrastructure.Numbering;
using ERP.Infrastructure.Repositories.Adapters;
using ERP.Infrastructure.Repositories.CRM;
using ERP.Infrastructure.Repositories.Finance;
using ERP.Infrastructure.Repositories.Sales;
using ERP.Infrastructure.Repositories.SCM;
using ERP.Shared.DTOs.Core;
using ERP.Shared.DTOs.CRM;
using ERP.Shared.DTOs.Finance;
using ERP.Shared.DTOs.Sales;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Sales;

/// <summary>QA report 2026-12-11: order-to-cash rules (SAL-003/004/005/006, CRM-003, NUM-001).</summary>
public class OrderToCashQaTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Creator = Guid.NewGuid();
    private static readonly Guid Approver = Guid.NewGuid();
    private static readonly Guid Warehouse = Guid.NewGuid();

    private sealed class FixedTenant : ERP.Shared.Abstractions.ITenantProvider
    {
        public Guid? GetTenantId() => Tenant;
    }
    private static readonly FixedTenant TenantProvider = new();

    private sealed class StubNumbers : IDocumentNumberService
    {
        public readonly List<string> Keys = [];
        public Task<string> NextAsync(string key, CancellationToken cancellationToken = default)
        {
            Keys.Add(key);
            return Task.FromResult($"{key}-{Keys.Count}");
        }
        public Task<IReadOnlyList<DocumentSequenceDto>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DocumentSequenceDto>>([]);
        public Task<DocumentSequenceDto> UpdateAsync(string key, UpdateDocumentSequenceDto dto, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();
    }

    private static ERPDbContext Db() => TestFiscalYears.Open(new(new DbContextOptionsBuilder<ERPDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options), Tenant);

    private static Guid Acc(ERPDbContext db, string code, string type, string purpose)
    {
        var id = Guid.NewGuid();
        db.ChartOfAccounts.Add(new ChartOfAccount { Id = id, AccountId = id, TenantId = Tenant, AccountCode = code, AccountName = "A" + code, AccountType = type, IsActive = true });
        db.AccountDefaults.Add(new AccountDefault { Id = Guid.NewGuid(), AccountDefaultId = Guid.NewGuid(), TenantId = Tenant, Purpose = purpose, AccountId = id, IsActive = true });
        db.SaveChanges();
        return id;
    }

    private static Guid Order(ERPDbContext db, string status)
    {
        var id = Guid.NewGuid();
        db.SalesOrders.Add(new SalesOrder { Id = id, TenantId = Tenant, OrderNumber = "TEST-SO-1", SalesOrderNumber = "TEST-SO-1", CustomerId = Guid.NewGuid(), Status = status, CreatedBy = Creator.ToString(), OrderDate = DateTime.UtcNow });
        db.SaveChanges();
        return id;
    }

    private static Guid Widget(ERPDbContext db)
    {
        if (!db.Warehouses.Any(w => w.Id == Warehouse))
            db.Warehouses.Add(new ERP.Domain.SCM.Warehouse { Id = Warehouse, TenantId = Tenant, WarehouseCode = "TEST-WH1", WarehouseName = "TEST-WH1", Name = "TEST-WH1" });
        var id = Guid.NewGuid();
        db.Items.Add(new Item { Id = id, TenantId = Tenant, ItemCode = "TEST-ITEM-1", ItemName = "TEST Widget" });
        db.SaveChanges();
        return id;
    }

    private static StockService Stock(ERPDbContext db) => new(new StockBalanceRepository(db), new StockLedgerRepository(db), db, settings: new TestCoreSettings());

    private static DispatchAdviceService Dispatches(ERPDbContext db) =>
        new(new DispatchAdviceRepository(db), new StubNumbers(), Stock(db), db: db, posting: new DocumentPostingService(db));

    private static CreateDispatchAdviceDto Dispatch(Guid? orderId, Guid item, decimal qty = 2) => new()
    {
        SalesOrderId = orderId, CustomerId = Guid.NewGuid(), WarehouseId = Warehouse,
        Lines = [new CreateDispatchAdviceLineDto { ItemId = item, Quantity = qty }],
    };

    private static async Task<Dictionary<Guid, decimal>> Net(ERPDbContext db) =>
        (await db.JournalEntries.Where(e => db.Journals.Any(j => j.JournalId == e.JournalId && JournalStatuses.InLedger.Contains(j.Status))).ToListAsync())
        .GroupBy(e => e.AccountId).ToDictionary(g => g.Key, g => g.Sum(e => e.Debit - e.Credit));

    // ---- SAL-006: dispatch and invoice need an approved order -----------------------------------

    [Fact]
    public async Task A_Draft_Order_Cannot_Be_Dispatched_Or_Invoiced()
    {
        await using var db = Db();
        var order = Order(db, "Draft");
        var item = Widget(db);

        var ex = await Assert.ThrowsAsync<ValidationException>(() => Dispatches(db).CreateAsync(Dispatch(order, item), Tenant, Creator));
        Assert.Contains("must be approved", ex.Message);

        var sales = new SalesInvoiceService(new SalesInvoiceRepository(db), new SalesInvoiceLineRepository(db),
            new InvoiceService(new ApplicationInvoiceRepositoryAdapter(db)), new TestCoreSettings(), db, new StubNumbers());
        var ex2 = await Assert.ThrowsAsync<ValidationException>(() => sales.CreateAsync(new CreateSalesInvoiceDto
        {
            CustomerId = Guid.NewGuid(), InvoiceDate = DateTime.UtcNow.Date, SalesOrderId = order,
            Lines = [new CreateSalesInvoiceLineDto { ItemId = item, Description = "w", Quantity = 1, UnitPrice = 10, LineNumber = 1 }],
        }, Tenant, Creator));
        Assert.Contains("TEST-SO-1 is Draft", ex2.Message);
    }

    [Fact]
    public async Task An_Approved_Order_Can_Be_Dispatched()
    {
        await using var db = Db();
        var id = await Dispatches(db).CreateAsync(Dispatch(Order(db, "Approved"), Widget(db)), Tenant, Creator);
        Assert.NotEqual(Guid.Empty, id);
    }

    // ---- SAL-004: dispatch moves stock, writes the stock ledger and posts COGS ------------------

    [Fact]
    public async Task Dispatch_Without_Stock_Is_Refused_And_Stock_Never_Goes_Negative()
    {
        await using var db = Db();
        var item = Widget(db);
        var svc = Dispatches(db);
        var id = await svc.CreateAsync(Dispatch(Order(db, "Approved"), item), Tenant, Creator);
        Assert.True(await svc.ApproveAsync(id, Tenant, Approver));

        var ex = await Assert.ThrowsAsync<ValidationException>(() => svc.DispatchAsync(id, Tenant, Approver));
        Assert.Contains("Not enough stock for TEST Widget", ex.Message);
        Assert.Equal("Approved", (await svc.GetByIdAsync(id, Tenant))!.Status);
        Assert.Empty(await db.StockLedgers.Where(l => l.QuantityOut > 0).ToListAsync());
        Assert.Empty(await db.Journals.ToListAsync());
    }

    [Fact]
    public async Task Dispatch_Issues_Stock_And_Posts_Cost_Of_Goods_Sold_At_Cost()
    {
        await using var db = Db();
        var cogs = Acc(db, "5100", "Expense", AccountPurposes.CostOfGoodsSold);
        var inventory = Acc(db, "1140", "Asset", AccountPurposes.Inventory);
        var item = Widget(db);
        Assert.True(await Stock(db).ReceiveStockAsync(Tenant, Warehouse, [(item, 5m, 250m)], Creator.ToString()));

        var svc = Dispatches(db);
        var id = await svc.CreateAsync(Dispatch(Order(db, "Approved"), item, 2), Tenant, Creator);
        Assert.True(await svc.ApproveAsync(id, Tenant, Approver));
        Assert.True(await svc.DispatchAsync(id, Tenant, Approver));

        Assert.Equal(3m, await Stock(db).GetStockLevelAsync(item, Warehouse, Tenant));
        var issue = await db.StockLedgers.SingleAsync(l => l.QuantityOut == 2m);
        Assert.StartsWith("DispatchAdvice", issue.ReferenceDocType);
        var net = await Net(db);
        Assert.Equal(500m, net[cogs]);        // Dr COGS 2 x 250
        Assert.Equal(-500m, net[inventory]);  // Cr Inventory
        Assert.Equal("Dispatched", (await svc.GetByIdAsync(id, Tenant))!.Status);
    }

    [Fact]
    public async Task The_Creator_Cannot_Approve_Their_Own_Dispatch_And_Is_Told_So()
    {
        await using var db = Db();
        var svc = Dispatches(db);
        var id = await svc.CreateAsync(Dispatch(Order(db, "Approved"), Widget(db)), Tenant, Creator);
        var ex = await Assert.ThrowsAsync<ForbiddenException>(() => svc.ApproveAsync(id, Tenant, Creator));
        Assert.Equal("You created this dispatch advice, so another user must approve it.", ex.Message);
    }

    // ---- CRM-003: quotes are accepted before they become orders ---------------------------------

    private static QuoteService Quotes(ERPDbContext db) => new(new QuoteRepository(db, TenantProvider), new QuoteLineRepository(db, TenantProvider),
        new SalesOrderRepository(db, TenantProvider), new SalesOrderLineRepository(db, TenantProvider), new StubNumbers(), db);

    [Fact]
    public async Task A_Quote_Copies_The_Customer_Terms_And_Can_Be_Accepted_By_Its_Creator()
    {
        await using var db = Db();
        var customer = Guid.NewGuid();
        db.Customers.Add(new Customer { Id = customer, TenantId = Tenant, CustomerName = "TEST Customer A", CustomerCode = "TEST-C001", CreditDays = 30 });
        db.SaveChanges();
        var quotes = Quotes(db);

        var id = await quotes.CreateAsync(new CreateQuoteDto { CustomerId = customer, QuoteDate = DateTime.UtcNow.Date, ValidUntil = DateTime.UtcNow.Date.AddDays(30) }, Tenant, Creator);
        var quote = (await quotes.GetByIdAsync(id, Tenant))!;
        Assert.Equal(30, quote.CreditDays);
        Assert.Equal("crm.quote-1", quote.QuoteNumber);

        Assert.True(await quotes.AcceptAsync(id, Tenant, Creator));
        Assert.Equal("Accepted", (await quotes.GetByIdAsync(id, Tenant))!.Status);
        await Assert.ThrowsAsync<ValidationException>(() => quotes.RejectAsync(id, Tenant, Creator));
    }

    [Fact]
    public async Task A_Sales_Order_Needs_An_Accepted_Quote()
    {
        await using var db = Db();
        var quoteId = Guid.NewGuid();
        db.Quotes.Add(new Quote { Id = quoteId, TenantId = Tenant, QuoteNumber = "TEST-QT-1", CustomerId = Guid.NewGuid(), Status = "Draft" });
        db.SaveChanges();
        var orders = new SalesOrderService(new SalesOrderRepository(db, TenantProvider), new SalesOrderLineRepository(db, TenantProvider),
            new InvoiceService(new ApplicationInvoiceRepositoryAdapter(db)), new StubNumbers(), Stock(db),
            null!, null!, null!, db);
        var dto = new CreateSalesOrderDto { CustomerId = Guid.NewGuid(), QuoteId = quoteId, OrderDate = DateTime.UtcNow.Date };

        var ex = await Assert.ThrowsAsync<ValidationException>(() => orders.CreateAsync(dto, Tenant, Creator));
        Assert.Contains("TEST-QT-1 is Draft", ex.Message);

        (await db.Quotes.SingleAsync(q => q.Id == quoteId)).Status = "Accepted";
        db.SaveChanges();
        Assert.NotEqual(Guid.Empty, await orders.CreateAsync(dto, Tenant, Creator));
    }

    // ---- NUM-001: blank numbers come from the series ---------------------------------------------

    [Fact]
    public async Task A_Sales_Invoice_Without_A_Number_Takes_The_Next_From_The_Series()
    {
        await using var db = Db();
        var numbers = new StubNumbers();
        var sales = new SalesInvoiceService(new SalesInvoiceRepository(db), new SalesInvoiceLineRepository(db),
            new InvoiceService(new ApplicationInvoiceRepositoryAdapter(db)), new TestCoreSettings(), db, numbers);
        var id = await sales.CreateAsync(new CreateSalesInvoiceDto
        {
            CustomerId = Guid.NewGuid(), InvoiceDate = DateTime.UtcNow.Date,
            Lines = [new CreateSalesInvoiceLineDto { ItemId = Guid.NewGuid(), Description = "w", Quantity = 1, UnitPrice = 10, LineNumber = 1 }],
        }, Tenant, Creator);
        Assert.Equal("sales.invoice-1", (await sales.GetByIdAsync(id, Tenant))!.InvoiceNumber);
    }

    [Fact]
    public void Sales_Series_Restart_Each_Fiscal_Year()
    {
        foreach (var key in new[] { "crm.quote", "crm.salesOrder", "sales.dispatchAdvice", "sales.invoice", "finance.payment" })
            Assert.Equal(ResetPolicies.FiscalYear, SequenceCatalog.Find(key)!.ResetPolicy);
    }

    // ---- SAL-003 siblings: bills and payments reach the ledger or are refused --------------------

    [Fact]
    public async Task A_Bill_Created_As_Issued_Posts_To_The_Ledger()
    {
        await using var db = Db();
        var ap = Acc(db, "2110", "Liability", AccountPurposes.AccountsPayable);
        var inv = Acc(db, "1140", "Asset", AccountPurposes.Inventory);
        var bills = new BillService(new BillRepository(db), db: db, posting: new DocumentPostingService(db));

        await bills.CreateAsync(new CreateBillDto { VendorId = Guid.NewGuid(), BillNumber = "AP-1", BillDate = DateTime.UtcNow.Date, SubTotal = 800, TotalAmount = 800, Status = "Issued" }, Tenant, Creator);

        var net = await Net(db);
        Assert.Equal(-800m, net[ap]);
        Assert.Equal(800m, net[inv]);
    }

    [Fact]
    public async Task A_Completed_Payment_That_Cannot_Post_Is_Refused()
    {
        await using var db = Db(); // no Cash / receivables mapping
        var payments = new PaymentService(new PaymentRepositoryAdapter(new PaymentRepository(db)), new ApplicationInvoiceRepositoryAdapter(db), db, new DocumentPostingService(db));
        await Assert.ThrowsAnyAsync<ERPException>(() => payments.CreateAsync(new CreatePaymentDto
        {
            TenantId = Tenant, CreatedBy = Creator.ToString(), RelatedInvoiceId = Guid.NewGuid(), Amount = 100,
            PaymentDate = DateTime.UtcNow.Date, PaymentMethod = "Cash", Status = "Completed",
        }));
    }
}
