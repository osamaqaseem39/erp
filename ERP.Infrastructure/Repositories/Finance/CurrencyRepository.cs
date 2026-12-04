using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.Abstractions;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Infrastructure.Repositories.Finance;

/// <summary>
/// The signed-in company's currencies. Each company keeps its own list (names, symbols, active flags)
/// in CompanyCurrencies; the shared Currencies table is only the master list of codes, which a company
/// never edits. A company's list is filled from the master list the first time it is used.
/// </summary>
public class CurrencyRepository : ICurrencyRepository
{
    private readonly ERPDbContext _context;
    private readonly ITenantProvider _tenants;

    public CurrencyRepository(ERPDbContext context, ITenantProvider tenants)
    {
        _context = context;
        _tenants = tenants;
    }

    private Guid TenantId => _tenants.GetTenantId() is Guid id && id != Guid.Empty
        ? id
        : throw new UnauthorizedException("Your session has no tenant. Please sign in again.");

    private IQueryable<CompanyCurrency> Own(Guid tenantId) => _context.CompanyCurrencies.Where(c => c.TenantId == tenantId);

    /// <summary>First use: copy the master list, so existing companies keep the currencies they had.</summary>
    private async Task<Guid> SeededTenantAsync()
    {
        var tenantId = TenantId;
        if (await Own(tenantId).AnyAsync())
        {
            await EnsureBaseListedAsync(tenantId);
            return tenantId;
        }
        var master = await _context.Currencies.AsNoTracking().ToListAsync();
        foreach (var c in master)
            _context.CompanyCurrencies.Add(new CompanyCurrency
            {
                TenantId = tenantId, CurrencyCode = c.CurrencyCode, CurrencyName = c.CurrencyName,
                Symbol = c.Symbol, IsActive = c.IsActive, CreatedAt = DateTime.UtcNow,
            });
        try
        {
            await _context.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Another request seeded it at the same moment (unique TenantId + code). Theirs is identical.
            foreach (var e in _context.ChangeTracker.Entries<CompanyCurrency>().Where(e => e.State == EntityState.Added).ToList())
                e.State = EntityState.Detached;
        }
        await EnsureBaseListedAsync(tenantId);
        return tenantId;
    }

    /// <summary>The company's base currency (set on Company profile) is always in its list, and active.</summary>
    private async Task EnsureBaseListedAsync(Guid tenantId)
    {
        var baseCode = await _context.Companies.AsNoTracking().Where(c => c.TenantId == tenantId)
            .Select(c => c.Currency).FirstOrDefaultAsync();
        if (string.IsNullOrWhiteSpace(baseCode)) return;
        var row = await Own(tenantId).FirstOrDefaultAsync(c => c.CurrencyCode == baseCode);
        if (row is { IsActive: true }) return;
        if (row != null) row.IsActive = true;
        else
        {
            var master = await _context.Currencies.AsNoTracking().FirstOrDefaultAsync(c => c.CurrencyCode == baseCode);
            if (master == null)
                _context.Currencies.Add(master = new Currency { CurrencyCode = baseCode, CurrencyName = baseCode, Iso4217 = baseCode, IsActive = true, CreatedAt = DateTime.UtcNow });
            _context.CompanyCurrencies.Add(new CompanyCurrency
            {
                TenantId = tenantId, CurrencyCode = baseCode, CurrencyName = master.CurrencyName,
                Symbol = master.Symbol, IsActive = true, CreatedAt = DateTime.UtcNow,
            });
        }
        try { await _context.SaveChangesAsync(); }
        catch (DbUpdateException)
        {
            foreach (var e in _context.ChangeTracker.Entries().Where(e => e.State == EntityState.Added).ToList())
                e.State = EntityState.Detached;
        }
    }

    private static Currency ToCurrency(CompanyCurrency c) => new()
    {
        CurrencyCode = c.CurrencyCode,
        CurrencyName = c.CurrencyName,
        Iso4217 = c.CurrencyCode.Length == 3 ? c.CurrencyCode : null,
        Symbol = c.Symbol,
        IsActive = c.IsActive,
        CreatedAt = c.CreatedAt,
    };

    public async Task<Currency?> GetByIdAsync(string currencyCode)
    {
        var tenantId = await SeededTenantAsync();
        var row = await Own(tenantId).AsNoTracking().FirstOrDefaultAsync(c => c.CurrencyCode == currencyCode);
        return row == null ? null : ToCurrency(row);
    }

    public async Task<IEnumerable<Currency>> GetAllAsync()
    {
        var tenantId = await SeededTenantAsync();
        return (await Own(tenantId).AsNoTracking().OrderBy(c => c.CurrencyCode).ToListAsync()).Select(ToCurrency).ToList();
    }

    public async Task<IEnumerable<Currency>> GetActiveAsync()
    {
        var tenantId = await SeededTenantAsync();
        return (await Own(tenantId).AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.CurrencyCode).ToListAsync()).Select(ToCurrency).ToList();
    }

    public async Task<Currency> CreateAsync(Currency entity)
    {
        var tenantId = await SeededTenantAsync();
        var code = entity.CurrencyCode.Trim().ToUpperInvariant();
        if (await Own(tenantId).AnyAsync(c => c.CurrencyCode == code))
            throw ValidationException.ForField("currencyCode", $"{code} is already in your currency list.");

        // The master list only gains codes (exchange rates reference it); companies never change its rows.
        if (!await _context.Currencies.AnyAsync(c => c.CurrencyCode == code))
            _context.Currencies.Add(new Currency
            {
                CurrencyCode = code, CurrencyName = entity.CurrencyName, Iso4217 = code.Length == 3 ? code : null,
                Symbol = entity.Symbol, IsActive = true, CreatedAt = DateTime.UtcNow,
            });

        var row = new CompanyCurrency
        {
            TenantId = tenantId, CurrencyCode = code, CurrencyName = entity.CurrencyName,
            Symbol = entity.Symbol, IsActive = entity.IsActive, CreatedAt = DateTime.UtcNow,
        };
        _context.CompanyCurrencies.Add(row);
        await _context.SaveChangesAsync();
        return ToCurrency(row);
    }

    public async Task<Currency> UpdateAsync(Currency entity)
    {
        var tenantId = await SeededTenantAsync();
        var row = await Own(tenantId).FirstOrDefaultAsync(c => c.CurrencyCode == entity.CurrencyCode)
            ?? throw new NotFoundException($"{entity.CurrencyCode} is not in your currency list.");
        row.CurrencyName = entity.CurrencyName;
        row.Symbol = entity.Symbol;
        row.IsActive = entity.IsActive;
        row.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();
        return ToCurrency(row);
    }

    public async Task<bool> DeleteAsync(string currencyCode)
    {
        var tenantId = await SeededTenantAsync();
        var row = await Own(tenantId).FirstOrDefaultAsync(c => c.CurrencyCode == currencyCode);
        if (row == null) return false;

        var baseCode = await _context.Companies.AsNoTracking().Where(c => c.TenantId == tenantId).Select(c => c.Currency).FirstOrDefaultAsync();
        if (string.Equals(baseCode, currencyCode, StringComparison.OrdinalIgnoreCase))
            throw new ValidationException($"{currencyCode} is your base currency and can't be removed.");
        if (await _context.ExchangeRates.AnyAsync(r => r.TenantId == tenantId && (r.FromCurrency == currencyCode || r.ToCurrency == currencyCode)))
            throw new ValidationException($"{currencyCode} has exchange rates. Deactivate it instead.");

        _context.CompanyCurrencies.Remove(row);
        await _context.SaveChangesAsync();
        return true;
    }

    public async Task<bool> ExistsAsync(string currencyCode)
    {
        var tenantId = await SeededTenantAsync();
        return await Own(tenantId).AnyAsync(c => c.CurrencyCode == currencyCode);
    }
}
