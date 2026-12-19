using ERP.Application.Core;
using ERP.Application.HRM;
using ERP.Domain.Core;
using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Infrastructure.Repositories.Adapters;
using ERP.Infrastructure.Repositories.HRM;
using ERP.Shared.DTOs.Core;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.HRM;

/// <summary>Leave requests routed through QAAE (baseline MoM §5).</summary>
public class LeaveApprovalEngineTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Requester = Guid.NewGuid();
    private static readonly Guid Manager = Guid.NewGuid();
    private static readonly Guid HrUser = Guid.NewGuid();
    private static readonly Guid EmployeeId = Guid.NewGuid();
    private static readonly Guid LeaveTypeId = Guid.NewGuid();

    private static async Task<(ERPDbContext db, LeaveService svc, ApprovalEngine engine)> SetupAsync()
    {
        var db = new ERPDbContext(new DbContextOptionsBuilder<ERPDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.LeaveTypes.Add(new LeaveType { Id = LeaveTypeId, TenantId = Tenant, Name = "Annual", Code = "ANNUAL", IsActive = true });
        db.Employees.Add(new Employee
        {
            Id = EmployeeId, TenantId = Tenant, EmployeeCode = "E-1", FirstName = "Ada", LastName = "Lovelace",
            WorkEmail = "ada@example.com", DateHired = new DateTime(2025, 1, 1), Status = "Active", IsActive = true
        });
        foreach (var u in new[] { Requester, Manager, HrUser })
            db.Users.Add(new User { Id = u, TenantId = Tenant, Username = u.ToString("N"), Email = $"{u:N}@x.test", PrimaryEmail = $"{u:N}@x.test", FirstName = "T", LastName = "U", FullName = "T U", PasswordSalt = "s", EmployeeId = u == Requester ? EmployeeId : null });
        var hr = new Role { TenantId = Tenant, RoleName = "HR" };
        db.Roles.Add(hr);
        db.UserRoles.Add(new UserRole { TenantId = Tenant, UserId = HrUser, RoleId = hr.Id });
        await db.SaveChangesAsync();
        var engine = new ApprovalEngine(db, new IApprovalCompletionHandler[] { new LeaveApprovalHandler(db) });
        var svc = new LeaveService(new LeaveRequestRepositoryAdapter(new LeaveRequestRepository(db)), engine);
        return (db, svc, engine);
    }

    private static Task<LeaveRequestDto> ApplyAsync(LeaveService svc, int days = 3) => svc.AddLeaveRequestAsync(new CreateLeaveRequestDto
    {
        TenantId = Tenant, EmployeeId = EmployeeId, LeaveTypeId = LeaveTypeId,
        StartDate = new DateTime(2027, 1, 4), EndDate = new DateTime(2027, 1, 4).AddDays(days - 1),
        DaysRequested = days, Reason = "Vacation", AppliedAt = DateTime.UtcNow
    }, Tenant, Requester);

    [Fact]
    public async Task Apply_Submits_To_Engine_And_Approve_Goes_Through_It()
    {
        var (db, svc, engine) = await SetupAsync();
        var leave = await ApplyAsync(svc);
        var req = await engine.GetLatestForDocumentAsync(LeaveService.LeaveDocType, leave.Id!.Value, Tenant);
        Assert.NotNull(req);
        Assert.Equal("Pending", req!.Status);
        Assert.Equal(3, req.Amount);

        var approved = await svc.ApproveLeaveAsync(new LeaveApprovalDto { LeaveRequestId = leave.Id.Value }, Tenant, Manager);
        Assert.Equal("Approved", approved.Status);
        Assert.Equal(Manager, approved.ApprovedBy);
        Assert.Equal("Approved", (await engine.GetAsync(req.Id, Tenant))!.Status);
    }

    [Fact]
    public async Task Requester_And_Employee_Cannot_Approve_Their_Own_Leave()
    {
        var (_, svc, _) = await SetupAsync();
        var leave = await ApplyAsync(svc);
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            svc.ApproveLeaveAsync(new LeaveApprovalDto { LeaveRequestId = leave.Id!.Value }, Tenant, Requester));
    }

    [Fact]
    public async Task Long_Leave_Needs_Hr_Step_From_Workflow()
    {
        var (_, svc, engine) = await SetupAsync();
        await engine.SaveWorkflowAsync(null, new SaveApprovalWorkflowDto
        {
            DocumentType = LeaveService.LeaveDocType, Name = "Leave",
            Steps =
            {
                new ApprovalStepDto { Sequence = 1, Name = "Manager", ApproverType = "User", ApproverUserId = Manager },
                new ApprovalStepDto { Sequence = 2, Name = "HR", ApproverType = "Role", ApproverRole = "HR", MinAmount = 5 }
            }
        }, Tenant, HrUser);

        var shortLeave = await ApplyAsync(svc, 2);
        Assert.Equal("Approved", (await svc.ApproveLeaveAsync(new LeaveApprovalDto { LeaveRequestId = shortLeave.Id!.Value }, Tenant, Manager)).Status);

        var longLeave = await ApplyAsync(svc, 7);
        var afterManager = await svc.ApproveLeaveAsync(new LeaveApprovalDto { LeaveRequestId = longLeave.Id!.Value }, Tenant, Manager);
        Assert.Equal("Pending", afterManager.Status);
        var afterHr = await svc.ApproveLeaveAsync(new LeaveApprovalDto { LeaveRequestId = longLeave.Id.Value }, Tenant, HrUser);
        Assert.Equal("Approved", afterHr.Status);
    }

    [Fact]
    public async Task Reject_Records_Reason_And_Cancel_Closes_Request()
    {
        var (_, svc, engine) = await SetupAsync();
        var a = await ApplyAsync(svc);
        var rejected = await svc.RejectLeaveAsync(new RejectLeaveRequestDto { LeaveRequestId = a.Id!.Value, Reason = "Busy period" }, Tenant, Manager);
        Assert.Equal("Rejected", rejected.Status);
        Assert.Equal("Busy period", rejected.RejectionReason);

        var b = await ApplyAsync(svc);
        var cancelled = await svc.CancelLeaveAsync(b.Id!.Value, "Plans changed", Tenant, HrUser);
        Assert.Equal("Cancelled", cancelled.Status);
        Assert.Equal("Cancelled", (await engine.GetLatestForDocumentAsync(LeaveService.LeaveDocType, b.Id.Value, Tenant))!.Status);
    }

    [Fact]
    public async Task Requester_Cancelling_In_Engine_Cancels_The_Leave()
    {
        var (db, svc, engine) = await SetupAsync();
        var leave = await ApplyAsync(svc);
        var req = await engine.GetLatestForDocumentAsync(LeaveService.LeaveDocType, leave.Id!.Value, Tenant);
        await engine.CancelAsync(req!.Id, "No longer needed", Tenant, Requester);
        Assert.Equal("Cancelled", (await svc.GetLeaveRequestByIdAsync(leave.Id.Value, Tenant))!.Status);
    }
}
