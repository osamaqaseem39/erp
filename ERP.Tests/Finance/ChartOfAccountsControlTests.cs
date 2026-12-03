using ERP.Application.Finance;
using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Finance;

/// <summary>Auto codes, normal balance, control accounts, delete guard, reorder and GL summary.</summary>
public class ChartOfAccountsControlTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    private static ERPDbContext Db() => new(new DbContextOptionsBuilder<ERPDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static AccountingService Svc(ERPDbContext db) =>
        new(new ApplicationJournalRepositoryAdapter(db), new ApplicationChartOfAccountRepositoryAdapter(db), db);

    private static Task<Guid> Add(AccountingService svc, string name, string type, Guid? parent = null, string? code = null,
        bool postable = true, string? control = null, string? normal = null) =>
        svc.AddChartOfAccountAsync(new CreateChartOfAccountDto
        {
            AccountCode = code ?? "", AccountName = name, AccountType = type, ParentAccountId = parent,
            IsPostingAllowed = postable, ControlType = control, NormalBalance = normal,
        }, Tenant, User);

    [Fact]
    public async Task Blank_Code_Is_Generated_From_Parent_And_Never_Reused()
    {
        await using var db = Db();
        var svc = Svc(db);
        var assets = await Add(svc, "Assets", "Asset", code: "1000", postable: false);
        var a1 = await Add(svc, "Cash", "Asset", assets);
        var a2 = await Add(svc, "Bank", "Asset", assets);
        Assert.Equal("100001", (await svc.GetChartOfAccountByIdAsync(a1, Tenant))!.AccountCode);
        Assert.Equal("100002", (await svc.GetChartOfAccountByIdAsync(a2, Tenant))!.AccountCode);

        Assert.True(await svc.DeleteChartOfAccountAsync(a2, Tenant));
        var a3 = await Add(svc, "Stock", "Asset", assets);
        // Only never-used accounts can be deleted, so freeing their code is safe. Used accounts are
        // deactivated instead and keep their code, which is then skipped.
        Assert.Equal("100002", (await svc.GetChartOfAccountByIdAsync(a3, Tenant))!.AccountCode);

        var root = await Add(svc, "Liabilities", "Liability", postable: false);
        Assert.Equal("2000", (await svc.GetChartOfAccountByIdAsync(root, Tenant))!.AccountCode);
    }

    [Fact]
    public async Task Normal_Balance_Defaults_From_Type_And_Allows_Contra()
    {
        await using var db = Db();
        var svc = Svc(db);
        var exp = await Add(svc, "Rent", "Expense", code: "5001");
        var rev = await Add(svc, "Sales", "Revenue", code: "4001");
        var contra = await Add(svc, "Accumulated depreciation", "Asset", code: "1501", normal: "Credit");
        Assert.Equal("Debit", (await svc.GetChartOfAccountByIdAsync(exp, Tenant))!.NormalBalance);
        Assert.Equal("Credit", (await svc.GetChartOfAccountByIdAsync(rev, Tenant))!.NormalBalance);
        Assert.Equal("Credit", (await svc.GetChartOfAccountByIdAsync(contra, Tenant))!.NormalBalance);
        await Assert.ThrowsAsync<ERP.Shared.Exceptions.ValidationException>(() => Add(svc, "Bad", "Asset", code: "1999", control: "Nonsense"));
    }

    [Fact]
    public async Task Manual_Journals_Cannot_Touch_Control_Accounts()
    {
        await using var db = Db();
        var svc = Svc(db);
        var ar = await Add(svc, "Accounts receivable", "Asset", code: "1200", control: "Receivables");
        var bank = await Add(svc, "Bank", "Asset", code: "1100", control: "Bank");
        var rent = await Add(svc, "Rent", "Expense", code: "5001");

        Assert.NotNull(await svc.CheckManualJournalAccountsAsync([rent, ar], Tenant));
        Assert.Null(await svc.CheckManualJournalAccountsAsync([rent], Tenant));
        // The cash/bank side of a payment voucher is allowed.
        Assert.Null(await svc.CheckManualJournalAccountsAsync([rent, bank], Tenant, bank));
    }

    [Fact]
    public async Task Delete_Check_Blocks_Children_And_Postings()
    {
        await using var db = Db();
        var svc = Svc(db);
        var parent = await Add(svc, "Assets", "Asset", code: "1000", postable: false);
        var cash = await Add(svc, "Cash", "Asset", parent);
        var check = await svc.CheckChartOfAccountDeleteAsync(parent, Tenant);
        Assert.False(check.CanDelete);
        Assert.Contains(check.Reasons, r => r.Contains("child"));

        db.JournalEntries.Add(new JournalEntry { Id = Guid.NewGuid(), EntryId = Guid.NewGuid(), JournalId = Guid.NewGuid(), TenantId = Tenant, AccountId = cash, Debit = 10 });
        await db.SaveChangesAsync();
        Assert.False((await svc.CheckChartOfAccountDeleteAsync(cash, Tenant)).CanDelete);
        Assert.False(await svc.DeleteChartOfAccountAsync(cash, Tenant));
    }

    [Fact]
    public async Task Reorder_Requires_Siblings_And_Sets_Order()
    {
        await using var db = Db();
        var svc = Svc(db);
        var p = await Add(svc, "Assets", "Asset", code: "1000", postable: false);
        var a = await Add(svc, "A", "Asset", p);
        var b = await Add(svc, "B", "Asset", p);
        var other = await Add(svc, "Liabilities", "Liability", postable: false);

        Assert.False(await svc.ReorderChartOfAccountsAsync(new ReorderChartOfAccountsDto { AccountIds = [a, other] }, Tenant, User));
        Assert.True(await svc.ReorderChartOfAccountsAsync(new ReorderChartOfAccountsDto { AccountIds = [b, a] }, Tenant, User));
        Assert.Equal(1, (await svc.GetChartOfAccountByIdAsync(b, Tenant))!.SortOrder);
        Assert.Equal(2, (await svc.GetChartOfAccountByIdAsync(a, Tenant))!.SortOrder);
    }

    [Fact]
    public async Task Gl_Summary_Rolls_Posted_Balances_Up_The_Tree()
    {
        await using var db = Db();
        var svc = Svc(db);
        var assets = await Add(svc, "Assets", "Asset", code: "1000", postable: false);
        var cash = await Add(svc, "Cash", "Asset", assets);
        var bank = await Add(svc, "Bank", "Asset", assets);
        var equity = await Add(svc, "Capital", "Equity", code: "3000");

        var posted = new Journal { Id = Guid.NewGuid(), TenantId = Tenant, JournalType = "Adjustment", Status = "Posted", JournalDate = DateTime.UtcNow.Date, JournalNumber = "J1" };
        posted.JournalId = posted.Id;
        var draft = new Journal { Id = Guid.NewGuid(), TenantId = Tenant, JournalType = "Adjustment", Status = "Draft", JournalDate = DateTime.UtcNow.Date, JournalNumber = "J2" };
        draft.JournalId = draft.Id;
        db.Journals.AddRange(posted, draft);
        JournalEntry E(Journal j, Guid acc, decimal dr, decimal cr) => new() { Id = Guid.NewGuid(), EntryId = Guid.NewGuid(), JournalId = j.JournalId, TenantId = Tenant, AccountId = acc, Debit = dr, Credit = cr };
        db.JournalEntries.AddRange(E(posted, cash, 100, 0), E(posted, bank, 50, 0), E(posted, equity, 0, 150), E(draft, cash, 999, 0));
        await db.SaveChangesAsync();

        var tree = (await svc.GetGlSummaryAsync(Tenant, null, null)).ToList();
        var a = tree.Single(n => n.AccountId == assets);
        Assert.Equal(150, a.Balance);
        Assert.Equal(2, a.Children.Count);
        Assert.Equal(150, tree.Single(n => n.AccountId == equity).Balance); // credit-normal, shown positive
    }
}
