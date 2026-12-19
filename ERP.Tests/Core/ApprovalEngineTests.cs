using ERP.Application.Core;
using ERP.Domain.Core;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Core;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Core;

public class ApprovalEngineTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid OtherTenant = Guid.NewGuid();
    private static readonly Guid Maker = Guid.NewGuid();
    private static readonly Guid HrUser = Guid.NewGuid();
    private static readonly Guid FinanceUser = Guid.NewGuid();
    private static readonly Guid Ceo = Guid.NewGuid();
    private static readonly Guid Stand = Guid.NewGuid();
    private const string DocType = "hrm.salary-revision";

    private sealed class RecordingHandler : IApprovalCompletionHandler
    {
        public string DocumentType => DocType;
        public List<string> Calls { get; } = new();
        public bool Throw { get; set; }
        public Task OnApprovedAsync(ApprovalRequest r, Guid actor)
        {
            if (Throw) throw new ConflictException("stale");
            Calls.Add($"approved:{r.DocumentId}");
            return Task.CompletedTask;
        }
        public Task OnRejectedAsync(ApprovalRequest r, Guid actor, string? c) { Calls.Add($"rejected:{r.DocumentId}"); return Task.CompletedTask; }
    }

    private static async Task<(ERPDbContext db, ApprovalEngine engine, RecordingHandler handler)> SetupAsync()
    {
        var db = new ERPDbContext(new DbContextOptionsBuilder<ERPDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var hr = new Role { Id = Guid.NewGuid(), TenantId = Tenant, Name = "HR Manager", RoleName = "HR Manager" };
        var fin = new Role { Id = Guid.NewGuid(), TenantId = Tenant, Name = "Finance Manager", RoleName = "Finance Manager" };
        db.Roles.AddRange(hr, fin);
        foreach (var u in new[] { Maker, HrUser, FinanceUser, Ceo, Stand })
            db.Users.Add(new User { Id = u, TenantId = Tenant, Username = u.ToString("N"), Email = $"{u:N}@x.test", PrimaryEmail = $"{u:N}@x.test", FirstName = "T", LastName = "U", FullName = "T U", PasswordSalt = "s" });
        db.UserRoles.AddRange(
            new UserRole { TenantId = Tenant, UserId = HrUser, RoleId = hr.Id },
            new UserRole { TenantId = Tenant, UserId = FinanceUser, RoleId = fin.Id });
        await db.SaveChangesAsync();
        var handler = new RecordingHandler();
        return (db, new ApprovalEngine(db, new[] { handler }), handler);
    }

    /// <summary>MoM §5.4 example: HR → Finance → CEO, with the CEO step only above an amount.</summary>
    private static SaveApprovalWorkflowDto SalaryRevision(decimal? autoMax = null) => new()
    {
        DocumentType = DocType, Name = "Salary revision", AutoApproveMaxAmount = autoMax, StepDueHours = 24,
        Steps =
        {
            new() { Sequence = 1, Name = "HR review", ApproverType = "Role", ApproverRole = "HR Manager" },
            new() { Sequence = 2, Name = "Finance budget", ApproverType = "Role", ApproverRole = "Finance Manager" },
            new() { Sequence = 3, Name = "CEO approval", ApproverType = "User", ApproverUserId = Ceo, MinAmount = 50_000m }
        }
    };

    private static SubmitApprovalDto Req(decimal amount, Guid? doc = null) => new()
    {
        DocumentType = DocType, DocumentId = doc ?? Guid.NewGuid(), Title = "Raise for E1", Amount = amount
    };

    private static ApprovalDecisionDto Approve => new() { Decision = "Approve" };

    [Fact]
    public async Task SequentialSteps_ConditionalStep_HandlerRunsOnlyAtTheEnd()
    {
        var (db, engine, handler) = await SetupAsync();
        await engine.SaveWorkflowAsync(null, SalaryRevision(), Tenant, Maker);

        var small = await engine.SubmitAsync(Req(10_000m), Tenant, Maker);
        Assert.Equal(2, small.TotalSteps); // CEO step skipped below 50k
        var big = await engine.SubmitAsync(Req(80_000m), Tenant, Maker);
        Assert.Equal(3, big.TotalSteps);

        Assert.Equal(2, (await engine.InboxAsync(Tenant, HrUser)).Count);
        Assert.Empty(await engine.InboxAsync(Tenant, FinanceUser));
        await Assert.ThrowsAsync<ForbiddenException>(() => engine.DecideAsync(big.Id, Approve, Tenant, FinanceUser));

        await engine.DecideAsync(big.Id, Approve, Tenant, HrUser);
        Assert.Single(await engine.InboxAsync(Tenant, FinanceUser));
        await engine.DecideAsync(big.Id, Approve, Tenant, FinanceUser);
        Assert.Empty(handler.Calls);
        var done = await engine.DecideAsync(big.Id, new() { Decision = "Approve", Comments = "ok" }, Tenant, Ceo);

        Assert.Equal("Approved", done.Status);
        Assert.Equal(new[] { $"approved:{big.DocumentId}" }, handler.Calls);
        Assert.Equal(new[] { "Submitted", "Approved", "Approved", "Approved" }, done.History.Select(h => h.Action));
        Assert.Null(await engine.GetAsync(big.Id, OtherTenant));
    }

    [Fact]
    public async Task Governance_SelfApproval_MakerChecker_And_CommentsRequired()
    {
        var (db, engine, _) = await SetupAsync();
        await engine.SaveWorkflowAsync(null, new SaveApprovalWorkflowDto
        {
            DocumentType = DocType, Name = "Two HR",
            Steps = { new() { Sequence = 1, Name = "HR 1", ApproverType = "Role", ApproverRole = "HR Manager" },
                      new() { Sequence = 2, Name = "HR 2", ApproverType = "Role", ApproverRole = "HR Manager" } }
        }, Tenant, Maker);

        // HR user cannot approve their own request
        var own = await engine.SubmitAsync(Req(1m), Tenant, HrUser);
        await Assert.ThrowsAsync<ForbiddenException>(() => engine.DecideAsync(own.Id, Approve, Tenant, HrUser));
        Assert.Empty(await engine.InboxAsync(Tenant, HrUser));

        // same person cannot clear two steps
        var r = await engine.SubmitAsync(Req(1m), Tenant, Maker);
        await engine.DecideAsync(r.Id, Approve, Tenant, HrUser);
        await Assert.ThrowsAsync<ForbiddenException>(() => engine.DecideAsync(r.Id, Approve, Tenant, HrUser));

        await Assert.ThrowsAsync<ValidationException>(() => engine.DecideAsync(r.Id, new() { Decision = "Reject" }, Tenant, HrUser));
        await Assert.ThrowsAsync<ConflictException>(() => engine.SubmitAsync(Req(1m, r.DocumentId), Tenant, Maker));
    }

    [Fact]
    public async Task Delegation_ActsOnBehalf_AndIsRecorded()
    {
        var (db, engine, _) = await SetupAsync();
        await engine.SaveWorkflowAsync(null, SalaryRevision(), Tenant, Maker);
        var r = await engine.SubmitAsync(Req(1_000m), Tenant, Maker);

        Assert.Empty(await engine.InboxAsync(Tenant, Stand));
        await engine.CreateDelegationAsync(new CreateApprovalDelegationDto
        {
            ToUserId = Stand, StartsAt = DateTime.UtcNow.AddHours(-1), EndsAt = DateTime.UtcNow.AddDays(3), Reason = "Leave"
        }, Tenant, HrUser);

        Assert.Single(await engine.InboxAsync(Tenant, Stand));
        var after = await engine.DecideAsync(r.Id, Approve, Tenant, Stand);
        var act = after.History.Single(h => h.Action == "Approved");
        Assert.Equal(Stand, act.ActorUserId);
        Assert.Equal(HrUser, act.OnBehalfOfUserId);

        // the delegator can no longer clear a later step of the same request (maker-checker covers on-behalf approvals)
        db.UserRoles.Add(new UserRole { TenantId = Tenant, UserId = HrUser, RoleId = db.Roles.Single(x => x.RoleName == "Finance Manager").Id });
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<ForbiddenException>(() => engine.DecideAsync(r.Id, Approve, Tenant, HrUser));
    }

    [Fact]
    public async Task Return_Resubmit_RestartsRouting_WithNewAmount()
    {
        var (db, engine, handler) = await SetupAsync();
        await engine.SaveWorkflowAsync(null, SalaryRevision(), Tenant, Maker);
        var r = await engine.SubmitAsync(Req(10_000m), Tenant, Maker);
        await engine.DecideAsync(r.Id, Approve, Tenant, HrUser);
        var returned = await engine.DecideAsync(r.Id, new() { Decision = "Return", Comments = "Attach budget" }, Tenant, FinanceUser);
        Assert.Equal("Returned", returned.Status);

        await Assert.ThrowsAsync<ForbiddenException>(() => engine.ResubmitAsync(r.Id, new(), Tenant, HrUser));
        var again = await engine.ResubmitAsync(r.Id, new ResubmitApprovalDto { Amount = 60_000m, Comments = "Budget attached" }, Tenant, Maker);
        Assert.Equal("Pending", again.Status);
        Assert.Equal(0, again.CurrentStepIndex);
        Assert.Equal(3, again.TotalSteps); // material change → CEO step now applies

        // HR approved before the return; the new cycle lets them approve again
        await engine.DecideAsync(r.Id, Approve, Tenant, HrUser);
        var rejected = await engine.DecideAsync(r.Id, new() { Decision = "Reject", Comments = "No budget" }, Tenant, FinanceUser);
        Assert.Equal("Rejected", rejected.Status);
        Assert.Equal(new[] { $"rejected:{r.DocumentId}" }, handler.Calls);
    }

    [Fact]
    public async Task AutoApproval_ByWorkflowLimit_And_PreApprovedReason()
    {
        var (db, engine, handler) = await SetupAsync();
        await engine.SaveWorkflowAsync(null, SalaryRevision(autoMax: 5_000m), Tenant, Maker);

        var auto = await engine.SubmitAsync(Req(4_000m), Tenant, Maker);
        Assert.Equal("AutoApproved", auto.Status);
        Assert.Contains(auto.History, h => h.Action == "AutoApproved" && h.ActorUserId == null);
        Assert.Equal("Pending", (await engine.SubmitAsync(Req(6_000m), Tenant, Maker)).Status);

        var pre = Req(999_999m); pre.PreApprovedReason = "Scheme pre-authorized";
        Assert.Equal("AutoApproved", (await engine.SubmitAsync(pre, Tenant, Maker)).Status);
        Assert.Equal(2, handler.Calls.Count);
    }

    [Fact]
    public async Task NoWorkflow_DefaultsToAnyOtherUser()
    {
        var (db, engine, _) = await SetupAsync();
        var r = await engine.SubmitAsync(Req(1m), Tenant, Maker);
        Assert.Equal("Authorized approver", r.CurrentStepName);
        await Assert.ThrowsAsync<ForbiddenException>(() => engine.DecideAsync(r.Id, Approve, Tenant, Maker));
        Assert.Equal("Approved", (await engine.DecideAsync(r.Id, Approve, Tenant, Stand)).Status);
    }

    [Fact]
    public async Task WorkflowEdit_BumpsVersion_InProgressRequestKeepsItsSteps()
    {
        var (db, engine, _) = await SetupAsync();
        var wf = await engine.SaveWorkflowAsync(null, SalaryRevision(), Tenant, Maker);
        var r = await engine.SubmitAsync(Req(1_000m), Tenant, Maker);

        var single = new SaveApprovalWorkflowDto
        {
            DocumentType = DocType, Name = "Salary revision v2",
            Steps = { new() { Sequence = 1, Name = "CEO only", ApproverType = "User", ApproverUserId = Ceo } }
        };
        var v2 = await engine.SaveWorkflowAsync(wf.Id, single, Tenant, Maker);
        Assert.Equal(2, v2.Version);

        var current = (await engine.GetAsync(r.Id, Tenant))!;
        Assert.Equal(1, current.WorkflowVersion);
        Assert.Equal("HR review", current.CurrentStepName);
        Assert.Equal("CEO only", (await engine.SubmitAsync(Req(1m), Tenant, Maker)).CurrentStepName);
    }

    [Fact]
    public async Task HandlerFailure_LeavesRequestPending()
    {
        var (db, engine, handler) = await SetupAsync();
        var r = await engine.SubmitAsync(Req(1m), Tenant, Maker);
        handler.Throw = true;
        await Assert.ThrowsAsync<ConflictException>(() => engine.DecideAsync(r.Id, Approve, Tenant, Stand));
        handler.Throw = false;
        var after = (await engine.GetAsync(r.Id, Tenant))!;
        Assert.Equal("Pending", after.Status);
        Assert.DoesNotContain(after.History, h => h.Action == "Approved");
    }
}
