using ERP.Application.Common;
using ERP.Application.Finance;
using ERP.Application.Inventory;
using ERP.Domain.Core;
using ERP.Domain.Finance;
using ERP.Domain.SCM;
using ERP.Infrastructure.Database;
using ERP.Infrastructure.Repositories.Adapters;
using ERP.Infrastructure.Repositories.Finance;
using ERP.Infrastructure.Repositories.SCM;
using ERP.Shared.DTOs.Finance;
using ERP.Shared.DTOs.Inventory;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Sales;

/// <summary>QA retest 2026-12-11, round 3: PAY-001, RPT-001, INV-004, FIN-014, FIN-015, SAL-006 wording.</summary>
public class OrderToCashQaRound3Tests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid Warehouse = Guid.NewGuid();
    private static readonly Guid Customer = Guid.NewGuid();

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

    private static Guid PostedInvoice(ERPDbContext db, decimal total, string currency = "PKR")
    {
        var id = Guid.NewGuid();
        db.Invoices.Add(new Invoice
        {
            Id = id, InvoiceId = id, TenantId = Tenant, CustomerId = Customer, InvoiceNumber = "TEST-INV-1",
            InvoiceDate = DateTime.UtcNow.Date, DueDate = DateTime.UtcNow.Date.AddDays(30), CurrencyCode = currency,
            SubTotal = total, TotalAmount = total, Balance = total, Status = "Posted",
        });
        db.SaveChanges();
        return id;
    }

    private static PaymentService Payments(ERPDbContext db) =>
        new(new PaymentRepositoryAdapter(new PaymentRepository(db)), new ApplicationInvoiceRepositoryAdapter(db), db, new DocumentPostingService(db));

    private static async Task<Dictionary<Guid, decimal>> Net(ERPDbContext db) =>
        (await db.JournalEntries.Where(e => db.Journals.Any(j => j.JournalId == e.JournalId && JournalStatuses.InLedger.Contains(j.Status))).ToListAsync())
        .GroupBy(e => e.AccountId).ToDictionary(g => g.Key, g => g.Sum(e => e.Debit - e.Credit));

    private static CreatePaymentDto Receipt(Guid invoice, decimal amount) => new()
    {
        TenantId = Tenant, CreatedBy = User.ToString(), RelatedInvoiceId = invoice, Amount = amount,
        PaymentDate = DateTime.UtcNow.Date, PaymentMethod = "Cash", Status = "Completed",
    };

    // ---- PAY-001 -----------------------------------------------------------------------------------

    [Fact]
    public async Task Ar_Invoices_Reach_The_Client_With_Their_Real_Id()
    {
        await using var db = Db();
        var id = PostedInvoice(db, 10_000);
        var listed = (await new InvoiceService(new ApplicationInvoiceRepositoryAdapter(db)).SearchInvoicesAsync(new InvoiceQuery { TenantId = Tenant, PageNumber = 1, PageSize = 50 })).Invoices.Single();
        Assert.Equal(id, listed.Id);           // was 00000000-…, so the payment picker sent an empty id
        Assert.Equal(id, listed.InvoiceId);
    }

    [Fact]
    public async Task A_Part_Payment_Then_The_Rest_Settles_The_Invoice_And_Posts_Cash_Against_Receivables()
    {
        await using var db = Db();
        var cash = Acc(db, "1110", "Asset", AccountPurposes.Cash);
        var ar = Acc(db, "1130", "Asset", AccountPurposes.AccountsReceivable);
        var inv = PostedInvoice(db, 10_000);
        var payments = Payments(db);

        var first = await payments.CreateAsync(Receipt(inv, 6_000));
        Assert.NotEqual(Guid.Empty, first);
        var invoice = await db.Invoices.AsNoTracking().SingleAsync(i => i.InvoiceId == inv);
        Assert.Equal(4_000m, invoice.Balance);
        Assert.Equal("PartiallyPaid", invoice.Status);
        Assert.Equal(Customer, (await db.Payments.AsNoTracking().SingleAsync(p => p.Id == first)).CustomerId);

        await payments.CreateAsync(Receipt(inv, 4_000));
        invoice = await db.Invoices.AsNoTracking().SingleAsync(i => i.InvoiceId == inv);
        Assert.Equal(0m, invoice.Balance);
        Assert.Equal("Paid", invoice.Status);

        var net = await Net(db);
        Assert.Equal(10_000m, net[cash]);   // Dr Cash 1110
        Assert.Equal(-10_000m, net[ar]);    // Cr Accounts receivable 1130
    }

    [Fact]
    public async Task Overpaying_An_Invoice_Is_Refused_And_Nothing_Is_Saved()
    {
        await using var db = Db();
        Acc(db, "1110", "Asset", AccountPurposes.Cash);
        Acc(db, "1130", "Asset", AccountPurposes.AccountsReceivable);
        var inv = PostedInvoice(db, 10_000);

        var ex = await Assert.ThrowsAsync<ValidationException>(() => Payments(db).CreateAsync(Receipt(inv, 12_000)));
        Assert.Contains("Overpayment", ex.Message);
        Assert.Equal(10_000m, (await db.Invoices.AsNoTracking().SingleAsync(i => i.InvoiceId == inv)).Balance);
    }

    // ---- INV-004 -----------------------------------------------------------------------------------

    private static (StockAdjustmentService Svc, StockService Stock, Guid Item) Adjustments(ERPDbContext db)
    {
        db.Warehouses.Add(new Warehouse { Id = Warehouse, TenantId = Tenant, WarehouseCode = "TEST-WH1", WarehouseName = "TEST-WH1", Name = "TEST-WH1" });
        var item = Guid.NewGuid();
        db.Items.Add(new Item { Id = item, TenantId = Tenant, ItemCode = "TEST-ITEM-1", ItemName = "TEST Widget" });
        db.SaveChanges();
        var stock = new StockService(new StockBalanceRepository(db), new StockLedgerRepository(db), db, settings: new TestCoreSettings());
        var svc = new StockAdjustmentService(new StockAdjustmentRepository(db), new ERP.Application.Services.StockService(new StockBalanceRepository(db), new StockLedgerRepository(db), db, new TestCoreSettings()),
            db, new DocumentPostingService(db));
        return (svc, stock, item);
    }

    private static CreateStockAdjustmentDto Increase(Guid item, decimal qty, decimal? cost) => new()
    {
        WarehouseId = Warehouse, AdjustmentType = "Increase", AdjustmentDate = DateTime.UtcNow.Date,
        Details = [new CreateStockAdjustmentDetailDto { ItemId = item, Quantity = qty, UnitCost = cost }],
    };

    [Fact]
    public async Task An_Increase_Needs_A_Quantity_And_A_Unit_Cost()
    {
        await using var db = Db();
        var (svc, _, item) = Adjustments(db);
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateAsync(Increase(item, 10, null), Tenant, User));
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateAsync(Increase(item, 0, 250), Tenant, User));
    }

    [Fact]
    public async Task A_Draft_Adjustment_Can_Be_Edited_Again_With_Its_Line_Ids()
    {
        await using var db = Db();
        var (svc, _, item) = Adjustments(db);
        var id = await svc.CreateAsync(Increase(item, 50, 100), Tenant, User);
        var saved = (await svc.GetByIdAsync(id, Tenant))!;

        // The form sends the existing line ids back: this used to fail with 409 CONFLICT.
        var update = new UpdateStockAdjustmentDto
        {
            Id = id, WarehouseId = Warehouse, AdjustmentType = "Increase", AdjustmentDate = saved.AdjustmentDate,
            Details = saved.Details.Select(d => new UpdateStockAdjustmentDetailDto { Id = d.Id, ItemId = d.ItemId, Quantity = 20, UnitCost = 250 }).ToList(),
        };
        Assert.True(await svc.UpdateAsync(update, Tenant, User));
        db.ChangeTracker.Clear();
        var line = (await svc.GetByIdAsync(id, Tenant))!.Details.Single();
        Assert.Equal(20m, line.QuantityDifference);
        Assert.Equal(250m, line.UnitCost);
    }

    [Fact]
    public async Task Posting_An_Increase_Adds_Stock_At_Its_Cost_And_Debits_Inventory()
    {
        await using var db = Db();
        var inventory = Acc(db, "1140", "Asset", AccountPurposes.Inventory);
        var offset = Acc(db, "5400", "Expense", AccountPurposes.StockAdjustment);
        var (svc, stock, item) = Adjustments(db);

        var id = await svc.CreateAsync(Increase(item, 20, 250), Tenant, User);
        Assert.True(await svc.PostAsync(id, Tenant, User));

        Assert.Equal(20m, await stock.GetStockLevelAsync(item, Warehouse, Tenant));
        var row = await db.StockLedgers.SingleAsync(r => r.ItemId == item);
        Assert.StartsWith("StockAdjustment", row.ReferenceDocType);
        Assert.Equal(5_000m, row.TotalValue);
        var net = await Net(db);
        Assert.Equal(5_000m, net[inventory]);   // Dr Inventory 1140
        Assert.Equal(-5_000m, net[offset]);     // Cr Stock adjustments
        Assert.Equal("Posted", (await svc.GetByIdAsync(id, Tenant))!.Status);
    }

    [Fact]
    public async Task A_Decrease_Below_Zero_Is_Refused_And_A_Decrease_Credits_Inventory()
    {
        await using var db = Db();
        var inventory = Acc(db, "1140", "Asset", AccountPurposes.Inventory);
        var cogs = Acc(db, "5100", "Expense", AccountPurposes.CostOfGoodsSold); // no StockAdjustment mapping: falls back to COGS
        var (svc, stock, item) = Adjustments(db);
        Assert.True(await stock.ReceiveStockAsync(Tenant, Warehouse, [(item, 10m, 100m)], User.ToString()));

        var tooMuch = await svc.CreateAsync(new CreateStockAdjustmentDto
        {
            WarehouseId = Warehouse, AdjustmentType = "Decrease",
            Details = [new CreateStockAdjustmentDetailDto { ItemId = item, Quantity = 15 }],
        }, Tenant, User);
        var ex = await Assert.ThrowsAsync<ValidationException>(() => svc.PostAsync(tooMuch, Tenant, User));
        Assert.Contains("can't go negative", ex.Message);
        Assert.Equal(10m, await stock.GetStockLevelAsync(item, Warehouse, Tenant));

        var ok = await svc.CreateAsync(new CreateStockAdjustmentDto
        {
            WarehouseId = Warehouse, AdjustmentType = "Decrease",
            Details = [new CreateStockAdjustmentDetailDto { ItemId = item, Quantity = 4 }],
        }, Tenant, User);
        Assert.True(await svc.PostAsync(ok, Tenant, User));
        Assert.Equal(6m, await stock.GetStockLevelAsync(item, Warehouse, Tenant));
        var net = await Net(db);
        Assert.Equal(-400m, net[inventory]);  // Cr Inventory 4 x 100
        Assert.Equal(400m, net[cogs]);
    }

    // ---- FIN-014 / FIN-015 / wording ---------------------------------------------------------------

    [Fact]
    public async Task A_Document_Without_A_Currency_Posts_In_The_Company_Currency()
    {
        await using var db = Db();
        db.Companies.Add(new Company { Id = Guid.NewGuid(), TenantId = Tenant, CompanyName = "TEST Company", Currency = "PKR" });
        Acc(db, "1130", "Asset", AccountPurposes.AccountsReceivable);
        Acc(db, "4100", "Revenue", AccountPurposes.SalesRevenue);
        var inv = PostedInvoice(db, 10_000, currency: "");

        var journal = await new DocumentPostingService(db).PostInvoiceAsync(inv, Tenant, User);
        Assert.Equal("PKR", (await db.Journals.SingleAsync(j => j.JournalId == journal)).CurrencyCode);
    }

    [Fact]
    public void Journals_Made_By_Documents_Cannot_Be_Reversed_Or_Unposted_Directly()
    {
        var invoiceJournal = new JournalDto { JournalNumber = "JV-2627-00003", EntityReferenceTable = "Invoices" };
        var ex = Assert.Throws<ValidationException>(() => DocumentJournals.EnsureManualUndoAllowed(invoiceJournal, "reversed"));
        Assert.Contains("Void the document", ex.Message);
        foreach (var table in new[] { "Bills", "Payments", "DispatchAdvices", "StockAdjustments", "SalesCreditNotes" })
            Assert.True(DocumentJournals.IsDocumentJournal(table));

        DocumentJournals.EnsureManualUndoAllowed(new JournalDto { JournalNumber = "JV-1" }, "reversed"); // manual: allowed
        Assert.False(DocumentJournals.IsDocumentJournal("OpeningBalances"));
    }

    [Theory]
    [InlineData("invoice", "an")]
    [InlineData("dispatch advice", "a")]
    public void Refusals_Use_The_Right_Article(string noun, string article) =>
        Assert.Equal(article, SalesOrderGate.Article(noun));
}
