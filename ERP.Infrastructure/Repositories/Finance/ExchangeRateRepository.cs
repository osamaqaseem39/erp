using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.Abstractions;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Infrastructure.Repositories.Finance;

/// <summary>The signed-in company's exchange rates. Every read and write is limited to that company.</summary>
public class ExchangeRateRepository : IExchangeRateRepository
{
    private readonly ERPDbContext _context;
    private readonly ITenantProvider _tenants;

    public ExchangeRateRepository(ERPDbContext context, ITenantProvider tenants)
    {
        _context = context;
        _tenants = tenants;
    }

    private Guid TenantId => _tenants.GetTenantId() is Guid id && id != Guid.Empty
        ? id
        : throw new UnauthorizedException("Your session has no tenant. Please sign in again.");

    private IQueryable<ExchangeRate> Own()
    {
        var tenantId = TenantId;
        return _context.ExchangeRates.Where(e => e.TenantId == tenantId);
    }

    public async Task<ExchangeRate?> GetByIdAsync(Guid id)
    {
        return await Own()
            .Include(e => e.FromCurrencyNavigation)
            .Include(e => e.ToCurrencyNavigation)
            .FirstOrDefaultAsync(e => e.ExchangeRateId == id);
    }

    public async Task<IEnumerable<ExchangeRate>> GetAllAsync()
    {
        return await Own()
            .Include(e => e.FromCurrencyNavigation)
            .Include(e => e.ToCurrencyNavigation)
            .OrderByDescending(e => e.EffectiveDate)
            .ToListAsync();
    }

    public async Task<IEnumerable<ExchangeRate>> GetByCurrencyAsync(string fromCurrency, string toCurrency)
    {
        return await Own()
            .Include(e => e.FromCurrencyNavigation)
            .Include(e => e.ToCurrencyNavigation)
            .Where(e => e.FromCurrency == fromCurrency && e.ToCurrency == toCurrency)
            .OrderByDescending(e => e.EffectiveDate)
            .ToListAsync();
    }

    public async Task<ExchangeRate?> GetCurrentRateAsync(string fromCurrency, string toCurrency)
    {
        var today = DateTime.Today;
        return await Own()
            .Include(e => e.FromCurrencyNavigation)
            .Include(e => e.ToCurrencyNavigation)
            .Where(e => e.FromCurrency == fromCurrency && 
                       e.ToCurrency == toCurrency && 
                       e.EffectiveDate <= today)
            .OrderByDescending(e => e.EffectiveDate)
            .FirstOrDefaultAsync();
    }

    public async Task<ExchangeRate> CreateAsync(ExchangeRate entity)
    {
        // The company comes from the session, never from the request body.
        var tenantId = TenantId;
        entity.TenantId = tenantId;
        foreach (var code in new[] { entity.FromCurrency, entity.ToCurrency })
            if (!await _context.CompanyCurrencies.AnyAsync(c => c.TenantId == tenantId && c.CurrencyCode == code && c.IsActive))
                throw new ValidationException($"{code} is not an active currency in your currency list.");
        if (string.Equals(entity.FromCurrency, entity.ToCurrency, StringComparison.OrdinalIgnoreCase))
            throw new ValidationException("Pick two different currencies.");
        _context.ExchangeRates.Add(entity);
        await _context.SaveChangesAsync();
        return entity;
    }

    public async Task<ExchangeRate> UpdateAsync(ExchangeRate entity)
    {
        if (entity.TenantId != TenantId) throw new NotFoundException("Exchange rate not found.");
        _context.ExchangeRates.Update(entity);
        await _context.SaveChangesAsync();
        return entity;
    }

    public async Task<bool> DeleteAsync(Guid id)
    {
        var entity = await GetByIdAsync(id);
        if (entity == null)
            return false;

        _context.ExchangeRates.Remove(entity);
        await _context.SaveChangesAsync();
        return true;
    }
}