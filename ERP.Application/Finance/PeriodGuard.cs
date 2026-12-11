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

    /// <summary>The open fiscal year covering the date. Posting outside one is refused (FIN-007).</summary>
    public static async Task<Guid> RequireFiscalYearAsync(ERPDbContext db, Guid tenantId, DateTime date)
    {
        var d = date.Date;
        var fy = await db.FiscalYears
            .Where(f => f.TenantId == tenantId && f.StartDate <= d && f.EndDate >= d)
            .OrderByDescending(f => f.StartDate)
            .Select(f => new { f.FiscalYearId, f.Name, f.Status })
            .FirstOrDefaultAsync();
        if (fy == null)
            throw ValidationException.ForField("date", $"No fiscal year covers {d:dd MMM yyyy}. Add one under Setup → Fiscal years, then post.");
        if (!string.Equals(fy.Status, "Active", StringComparison.OrdinalIgnoreCase))
            throw ValidationException.ForField("date", $"Fiscal year {fy.Name} is {fy.Status.ToLowerInvariant()}; nothing can be posted into it.");
        return fy.FiscalYearId;
    }
}
