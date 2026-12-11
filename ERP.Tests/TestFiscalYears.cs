using ERP.Domain.Core;
using ERP.Infrastructure.Database;

namespace ERP.Tests;

/// <summary>Posting needs an open fiscal year (FIN-007). Tests that post get one wide year for their tenant.</summary>
public static class TestFiscalYears
{
    public static ERPDbContext Open(ERPDbContext db, Guid tenantId)
    {
        var id = Guid.NewGuid();
        db.FiscalYears.Add(new FiscalYear
        {
            Id = id, FiscalYearId = id, TenantId = tenantId, Name = "FY test",
            StartDate = new DateTime(2000, 1, 1), EndDate = new DateTime(2099, 12, 31), Status = "Active", IsActive = true,
        });
        db.SaveChanges();
        return db;
    }
}
