using ERP.Domain.Finance;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Finance;

/// <summary>
/// Resolves a posting purpose (AccountsReceivable, SalesRevenue, …) to an account. Mappings are
/// effective-dated: the active one with the latest EffectiveFrom on or before the date wins, and an
/// undated mapping applies when no dated one does. Admins can repoint a purpose without a code change.
/// </summary>
public static class AccountDefaultResolver
{
    public static IQueryable<AccountDefault> InForce(this IQueryable<AccountDefault> q, string purpose, Guid tenantId, DateTime? asOf = null)
    {
        var day = (asOf ?? DateTime.UtcNow).Date;
        return q.Where(d => d.TenantId == tenantId && d.Purpose == purpose && d.IsActive && (d.EffectiveFrom == null || d.EffectiveFrom <= day))
            .OrderByDescending(d => d.EffectiveFrom.HasValue)
            .ThenByDescending(d => d.EffectiveFrom);
    }

    public static async Task<Guid?> ResolveAccountIdAsync(this IQueryable<AccountDefault> q, string purpose, Guid tenantId, DateTime? asOf = null)
        => await q.AsNoTracking().InForce(purpose, tenantId, asOf).Select(d => (Guid?)d.AccountId).FirstOrDefaultAsync();
}
