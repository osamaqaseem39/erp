using ERP.Application.Finance;
using ERP.Domain.Finance;
using ERP.Domain.Projects;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Finance;

public class AnalyticDistributionTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid Approver = Guid.NewGuid();
    private static readonly DateTime Day = new(2026, 7, 10);

    private sealed record Setup(ERPDbContext Db, AccountingService Acc, AnalyticService Analytics,
        Guid Cash, Guid Rent, Guid Sales, Guid Sales2, Guid Ops, Guid Admin, Guid Project);

    private static async Task<Setup> SeedAsync()
    {
        var db = TestFiscalYears.Open(new ERPDbContext(new DbContextOptionsBuilder<ERPDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options), Tenant);
        ChartOfAccount A(string code, string name, string type)
        {
            var id = Guid.NewGuid();
            return new ChartOfAccount
            {
                Id = id, AccountId = id, TenantId = Tenant, AccountCode = code, AccountName = name,
                AccountType = type, IsPostingAllowed = true, IsActive = true
            };
        }
        CostCenter C(string code, string name)
        {
            var id = Guid.NewGuid();
            return new CostCenter { Id = id, CostCenterId = id, TenantId = Tenant, CostCenterCode = code, CostCenterName = name };
        }
        var cash = A("1111", "Cash", "Asset");
        var rent = A("5000", "Rent", "Expense");
        var sales = A("4000", "Sales", "Revenue");
        var ops = C("OPS", "Operations");
        var admin = C("ADM", "Admin");
        var other = C("SAL", "Sales team");
        var project = new Project { TenantId = Tenant, ProjectCode = "P1", ProjectName = "Warehouse fit-out" };
        db.ChartOfAccounts.AddRange(cash, rent, sales);
        db.CostCenters.AddRange(ops, admin, other);
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        var acc = new AccountingService(new ApplicationJournalRepositoryAdapter(db), new ApplicationChartOfAccountRepositoryAdapter(db), db);
        return new Setup(db, acc, new AnalyticService(db), cash.AccountId, rent.AccountId, sales.AccountId,
            other.CostCenterId, ops.CostCenterId, admin.CostCenterId, project.Id);
    }

    private static async Task<Guid> PostAsync(Setup s, string type, CreateVoucherLineDto line)
    {
        var id = await s.Acc.AddJournalAsync(new JournalCreateDto
        {
            JournalType = type, JournalDate = Day, CashOrBankAccountId = s.Cash,
            DebitLines = type == "CashPayment" ? [line] : null,
            CreditLines = type == "CashReceipt" ? [line] : null,
        }, Tenant, User);
        Assert.NotEqual(Guid.Empty, id);
        await s.Acc.ApproveJournalAsync(id, Tenant, Approver);
        await s.Acc.PostJournalAsync(id, Tenant, Approver, allowPostWithoutApprove: false);
        return id;
    }

    [Fact]
    public async Task Split_Voucher_Line_Reports_Each_Share()
    {
        var s = await SeedAsync();
        await PostAsync(s, "CashPayment", new CreateVoucherLineDto
        {
            AccountId = s.Rent, Amount = 1_000m,
            AnalyticDistribution =
            [
                new() { Dimension = "CostCenter", TargetId = s.Ops, Percentage = 60 },
                new() { Dimension = "CostCenter", TargetId = s.Admin, Percentage = 40 },
                new() { Dimension = "Project", TargetId = s.Project, Percentage = 25 },
            ]
        });
        await PostAsync(s, "CashReceipt", new CreateVoucherLineDto
        {
            AccountId = s.Sales, Amount = 2_500m,
            AnalyticDistribution = [new() { Dimension = "CostCenter", TargetId = s.Ops, Percentage = 100 }]
        });

        var byCc = await s.Analytics.GetReportAsync(Tenant, "CostCenter", Day, Day);
        var ops = byCc.Single(r => r.Code == "OPS");
        Assert.Equal(2_500m, ops.Income);
        Assert.Equal(600m, ops.Expense);
        Assert.Equal(1_900m, ops.Net);
        var admin = byCc.Single(r => r.Code == "ADM");
        Assert.Equal(400m, admin.Expense);
        Assert.Equal(-400m, admin.Net);
        Assert.Equal(2, byCc.Count);       // cash lines carry no split

        var byProject = await s.Analytics.GetReportAsync(Tenant, "project", null, null);
        Assert.Equal(250m, Assert.Single(byProject).Expense);   // 25% allocated, rest unallocated

        var lines = await s.Analytics.GetLinesAsync(Tenant, "CostCenter", s.Ops, Day, Day);
        Assert.Equal(2, lines.Count);
        Assert.Contains(lines, l => l.AccountCode == "5000" && l.Percentage == 60 && l.Amount == 600m);
        Assert.Contains(lines, l => l.AccountCode == "4000" && l.Amount == -2_500m);
    }

    [Fact]
    public async Task Line_Without_Split_Counts_Fully_To_Its_Cost_Center()
    {
        var s = await SeedAsync();
        await PostAsync(s, "CashPayment", new CreateVoucherLineDto { AccountId = s.Rent, Amount = 300m, CostCenterId = s.Sales2 });

        var row = Assert.Single(await s.Analytics.GetReportAsync(Tenant, "CostCenter", null, null));
        Assert.Equal("SAL", row.Code);
        Assert.Equal(300m, row.Expense);
    }

    [Fact]
    public async Task Draft_Journals_Are_Left_Out_And_Reversal_Nets_To_Zero()
    {
        var s = await SeedAsync();
        var split = new List<AnalyticSplitDto> { new() { TargetId = s.Ops, Percentage = 50 }, new() { TargetId = s.Admin, Percentage = 50 } };
        var draft = await s.Acc.AddJournalAsync(new JournalCreateDto
        {
            JournalType = "CashPayment", JournalDate = Day, CashOrBankAccountId = s.Cash,
            DebitLines = [new CreateVoucherLineDto { AccountId = s.Rent, Amount = 50m, AnalyticDistribution = split }]
        }, Tenant, User);
        Assert.NotEqual(Guid.Empty, draft);
        Assert.Empty(await s.Analytics.GetReportAsync(Tenant, "CostCenter", null, null));

        var posted = await PostAsync(s, "CashPayment", new CreateVoucherLineDto { AccountId = s.Rent, Amount = 200m, AnalyticDistribution = split });
        Assert.Equal(100m, (await s.Analytics.GetReportAsync(Tenant, "CostCenter", null, null)).Single(r => r.Code == "OPS").Expense);

        Assert.NotEqual(Guid.Empty, await s.Acc.ReverseJournalAsync(posted, Tenant, Approver, "wrong month", Day));
        var after = await s.Analytics.GetReportAsync(Tenant, "CostCenter", null, null);
        Assert.All(after, r => Assert.Equal(0m, r.Expense));
        Assert.Equal(2, (await s.Analytics.GetLinesAsync(Tenant, "CostCenter", s.Ops, null, null)).Count); // original + reversal
    }

    [Fact]
    public async Task Journal_Shows_Its_Splits_With_Names()
    {
        var s = await SeedAsync();
        var id = await PostAsync(s, "CashPayment", new CreateVoucherLineDto
        {
            AccountId = s.Rent, Amount = 10m,
            AnalyticDistribution = [new() { TargetId = s.Ops, Percentage = 70 }, new() { TargetId = s.Admin, Percentage = 30 }]
        });

        var journal = await s.Acc.GetJournalByIdAsync(id, Tenant);
        var rentLine = journal!.JournalEntries!.Single(l => l.AccountId == s.Rent);
        Assert.Equal(2, rentLine.AnalyticDistribution!.Count);
        Assert.Equal("Operations", rentLine.AnalyticDistribution[0].TargetName);
        Assert.Null(journal.JournalEntries!.Single(l => l.AccountId == s.Cash).AnalyticDistribution);
    }

    [Theory]
    [InlineData("CostCenter", 60, 50)]   // over 100
    [InlineData("Department", 50, 0)]    // unknown dimension
    [InlineData("CostCenter", 0, 0)]     // zero share
    public async Task Bad_Splits_Are_Refused_Before_Anything_Is_Written(string dimension, int first, int second)
    {
        var s = await SeedAsync();
        var splits = new List<AnalyticSplitDto> { new() { Dimension = dimension, TargetId = s.Ops, Percentage = first } };
        if (second > 0) splits.Add(new() { Dimension = dimension, TargetId = s.Admin, Percentage = second });

        await Assert.ThrowsAsync<ValidationException>(() => s.Acc.AddJournalAsync(new JournalCreateDto
        {
            JournalType = "CashPayment", JournalDate = Day, CashOrBankAccountId = s.Cash,
            DebitLines = [new CreateVoucherLineDto { AccountId = s.Rent, Amount = 10m, AnalyticDistribution = splits }]
        }, Tenant, User));
        Assert.Empty(s.Db.Journals);
    }

    [Fact]
    public async Task Unknown_Or_Other_Tenant_Target_Is_Refused()
    {
        var s = await SeedAsync();
        var error = await AnalyticService.ValidateAsync(s.Db, Guid.NewGuid(),
            [new AnalyticSplitDto { TargetId = s.Ops, Percentage = 10 }]);
        Assert.NotNull(error);
        Assert.NotNull(await AnalyticService.ValidateAsync(s.Db, Tenant,
            [new AnalyticSplitDto { Dimension = "Project", TargetId = Guid.NewGuid(), Percentage = 10 }]));
        Assert.Null(await AnalyticService.ValidateAsync(s.Db, Tenant,
            [new AnalyticSplitDto { Dimension = "Project", TargetId = s.Project, Percentage = 10 }]));
    }

    [Fact]
    public async Task Line_Update_Replaces_Or_Clears_Splits()
    {
        var s = await SeedAsync();
        var journal = await s.Acc.AddJournalAsync(new JournalCreateDto { JournalType = "Adjustment", JournalDate = Day }, Tenant, User);
        var line = await s.Acc.AddJournalEntryAsync(new CreateJournalEntryDto
        {
            AccountId = s.Rent, Debit = 100m,
            AnalyticDistribution = [new() { TargetId = s.Ops, Percentage = 100 }]
        }, journal, Tenant, User);
        Assert.Equal(1, await s.Db.JournalEntryAnalytics.CountAsync(a => a.EntryId == line));

        await s.Acc.UpdateJournalEntryAsync(new UpdateJournalEntryDto
        {
            EntryId = line, AnalyticDistribution = [new() { TargetId = s.Admin, Percentage = 20 }, new() { TargetId = s.Ops, Percentage = 80 }]
        }, Tenant, User);
        Assert.Equal(2, await s.Db.JournalEntryAnalytics.CountAsync(a => a.EntryId == line));

        await s.Acc.UpdateJournalEntryAsync(new UpdateJournalEntryDto { EntryId = line, AnalyticDistribution = [] }, Tenant, User);
        Assert.Equal(0, await s.Db.JournalEntryAnalytics.CountAsync(a => a.EntryId == line));
    }
}
