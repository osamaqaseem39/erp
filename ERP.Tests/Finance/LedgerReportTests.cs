using ERP.Application.Finance;
using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Finance;

/// <summary>GL journal list filters, control-account reconciliation and division profit.</summary>
public class LedgerReportTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTime Day = new(2026, 3, 10);

    private static ERPDbContext Db() => new(new DbContextOptionsBuilder<ERPDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static Guid Acc(ERPDbContext db, string code, string type, string? control = null)
    {
        var id = Guid.NewGuid();
        db.ChartOfAccounts.Add(new ChartOfAccount { Id = id, AccountId = id, TenantId = Tenant, AccountCode = code, AccountName = "A" + code, AccountType = type, ControlType = control });
        db.SaveChanges();
        return id;
    }

    private static Guid Post(ERPDbContext db, Guid dr, Guid cr, decimal amt, string no, string? table = null, Guid? cc = null, DateTime? date = null, string status = "Posted", string narration = "n")
    {
        var id = Guid.NewGuid();
        db.Journals.Add(new Journal { Id = id, JournalId = id, TenantId = Tenant, JournalType = "Journal", Status = status, JournalDate = date ?? Day, JournalNumber = no, Description = narration, EntityReferenceTable = table, EntityReferenceId = table == null ? null : Guid.NewGuid() });
        db.JournalEntries.Add(new JournalEntry { Id = Guid.NewGuid(), EntryId = Guid.NewGuid(), JournalId = id, TenantId = Tenant, AccountId = dr, Debit = amt, CostCenterId = cc });
        db.JournalEntries.Add(new JournalEntry { Id = Guid.NewGuid(), EntryId = Guid.NewGuid(), JournalId = id, TenantId = Tenant, AccountId = cr, Credit = amt, CostCenterId = cc });
        db.SaveChanges();
        return id;
    }

    [Fact]
    public async Task Journal_List_Filters_By_Period_Source_And_Search()
    {
        await using var db = Db();
        var cash = Acc(db, "1110", "Asset"); var sales = Acc(db, "4100", "Revenue");
        Post(db, cash, sales, 100, "JV-1", narration: "electricity");
        Post(db, cash, sales, 50, "INV-1", table: "Invoices");
        Post(db, cash, sales, 70, "JV-OLD", date: Day.AddMonths(-2));
        var svc = new LedgerReportService(db);

        var march = await svc.GetJournalsAsync(new LedgerJournalQuery { From = new DateTime(2026, 3, 1), To = new DateTime(2026, 3, 31) }, Tenant);
        Assert.Equal(2, march.TotalCount);
        Assert.Equal(150, march.TotalDebit);
        Assert.Equal(new[] { "Invoices", "Manual" }, march.Sources);

        var manual = await svc.GetJournalsAsync(new LedgerJournalQuery { From = new DateTime(2026, 3, 1), Source = "Manual" }, Tenant);
        Assert.Equal("JV-1", Assert.Single(manual.Items).JournalNumber);
        var search = await svc.GetJournalsAsync(new LedgerJournalQuery { Search = "electric" }, Tenant);
        Assert.Equal("JV-1", Assert.Single(search.Items).JournalNumber);
    }

    [Fact]
    public async Task Control_Account_Reconciles_Against_Open_Invoices()
    {
        await using var db = Db();
        var ar = Acc(db, "1130", "Asset", "Receivables"); var sales = Acc(db, "4100", "Revenue");
        var customer = Guid.NewGuid();
        db.Customers.Add(new ERP.Domain.CRM.Customer { Id = customer, TenantId = Tenant, CustomerName = "Acme" });
        db.Invoices.Add(new Invoice { Id = Guid.NewGuid(), TenantId = Tenant, CustomerId = customer, Status = "Issued", Balance = 300 });
        db.SaveChanges();
        Post(db, ar, sales, 300, "INV-1", table: "Invoices");
        var svc = new LedgerReportService(db);

        var card = (await svc.GetControlAccountsAsync(Tenant)).Single(c => c.ControlType == "Receivables");
        Assert.Equal(300, card.Balance);
        Assert.Equal("Acme", Assert.Single(card.Records).Name);
        Assert.True(card.Reconciled);

        Post(db, ar, sales, 25, "JV-2"); // posted straight to the control account
        card = (await svc.GetControlAccountsAsync(Tenant)).Single(c => c.ControlType == "Receivables");
        Assert.Equal(25, card.Unassigned);
        Assert.False(card.Reconciled);
        Assert.False((await svc.GetControlAccountsAsync(Tenant)).Single(c => c.ControlType == "Cash").HasSubledger);
    }

    [Fact]
    public async Task Divisions_Split_Profit_By_Cost_Centre()
    {
        await using var db = Db();
        var cash = Acc(db, "1110", "Asset"); var sales = Acc(db, "4100", "Revenue"); var rent = Acc(db, "6100", "Expense");
        var north = Guid.NewGuid();
        db.CostCenters.Add(new CostCenter { Id = north, CostCenterId = north, TenantId = Tenant, CostCenterName = "North", CostCenterCode = "N" });
        db.SaveChanges();
        Post(db, cash, sales, 1000, "S1", cc: north);
        Post(db, rent, cash, 400, "E1", cc: north);
        Post(db, cash, sales, 200, "S2");
        Post(db, cash, sales, 999, "D1", status: "Draft");

        var r = await new LedgerReportService(db).GetDivisionsAsync(Tenant, new DateTime(2026, 3, 1), new DateTime(2026, 3, 31));
        var n = r.Items.Single(i => i.Name == "North");
        Assert.Equal(1000, n.Revenue);
        Assert.Equal(400, n.Expenses);
        Assert.Equal(60m, n.MarginPercent);
        Assert.Equal(200, r.Items.Single(i => i.CostCenterId == null).Profit);
        Assert.Equal(800, r.Total.Profit);
    }
}
