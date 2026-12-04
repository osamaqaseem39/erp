using ERP.Application.Finance;
using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Finance;

/// <summary>
/// Reversing a journal marks the original "Reversed" and posts a mirror journal. Every ledger read must
/// count both, so the pair nets to zero (before the fix, only the mirror was counted).
/// </summary>
public class ReversalLedgerTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateTime Day = new(2026, 7, 10);

    private static async Task<(ERPDbContext Db, AccountingService Acc, Guid Cash, Guid Rent)> SeedAsync()
    {
        var db = TestFiscalYears.Open(new ERPDbContext(new DbContextOptionsBuilder<ERPDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options), Tenant);
        var cash = Guid.NewGuid();
        var rent = Guid.NewGuid();
        db.ChartOfAccounts.AddRange(
            new ChartOfAccount { Id = cash, AccountId = cash, TenantId = Tenant, AccountCode = "1111", AccountName = "Cash", AccountType = "Asset", IsPostingAllowed = true, IsActive = true },
            new ChartOfAccount { Id = rent, AccountId = rent, TenantId = Tenant, AccountCode = "5000", AccountName = "Rent", AccountType = "Expense", IsPostingAllowed = true, IsActive = true });
        await db.SaveChangesAsync();
        var acc = new AccountingService(new ApplicationJournalRepositoryAdapter(db), new ApplicationChartOfAccountRepositoryAdapter(db), db);
        return (db, acc, cash, rent);
    }

    private static async Task<Guid> PayRentAsync(AccountingService acc, Guid cash, Guid rent, decimal amount)
    {
        var id = await acc.AddJournalAsync(new JournalCreateDto
        {
            JournalType = "CashPayment", JournalDate = Day, CashOrBankAccountId = cash,
            DebitLines = [new CreateVoucherLineDto { AccountId = rent, Amount = amount }]
        }, Tenant, User);
        await acc.PostJournalAsync(id, Tenant, User);
        return id;
    }

    [Fact]
    public async Task Reversed_Journal_Nets_To_Zero_In_Every_Ledger_Report()
    {
        var (_, acc, cash, rent) = await SeedAsync();
        var reversed = await PayRentAsync(acc, cash, rent, 100m);
        await PayRentAsync(acc, cash, rent, 40m);
        Assert.NotEqual(Guid.Empty, await acc.ReverseJournalAsync(reversed, Tenant, User, "duplicate", Day));

        var tb = await acc.GetTrialBalanceAsync(Tenant, Day, Day);
        var rentTb = tb.Lines.Single(l => l.AccountCode == "5000");
        Assert.Equal(40m, rentTb.Debit - rentTb.Credit);
        var cashTb = tb.Lines.Single(l => l.AccountCode == "1111");
        Assert.Equal(-40m, cashTb.Debit - cashTb.Credit);

        var pl = await acc.GetProfitAndLossAsync(Tenant, Day, Day);
        Assert.Equal(40m, pl.TotalExpenses);

        var summary = (await acc.GetGlSummaryAsync(Tenant, Day, Day)).Single(n => n.AccountCode == "5000");
        Assert.Equal(40m, summary.Debit - summary.Credit);

        var ledger = await acc.GetAccountTransactionsAsync(rent, Tenant, Day, Day);
        Assert.Equal(40m, ledger!.ClosingBalance);
        Assert.Equal(3, ledger.Items.Count);   // original, its reversal, and the 40 payment
    }

    [Fact]
    public async Task Status_Filter_Still_Separates_Posted_From_Reversed()
    {
        var (db, acc, cash, rent) = await SeedAsync();
        var reversed = await PayRentAsync(acc, cash, rent, 100m);
        await acc.ReverseJournalAsync(reversed, Tenant, User, null, Day);
        var repo = new ApplicationJournalRepositoryAdapter(db);

        Assert.Single(await repo.GetAllAsync(Tenant, status: JournalStatuses.Reversed));
        Assert.Single(await repo.GetAllAsync(Tenant, status: JournalStatuses.Posted));   // the mirror only
        Assert.Equal(2, (await repo.GetAllAsync(Tenant, status: JournalStatuses.Ledger)).Count());
    }
}
