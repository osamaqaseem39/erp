using ERP.Application.Interfaces.Finance;
using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Finance;

public class AccountDefaultService : IAccountDefaultService
{
    private readonly ERPDbContext _db;
    private readonly IChartOfAccountRepository _accounts;

    public AccountDefaultService(ERPDbContext db, IChartOfAccountRepository accounts)
    {
        _db = db;
        _accounts = accounts;
    }

    public async Task<IEnumerable<AccountDefaultDto>> GetAllAsync(Guid tenantId)
    {
        if (tenantId == Guid.Empty) return Array.Empty<AccountDefaultDto>();
        var list = await _db.AccountDefaults.Include(d => d.Account)
            .Where(d => d.TenantId == tenantId)
            .OrderBy(d => d.Purpose).ThenBy(d => d.EffectiveFrom)
            .ToListAsync();
        return list.Select(Map);
    }

    public async Task<AccountDefaultDto?> GetByPurposeAsync(string purpose, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return null;
        var entity = await _db.AccountDefaults.Include(d => d.Account)
            .InForce(purpose, tenantId)
            .FirstOrDefaultAsync();
        return entity == null ? null : Map(entity);
    }

    public async Task<IEnumerable<AccountDefaultDto>> UpsertAsync(UpsertAccountDefaultsDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) return Array.Empty<AccountDefaultDto>();
        foreach (var item in dto.Defaults)
        {
            if (string.IsNullOrWhiteSpace(item.Purpose) || item.AccountId == Guid.Empty)
                throw ValidationException.ForField("accountId", "Pick an account for each purpose.");
            var purpose = AccountPurposes.All.FirstOrDefault(p => p.Equals(item.Purpose, StringComparison.OrdinalIgnoreCase))
                ?? throw ValidationException.ForField("purpose", $"Unknown purpose '{item.Purpose}'.");
            item.Purpose = purpose;

            var account = await _accounts.GetByIdAsync(item.AccountId, tenantId);
            if (account == null)
                throw ValidationException.ForField("accountId", "Account not found.");
            if (!account.IsActive)
                throw ValidationException.ForField("accountId", $"{account.AccountCode} {account.AccountName} is inactive.");
            if (!account.IsPostingAllowed
                || await _db.ChartOfAccounts.AnyAsync(c => c.TenantId == tenantId && c.ParentAccountId == account.AccountId && c.IsActive))
                throw ValidationException.ForField("accountId", $"{account.AccountCode} {account.AccountName} is a group; pick a posting account.");
            if (!string.IsNullOrEmpty(account.ControlType))
            {
                var allowed = AccountPurposes.AllowedControlTypes.TryGetValue(purpose, out var types) ? types : [];
                if (!allowed.Contains(account.ControlType, StringComparer.OrdinalIgnoreCase))
                    throw ValidationException.ForField("accountId",
                        $"{account.AccountCode} {account.AccountName} is the {account.ControlType} control account and can't be used for {AccountPurposes.Info[purpose].Label}.");
            }

            var effective = item.EffectiveFrom?.Date;
            var existing = await _db.AccountDefaults
                .FirstOrDefaultAsync(d => d.TenantId == tenantId && d.Purpose == item.Purpose && d.EffectiveFrom == effective);

            if (existing == null)
            {
                var id = Guid.NewGuid();
                _db.AccountDefaults.Add(new AccountDefault
                {
                    Id = id,
                    AccountDefaultId = id,
                    TenantId = tenantId,
                    Purpose = item.Purpose,
                    AccountId = item.AccountId,
                    IsActive = item.IsActive,
                    EffectiveFrom = effective,
                    CreatedBy = userId.ToString(),
                    CreatedAt = DateTime.UtcNow
                });
            }
            else
            {
                existing.AccountId = item.AccountId;
                existing.IsActive = item.IsActive;
                existing.UpdatedBy = userId.ToString();
                existing.UpdatedAt = DateTime.UtcNow;
            }
        }

        await _db.SaveChangesAsync();
        return await GetAllAsync(tenantId);
    }

    public async Task<IReadOnlyList<AccountMappingChecklistItemDto>> GetChecklistAsync(Guid tenantId, DateTime? asOf = null)
    {
        if (tenantId == Guid.Empty) return Array.Empty<AccountMappingChecklistItemDto>();
        var day = (asOf ?? DateTime.UtcNow).Date;
        var rows = await _db.AccountDefaults.AsNoTracking().Include(d => d.Account)
            .Where(d => d.TenantId == tenantId).ToListAsync();
        return AccountPurposes.All.Select(purpose =>
        {
            var mine = rows.Where(r => r.Purpose.Equals(purpose, StringComparison.OrdinalIgnoreCase)).ToList();
            var current = mine.Where(r => r.IsActive && (r.EffectiveFrom == null || r.EffectiveFrom <= day))
                .OrderByDescending(r => r.EffectiveFrom.HasValue).ThenByDescending(r => r.EffectiveFrom)
                .FirstOrDefault();
            var info = AccountPurposes.Info.TryGetValue(purpose, out var i) ? i : (purpose, "");
            return new AccountMappingChecklistItemDto
            {
                Purpose = purpose,
                Label = info.Item1,
                UsedFor = info.Item2,
                Status = current == null ? "Missing" : current.Account is { IsActive: false } ? "Inactive" : "Mapped",
                AccountDefaultId = current?.AccountDefaultId,
                AccountId = current?.AccountId,
                AccountCode = current?.Account?.AccountCode,
                AccountName = current?.Account?.AccountName,
                EffectiveFrom = current?.EffectiveFrom,
                AllowedControlTypes = AccountPurposes.AllowedControlTypes.TryGetValue(purpose, out var t) ? t : [],
                HistoryCount = mine.Count,
            };
        }).ToList();
    }

    public async Task<bool> DeactivateAsync(Guid id, Guid tenantId, Guid userId)
    {
        var row = await _db.AccountDefaults.FirstOrDefaultAsync(d => d.TenantId == tenantId && (d.Id == id || d.AccountDefaultId == id));
        if (row == null) return false;
        row.IsActive = false;
        row.UpdatedBy = userId.ToString();
        row.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return true;
    }

    private static AccountDefaultDto Map(AccountDefault e) => new()
    {
        Id = e.Id,
        AccountDefaultId = e.AccountDefaultId,
        TenantId = e.TenantId,
        Purpose = e.Purpose,
        AccountId = e.AccountId,
        AccountCode = e.Account?.AccountCode,
        AccountName = e.Account?.AccountName,
        IsActive = e.IsActive,
        EffectiveFrom = e.EffectiveFrom,
        CreatedAt = e.CreatedAt,
        UpdatedAt = e.UpdatedAt
    };
}
