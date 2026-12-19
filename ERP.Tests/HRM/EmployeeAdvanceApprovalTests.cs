using ERP.Application.Core;
using ERP.Application.HRM;
using ERP.Domain.Core;
using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Core;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.HRM;

/// <summary>Salary advances routed through QAAE (baseline MoM §5).</summary>
public class EmployeeAdvanceApprovalTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid HrClerk = Guid.NewGuid();
    private static readonly Guid Approver = Guid.NewGuid();
    private static readonly Guid EmployeeUser = Guid.NewGuid();
    private static readonly Guid EmployeeId = Guid.NewGuid();

    private static async Task<(ERPDbContext db, EmployeeAdvanceService svc, ApprovalEngine engine)> SetupAsync()
    {
        var db = new ERPDbContext(new DbContextOptionsBuilder<ERPDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Employees.Add(new Employee
        {
            Id = EmployeeId, TenantId = Tenant, EmployeeCode = "E-1", FirstName = "Ada", LastName = "Lovelace",
            WorkEmail = "ada@example.com", DateHired = new DateTime(2025, 1, 1), Status = "Active", IsActive = true
        });
        foreach (var u in new[] { HrClerk, Approver, EmployeeUser })
            db.Users.Add(new User { Id = u, TenantId = Tenant, Username = u.ToString("N"), Email = $"{u:N}@x.test", PrimaryEmail = $"{u:N}@x.test", FirstName = "T", LastName = "U", FullName = "T U", PasswordSalt = "s", EmployeeId = u == EmployeeUser ? EmployeeId : null });
        await db.SaveChangesAsync();
        var engine = new ApprovalEngine(db, new IApprovalCompletionHandler[] { new EmployeeAdvanceApprovalHandler(db) });
        return (db, new EmployeeAdvanceService(db, engine), engine);
    }

    private static Task<EmployeeAdvanceDto> RequestAsync(EmployeeAdvanceService svc, decimal amount = 50000) =>
        svc.DisburseAsync(new CreateEmployeeAdvanceDto { EmployeeId = EmployeeId, Amount = amount, Notes = "Medical" }, Tenant, HrClerk);

    [Fact]
    public async Task New_Advance_Waits_For_Approval_Then_Is_Disbursed()
    {
        var (_, svc, engine) = await SetupAsync();
        var adv = await RequestAsync(svc);
        Assert.Equal("PendingApproval", adv.Status);
        var req = await engine.GetLatestForDocumentAsync(EmployeeAdvanceService.AdvanceDocType, adv.Id, Tenant);
        Assert.Equal("Pending", req!.Status);
        Assert.Equal(50000, req.Amount);

        await Assert.ThrowsAsync<ConflictException>(() =>
            svc.RecoverAsync(adv.Id, new RecoverEmployeeAdvanceDto { Amount = 1000 }, Tenant, HrClerk));

        var approved = await svc.ApproveAsync(adv.Id, null, Tenant, Approver);
        Assert.Equal("Disbursed", approved.Status);
        var recovered = await svc.RecoverAsync(adv.Id, new RecoverEmployeeAdvanceDto { Amount = 10000 }, Tenant, HrClerk);
        Assert.Equal("PartiallyRecovered", recovered.Status);
    }

    [Fact]
    public async Task Requester_And_The_Employee_Cannot_Approve()
    {
        var (_, svc, _) = await SetupAsync();
        var adv = await RequestAsync(svc);
        await Assert.ThrowsAsync<ForbiddenException>(() => svc.ApproveAsync(adv.Id, null, Tenant, HrClerk));
        await Assert.ThrowsAsync<ForbiddenException>(() => svc.ApproveAsync(adv.Id, null, Tenant, EmployeeUser));
    }

    [Fact]
    public async Task Reject_Needs_Comments_And_Marks_Rejected()
    {
        var (_, svc, _) = await SetupAsync();
        var adv = await RequestAsync(svc);
        await Assert.ThrowsAsync<ValidationException>(() => svc.RejectAsync(adv.Id, null, Tenant, Approver));
        var rejected = await svc.RejectAsync(adv.Id, "Exceeds policy", Tenant, Approver);
        Assert.Equal("Rejected", rejected.Status);
        Assert.Contains("Exceeds policy", rejected.Notes);
    }

    [Fact]
    public async Task Small_Advance_Auto_Approved_Under_Workflow_Limit()
    {
        var (_, svc, engine) = await SetupAsync();
        await engine.SaveWorkflowAsync(null, new SaveApprovalWorkflowDto
        {
            DocumentType = EmployeeAdvanceService.AdvanceDocType, Name = "Advances", AutoApproveMaxAmount = 10000,
            Steps = { new ApprovalStepDto { Sequence = 1, Name = "Approver", ApproverType = "User", ApproverUserId = Approver } }
        }, Tenant, HrClerk);

        Assert.Equal("Disbursed", (await RequestAsync(svc, 5000)).Status);
        Assert.Equal("PendingApproval", (await RequestAsync(svc, 20000)).Status);
    }

    [Fact]
    public async Task Requester_Cancelling_Cancels_The_Advance()
    {
        var (_, svc, engine) = await SetupAsync();
        var adv = await RequestAsync(svc);
        var req = await engine.GetLatestForDocumentAsync(EmployeeAdvanceService.AdvanceDocType, adv.Id, Tenant);
        await engine.CancelAsync(req!.Id, "Not needed", Tenant, HrClerk);
        Assert.Equal("Cancelled", (await svc.GetAsync(adv.Id, Tenant))!.Status);
    }
}
