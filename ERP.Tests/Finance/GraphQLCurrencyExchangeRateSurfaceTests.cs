using ERP.Api.GraphQL.Finance;
using ERP.Application.Finance;
using ERP.Infrastructure.Database;
using ERP.Infrastructure.Repositories.Finance;
using ERP.Shared.DTOs.Finance;
using ERP.Shared.Abstractions;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Finance;

public class GraphQLCurrencyExchangeRateSurfaceTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    private sealed class FixedTenant(Guid id) : ITenantProvider
    {
        public Guid? GetTenantId() => id;
    }

    private static ERPDbContext Db() => new(new DbContextOptionsBuilder<ERPDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    [Fact]
    public void Surface_ExposesCurrencyAndExchangeRateOps()
    {
        var queries = typeof(FinanceQueries).GetMethods()
            .Where(m => m.DeclaringType == typeof(FinanceQueries))
            .Select(m => m.Name)
            .ToHashSet(StringComparer.Ordinal);
        var mutations = typeof(FinanceMutations).GetMethods()
            .Where(m => m.DeclaringType == typeof(FinanceMutations))
            .Select(m => m.Name)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("GetCurrency", queries);
        Assert.Contains("GetCurrencies", queries);
        Assert.Contains("CurrencyExists", queries);
        Assert.Contains("GetExchangeRate", queries);
        Assert.Contains("GetExchangeRates", queries);
        Assert.Contains("GetExchangeRatesByCurrency", queries);
        Assert.Contains("GetCurrentExchangeRate", queries);
        Assert.Contains("ConvertAmount", queries);

        Assert.Contains("AddCurrency", mutations);
        Assert.Contains("UpdateCurrency", mutations);
        Assert.Contains("DeleteCurrency", mutations);
        Assert.Contains("AddExchangeRate", mutations);
        Assert.Contains("UpdateExchangeRate", mutations);
        Assert.Contains("DeleteExchangeRate", mutations);
    }

    [Fact]
    public async Task GraphQL_Currency_Create_List_Exists()
    {
        await using var db = Db();
        var svc = new CurrencyService(new CurrencyRepository(db, new FixedTenant(Tenant)));
        var gql = new FinanceMutations(
            accountingService: null!,
            invoiceService: null!,
            billService: null!,
            paymentService: null!,
            bankService: null!,
            fixedAssetService: null!);
        var queries = new FinanceQueries(
            accountingService: null!,
            invoiceService: null!,
            paymentService: null!,
            bankService: null!,
            fixedAssetService: null!);

        var created = await gql.AddCurrency(svc, new CreateCurrencyDto
        {
            CurrencyCode = "PKR",
            CurrencyName = "Pakistani Rupee",
            Iso4217 = "PKR",
            Symbol = "Rs"
        });
        Assert.Equal("PKR", created.CurrencyCode);

        Assert.True(await queries.CurrencyExists(svc, "PKR"));
        var listed = (await queries.GetCurrencies(svc)).ToList();
        Assert.Contains(listed, c => c.CurrencyCode == "PKR");

        var updated = await gql.UpdateCurrency(svc, new UpdateCurrencyDto
        {
            CurrencyCode = "PKR",
            CurrencyName = "Rupee"
        });
        Assert.Equal("Rupee", updated.CurrencyName);
    }

    [Fact]
    public async Task GraphQL_ExchangeRate_Create_Current_And_Convert()
    {
        await using var db = Db();
        var currencies = new CurrencyService(new CurrencyRepository(db, new FixedTenant(Tenant)));
        var rates = new ExchangeRateService(new ExchangeRateRepository(db, new FixedTenant(Tenant)));
        var gql = new FinanceMutations(
            accountingService: null!,
            invoiceService: null!,
            billService: null!,
            paymentService: null!,
            bankService: null!,
            fixedAssetService: null!);
        var queries = new FinanceQueries(
            accountingService: null!,
            invoiceService: null!,
            paymentService: null!,
            bankService: null!,
            fixedAssetService: null!);

        await gql.AddCurrency(currencies, new CreateCurrencyDto
        {
            CurrencyCode = "USD", CurrencyName = "US Dollar", Iso4217 = "USD", Symbol = "$"
        });
        await gql.AddCurrency(currencies, new CreateCurrencyDto
        {
            CurrencyCode = "EUR", CurrencyName = "Euro", Iso4217 = "EUR", Symbol = "€"
        });

        var rate = await gql.AddExchangeRate(rates, new CreateExchangeRateDto
        {
            TenantId = Tenant,
            FromCurrency = "USD",
            ToCurrency = "EUR",
            Rate = 0.9m,
            EffectiveDate = DateTime.UtcNow.Date.AddDays(-1)
        });
        Assert.Equal(0.9m, rate.Rate);

        var current = await queries.GetCurrentExchangeRate(rates, "USD", "EUR");
        Assert.NotNull(current);
        Assert.Equal(0.9m, current!.Rate);

        var converted = await queries.ConvertAmount(rates, 100m, "USD", "EUR");
        Assert.Equal(90m, converted);
    }

    [Fact]
    public async Task Currencies_And_Rates_Are_Per_Company()
    {
        // Each company keeps its own currency list and exchange rates; editing one never touches another.
        await using var db = Db();
        var other = Guid.NewGuid();
        db.Currencies.Add(new ERP.Domain.Finance.Currency { CurrencyCode = "USD", CurrencyName = "US Dollar", Symbol = "$", IsActive = true });
        db.Currencies.Add(new ERP.Domain.Finance.Currency { CurrencyCode = "PKR", CurrencyName = "Pakistani Rupee", Symbol = "Rs", IsActive = true });
        db.Companies.Add(new ERP.Domain.Core.Company { Id = Guid.NewGuid(), TenantId = Tenant, CompanyName = "A", Currency = "PKR" });
        db.Companies.Add(new ERP.Domain.Core.Company { Id = Guid.NewGuid(), TenantId = other, CompanyName = "B", Currency = "USD" });
        await db.SaveChangesAsync();
        var mine = new CurrencyService(new CurrencyRepository(db, new FixedTenant(Tenant)));
        var theirs = new CurrencyService(new CurrencyRepository(db, new FixedTenant(other)));
        var myRates = new ExchangeRateService(new ExchangeRateRepository(db, new FixedTenant(Tenant)));
        var theirRates = new ExchangeRateService(new ExchangeRateRepository(db, new FixedTenant(other)));

        // Both start with the master list.
        Assert.Equal(2, (await mine.GetAllAsync()).Count());
        Assert.Equal(2, (await theirs.GetAllAsync()).Count());

        await mine.UpdateAsync(new UpdateCurrencyDto { CurrencyCode = "USD", CurrencyName = "Greenback", IsActive = false });
        await mine.CreateAsync(new CreateCurrencyDto { CurrencyCode = "EUR", CurrencyName = "Euro", Symbol = "€" });

        var theirUsd = await theirs.GetByIdAsync("USD");
        Assert.Equal("US Dollar", theirUsd!.CurrencyName);
        Assert.True(theirUsd.IsActive);
        Assert.False(await theirs.ExistsAsync("EUR"));
        Assert.Equal("US Dollar", (await db.Currencies.SingleAsync(c => c.CurrencyCode == "USD")).CurrencyName); // master untouched

        // The company comes from the session, not the request; the other company can't see the rate.
        var rate = await myRates.CreateAsync(new CreateExchangeRateDto { TenantId = other, FromCurrency = "EUR", ToCurrency = "PKR", Rate = 300m, EffectiveDate = DateTime.UtcNow.Date });
        Assert.Equal(Tenant, rate.TenantId);
        Assert.Empty(await theirRates.GetAllAsync());
        Assert.Null(await theirRates.GetByIdAsync(rate.Id));
        Assert.False(await theirRates.DeleteAsync(rate.Id));

        // Rates need currencies that are active in your own list.
        await Assert.ThrowsAsync<ValidationException>(() => myRates.CreateAsync(new CreateExchangeRateDto { FromCurrency = "USD", ToCurrency = "PKR", Rate = 280m, EffectiveDate = DateTime.UtcNow.Date }));
        // The base currency stays in the list and can't be removed; a currency with rates can't be removed either.
        await Assert.ThrowsAsync<ValidationException>(() => mine.DeleteAsync("PKR"));
        await Assert.ThrowsAsync<ValidationException>(() => mine.DeleteAsync("EUR"));
    }
}
