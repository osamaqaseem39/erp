using ERP.Application.Finance;
using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Finance;

/// <summary>Mappings checklist, validation of mapped accounts, and dated history.</summary>
public class AccountMappingTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    private static ERPDbContext Db() => new(new DbContextOptionsBuilder<ERPDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static AccountDefaultService Svc(ERPDbContext db) => new(db, new ApplicationChartOfAccountRepositoryAdapter(db));

    private static Guid Account(ERPDbContext db, string code, string type, string? control = null, Guid? parent = null, bool active = true)
    {
        var id = Guid.NewGuid();
        db.ChartOfAccounts.Add(new ChartOfAccount { Id = id, AccountId = id, TenantId = Tenant, AccountCode = code, AccountName = "A" + code, AccountType = type, ControlType = control, ParentAccountId = parent, IsActive = active });
        db.SaveChanges();
        return id;
    }

    private static UpsertAccountDefaultsDto One(string purpose, Guid account, DateTime? from = null) =>
        new() { Defaults = [new UpsertAccountDefaultDto { Purpose = purpose, AccountId = account, EffectiveFrom = from }] };

    [Fact]
    public async Task Checklist_Lists_Every_Purpose_And_Flags_Missing()
    {
        await using var db = Db();
        var sales = Account(db, "4100", "Revenue");
        await Svc(db).UpsertAsync(One(AccountPurposes.SalesRevenue, sales), Tenant, User);

        var list = await Svc(db).GetChecklistAsync(Tenant);
        Assert.Equal(AccountPurposes.All.Count, list.Count);
        Assert.Equal("Mapped", list.Single(x => x.Purpose == AccountPurposes.SalesRevenue).Status);
        Assert.Equal("Missing", list.Single(x => x.Purpose == AccountPurposes.Cash).Status);
        Assert.Equal("Sales revenue", list.Single(x => x.Purpose == AccountPurposes.SalesRevenue).Label);
    }

    [Fact]
    public async Task Rejects_Groups_Inactive_And_Wrong_Control_Accounts()
    {
        await using var db = Db();
        var group = Account(db, "1100", "Asset");
        Account(db, "1110", "Asset", parent: group);
        var inactive = Account(db, "4200", "Revenue", active: false);
        var ar = Account(db, "1130", "Asset", control: "Receivables");

        await Assert.ThrowsAsync<ValidationException>(() => Svc(db).UpsertAsync(One(AccountPurposes.Cash, group), Tenant, User));
        await Assert.ThrowsAsync<ValidationException>(() => Svc(db).UpsertAsync(One(AccountPurposes.SalesRevenue, inactive), Tenant, User));
        await Assert.ThrowsAsync<ValidationException>(() => Svc(db).UpsertAsync(One(AccountPurposes.SalesRevenue, ar), Tenant, User));
        await Svc(db).UpsertAsync(One(AccountPurposes.AccountsReceivable, ar), Tenant, User);
        Assert.Equal(1, await db.AccountDefaults.CountAsync());
    }

    [Fact]
    public async Task New_Effective_Date_Keeps_History_And_Deactivate_Reverts()
    {
        await using var db = Db();
        var a = Account(db, "4100", "Revenue");
        var b = Account(db, "4110", "Revenue");
        var svc = Svc(db);
        await svc.UpsertAsync(One(AccountPurposes.SalesRevenue, a), Tenant, User);
        await svc.UpsertAsync(One(AccountPurposes.SalesRevenue, b, new DateTime(2026, 1, 1)), Tenant, User);

        var now = (await svc.GetChecklistAsync(Tenant, new DateTime(2026, 6, 1))).Single(x => x.Purpose == AccountPurposes.SalesRevenue);
        Assert.Equal(b, now.AccountId);
        Assert.Equal(2, now.HistoryCount);
        var before = (await svc.GetChecklistAsync(Tenant, new DateTime(2025, 6, 1))).Single(x => x.Purpose == AccountPurposes.SalesRevenue);
        Assert.Equal(a, before.AccountId);

        Assert.True(await svc.DeactivateAsync(now.AccountDefaultId!.Value, Tenant, User));
        var after = (await svc.GetChecklistAsync(Tenant, new DateTime(2026, 6, 1))).Single(x => x.Purpose == AccountPurposes.SalesRevenue);
        Assert.Equal(a, after.AccountId);
    }
}
