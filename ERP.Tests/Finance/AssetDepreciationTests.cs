using ERP.Application.Finance;
using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Finance;

public class AssetDepreciationTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateTime Jan = new(2026, 1, 1);

    [Fact]
    public void StraightLine_Spreads_Cost_Less_Salvage_Evenly()
    {
        var plan = DepreciationCalculator.Schedule(12_000m, 2_000m, 10, "StraightLine", null, new DateTime(2026, 1, 20));
        Assert.Equal(10, plan.Count);
        Assert.All(plan, m => Assert.Equal(1_000m, m.Amount));
        Assert.Equal(new DateTime(2026, 1, 31), plan[0].PeriodEnd);
        Assert.Equal(2_000m, plan[^1].BookValue);
    }

    [Fact]
    public void StraightLine_Last_Month_Absorbs_Rounding()
    {
        var plan = DepreciationCalculator.Schedule(1_000m, 0m, 3, "StraightLine", null, Jan);
        Assert.Equal([333.33m, 333.33m, 333.34m], plan.Select(m => m.Amount));
        Assert.Equal(0m, plan[^1].BookValue);
    }

    [Fact]
    public void ReducingBalance_Charges_Less_Each_Month_And_Ends_At_Salvage()
    {
        // 24 months, rate 60%/yr = 5% a month of what is left above salvage.
        var plan = DepreciationCalculator.Schedule(10_000m, 1_000m, 24, "ReducingBalance", 60m, Jan);
        Assert.Equal(450m, plan[0].Amount);
        Assert.Equal(427.50m, plan[1].Amount);
        Assert.True(plan.Take(23).Zip(plan.Skip(1).Take(22)).All(p => p.First.Amount >= p.Second.Amount));
        Assert.Equal(1_000m, plan[^1].BookValue);
    }

    [Fact]
    public void ReducingBalance_Defaults_To_Double_Declining()
    {
        Assert.Equal(40m, DepreciationCalculator.EffectiveRate(null, 60));   // 5 years → 2/5 = 40%
        Assert.Equal(25m, DepreciationCalculator.EffectiveRate(25m, 60));
    }

    [Fact]
    public void ReducingThenStraight_Switches_When_Straight_Line_Is_Larger()
    {
        var reducing = DepreciationCalculator.Schedule(12_000m, 0m, 12, "ReducingBalance", 50m, Jan);
        var mixed = DepreciationCalculator.Schedule(12_000m, 0m, 12, "ReducingThenStraight", 50m, Jan);
        // 50%/yr on 12 months: reducing alone starts at 500, straight line on 12,000/12 = 1,000 wins.
        Assert.Equal(500m, reducing[0].Amount);
        Assert.Equal(1_000m, mixed[0].Amount);
        Assert.Equal(0m, mixed[^1].BookValue);
        Assert.Equal(12, mixed.Count);
    }

    [Theory]
    [InlineData("declining balance", "ReducingBalance")]
    [InlineData("degressive_then_linear", "StraightLine")]
    [InlineData("DecliningThenLinear", "ReducingThenStraight")]
    [InlineData(null, "StraightLine")]
    public void Normalize_Accepts_Common_Names(string? input, string expected) =>
        Assert.Equal(expected, DepreciationCalculator.Normalize(input));

    private static ERPDbContext Db() => TestFiscalYears.Open(new(new DbContextOptionsBuilder<ERPDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options), Tenant);

    private static FixedAssetService Svc(ERPDbContext db) =>
        new(db, new AccountingService(new ApplicationJournalRepositoryAdapter(db), new ApplicationChartOfAccountRepositoryAdapter(db), db));

    private static ChartOfAccount Account(string code, string name, string type)
    {
        var id = Guid.NewGuid();
        return new ChartOfAccount
        {
            Id = id, AccountId = id, TenantId = Tenant, AccountCode = code, AccountName = name,
            AccountType = type, IsPostingAllowed = true, IsActive = true
        };
    }

    [Fact]
    public async Task Service_Uses_Asset_Settings_And_Never_Goes_Below_Salvage()
    {
        await using var db = Db();
        var gl = Account("1500", "Fixed Assets", "Asset");
        db.ChartOfAccounts.Add(gl);
        await db.SaveChangesAsync();
        var svc = Svc(db);

        var id = await svc.AddAssetAsync(new CreateFixedAssetDto
        {
            AssetName = "Laptop", AssetType = "IT", GLAccountId = gl.AccountId,
            PurchasePrice = 1_300m, PurchaseDate = Jan,
            DepreciationMethod = "StraightLine", UsefulLifeMonths = 12, SalvageValue = 100m
        }, Tenant, User);
        Assert.NotEqual(Guid.Empty, id);

        Assert.Equal(100m, await svc.CalculateDepreciationAsync(id, Jan, new DateTime(2026, 1, 31), Tenant));
        Assert.Equal(1_200m, await svc.CalculateDepreciationAsync(id, Jan, new DateTime(2027, 12, 31), Tenant));

        Assert.True(await svc.PostDepreciationForPeriodAsync(Jan, new DateTime(2027, 12, 31), Tenant, User));
        var asset = await svc.GetAssetByIdAsync(id, Tenant);
        Assert.Equal(100m, asset!.BookValue);
        Assert.Equal(12, asset.UsefulLifeMonths);
        Assert.Equal(100m, asset.SalvageValue);
        Assert.False(await svc.PostDepreciationForPeriodAsync(new DateTime(2028, 1, 1), new DateTime(2028, 1, 31), Tenant, User));
    }

    [Fact]
    public async Task Service_Falls_Back_To_Category_Settings_And_Accounts()
    {
        await using var db = Db();
        var gl = Account("1500", "Fixed Assets", "Asset");
        var expense = Account("5710", "Vehicle Depreciation", "Expense");
        var accum = Account("1591", "Vehicle Accum Dep", "Asset");
        db.ChartOfAccounts.AddRange(gl, expense, accum);
        db.AssetCategories.Add(new AssetCategory
        {
            Id = Guid.NewGuid(), TenantId = Tenant, Code = "VEH", Name = "Vehicle",
            UsefulLifeMonths = 48, DepreciationMethod = "StraightLine",
            DepExpenseAccountId = expense.AccountId, AccumDepAccountId = accum.AccountId
        });
        await db.SaveChangesAsync();
        var svc = Svc(db);

        var id = await svc.AddAssetAsync(new CreateFixedAssetDto
        {
            AssetName = "Van", AssetType = "Vehicle", GLAccountId = gl.AccountId,
            PurchasePrice = 48_000m, PurchaseDate = Jan
        }, Tenant, User);

        Assert.Equal(48, (await svc.GetAssetByIdAsync(id, Tenant))!.UsefulLifeMonths);
        Assert.True(await svc.PostDepreciationForPeriodAsync(Jan, new DateTime(2026, 1, 31), Tenant, User));

        var dep = await db.DepreciationEntries.SingleAsync(d => d.AssetId == id);
        Assert.Equal(1_000m, dep.DepreciationAmount);
        var lines = await db.Journals.Include(j => j.JournalEntries)
            .Where(j => j.JournalId == dep.PostedJournalId).SelectMany(j => j.JournalEntries).ToListAsync();
        Assert.Contains(lines, l => l.AccountId == expense.AccountId && l.Debit == 1_000m);
        Assert.Contains(lines, l => l.AccountId == accum.AccountId && l.Credit == 1_000m);
    }

    [Fact]
    public async Task Rejects_Salvage_Not_Below_Cost_And_Bad_Life()
    {
        await using var db = Db();
        var gl = Account("1500", "Fixed Assets", "Asset");
        db.ChartOfAccounts.Add(gl);
        await db.SaveChangesAsync();
        var svc = Svc(db);
        CreateFixedAssetDto Dto() => new()
        {
            AssetName = "X", GLAccountId = gl.AccountId, PurchasePrice = 1_000m, PurchaseDate = Jan
        };

        var bad1 = Dto(); bad1.SalvageValue = 1_000m;
        var bad2 = Dto(); bad2.UsefulLifeMonths = 0;
        var bad3 = Dto(); bad3.DepreciationRate = 150m;
        Assert.Equal(Guid.Empty, await svc.AddAssetAsync(bad1, Tenant, User));
        Assert.Equal(Guid.Empty, await svc.AddAssetAsync(bad2, Tenant, User));
        Assert.Equal(Guid.Empty, await svc.AddAssetAsync(bad3, Tenant, User));
    }

    [Fact]
    public async Task Schedule_Marks_Posted_And_Planned_Months()
    {
        await using var db = Db();
        var gl = Account("1500", "Fixed Assets", "Asset");
        db.ChartOfAccounts.Add(gl);
        await db.SaveChangesAsync();
        var svc = Svc(db);
        var id = await svc.AddAssetAsync(new CreateFixedAssetDto
        {
            AssetName = "Press", GLAccountId = gl.AccountId, PurchasePrice = 600m, PurchaseDate = Jan,
            UsefulLifeMonths = 6
        }, Tenant, User);
        await svc.PostDepreciationForPeriodAsync(Jan, new DateTime(2026, 2, 28), Tenant, User);

        var schedule = await svc.GetDepreciationScheduleAsync(id, Tenant);
        var lines = (List<DepreciationScheduleLineDto>)schedule.GetType().GetProperty("Lines")!.GetValue(schedule)!;
        Assert.Equal(6, lines.Count);
        Assert.Equal(2, lines.Count(l => l.Status == "Posted"));
        Assert.Equal(0m, lines[^1].BookValue);
    }
}
