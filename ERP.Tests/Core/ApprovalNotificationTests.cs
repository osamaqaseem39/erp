using ERP.Application.Core;
using ERP.Domain.Core;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Core;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Core;

/// <summary>QAAE §5: approvers hear when a step reaches them; requesters hear the outcome.</summary>
public class ApprovalNotificationTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Maker = Guid.NewGuid();
    private static readonly Guid HrA = Guid.NewGuid();
    private static readonly Guid HrB = Guid.NewGuid();
    private static readonly Guid Ceo = Guid.NewGuid();
    private static readonly Guid Stand = Guid.NewGuid();
    private static readonly Guid Inactive = Guid.NewGuid();
    private const string DocType = "hrm.test";

    private sealed class FakeEmail : ITenantEmailSender
    {
        public bool Configured { get; set; } = true;
        public List<(string to, string subject)> Sent { get; } = new();
        public Task<bool> TrySendAsync(Guid tenantId, string toEmail, string subject, string bodyText, CancellationToken ct = default)
        {
            if (!Configured) return Task.FromResult(false);
            Sent.Add((toEmail, subject));
            return Task.FromResult(true);
        }
        public Task<bool> TrySendWithAttachmentAsync(Guid tenantId, string toEmail, string subject, string bodyText, byte[]? a, string? n, string? t, CancellationToken ct = default)
            => TrySendAsync(tenantId, toEmail, subject, bodyText, ct);
    }

    private static async Task<(ERPDbContext db, ApprovalEngine engine)> SetupAsync()
    {
        var db = new ERPDbContext(new DbContextOptionsBuilder<ERPDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var hr = new Role { Id = Guid.NewGuid(), TenantId = Tenant, Name = "HR Manager", RoleName = "HR Manager" };
        db.Roles.Add(hr);
        foreach (var u in new[] { Maker, HrA, HrB, Ceo, Stand, Inactive })
            db.Users.Add(new User { Id = u, TenantId = Tenant, Username = u.ToString("N"), Email = $"{u:N}@x.test", PrimaryEmail = $"{u:N}@x.test",
                FirstName = "T", LastName = "U", FullName = "T U", PasswordSalt = "s", IsActive = u != Inactive });
        db.UserRoles.AddRange(
            new UserRole { TenantId = Tenant, UserId = HrA, RoleId = hr.Id },
            new UserRole { TenantId = Tenant, UserId = HrB, RoleId = hr.Id },
            new UserRole { TenantId = Tenant, UserId = Inactive, RoleId = hr.Id },
            new UserRole { TenantId = Tenant, UserId = Maker, RoleId = hr.Id }); // requester holds the role: never notified
        await db.SaveChangesAsync();
        var engine = new ApprovalEngine(db, Array.Empty<IApprovalCompletionHandler>());
        await engine.SaveWorkflowAsync(null, new SaveApprovalWorkflowDto
        {
            DocumentType = DocType, Name = "Test",
            Steps =
            {
                new() { Sequence = 1, Name = "HR review", ApproverType = "Role", ApproverRole = "HR Manager" },
                new() { Sequence = 2, Name = "CEO", ApproverType = "User", ApproverUserId = Ceo }
            }
        }, Tenant, Maker);
        return (db, engine);
    }

    private static SubmitApprovalDto Req() => new() { DocumentType = DocType, DocumentId = Guid.NewGuid(), Title = "Loan for E1", Amount = 5000m };

    private static List<UserNotification> For(ERPDbContext db, Guid user) => db.UserNotifications.Where(n => n.UserId == user).ToList();

    [Fact]
    public async Task Submit_NotifiesActiveRoleHolders_ButNotRequesterOrInactive()
    {
        var (db, engine) = await SetupAsync();
        await engine.SubmitAsync(Req(), Tenant, Maker);

        Assert.Single(For(db, HrA));
        Assert.Single(For(db, HrB));
        Assert.Empty(For(db, Maker));
        Assert.Empty(For(db, Inactive));
        Assert.Empty(For(db, Ceo)); // not their step yet
        var n = For(db, HrA)[0];
        Assert.Equal("ApprovalPending", n.Kind);
        Assert.Contains("step 1 of 2", n.Body);
    }

    [Fact]
    public async Task NextStep_NotifiesNamedApproverAndDelegate_FinalOutcome_NotifiesRequester()
    {
        var (db, engine) = await SetupAsync();
        await engine.CreateDelegationAsync(new CreateApprovalDelegationDto
        {
            ToUserId = Stand, StartsAt = DateTime.UtcNow.AddHours(-1), EndsAt = DateTime.UtcNow.AddDays(1)
        }, Tenant, Ceo);
        var r = await engine.SubmitAsync(Req(), Tenant, Maker);

        await engine.DecideAsync(r.Id, new ApprovalDecisionDto { Decision = "Approve" }, Tenant, HrA);
        Assert.Single(For(db, Ceo));
        Assert.Single(For(db, Stand));
        Assert.Empty(For(db, Maker));

        await engine.DecideAsync(r.Id, new ApprovalDecisionDto { Decision = "Approve" }, Tenant, Ceo);
        var done = Assert.Single(For(db, Maker));
        Assert.Equal("ApprovalApproved", done.Kind);
    }

    [Fact]
    public async Task RejectAndReturn_NotifyRequesterWithComments_ResubmitRenotifiesApprovers()
    {
        var (db, engine) = await SetupAsync();
        var r = await engine.SubmitAsync(Req(), Tenant, Maker);
        await engine.DecideAsync(r.Id, new ApprovalDecisionDto { Decision = "Return", Comments = "Attach payslip" }, Tenant, HrA);
        var ret = Assert.Single(For(db, Maker));
        Assert.Equal("ApprovalReturned", ret.Kind);
        Assert.Contains("Attach payslip", ret.Body);

        await engine.ResubmitAsync(r.Id, new ResubmitApprovalDto(), Tenant, Maker);
        Assert.Equal(2, For(db, HrA).Count);

        await engine.DecideAsync(r.Id, new ApprovalDecisionDto { Decision = "Reject", Comments = "Over limit" }, Tenant, HrB);
        Assert.Contains(For(db, Maker), n => n.Kind == "ApprovalRejected" && n.Body!.Contains("Over limit"));
    }

    [Fact]
    public async Task NoWorkflow_AnyStep_NoApproverNotifications_SummaryCountsInbox()
    {
        var (db, engine) = await SetupAsync();
        await engine.SubmitAsync(new SubmitApprovalDto { DocumentType = "hrm.other", DocumentId = Guid.NewGuid(), Title = "X" }, Tenant, Maker);
        Assert.Empty(db.UserNotifications.ToList());

        var svc = new UserNotificationService(db, engine);
        var s = await svc.SummaryAsync(Tenant, HrA);
        Assert.Equal(0, s.Unread);
        Assert.Equal(1, s.PendingApprovals);
    }

    [Fact]
    public async Task Service_ListReadAndEmailDispatch()
    {
        var (db, engine) = await SetupAsync();
        await engine.SubmitAsync(Req(), Tenant, Maker);
        await engine.SubmitAsync(Req(), Tenant, Maker);
        var email = new FakeEmail();
        var svc = new UserNotificationService(db, engine, email);

        Assert.Equal(2, (await svc.SummaryAsync(Tenant, HrA)).Unread);
        var list = await svc.ListAsync(Tenant, HrA);
        await svc.MarkReadAsync(list[0].Id, Tenant, HrA);
        Assert.Single(await svc.ListAsync(Tenant, HrA, unreadOnly: true));
        await Assert.ThrowsAsync<ERP.Shared.Exceptions.NotFoundException>(() => svc.MarkReadAsync(list[1].Id, Tenant, HrB));

        // 4 rows (2 per HR user); the read one is not emailed
        Assert.Equal(4, await svc.DispatchEmailsAsync());
        Assert.Equal(3, email.Sent.Count);
        Assert.Equal(1, db.UserNotifications.Count(n => n.EmailStatus == "Skipped"));
        Assert.Equal(0, await svc.DispatchEmailsAsync());

        Assert.Equal(1, await svc.MarkAllReadAsync(Tenant, HrA));
        Assert.Equal(0, (await svc.SummaryAsync(Tenant, HrA)).Unread);
    }
}
