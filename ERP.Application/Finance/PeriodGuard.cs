using ERP.Infrastructure.Database;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Finance;

/// <summary>
/// Blocks ledger writes dated inside a closed accounting period. Admins with backdate rights pass.
/// Applies to posting, unposting and reversing, whatever document triggered them.
/// </summary>
public static class PeriodGuard
{
    public static async Task<string?> ClosedPeriodNameAsync(ERPDbContext db, Guid tenantId, DateTime date)
    {
        var d = date.Date;
        return await db.AccountingPeriods.AsNoTracking()
            .Where(p => p.TenantId == tenantId && p.IsActive && (p.Status == "Closed" || p.IsLocked)
                && p.StartDate <= d && p.EndDate >= d)
            .Select(p => p.Name)
            .FirstOrDefaultAsync();
    }

    public static async Task EnsureOpenAsync(ERPDbContext db, Guid tenantId, DateTime date, bool canBackdate)
    {
        if (canBackdate) return;
        var closed = await ClosedPeriodNameAsync(db, tenantId, date);
        if (closed != null) throw new PeriodClosedException(closed, date.Date);
    }
}
