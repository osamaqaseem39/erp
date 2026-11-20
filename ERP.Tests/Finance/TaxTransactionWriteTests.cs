using ERP.Application.Finance;
using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Finance;

public class TaxTransactionWriteTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid Customer = Guid.NewGuid();
    private static readonly Guid TaxCode = Guid.NewGuid();

    private static ERPDbContext Db() => new(
        new DbContextOptionsBuilder<ERPDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static async Task SeedTaxCodeAsync(ERPDbContext db)
    {
        db.TaxCodes.Add(new TaxCode
        {
            Id = TaxCode,
            TaxCodeId = TaxCode,
            TenantId = Tenant,
            Code = "VAT15",
            TaxCodeName = "VAT 15%",
            TaxRate = 15m,
            TaxType = "Sales",
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task PostInvoice_WithTax_WritesTaxTransaction()
    {
        await using var db = Db();
        await SeedTaxCodeAsync(db);

        var tax = new TaxTransactionService(db);
        var invoices = new InvoiceService(new ApplicationInvoiceRepositoryAdapter(db), taxTransactions: tax);

        var id = await invoices.AddInvoiceAsync(new InvoiceCreateDto
        {
            CustomerId = Customer,
            InvoiceNumber = "AR-TAX-1",
            InvoiceDate = DateTime.UtcNow.Date,
            DueDate = DateTime.UtcNow.Date.AddDays(30),
            SubTotal = 100m,
            TaxAmount = 15m,
            TotalAmount = 115m
        }, Tenant, User);

        Assert.NotEqual(Guid.Empty, await invoices.PostInvoiceAsync(id, Tenant, User));

        var rows = await db.TaxTransactions.Where(t => t.TenantId == Tenant).ToListAsync();
        Assert.Single(rows);
        Assert.Equal("Invoices", rows[0].EntityReferenceTable);
        Assert.Equal(id, rows[0].EntityReferenceId);
        Assert.Equal(15m, rows[0].TaxAmount);
        Assert.Equal(100m, rows[0].TaxableAmount);
        Assert.Equal(TaxCode, rows[0].TaxCodeId);
    }

    [Fact]
    public async Task PostInvoice_EmptyTenant_WritesNothing()
    {
        await using var db = Db();
        await SeedTaxCodeAsync(db);
        var tax = new TaxTransactionService(db);
        var invoices = new InvoiceService(new ApplicationInvoiceRepositoryAdapter(db), taxTransactions: tax);

        var id = await invoices.AddInvoiceAsync(new InvoiceCreateDto
        {
            CustomerId = Customer,
            InvoiceNumber = "AR-TAX-X",
            InvoiceDate = DateTime.UtcNow.Date,
            DueDate = DateTime.UtcNow.Date.AddDays(30),
            SubTotal = 100m,
            TaxAmount = 15m,
            TotalAmount = 115m
        }, Tenant, User);

        Assert.Equal(Guid.Empty, await invoices.PostInvoiceAsync(id, Guid.Empty, User));
        Assert.Empty(await db.TaxTransactions.Where(t => t.EntityReferenceId == id).ToListAsync());
    }

    [Fact]
    public async Task RecordDocumentTax_IsIdempotent()
    {
        await using var db = Db();
        await SeedTaxCodeAsync(db);
        var tax = new TaxTransactionService(db);
        var docId = Guid.NewGuid();

        await tax.RecordDocumentTaxAsync(Tenant, "Invoices", docId, 10m, 50m, userId: User);
        await tax.RecordDocumentTaxAsync(Tenant, "Invoices", docId, 10m, 50m, userId: User);

        Assert.Equal(1, await db.TaxTransactions.CountAsync(t => t.EntityReferenceId == docId));
    }

    [Fact]
    public async Task RecordDocumentTax_ZeroTax_NoRow()
    {
        await using var db = Db();
        await SeedTaxCodeAsync(db);
        var tax = new TaxTransactionService(db);

        await tax.RecordDocumentTaxAsync(Tenant, "Invoices", Guid.NewGuid(), 0m, 100m, userId: User);
        Assert.Empty(await db.TaxTransactions.Where(t => t.TenantId == Tenant).ToListAsync());
    }
}
