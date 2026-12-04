using ERP.Application.Finance;
using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.Abstractions;
using ERP.Shared.DTOs.Finance;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Finance;

/// <summary>Month locks, the closed-period guard, dated reversals, postable accounts and source links.</summary>
public class PeriodLockTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateTime March = new(2026, 3, 15);

    private static ERPDbContext Db() => TestFiscalYears.Open(new(new DbContextOptionsBuilder<ERPDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options), Tenant);

    private sealed class Caller(bool backdate) : IAuditContext
    {
        public Guid? UserId => User;
        public Guid? TenantId => Tenant;
        public string? IpAddress => null;
        public string? UserAgent => null;
        public bool IsSuperAdmin => false;
        public bool CanBackdate => backdate;
    }

    private static AccountingService Svc(ERPDbContext db, bool backdate = false) =>
        new(new ApplicationJournalRepositoryAdapter(db, caller: new Caller(backdate)), new ApplicationChartOfAccountRepositoryAdapter(db), db);

    private static async Task<(Guid Cash, Guid Sales)> Accounts(AccountingService svc)
    {
        var cash = await svc.AddChartOfAccountAsync(new CreateChartOfAccountDto { AccountCode = "1110", AccountName = "Cash", AccountType = "Asset" }, Tenant, User);
        var sales = await svc.AddChartOfAccountAsync(new CreateChartOfAccountDto { AccountCode = "4110", AccountName = "Sales", AccountType = "Revenue" }, Tenant, User);
        return (cash, sales);
    }

    private static Guid Draft(ERPDbContext db, Guid dr, Guid cr, DateTime date, decimal amount = 100, string? source = null, Guid? sourceId = null)
    {
        var id = Guid.NewGuid();
        db.Journals.Add(new Journal { Id = id, JournalId = id, TenantId = Tenant, JournalType = "Adjustment", Status = "Draft", JournalDate = date, JournalNumber = "J-" + id.ToString("N")[..6], TotalDebit = amount, TotalCredit = amount, EntityReferenceTable = source, EntityReferenceId = sourceId });
        db.JournalEntries.Add(new JournalEntry { Id = Guid.NewGuid(), EntryId = Guid.NewGuid(), JournalId = id, TenantId = Tenant, AccountId = dr, Debit = amount });
        db.JournalEntries.Add(new JournalEntry { Id = Guid.NewGuid(), EntryId = Guid.NewGuid(), JournalId = id, TenantId = Tenant, AccountId = cr, Credit = amount });
        db.SaveChanges();
        return id;
    }

    [Fact]
    public async Task Locking_A_Month_Creates_The_Period_And_Needs_A_Reason()
    {
        await using var db = Db();
        var periods = new AccountingPeriodService(db);
        await Assert.ThrowsAsync<ValidationException>(() => periods.LockMonthAsync(new PeriodLockDto { Year = 2026, Month = 3 }, Tenant, User));

        var row = await periods.LockMonthAsync(new PeriodLockDto { Year = 2026, Month = 3, Reason = "VAT filed" }, Tenant, User);
        Assert.Equal("Closed", row.Status);
        Assert.Equal("VAT filed", row.CloseReason);

        var year = await periods.GetYearAsync(2026, Tenant);
        Assert.Equal(12, year.Count);
        Assert.Equal(1, year.Count(m => m.Status == "Closed"));

        var reopened = await periods.UnlockMonthAsync(new PeriodLockDto { Year = 2026, Month = 3, Reason = "Late bill" }, Tenant, User);
        Assert.Equal("Open", reopened.Status);
    }

    [Fact]
    public async Task Posting_Into_A_Closed_Month_Fails_Unless_Backdating()
    {
        await using var db = Db();
        var (cash, sales) = await Accounts(Svc(db));
        await new AccountingPeriodService(db).LockMonthAsync(new PeriodLockDto { Year = 2026, Month = 3, Reason = "closed" }, Tenant, User);

        var blocked = Draft(db, cash, sales, March);
        await Assert.ThrowsAsync<PeriodClosedException>(() => Svc(db).PostJournalAsync(blocked, Tenant, User));

        var april = Draft(db, cash, sales, March.AddMonths(1));
        Assert.NotEqual(Guid.Empty, await Svc(db).PostJournalAsync(april, Tenant, User));

        Assert.NotEqual(Guid.Empty, await Svc(db, backdate: true).PostJournalAsync(blocked, Tenant, User));
        await Assert.ThrowsAsync<PeriodClosedException>(() => Svc(db).UnpostJournalAsync(blocked, Tenant, User));
    }

    [Fact]
    public async Task Reversal_Uses_The_Given_Date_And_Respects_Locks()
    {
        await using var db = Db();
        var svc = Svc(db);
        var (cash, sales) = await Accounts(svc);
        var j = Draft(db, cash, sales, March);
        Assert.NotEqual(Guid.Empty, await svc.PostJournalAsync(j, Tenant, User));

        await Assert.ThrowsAsync<ValidationException>(() => svc.ReverseJournalAsync(j, Tenant, User, "oops", March.AddDays(-1)));
        await new AccountingPeriodService(db).LockMonthAsync(new PeriodLockDto { Year = 2026, Month = 4, Reason = "closed" }, Tenant, User);
        await Assert.ThrowsAsync<PeriodClosedException>(() => svc.ReverseJournalAsync(j, Tenant, User, "oops", new DateTime(2026, 4, 2)));

        Assert.NotEqual(Guid.Empty, await svc.ReverseJournalAsync(j, Tenant, User, "oops", new DateTime(2026, 5, 2)));
        var rev = await db.Journals.SingleAsync(x => x.ReversedFromJournalId == j);
        Assert.Equal(new DateTime(2026, 5, 2), rev.JournalDate);
        Assert.Equal("Reversed", (await db.Journals.SingleAsync(x => x.JournalId == j)).Status);
    }

    [Fact]
    public async Task Groups_And_Inactive_Accounts_Cannot_Receive_Postings()
    {
        await using var db = Db();
        var svc = Svc(db);
        var (cash, sales) = await Accounts(svc);
        await svc.AddChartOfAccountAsync(new CreateChartOfAccountDto { AccountCode = "1111", AccountName = "Petty cash", AccountType = "Asset", ParentAccountId = cash }, Tenant, User);
        var toGroup = Draft(db, cash, sales, March);
        await Assert.ThrowsAsync<ValidationException>(() => svc.PostJournalAsync(toGroup, Tenant, User));

        var other = await svc.AddChartOfAccountAsync(new CreateChartOfAccountDto { AccountCode = "1120", AccountName = "Bank", AccountType = "Asset" }, Tenant, User);
        (await db.ChartOfAccounts.SingleAsync(a => a.AccountId == other)).IsActive = false;
        await db.SaveChangesAsync();
        var toInactive = Draft(db, other, sales, March);
        await Assert.ThrowsAsync<ValidationException>(() => svc.PostJournalAsync(toInactive, Tenant, User));
    }

    [Fact]
    public async Task For_Source_Finds_Document_Journals_And_Their_Reversals()
    {
        await using var db = Db();
        var svc = Svc(db);
        var (cash, sales) = await Accounts(svc);
        var invoice = Guid.NewGuid();
        var j = Draft(db, cash, sales, March, source: "Invoices", sourceId: invoice);
        Draft(db, cash, sales, March, source: "Invoices", sourceId: Guid.NewGuid());
        Assert.NotEqual(Guid.Empty, await svc.PostJournalAsync(j, Tenant, User));
        await svc.ReverseJournalAsync(j, Tenant, User, "void", March);

        var links = await svc.GetJournalsForSourceAsync("Invoices", invoice, Tenant);
        Assert.Equal(2, links.Count);
        Assert.Contains(links, l => l.ReversedFromJournalId == j);
    }

    [Fact]
    public void Missing_Mapping_Carries_The_Purpose()
    {
        var ex = new MissingMappingException("SalesRevenue");
        Assert.Equal("MISSING_MAPPING", ex.ErrorCode);
        Assert.Equal("SalesRevenue", ex.Purpose);
    }
}
