using ERP.Application.Core;
using ERP.Application.HRM;
using ERP.Domain.Core;
using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.HRM;

/// <summary>Resignation / separation (Questech HRMS §4): QAAE approval, clearance, completion, withdrawal.</summary>
public class SeparationTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Hr = Guid.NewGuid();
    private static readonly Guid Approver = Guid.NewGuid();
    private static readonly Guid EmployeeUser = Guid.NewGuid();
    private static readonly Guid EmployeeId = Guid.NewGuid();

    private static async Task<(ERPDbContext db, SeparationService svc)> SetupAsync()
    {
        var db = new ERPDbContext(new DbContextOptionsBuilder<ERPDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Employees.Add(new Employee
        {
            Id = EmployeeId, TenantId = Tenant, EmployeeCode = "E-9", FirstName = "Ada", LastName = "Lovelace", Status = "Active", IsActive = true
        });
        foreach (var u in new[] { Hr, Approver, EmployeeUser })
            db.Users.Add(new User { Id = u, TenantId = Tenant, Username = u.ToString("N"), Email = $"{u:N}@x.test", PrimaryEmail = $"{u:N}@x.test", FirstName = "T", LastName = "U", FullName = "T U", PasswordSalt = "s", EmployeeId = u == EmployeeUser ? EmployeeId : null });
        await db.SaveChangesAsync();
        var engine = new ApprovalEngine(db, new IApprovalCompletionHandler[] { new SeparationApprovalHandler(db) });
        return (db, new SeparationService(db, engine));
    }

    private static Task<EmployeeSeparationDto> ResignAsync(SeparationService svc, DateTime notice, DateTime? lwd = null) =>
        svc.RequestAsync(new CreateSeparationDto
        {
            EmployeeId = EmployeeId, SeparationType = "Resignation", NoticeDate = notice, NoticePeriodDays = 30, LastWorkingDay = lwd, Reason = "Higher studies"
        }, Tenant, EmployeeUser);

    [Fact]
    public async Task Resignation_Waits_For_Approval_And_Reports_Notice_Shortfall()
    {
        var (_, svc) = await SetupAsync();
        var notice = DateTime.UtcNow.Date.AddDays(-40);
        var sep = await ResignAsync(svc, notice, notice.AddDays(20));
        Assert.Equal("PendingApproval", sep.Status);
        Assert.Equal(10, sep.NoticeShortfallDays);
        await Assert.ThrowsAsync<ConflictException>(() => ResignAsync(svc, notice)); // one open separation
        // The employee filed it: they can't approve their own separation.
        await Assert.ThrowsAsync<ForbiddenException>(() => svc.ApproveAsync(sep.Id, null, Tenant, EmployeeUser));
    }

    [Fact]
    public async Task Approval_Creates_Clearance_And_Completion_Needs_It_All()
    {
        var (db, svc) = await SetupAsync();
        var notice = DateTime.UtcNow.Date.AddDays(-35);
        var sep = await ResignAsync(svc, notice);  // last day = notice + 30, already past
        var approved = await svc.ApproveAsync(sep.Id, null, Tenant, Approver);
        Assert.Equal("Approved", approved.Status);
        Assert.Equal(SeparationService.DefaultClearance.Length, approved.Clearance.Count);
        Assert.Equal(notice.AddDays(30), (await db.Employees.AsNoTracking().FirstAsync(e => e.Id == EmployeeId)).DateTerminated);

        await Assert.ThrowsAsync<ConflictException>(() => svc.CompleteAsync(sep.Id, new CompleteSeparationDto(), Tenant, Hr));
        foreach (var item in approved.Clearance)
            await svc.ClearItemAsync(sep.Id, new ClearSeparationItemDto { ItemId = item.Id, Status = item.Department == "IT" ? "NotApplicable" : "Cleared" }, Tenant, Hr);

        var done = await svc.CompleteAsync(sep.Id, new CompleteSeparationDto { EligibleForRehire = false, ExitInterviewNotes = "Good tenure" }, Tenant, Hr);
        Assert.Equal("Completed", done.Status);
        Assert.False(done.EligibleForRehire);
        Assert.Equal("Terminated", (await db.Employees.AsNoTracking().FirstAsync(e => e.Id == EmployeeId)).Status);
    }

    [Fact]
    public async Task Cannot_Complete_Before_Last_Working_Day()
    {
        var (_, svc) = await SetupAsync();
        var sep = await ResignAsync(svc, DateTime.UtcNow.Date);
        var approved = await svc.ApproveAsync(sep.Id, null, Tenant, Approver);
        foreach (var item in approved.Clearance)
            await svc.ClearItemAsync(sep.Id, new ClearSeparationItemDto { Department = item.Department }, Tenant, Hr);
        await Assert.ThrowsAsync<ConflictException>(() => svc.CompleteAsync(sep.Id, new CompleteSeparationDto(), Tenant, Hr));
    }

    [Fact]
    public async Task Withdrawal_Undoes_The_Termination_Date()
    {
        var (db, svc) = await SetupAsync();
        var sep = await ResignAsync(svc, DateTime.UtcNow.Date);
        await svc.ApproveAsync(sep.Id, null, Tenant, Approver);
        var withdrawn = await svc.WithdrawAsync(sep.Id, "Counter-offer accepted", Tenant, Hr);
        Assert.Equal("Withdrawn", withdrawn.Status);
        Assert.Null((await db.Employees.AsNoTracking().FirstAsync(e => e.Id == EmployeeId)).DateTerminated);

        // A pending one withdraws its approval request too.
        var again = await ResignAsync(svc, DateTime.UtcNow.Date);
        Assert.Equal("Withdrawn", (await svc.WithdrawAsync(again.Id, null, Tenant, EmployeeUser)).Status);
        // ...so a new resignation can be filed and rejected.
        var third = await ResignAsync(svc, DateTime.UtcNow.Date);
        Assert.Equal("Rejected", (await svc.RejectAsync(third.Id, "Needed for project", Tenant, Approver)).Status);
    }
}
