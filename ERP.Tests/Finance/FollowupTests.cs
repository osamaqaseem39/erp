using ERP.Application.Finance;
using ERP.Domain.CRM;
using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Finance;

public class FollowupTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateTime Today = new(2026, 6, 30);

    private static ERPDbContext Db() => new(new DbContextOptionsBuilder<ERPDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static Customer AddCustomer(ERPDbContext db, string name)
    {
        var c = new Customer { TenantId = Tenant, CustomerCode = name[..3].ToUpperInvariant(), CustomerName = name, CompanyName = name };
        db.Customers.Add(c);
        return c;
    }

    private static void AddInvoice(ERPDbContext db, Customer c, string number, int daysOverdue, decimal balance,
        string status = "Issued", decimal? total = null)
    {
        var id = Guid.NewGuid();
        db.Invoices.Add(new Invoice
        {
            Id = id, InvoiceId = id, TenantId = Tenant, CustomerId = c.Id, InvoiceNumber = number,
            InvoiceDate = Today.AddDays(-daysOverdue - 30), DueDate = Today.AddDays(-daysOverdue),
            CurrencyCode = "USD", TotalAmount = total ?? balance, Balance = balance, Status = status
        });
    }

    [Fact]
    public async Task List_Uses_Default_Levels_And_Puts_Action_Needed_First()
    {
        await using var db = Db();
        var late = AddCustomer(db, "Late Ltd");
        var early = AddCustomer(db, "Early Co");
        var notDue = AddCustomer(db, "Future Inc");
        var paid = AddCustomer(db, "Paid Up");
        AddInvoice(db, late, "INV-1", 35, 500m);
        AddInvoice(db, late, "INV-2", 10, 250m, "PartiallyPaid", 400m);
        AddInvoice(db, early, "INV-3", 3, 100m);
        AddInvoice(db, notDue, "INV-4", -10, 900m);
        AddInvoice(db, paid, "INV-5", 90, 0m, "Paid");
        AddInvoice(db, paid, "INV-6", 90, 50m, "Draft");
        await db.SaveChangesAsync();

        var list = await new FollowupService(db).GetFollowupListAsync(Tenant, Today, false);

        Assert.Equal(3, list.Count);
        var first = list[0];
        Assert.Equal("Late Ltd", first.CustomerName);
        Assert.Equal("ActionNeeded", first.Status);
        Assert.Equal("Second reminder", first.DueLevel);
        Assert.Equal(35, first.MaxDaysOverdue);
        Assert.Equal(750m, first.TotalOverdue);
        Assert.Equal(2, first.OverdueInvoiceCount);

        var e = list.Single(s => s.CustomerName == "Early Co");
        Assert.Equal("Waiting", e.Status);       // 3 days: below the 7-day first level
        Assert.Null(e.DueLevel);
        var f = list.Single(s => s.CustomerName == "Future Inc");
        Assert.Equal("UpToDate", f.Status);
        Assert.Equal(900m, f.TotalDue);
        Assert.Equal(0m, f.TotalOverdue);

        var onlyAction = await new FollowupService(db).GetFollowupListAsync(Tenant, Today, true);
        Assert.Single(onlyAction);
    }

    [Fact]
    public async Task Recording_Clears_The_Level_Until_The_Next_One_Is_Reached()
    {
        await using var db = Db();
        var c = AddCustomer(db, "Acme");
        AddInvoice(db, c, "INV-9", 8, 300m);
        await db.SaveChangesAsync();
        var svc = new FollowupService(db);

        Assert.Equal("ActionNeeded", (await svc.GetFollowupListAsync(Tenant, Today, false))[0].Status);
        var id = await svc.RecordAsync(c.Id, new RecordFollowupDto { Note = "Emailed", FollowupDate = Today }, Tenant, User);
        Assert.NotEqual(Guid.Empty, id);

        var after = (await svc.GetFollowupListAsync(Tenant, Today, false))[0];
        Assert.Equal("Waiting", after.Status);
        Assert.Equal("First reminder", after.LastLevel);

        // 30 days overdue reaches the second level.
        var later = (await svc.GetFollowupListAsync(Tenant, Today.AddDays(22), false))[0];
        Assert.Equal("ActionNeeded", later.Status);
        Assert.Equal("Second reminder", later.DueLevel);
    }

    [Fact]
    public async Task Promise_Date_Holds_The_Customer_Until_It_Passes()
    {
        await using var db = Db();
        var c = AddCustomer(db, "Promise Co");
        AddInvoice(db, c, "INV-7", 40, 1_000m);
        await db.SaveChangesAsync();
        var svc = new FollowupService(db);

        await svc.RecordAsync(c.Id, new RecordFollowupDto
        {
            Note = "Will pay Friday", FollowupDate = Today, NextActionDate = Today.AddDays(5)
        }, Tenant, User);

        Assert.Equal("Waiting", (await svc.GetFollowupListAsync(Tenant, Today.AddDays(4), false))[0].Status);
        // Still at the 30-day level, but the promise was broken.
        Assert.Equal("ActionNeeded", (await svc.GetFollowupListAsync(Tenant, Today.AddDays(5), false))[0].Status);
    }

    [Fact]
    public async Task Record_Refuses_When_Nothing_Is_Overdue_Or_Next_Date_Not_Later()
    {
        await using var db = Db();
        var c = AddCustomer(db, "Fine Ltd");
        AddInvoice(db, c, "INV-8", -5, 100m);
        var d = AddCustomer(db, "Late Ltd");
        AddInvoice(db, d, "INV-10", 10, 100m);
        await db.SaveChangesAsync();
        var svc = new FollowupService(db);

        Assert.Equal(Guid.Empty, await svc.RecordAsync(c.Id, new RecordFollowupDto { FollowupDate = Today }, Tenant, User));
        Assert.Equal(Guid.Empty, await svc.RecordAsync(d.Id, new RecordFollowupDto
        {
            FollowupDate = Today, NextActionDate = Today
        }, Tenant, User));
        Assert.Equal(Guid.Empty, await svc.RecordAsync(d.Id, new RecordFollowupDto { FollowupDate = Today }, Guid.NewGuid(), User));
    }

    [Fact]
    public async Task Custom_Levels_Replace_Defaults_And_Fill_The_Message()
    {
        await using var db = Db();
        var c = AddCustomer(db, "Custom Co");
        AddInvoice(db, c, "INV-11", 15, 1_234.5m);
        AddInvoice(db, c, "INV-12", 2, 100m);
        await db.SaveChangesAsync();
        var svc = new FollowupService(db);

        Assert.NotEqual(Guid.Empty, await svc.CreateLevelAsync(new CreateFollowupLevelDto
        {
            Name = "Polite nudge", DaysOverdue = 1, MessageTemplate = "Hi {customer}: {amount} over {days} days on {invoices}."
        }, Tenant, User));
        Assert.Equal(Guid.Empty, await svc.CreateLevelAsync(new CreateFollowupLevelDto { Name = "Dup", DaysOverdue = 1 }, Tenant, User));

        var levels = await svc.GetLevelsAsync(Tenant);
        Assert.Single(levels);
        Assert.False(levels[0].IsDefault);

        var detail = await svc.GetCustomerAsync(c.Id, Tenant, Today);
        Assert.Equal("Polite nudge", detail!.DueLevel);
        Assert.Equal("Hi Custom Co: 1,334.50 over 15 days on INV-11, INV-12.", detail.SuggestedMessage);
        Assert.Equal(2, detail.OpenInvoices.Count);
        Assert.Equal("INV-11", detail.OpenInvoices[0].InvoiceNumber);
    }

    [Fact]
    public async Task Other_Tenants_Data_Is_Not_Visible()
    {
        await using var db = Db();
        var c = AddCustomer(db, "Mine");
        AddInvoice(db, c, "INV-13", 20, 100m);
        await db.SaveChangesAsync();
        var svc = new FollowupService(db);

        Assert.Empty(await svc.GetFollowupListAsync(Guid.NewGuid(), Today, false));
        Assert.Null(await svc.GetCustomerAsync(c.Id, Guid.NewGuid(), Today));
    }
}
