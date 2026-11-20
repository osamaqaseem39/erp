using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Finance;

public interface ITaxTransactionService
{
    /// <summary>
    /// Persist tax rows for a posted document. No-op when tax is zero or tenant empty.
    /// Resolves TaxCodeId by matching rate when possible; otherwise first active tenant TaxCode.
    /// </summary>
    Task RecordDocumentTaxAsync(
        Guid tenantId,
        string entityReferenceTable,
        Guid entityReferenceId,
        decimal taxAmount,
        decimal taxableAmount,
        decimal? preferredTaxRate = null,
        Guid? userId = null,
        CancellationToken cancellationToken = default);
}

public class TaxTransactionService : ITaxTransactionService
{
    private readonly ERPDbContext _db;

    public TaxTransactionService(ERPDbContext db) => _db = db;

    public async Task RecordDocumentTaxAsync(
        Guid tenantId,
        string entityReferenceTable,
        Guid entityReferenceId,
        decimal taxAmount,
        decimal taxableAmount,
        decimal? preferredTaxRate = null,
        Guid? userId = null,
        CancellationToken cancellationToken = default)
    {
        if (tenantId == Guid.Empty || entityReferenceId == Guid.Empty) return;
        if (string.IsNullOrWhiteSpace(entityReferenceTable)) return;
        if (taxAmount == 0m) return;

        // Idempotent: skip if already recorded for this document
        var exists = await _db.TaxTransactions.AsNoTracking().AnyAsync(
            t => t.TenantId == tenantId
                 && t.EntityReferenceTable == entityReferenceTable
                 && t.EntityReferenceId == entityReferenceId,
            cancellationToken);
        if (exists) return;

        var taxCodeId = await ResolveTaxCodeIdAsync(tenantId, preferredTaxRate, cancellationToken);
        if (taxCodeId == Guid.Empty) return;

        _db.TaxTransactions.Add(new TaxTransaction
        {
            TaxTransactionId = Guid.NewGuid(),
            TenantId = tenantId,
            TaxCodeId = taxCodeId,
            EntityReferenceTable = entityReferenceTable.Trim(),
            EntityReferenceId = entityReferenceId,
            TaxAmount = Math.Round(taxAmount, 8),
            TaxableAmount = Math.Round(taxableAmount, 8),
            CreatedAt = DateTime.UtcNow,
            CreatedBy = userId
        });
        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task<Guid> ResolveTaxCodeIdAsync(
        Guid tenantId, decimal? preferredTaxRate, CancellationToken cancellationToken)
    {
        var q = _db.TaxCodes.AsNoTracking()
            .Where(c => c.TenantId == tenantId && c.IsActive);

        if (preferredTaxRate.HasValue && preferredTaxRate.Value > 0)
        {
            var rate = preferredTaxRate.Value;
            var match = await q
                .Where(c => c.TaxRate == rate)
                .OrderBy(c => c.Code)
                .Select(c => c.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (match != Guid.Empty) return match;
        }

        return await q
            .OrderBy(c => c.Code)
            .Select(c => c.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }
}
