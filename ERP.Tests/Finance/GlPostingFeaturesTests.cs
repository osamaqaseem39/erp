using ERP.Application.Finance;
using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Finance;

/// <summary>Idempotent journals, account transactions, dated account defaults and the starter chart.</summary>
public class GlPostingFeaturesTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    private static ERPDbContext Db() => new(new DbContextOptionsBuilder<ERPDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static AccountingService Svc(ERPDbContext db) =>
        new(new ApplicationJournalRepositoryAdapter(db), new ApplicationChartOfAccountRepositoryAdapter(db), db);

    [Fact]
    public async Task Same_Idempotency_Key_Returns_The_First_Journal()
    {
        await using var db = Db();
        var svc = Svc(db);
        var dto = new JournalCreateDto { JournalType = "Adjustment", JournalDate = DateTime.UtcNow.Date, IdempotencyKey = "retry-1" };
        var first = await svc.AddJournalAsync(dto, Tenant, User);
        var second = await svc.AddJournalAsync(new JournalCreateDto { JournalType = "Adjustment", JournalDate = DateTime.UtcNow.Date, IdempotencyKey = "retry-1" }, Tenant, User);
        var other = await svc.AddJournalAsync(new JournalCreateDto { JournalType = "Adjustment", JournalDate = DateTime.UtcNow.Date }, Tenant, User);

        Assert.NotEqual(Guid.Empty, first);
        Assert.Equal(first, second);
        Assert.NotEqual(first, other);
        Assert.Equal(2, await db.Journals.CountAsync());
    }

    [Fact]
    public async Task Account_Transactions_Have_Opening_And_Running_Balance()
    {
        await using var db = Db();
        var svc = Svc(db);
        var cash = await svc.AddChartOfAccountAsync(new CreateChartOfAccountDto { AccountCode = "1110", AccountName = "Cash", AccountType = "Asset" }, Tenant, User);
        var day = new DateTime(2026, 6, 15);

        void Post(DateTime date, decimal dr, decimal cr, string no, string status = "Posted", string? source = null)
        {
            var j = new Journal { Id = Guid.NewGuid(), TenantId = Tenant, JournalType = "Adjustment", Status = status, JournalDate = date, JournalNumber = no, EntityReferenceTable = source, EntityReferenceId = source == null ? null : Guid.NewGuid() };
            j.JournalId = j.Id;
            db.Journals.Add(j);
            db.JournalEntries.Add(new JournalEntry { Id = Guid.NewGuid(), EntryId = Guid.NewGuid(), JournalId = j.JournalId, TenantId = Tenant, AccountId = cash, Debit = dr, Credit = cr });
        }
        Post(day.AddDays(-30), 500, 0, "J0");              // before the period → opening
        Post(day, 200, 0, "J1", source: "Invoices");
        Post(day.AddDays(1), 0, 50, "J2");
        Post(day.AddDays(2), 999, 0, "J3", status: "Draft"); // drafts are ignored
        await db.SaveChangesAsync();

        var r = (await svc.GetAccountTransactionsAsync(cash, Tenant, day, day.AddDays(10)))!;
        Assert.Equal(500, r.OpeningBalance);
        Assert.Equal(2, r.Items.Count);
        Assert.Equal(700, r.Items[0].Balance);
        Assert.Equal("Invoices", r.Items[0].SourceTable);
        Assert.Equal(650, r.Items[1].Balance);
        Assert.Equal(650, r.ClosingBalance);
    }

    [Fact]
    public async Task Dated_Defaults_Pick_The_Mapping_In_Force()
    {
        await using var db = Db();
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var c = Guid.NewGuid();
        AccountDefault D(Guid acc, DateTime? from) { var id = Guid.NewGuid(); return new() { Id = id, AccountDefaultId = id, TenantId = Tenant, Purpose = "SalesRevenue", AccountId = acc, EffectiveFrom = from }; }
        db.AccountDefaults.AddRange(D(a, null), D(b, new DateTime(2026, 1, 1)), D(c, new DateTime(2026, 7, 1)));
        await db.SaveChangesAsync();

        Assert.Equal(a, await db.AccountDefaults.ResolveAccountIdAsync("SalesRevenue", Tenant, new DateTime(2025, 12, 31)));
        Assert.Equal(b, await db.AccountDefaults.ResolveAccountIdAsync("SalesRevenue", Tenant, new DateTime(2026, 3, 1)));
        Assert.Equal(c, await db.AccountDefaults.ResolveAccountIdAsync("SalesRevenue", Tenant, new DateTime(2026, 8, 1)));
    }

    [Fact]
    public async Task Seed_Builds_A_Tree_With_Controls_And_Maps_Purposes()
    {
        await using var db = Db();
        var svc = Svc(db);
        var n = await svc.SeedDefaultChartOfAccountsAsync(Tenant, User);
        Assert.True(n > 40);
        var all = (await svc.GetAllChartOfAccountsAsync(Tenant)).ToList();
        var ar = all.Single(x => x.AccountCode == "1130");
        Assert.Equal("Receivables", ar.ControlType);
        Assert.Equal(3, ar.Level);
        Assert.Equal("Credit", all.Single(x => x.AccountCode == "1220").NormalBalance); // contra asset
        Assert.Equal(ar.AccountId, await db.AccountDefaults.ResolveAccountIdAsync(AccountPurposes.AccountsReceivable, Tenant));
        Assert.Equal(0, await svc.SeedDefaultChartOfAccountsAsync(Tenant, User)); // only seeds an empty chart
    }
}
