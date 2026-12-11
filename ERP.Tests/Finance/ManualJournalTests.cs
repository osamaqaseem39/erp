using ERP.Application.Finance;
using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Finance;

/// <summary>Journal vouchers: validation, posting, edit in place, delete, narration and detail links.</summary>
public class ManualJournalTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateTime Day = new(2026, 3, 10);

    private static ERPDbContext Db() => TestFiscalYears.Open(new(new DbContextOptionsBuilder<ERPDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options), Tenant);

    private static (ManualJournalService Vouchers, AccountingService Accounting) Svc(ERPDbContext db)
    {
        var acc = new AccountingService(new ApplicationJournalRepositoryAdapter(db), new ApplicationChartOfAccountRepositoryAdapter(db), db);
        return (new ManualJournalService(db, acc), acc);
    }

    private static Guid Acc(ERPDbContext db, string code, string? control = null)
    {
        var id = Guid.NewGuid();
        db.ChartOfAccounts.Add(new ChartOfAccount { Id = id, AccountId = id, TenantId = Tenant, AccountCode = code, AccountName = "A" + code, AccountType = "Expense", ControlType = control });
        db.SaveChanges();
        return id;
    }

    private static SaveJournalVoucherDto V(Guid dr, Guid cr, decimal a = 100, decimal b = 100, bool post = false, DateTime? date = null) => new()
    {
        Date = date ?? Day, Narration = "Accrue electricity", Post = post,
        Lines = [new() { AccountId = dr, Debit = a }, new() { AccountId = cr, Credit = b }],
    };

    [Fact]
    public async Task Rejects_Unbalanced_OneSided_And_Control_Lines()
    {
        await using var db = Db();
        var (v, _) = Svc(db);
        var a = Acc(db, "6100"); var b = Acc(db, "2104"); var ar = Acc(db, "1130", "Receivables");

        var unbalanced = await Assert.ThrowsAsync<ValidationException>(() => v.CreateAsync(V(a, b, 100, 90), Tenant, User));
        Assert.Contains("unbalanced", unbalanced.Message);
        var both = V(a, b); both.Lines[0].Credit = 5;
        await Assert.ThrowsAsync<ValidationException>(() => v.CreateAsync(both, Tenant, User));
        await Assert.ThrowsAsync<ValidationException>(() => v.CreateAsync(V(a, ar), Tenant, User));
        await Assert.ThrowsAsync<ValidationException>(() => v.CreateAsync(new SaveJournalVoucherDto { Date = Day, Lines = V(a, b).Lines }, Tenant, User));
        Assert.Equal(0, await db.Journals.CountAsync());
    }

    [Fact]
    public async Task Create_And_Post_In_One_Step_Then_Posted_Is_Final()
    {
        await using var db = Db();
        var (v, _) = Svc(db);
        var a = Acc(db, "6100"); var b = Acc(db, "2104"); var c = Acc(db, "2105");

        // FIN-003: a posted journal is corrected by reversal, never edited or deleted in place.
        var created = await v.CreateAsync(V(a, b, post: true), Tenant, User);
        Assert.Equal("Posted", created.Status);
        Assert.Equal("JV-0099-00001", created.JournalNumber);
        Assert.False(created.CanEdit);
        Assert.Equal(100, created.TotalDebit);
        await Assert.ThrowsAsync<ValidationException>(() => v.UpdateAsync(created.JournalId, V(a, c, 250, 250), Tenant, User));
        await Assert.ThrowsAsync<ValidationException>(() => v.DeleteAsync(created.JournalId, Tenant));
        Assert.Equal(100, (await v.GetAsync(created.JournalId, Tenant))!.TotalDebit);

        // A draft can still be edited and then posted; it carries a DRAFT- number until it gets
        // the next running journal number on posting (FIN-009).
        var draft = await v.CreateAsync(V(a, b), Tenant, User);
        Assert.True(draft.CanEdit);
        Assert.StartsWith("DRAFT-", draft.JournalNumber);
        var edited = await v.UpdateAsync(draft.JournalId, V(a, c, 250, 250, post: true), Tenant, User);
        Assert.Equal("JV-0099-00002", edited.JournalNumber); // test fiscal year runs 2000-2099; second posting
        Assert.Equal("Posted", edited.Status);
        Assert.Equal(250, edited.TotalCredit);
    }

    [Fact]
    public async Task Post_Outside_A_Fiscal_Year_Saves_Nothing()
    {
        await using var db = Db();
        var (v, _) = Svc(db);
        var a = Acc(db, "6100"); var b = Acc(db, "2104");

        // FIN-011: "Post" either posts or leaves nothing behind; no stray draft.
        var ex = await Assert.ThrowsAsync<ValidationException>(() => v.CreateAsync(V(a, b, post: true, date: new DateTime(1999, 6, 1)), Tenant, User));
        Assert.Contains("No fiscal year", ex.Message);
        Assert.Equal(0, await db.Journals.CountAsync());

        // Saving as a draft outside a fiscal year is still allowed.
        Assert.Equal("Draft", (await v.CreateAsync(V(a, b, date: new DateTime(1999, 6, 1)), Tenant, User)).Status);
    }

    [Fact]
    public async Task Posted_Journals_Are_Numbered_In_Sequence_Per_Fiscal_Year()
    {
        // FIN-009: JV-2526-00001... in FY 2025-26, restarting at 00001 in FY 2026-27 (July-June).
        await using var db = new ERPDbContext(new DbContextOptionsBuilder<ERPDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        foreach (var (name, start) in new[] { ("FY 2025-26", 2025), ("FY 2026-27", 2026) })
        {
            var id = Guid.NewGuid();
            db.FiscalYears.Add(new ERP.Domain.Core.FiscalYear { Id = id, FiscalYearId = id, TenantId = Tenant, Name = name,
                StartDate = new DateTime(start, 7, 1), EndDate = new DateTime(start + 1, 6, 30), Status = "Active", IsActive = true });
        }
        db.SaveChanges();
        var (v, acc) = Svc(db);
        var a = Acc(db, "6100"); var b = Acc(db, "2104");
        async Task<string> Post(DateTime d) => (await v.CreateAsync(V(a, b, post: true, date: d), Tenant, User)).JournalNumber;

        Assert.Equal("JV-2526-00001", await Post(new DateTime(2026, 6, 10)));
        Assert.Equal("JV-2526-00002", await Post(new DateTime(2026, 6, 30)));
        Assert.Equal("JV-2627-00001", await Post(new DateTime(2026, 7, 1)));
        // A late posting into last year continues last year's numbers; it doesn't restart or reuse this year's.
        Assert.Equal("JV-2526-00003", await Post(new DateTime(2026, 6, 15)));
        var current = await v.CreateAsync(V(a, b, post: true, date: new DateTime(2026, 8, 1)), Tenant, User);
        Assert.Equal("JV-2627-00002", current.JournalNumber);

        // A reversal is a posted journal too, so it takes the next number.
        await acc.ReverseJournalAsync(current.JournalId, Tenant, User, "wrong", new DateTime(2026, 8, 2));
        var detail = (await v.GetAsync(current.JournalId, Tenant))!;
        Assert.Equal("JV-2627-00003", detail.ReversedByJournalNumber);
        Assert.Equal(6, await db.Journals.Select(j => j.JournalNumber).Distinct().CountAsync());
    }

    [Fact]
    public async Task Same_Key_Returns_The_Same_Voucher()
    {
        await using var db = Db();
        var (v, _) = Svc(db);
        var a = Acc(db, "6100"); var b = Acc(db, "2104");
        var d1 = V(a, b); d1.IdempotencyKey = "k1";
        var d2 = V(a, b); d2.IdempotencyKey = "k1";
        Assert.Equal((await v.CreateAsync(d1, Tenant, User)).JournalId, (await v.CreateAsync(d2, Tenant, User)).JournalId);
        Assert.Equal(1, await db.Journals.CountAsync());
    }

    [Fact]
    public async Task Closed_Period_Blocks_Edit_And_Delete()
    {
        await using var db = Db();
        var (v, _) = Svc(db);
        var a = Acc(db, "6100"); var b = Acc(db, "2104");
        var j = await v.CreateAsync(V(a, b), Tenant, User);
        await new AccountingPeriodService(db).LockMonthAsync(new PeriodLockDto { Year = 2026, Month = 3, Reason = "closed" }, Tenant, User);

        Assert.False((await v.GetAsync(j.JournalId, Tenant))!.CanEdit);
        await Assert.ThrowsAsync<PeriodClosedException>(() => v.UpdateAsync(j.JournalId, V(a, b, 5, 5), Tenant, User));
        await Assert.ThrowsAsync<PeriodClosedException>(() => v.DeleteAsync(j.JournalId, Tenant));
        // Narration can still be corrected.
        Assert.Equal("Fixed text", (await v.SetNarrationAsync(j.JournalId, "Fixed text", Tenant, User)).Narration);
    }

    [Fact]
    public async Task Document_Journals_Cannot_Be_Edited_And_Reversal_Links_Show()
    {
        await using var db = Db();
        var (v, acc) = Svc(db);
        var a = Acc(db, "6100"); var b = Acc(db, "2104");
        var j = await v.CreateAsync(V(a, b, post: true), Tenant, User);
        (await db.Journals.SingleAsync()).EntityReferenceTable = "Invoices";
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<ValidationException>(() => v.DeleteAsync(j.JournalId, Tenant));

        await acc.ReverseJournalAsync(j.JournalId, Tenant, User, "wrong", Day);
        var detail = (await v.GetAsync(j.JournalId, Tenant))!;
        Assert.Equal("Reversed", detail.Status);
        Assert.NotNull(detail.ReversedByJournalNumber);
        var rev = (await v.GetAsync(detail.ReversedByJournalId!.Value, Tenant))!;
        Assert.Equal(j.JournalNumber, rev.ReversesJournalNumber);
        Assert.False(rev.IsManual);
    }

    [Fact]
    public async Task Delete_Removes_A_Manual_Journal()
    {
        await using var db = Db();
        var (v, _) = Svc(db);
        var a = Acc(db, "6100"); var b = Acc(db, "2104");
        var j = await v.CreateAsync(V(a, b), Tenant, User);
        await v.DeleteAsync(j.JournalId, Tenant);
        Assert.Equal(0, await db.Journals.CountAsync());
        Assert.Equal(0, await db.JournalEntries.CountAsync());
    }
}
