using ERP.Application.Finance;
using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Finance;

/// <summary>Financial statements balance; account transactions sub-account and sub-ledger options.</summary>
public class StatementsTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    private static ERPDbContext Db() => new(new DbContextOptionsBuilder<ERPDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static Guid Acc(ERPDbContext db, string code, string type, Guid? parent = null, string? normal = null, string? control = null)
    {
        var id = Guid.NewGuid();
        db.ChartOfAccounts.Add(new ChartOfAccount { Id = id, AccountId = id, TenantId = Tenant, AccountCode = code, AccountName = "A" + code, AccountType = type, ParentAccountId = parent, NormalBalance = normal, ControlType = control });
        db.SaveChanges();
        return id;
    }

    private static void Post(ERPDbContext db, DateTime date, Guid dr, Guid cr, decimal amt, string? table = null, string status = "Posted")
    {
        var id = Guid.NewGuid();
        db.Journals.Add(new Journal { Id = id, JournalId = id, TenantId = Tenant, JournalType = "Journal", Status = status, JournalDate = date, JournalNumber = "J" + id.ToString("N")[..6], EntityReferenceTable = table, EntityReferenceId = table == null ? null : Guid.NewGuid() });
        db.JournalEntries.Add(new JournalEntry { Id = Guid.NewGuid(), EntryId = Guid.NewGuid(), JournalId = id, TenantId = Tenant, AccountId = dr, Debit = amt });
        db.JournalEntries.Add(new JournalEntry { Id = Guid.NewGuid(), EntryId = Guid.NewGuid(), JournalId = id, TenantId = Tenant, AccountId = cr, Credit = amt });
        db.SaveChanges();
    }

    [Fact]
    public async Task Statements_Balance_With_Retained_Earnings_And_Contra_Accounts()
    {
        await using var db = Db();
        var assets = Acc(db, "1000", "Asset");
        var cash = Acc(db, "1100", "Asset", assets);
        var equipment = Acc(db, "1200", "Asset", assets);
        var accDep = Acc(db, "1290", "Asset", assets, normal: "Credit");
        var capital = Acc(db, "3100", "Equity");
        var loan = Acc(db, "2100", "Liability");
        var sales = Acc(db, "4100", "Revenue");
        var rent = Acc(db, "6100", "Expense");
        var dep = Acc(db, "6200", "Expense");

        Post(db, new DateTime(2025, 1, 5), cash, capital, 1000);
        Post(db, new DateTime(2025, 6, 1), cash, sales, 500);      // last year's profit
        Post(db, new DateTime(2025, 7, 1), rent, cash, 200);
        Post(db, new DateTime(2026, 2, 1), equipment, loan, 800);
        Post(db, new DateTime(2026, 3, 1), cash, sales, 300);
        Post(db, new DateTime(2026, 3, 31), dep, accDep, 50);
        Post(db, new DateTime(2026, 4, 1), cash, sales, 9999, status: "Draft");

        var r = await new LedgerReportService(db).GetStatementsAsync(Tenant, new DateTime(2026, 1, 1), new DateTime(2026, 12, 31));

        Assert.Equal(300, r.RetainedEarnings);
        Assert.Equal(250, r.ProfitForPeriod);
        Assert.Equal(1600 + 800 - 50, r.TotalAssets);
        Assert.Equal(800, r.TotalLiabilities);
        Assert.Equal(1000 + 300 + 250, r.TotalEquity);
        Assert.Equal(0, r.BalanceCheck);
        Assert.Equal(300, r.TotalIncome);
        Assert.Equal(50, r.TotalExpenses);
        Assert.Equal(r.TrialBalanceDebit, r.TrialBalanceCredit);
        Assert.Contains(r.TrialBalance, x => x.AccountId == accDep && x.Credit == 50);
    }

    [Fact]
    public async Task Transactions_Can_Exclude_Sub_Accounts_And_Filter_The_Subledger()
    {
        await using var db = Db();
        var ar = Acc(db, "1130", "Asset", control: "Receivables");
        var arDetail = Acc(db, "113001", "Asset", ar);
        var sales = Acc(db, "4100", "Revenue");
        Post(db, new DateTime(2026, 3, 1), ar, sales, 100, table: "Invoices");
        Post(db, new DateTime(2026, 3, 2), ar, sales, 30);
        Post(db, new DateTime(2026, 3, 3), arDetail, sales, 7);
        var svc = new AccountingService(new ApplicationJournalRepositoryAdapter(db), new ApplicationChartOfAccountRepositoryAdapter(db), db);

        var all = (await svc.GetAccountTransactionsAsync(ar, Tenant, null, null))!;
        Assert.Equal(3, all.Items.Count);
        Assert.True(all.IncludesSubAccounts);
        Assert.Equal(new[] { "Invoices" }, all.SubledgerKinds);
        Assert.Equal("A113001", all.Items.Single(i => i.Debit == 7).AccountName);

        var own = (await svc.GetAccountTransactionsAsync(ar, Tenant, null, null, includeSubAccounts: false))!;
        Assert.Equal(2, own.Items.Count);
        var unassigned = (await svc.GetAccountTransactionsAsync(ar, Tenant, null, null, includeSubAccounts: false, subledger: "unassigned"))!;
        Assert.Equal(30, Assert.Single(unassigned.Items).Debit);
        var invoices = (await svc.GetAccountTransactionsAsync(ar, Tenant, null, null, subledger: "Invoices"))!;
        Assert.Equal(100, Assert.Single(invoices.Items).Debit);
        Assert.Equal("A1130", Assert.Single((await svc.GetAccountTransactionsAsync(arDetail, Tenant, null, null))!.Path).AccountName);
    }
}
