using ERP.Application.Finance;
using ERP.Application.Sales;
using ERP.Infrastructure.Repositories.Sales;
using ERP.Shared.DTOs.Sales;
using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Finance;

/// <summary>Invoices, bills and payments post through the mappings, once, and reverse on void.</summary>
public class DocumentPostingTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateTime Day = new(2026, 3, 10);

    private static ERPDbContext Db() => TestFiscalYears.Open(new(new DbContextOptionsBuilder<ERPDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options), Tenant);

    private static Guid Acc(ERPDbContext db, string code, string type, string? purpose = null)
    {
        var id = Guid.NewGuid();
        db.ChartOfAccounts.Add(new ChartOfAccount { Id = id, AccountId = id, TenantId = Tenant, AccountCode = code, AccountName = "A" + code, AccountType = type, IsActive = true });
        if (purpose != null)
            db.AccountDefaults.Add(new AccountDefault { Id = Guid.NewGuid(), AccountDefaultId = Guid.NewGuid(), TenantId = Tenant, Purpose = purpose, AccountId = id, IsActive = true });
        db.SaveChanges();
        return id;
    }

    private static Guid Invoice(ERPDbContext db, decimal sub, decimal tax, params (Guid Account, decimal Amount)[] lines)
    {
        var id = Guid.NewGuid();
        db.Invoices.Add(new Invoice { Id = id, InvoiceId = id, TenantId = Tenant, CustomerId = Guid.NewGuid(), InvoiceNumber = "INV-1", InvoiceDate = Day, DueDate = Day, CurrencyCode = "USD", SubTotal = sub, TaxTotal = tax, TotalAmount = sub + tax, Balance = sub + tax, Status = "Draft" });
        foreach (var l in lines)
            db.InvoiceLines.Add(new InvoiceLine { InvoiceLineId = Guid.NewGuid(), InvoiceId = id, Description = "x", Quantity = 1, UnitPrice = l.Amount, LineTotal = l.Amount, GLAccountId = l.Account });
        db.SaveChanges();
        return id;
    }

    private static async Task<Dictionary<Guid, decimal>> Net(ERPDbContext db) =>
        (await db.JournalEntries.Where(e => db.Journals.Any(j => j.JournalId == e.JournalId && JournalStatuses.InLedger.Contains(j.Status))).ToListAsync())
        .GroupBy(e => e.AccountId).ToDictionary(g => g.Key, g => g.Sum(e => e.Debit - e.Credit));

    private static SalesInvoiceService Sales(ERPDbContext db) => new(
        new SalesInvoiceRepository(db), new SalesInvoiceLineRepository(db),
        new InvoiceService(new ApplicationInvoiceRepositoryAdapter(db), posting: new DocumentPostingService(db)),
        new TestCoreSettings(), db);

    private static Task<Guid> SalesInvoice(SalesInvoiceService sales) => sales.CreateAsync(new CreateSalesInvoiceDto
    {
        InvoiceNumber = "TEST-INV-1", CustomerId = Guid.NewGuid(), InvoiceDate = Day, DueDate = Day.AddDays(30),
        Lines = [new CreateSalesInvoiceLineDto { ItemId = Guid.NewGuid(), Description = "Widget", Quantity = 10, UnitPrice = 1000, LineNumber = 1 }],
    }, Tenant, User);

    [Fact]
    public async Task Posting_A_Sales_Invoice_Writes_The_Ledger_In_The_Same_Step()
    {
        // SAL-003: "Posted" sales invoices used to leave receivables and revenue out of the books.
        await using var db = Db();
        var ar = Acc(db, "1130", "Asset", AccountPurposes.AccountsReceivable);
        var sales = Acc(db, "4100", "Revenue", AccountPurposes.SalesRevenue);
        var svc = Sales(db);
        var id = await SalesInvoice(svc);

        Assert.True(await svc.PostInvoiceAsync(id, Tenant, User));

        var net = await Net(db);
        Assert.Equal(10_000m, net[ar]);
        Assert.Equal(-10_000m, net[sales]);
        Assert.Equal("Posted", (await svc.GetByIdAsync(id, Tenant))!.Status);
    }

    [Fact]
    public async Task A_Sales_Invoice_That_Cannot_Reach_The_Ledger_Stays_Draft()
    {
        await using var db = Db();
        Acc(db, "1130", "Asset", AccountPurposes.AccountsReceivable); // no sales revenue mapping
        var svc = Sales(db);
        var id = await SalesInvoice(svc);

        await Assert.ThrowsAnyAsync<ERPException>(() => svc.PostInvoiceAsync(id, Tenant, User));
        Assert.Equal("Draft", (await svc.GetByIdAsync(id, Tenant))!.Status);
        Assert.Empty(await db.Journals.ToListAsync());

        // Once mapped, posting again works and creates exactly one journal.
        Acc(db, "4100", "Revenue", AccountPurposes.SalesRevenue);
        Assert.True(await svc.PostInvoiceAsync(id, Tenant, User));
        Assert.Single(await db.Journals.ToListAsync());
    }

    [Fact]
    public async Task Invoice_Posts_Once_By_Line_Account_And_Void_Reverses()
    {
        await using var db = Db();
        var ar = Acc(db, "1130", "Asset", AccountPurposes.AccountsReceivable);
        Acc(db, "4100", "Revenue", AccountPurposes.SalesRevenue);
        var services = Acc(db, "4200", "Revenue");
        var tax = Acc(db, "2200", "Liability", AccountPurposes.OutputTax);
        var id = Invoice(db, 100, 15, (services, 100));
        var svc = new DocumentPostingService(db);

        var j1 = await svc.PostInvoiceAsync(id, Tenant, User);
        Assert.Equal(j1, await svc.PostInvoiceAsync(id, Tenant, User));
        var net = await Net(db);
        Assert.Equal(115, net[ar]);
        Assert.Equal(-100, net[services]);
        Assert.Equal(-15, net[tax]);
        var j = await db.Journals.SingleAsync(x => x.JournalId == j1);
        Assert.Equal(("Invoices", id), (j.EntityReferenceTable!, j.EntityReferenceId!.Value));

        Assert.Equal(1, await svc.ReverseAsync(DocumentPostingService.Invoices, id, Tenant, User));
        Assert.All((await Net(db)).Values, v => Assert.Equal(0, v));
        Assert.Equal(0, await svc.ReverseAsync(DocumentPostingService.Invoices, id, Tenant, User));

        // Re-posting after a reversal posts a fresh journal.
        Assert.NotEqual(j1, await svc.PostInvoiceAsync(id, Tenant, User));
    }

    [Fact]
    public async Task Missing_Mapping_Blocks_With_The_Purpose_And_Writes_Nothing()
    {
        await using var db = Db();
        Acc(db, "4100", "Revenue", AccountPurposes.SalesRevenue);
        var id = Invoice(db, 50, 0);
        var ex = await Assert.ThrowsAsync<MissingMappingException>(() => new DocumentPostingService(db).PostInvoiceAsync(id, Tenant, User));
        Assert.Equal(AccountPurposes.AccountsReceivable, ex.Purpose);
        Assert.Equal(0, await db.Journals.CountAsync());
    }

    [Fact]
    public async Task Payments_Use_The_Bank_Account_And_Clear_The_Control_Account()
    {
        await using var db = Db();
        var ar = Acc(db, "1130", "Asset", AccountPurposes.AccountsReceivable);
        var ap = Acc(db, "2100", "Liability", AccountPurposes.AccountsPayable);
        var cash = Acc(db, "1110", "Asset", AccountPurposes.Cash);
        var bankGl = Acc(db, "1120", "Asset");
        var bankId = Guid.NewGuid();
        db.BankAccounts.Add(new BankAccount { Id = bankId, TenantId = Tenant, AccountName = "Main", AccountNumber = "1", GLAccountId = bankGl });
        var receipt = new Payment { Id = Guid.NewGuid(), TenantId = Tenant, PaymentNumber = "R1", PaymentDate = Day, Amount = 40, BankAccountId = bankId, CustomerId = Guid.NewGuid(), Status = "Completed" };
        var paid = new Payment { Id = Guid.NewGuid(), TenantId = Tenant, PaymentNumber = "P1", PaymentDate = Day, Amount = 25, PaymentMethod = "Cash", SupplierId = Guid.NewGuid(), Status = "Completed" };
        db.Payments.AddRange(receipt, paid);
        db.SaveChanges();
        var svc = new DocumentPostingService(db);

        await svc.PostPaymentAsync(receipt.Id, Tenant, User);
        await svc.PostPaymentAsync(paid.Id, Tenant, User);
        var net = await Net(db);
        Assert.Equal(40, net[bankGl]);
        Assert.Equal(-40, net[ar]);
        Assert.Equal(25, net[ap]);
        Assert.Equal(-25, net[cash]);
    }

    [Fact]
    public async Task Backfill_Dry_Run_Then_Posts_And_Reports_Skips()
    {
        await using var db = Db();
        Acc(db, "1130", "Asset", AccountPurposes.AccountsReceivable);
        Acc(db, "4100", "Revenue", AccountPurposes.SalesRevenue);
        var ok = Invoice(db, 80, 0);
        var needsTax = Invoice(db, 10, 2); // no OutputTax mapping
        foreach (var i in db.Invoices) i.Status = "Posted";
        db.Invoices.Add(new Invoice { Id = Guid.NewGuid(), InvoiceId = Guid.NewGuid(), TenantId = Tenant, InvoiceNumber = "D", Status = "Draft", TotalAmount = 5, CurrencyCode = "USD" });
        db.SaveChanges();
        var svc = new DocumentPostingService(db);

        var dry = await svc.BackfillAsync(Tenant, User, dryRun: true);
        Assert.Equal(2, dry.Found);
        Assert.Equal(0, await db.Journals.CountAsync());

        var run = await svc.BackfillAsync(Tenant, User, dryRun: false);
        Assert.Equal((1, 1), (run.Posted, run.Skipped));
        Assert.Contains("OutputTax", run.Items.Single(x => x.SourceId == needsTax).Result);
        Assert.Equal(ok, (await db.Journals.SingleAsync()).EntityReferenceId);
        Assert.Equal(1, (await svc.BackfillAsync(Tenant, User, dryRun: true)).Found);
    }

    [Fact]
    public async Task Withholding_Posts_Dr_Ap_Cr_WhtPayable_Once()
    {
        await using var db = Db();
        var ap = Acc(db, "2110", "Liability", AccountPurposes.AccountsPayable);
        var wht = Acc(db, "2130", "Liability", AccountPurposes.WithholdingTaxPayable);
        var svc = new DocumentPostingService(db);
        var voucher = Guid.NewGuid();

        var j1 = await svc.PostWithholdingAsync(voucher, "PV-1", Guid.NewGuid(), 50m, Day, "PKR", Tenant, User);
        Assert.Equal(j1, await svc.PostWithholdingAsync(voucher, "PV-1", null, 50m, Day, "PKR", Tenant, User));
        var net = await Net(db);
        Assert.Equal(50, net[ap]);
        Assert.Equal(-50, net[wht]);
        await Assert.ThrowsAsync<ValidationException>(() => svc.PostWithholdingAsync(Guid.NewGuid(), "PV-2", null, 0m, Day, "PKR", Tenant, User));
    }
}
