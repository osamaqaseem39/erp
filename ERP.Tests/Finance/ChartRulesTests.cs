using ERP.Application.Finance;
using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Finance;

/// <summary>Chart of accounts rules: parents, moves, type changes, control uniqueness and status changes.</summary>
public class ChartRulesTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    private static ERPDbContext Db() => new(new DbContextOptionsBuilder<ERPDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static AccountingService Svc(ERPDbContext db) =>
        new(new ApplicationJournalRepositoryAdapter(db), new ApplicationChartOfAccountRepositoryAdapter(db), db);

    private static Task<Guid> Add(AccountingService svc, string name, string type, Guid? parent = null, string? control = null) =>
        svc.AddChartOfAccountAsync(new CreateChartOfAccountDto { AccountName = name, AccountType = type, ParentAccountId = parent, ControlType = control, IsActive = true, IsPostingAllowed = true }, Tenant, User);

    private static void Posting(ERPDbContext db, Guid account)
    {
        var j = Guid.NewGuid();
        db.Journals.Add(new Journal { Id = j, JournalId = j, TenantId = Tenant, JournalType = "Journal", Status = "Posted", JournalDate = DateTime.UtcNow, JournalNumber = "J" + j.ToString("N")[..4] });
        db.JournalEntries.Add(new JournalEntry { Id = Guid.NewGuid(), EntryId = Guid.NewGuid(), JournalId = j, TenantId = Tenant, AccountId = account, Debit = 10 });
        db.SaveChanges();
    }

    [Fact]
    public async Task Parent_Must_Match_Type_Be_Active_And_Have_No_Postings()
    {
        await using var db = Db();
        var svc = Svc(db);
        var assets = await Add(svc, "Assets", "Asset");
        await Assert.ThrowsAsync<ValidationException>(() => Add(svc, "Rent", "Expense", assets));

        var used = await Add(svc, "Used", "Asset");
        Posting(db, used);
        await Assert.ThrowsAsync<ValidationException>(() => Add(svc, "Child", "Asset", used));

        var bank = await Add(svc, "Bank", "Asset", control: "Bank");
        Posting(db, bank);
        Assert.NotEqual(Guid.Empty, await Add(svc, "Main current account", "Asset", bank)); // detail ledger allowed

        await svc.SetChartOfAccountStatusAsync(assets, false, Tenant, User);
        await Assert.ThrowsAsync<ValidationException>(() => Add(svc, "Under inactive", "Asset", assets));
    }

    [Fact]
    public async Task Move_Prevents_Cycles_And_Type_Change_Needs_No_Postings()
    {
        await using var db = Db();
        var svc = Svc(db);
        var a = await Add(svc, "A", "Asset");
        var b = await Add(svc, "B", "Asset", a);
        var c = await Add(svc, "C", "Asset", b);
        await Assert.ThrowsAsync<ValidationException>(() => svc.UpdateChartOfAccountAsync(new UpdateChartOfAccountDto { AccountId = a, ParentAccountId = c }, Tenant, User));

        var other = await Add(svc, "Other", "Asset");
        Assert.Equal(b, await svc.UpdateChartOfAccountAsync(new UpdateChartOfAccountDto { AccountId = b, ParentAccountId = other }, Tenant, User));
        Assert.Equal(other, (await db.ChartOfAccounts.SingleAsync(x => x.AccountId == b)).ParentAccountId);

        var lone = await Add(svc, "Lone", "Asset");
        Posting(db, lone);
        await Assert.ThrowsAsync<ValidationException>(() => svc.UpdateChartOfAccountAsync(new UpdateChartOfAccountDto { AccountId = lone, AccountType = "Expense" }, Tenant, User));
        var code = (await db.ChartOfAccounts.SingleAsync(x => x.AccountId == lone)).AccountCode;
        await Assert.ThrowsAsync<ValidationException>(() => svc.UpdateChartOfAccountAsync(new UpdateChartOfAccountDto { AccountId = lone, AccountCode = code + "9" }, Tenant, User));
    }

    [Fact]
    public async Task One_Control_Account_Per_Type_And_Side()
    {
        await using var db = Db();
        var svc = Svc(db);
        await Add(svc, "Receivables", "Asset", control: "Receivables");
        await Assert.ThrowsAsync<ValidationException>(() => Add(svc, "Receivables 2", "Asset", control: "Receivables"));
        await Add(svc, "Bank 1", "Asset", control: "Bank");
        Assert.NotEqual(Guid.Empty, await Add(svc, "Bank 2", "Asset", control: "Bank"));
        await Add(svc, "Advances", "Asset", control: "Employees");
        Assert.NotEqual(Guid.Empty, await Add(svc, "Salaries payable", "Liability", control: "Employees"));
    }

    [Fact]
    public async Task Status_Changes_Respect_Children_Mappings_And_Parents()
    {
        await using var db = Db();
        var svc = Svc(db);
        var group = await Add(svc, "Group", "Revenue");
        var child = await Add(svc, "Sales", "Revenue", group);
        await Assert.ThrowsAsync<ValidationException>(() => svc.SetChartOfAccountStatusAsync(group, false, Tenant, User));

        db.AccountDefaults.Add(new AccountDefault { Id = Guid.NewGuid(), AccountDefaultId = Guid.NewGuid(), TenantId = Tenant, Purpose = "SalesRevenue", AccountId = child, IsActive = true });
        db.SaveChanges();
        await Assert.ThrowsAsync<ValidationException>(() => svc.SetChartOfAccountStatusAsync(child, false, Tenant, User));

        db.AccountDefaults.RemoveRange(db.AccountDefaults);
        db.SaveChanges();
        Assert.True(await svc.SetChartOfAccountStatusAsync(child, false, Tenant, User));
        Assert.True(await svc.SetChartOfAccountStatusAsync(group, false, Tenant, User));
        await Assert.ThrowsAsync<ValidationException>(() => svc.SetChartOfAccountStatusAsync(child, true, Tenant, User));
    }
}
