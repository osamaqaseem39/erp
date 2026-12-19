using ERP.Application.Core;
using ERP.Application.Workplace;
using ERP.Domain.Core;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Core;
using ERP.Shared.DTOs.Workplace;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Workplace;

/// <summary>Questech baseline §9/§10: meeting → minutes → approval → tasks → review.</summary>
public class MeetingTaskTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Manager = Guid.NewGuid();
    private static readonly Guid Ali = Guid.NewGuid();
    private static readonly Guid Sara = Guid.NewGuid();
    private static readonly Guid Director = Guid.NewGuid();

    private sealed record World(ERPDbContext Db, MeetingService Meetings, WorkTaskService Tasks, ApprovalEngine Engine);

    private static async Task<World> SetupAsync()
    {
        var db = new ERPDbContext(new DbContextOptionsBuilder<ERPDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        foreach (var u in new[] { Manager, Ali, Sara, Director })
            db.Users.Add(new User { Id = u, TenantId = Tenant, Username = u.ToString("N"), Email = $"{u:N}@x.test", PrimaryEmail = $"{u:N}@x.test", FirstName = "T", LastName = "U", FullName = u == Ali ? "Ali" : "User", PasswordSalt = "s" });
        await db.SaveChangesAsync();
        var engine = new ApprovalEngine(db, new IApprovalCompletionHandler[] { new MinutesApprovalHandler(db) });
        return new World(db, new MeetingService(db, engine), new WorkTaskService(db), engine);
    }

    private static Task<MeetingDto> ScheduleAsync(World w) => w.Meetings.CreateAsync(new CreateMeetingDto
    {
        Title = "Q1 planning", Agenda = "Targets; hiring", ScheduledAt = DateTime.UtcNow.AddDays(1), DurationMinutes = 60,
        Location = "Board room", ParticipantUserIds = { Ali, Sara }
    }, Tenant, Manager);

    private static RecordMinutesDto Minutes() => new()
    {
        Minutes = "Agreed Q1 targets. Hiring two engineers.",
        AttendedUserIds = new() { Ali },
        ActionItems =
        {
            new() { Description = "Publish Q1 targets", AssigneeUserId = Ali, DueDate = DateTime.UtcNow.AddDays(7), Priority = "High" },
            new() { Description = "Open two engineer vacancies", AssigneeUserId = Sara, DueDate = DateTime.UtcNow.AddDays(14) }
        }
    };

    private static int Notes(World w, Guid user, string kind) => w.Db.UserNotifications.Count(n => n.UserId == user && n.Kind == kind);

    [Fact]
    public async Task Meeting_Invites_Minutes_Approval_GeneratesTasks()
    {
        var w = await SetupAsync();
        var m = await ScheduleAsync(w);
        Assert.Equal(3, m.ParticipantCount); // organizer + 2
        Assert.Equal(1, Notes(w, Ali, "MeetingInvite"));
        Assert.Equal(0, Notes(w, Manager, "MeetingInvite"));

        // Only the organizer records minutes.
        await Assert.ThrowsAsync<ForbiddenException>(() => w.Meetings.RecordMinutesAsync(m.Id, Minutes(), Tenant, Ali));
        m = await w.Meetings.RecordMinutesAsync(m.Id, Minutes(), Tenant, Manager);
        Assert.Equal("Held", m.Status);
        Assert.Equal(2, m.ActionItems.Count);
        Assert.True(m.Participants.Single(p => p.UserId == Ali).Attended);
        Assert.False(m.Participants.Single(p => p.UserId == Sara).Attended);

        m = await w.Meetings.SubmitMinutesAsync(m.Id, Tenant, Manager);
        Assert.Equal("MinutesPendingApproval", m.Status);
        Assert.Empty(w.Db.WorkTasks.ToList()); // nothing before approval

        // Organizer cannot approve their own minutes.
        await Assert.ThrowsAsync<ForbiddenException>(() => w.Meetings.ApproveMinutesAsync(m.Id, null, Tenant, Manager));
        m = await w.Meetings.ApproveMinutesAsync(m.Id, null, Tenant, Director);
        Assert.Equal("MinutesApproved", m.Status);
        Assert.All(m.ActionItems, a => Assert.NotNull(a.TaskId));

        var aliTasks = await w.Tasks.MineAsync(Tenant, Ali);
        var t = Assert.Single(aliTasks);
        Assert.Equal("Publish Q1 targets", t.Title);
        Assert.Equal("High", t.Priority);
        Assert.Equal(Manager, t.ReviewerUserId);
        Assert.Equal("Q1 planning", t.MeetingTitle);
        Assert.Equal(1, Notes(w, Ali, "TaskAssigned"));
        Assert.Equal(1, Notes(w, Ali, "MinutesApproved"));
    }

    [Fact]
    public async Task RejectedMinutes_BackToHeld_EditAndResubmit()
    {
        var w = await SetupAsync();
        var m = await ScheduleAsync(w);
        await w.Meetings.RecordMinutesAsync(m.Id, Minutes(), Tenant, Manager);
        await w.Meetings.SubmitMinutesAsync(m.Id, Tenant, Manager);
        m = await w.Meetings.RejectMinutesAsync(m.Id, new MeetingNoteDto { Comments = "Add owners for hiring" }, Tenant, Director);
        Assert.Equal("Held", m.Status);
        Assert.Empty(w.Db.WorkTasks.ToList());

        await w.Meetings.RecordMinutesAsync(m.Id, Minutes(), Tenant, Manager);
        m = await w.Meetings.SubmitMinutesAsync(m.Id, Tenant, Manager);
        Assert.Equal("MinutesPendingApproval", m.Status);
    }

    [Fact]
    public async Task ReturnedMinutes_CanBeEdited_AndResubmitted()
    {
        var w = await SetupAsync();
        var m = await ScheduleAsync(w);
        await w.Meetings.RecordMinutesAsync(m.Id, Minutes(), Tenant, Manager);
        await w.Meetings.SubmitMinutesAsync(m.Id, Tenant, Manager);
        await w.Engine.DecideByDocumentAsync(MeetingService.MinutesDocType, m.Id, new ApprovalDecisionDto { Decision = "Return", Comments = "Fix dates" }, Tenant, Director);

        var edited = Minutes();
        edited.ActionItems.RemoveAt(1);
        m = await w.Meetings.RecordMinutesAsync(m.Id, edited, Tenant, Manager);
        Assert.Equal("Held", m.Status);
        m = await w.Meetings.SubmitMinutesAsync(m.Id, Tenant, Manager);
        Assert.Equal("MinutesPendingApproval", m.Status);
        m = await w.Meetings.ApproveMinutesAsync(m.Id, null, Tenant, Director);
        Assert.Single(w.Db.WorkTasks.ToList());
    }

    [Fact]
    public async Task Task_Lifecycle_Start_Submit_Reopen_Accept()
    {
        var w = await SetupAsync();
        var t = await w.Tasks.CreateAsync(new CreateWorkTaskDto { Title = "Draft policy", AssigneeUserId = Ali, DueDate = DateTime.UtcNow.AddDays(3) }, Tenant, Manager);
        Assert.Equal("Open", t.Status);

        await Assert.ThrowsAsync<ForbiddenException>(() => w.Tasks.StartAsync(t.Id, Tenant, Sara));
        await w.Tasks.StartAsync(t.Id, Tenant, Ali);
        await Assert.ThrowsAsync<ValidationException>(() => w.Tasks.SubmitAsync(t.Id, new SubmitWorkTaskDto(), Tenant, Ali));
        t = await w.Tasks.SubmitAsync(t.Id, new SubmitWorkTaskDto { CompletionNote = "Shared draft v1" }, Tenant, Ali);
        Assert.Equal("InReview", t.Status);
        Assert.Single(await w.Tasks.MineAsync(Tenant, Manager, "review"));

        await Assert.ThrowsAsync<ForbiddenException>(() => w.Tasks.ReviewAsync(t.Id, new ReviewWorkTaskDto { Decision = "Accept" }, Tenant, Ali));
        t = await w.Tasks.ReviewAsync(t.Id, new ReviewWorkTaskDto { Decision = "Reopen", Comments = "Add leave section" }, Tenant, Manager);
        Assert.Equal("InProgress", t.Status);
        Assert.Equal(1, Notes(w, Ali, "TaskReopened"));

        await w.Tasks.SubmitAsync(t.Id, new SubmitWorkTaskDto { CompletionNote = "v2 with leave section" }, Tenant, Ali);
        await Assert.ThrowsAsync<ValidationException>(() => w.Tasks.ReviewAsync(t.Id, new ReviewWorkTaskDto { Decision = "Accept" }, Tenant, Manager));
        t = await w.Tasks.ReviewAsync(t.Id, new ReviewWorkTaskDto { Decision = "Accept", QualityRating = 4 }, Tenant, Manager);
        Assert.Equal("Done", t.Status);
        Assert.NotNull(t.CompletedAt);
        Assert.Contains(t.Comments, c => c.Text.Contains("Add leave section"));
        Assert.Empty(await w.Tasks.MineAsync(Tenant, Ali)); // closed tasks hidden by default
    }

    [Fact]
    public async Task Reassign_Comment_Overdue_And_SelfReviewed()
    {
        var w = await SetupAsync();
        var t = await w.Tasks.CreateAsync(new CreateWorkTaskDto { Title = "Book venue", AssigneeUserId = Ali, DueDate = DateTime.UtcNow.Date }, Tenant, Manager);
        t = await w.Tasks.ReassignAsync(t.Id, new ReassignWorkTaskDto { AssigneeUserId = Sara, Reason = "Ali on leave" }, Tenant, Manager);
        Assert.Equal(Sara, t.AssigneeUserId);
        Assert.Equal(1, Notes(w, Ali, "TaskReassigned"));

        await Assert.ThrowsAsync<ForbiddenException>(() => w.Tasks.CommentAsync(t.Id, new AddTaskCommentDto { Text = "hi" }, Tenant, Director));
        await w.Tasks.CommentAsync(t.Id, new AddTaskCommentDto { Text = "Hall B is free" }, Tenant, Sara);
        Assert.Equal(1, Notes(w, Manager, "TaskComment"));

        // Two days later: one overdue reminder to assignee and assigner, never repeated.
        Assert.Equal(1, await w.Tasks.NotifyOverdueAsync(DateTime.UtcNow.AddDays(2)));
        Assert.Equal(0, await w.Tasks.NotifyOverdueAsync(DateTime.UtcNow.AddDays(3)));
        Assert.Equal(1, Notes(w, Sara, "TaskOverdue"));
        Assert.Equal(1, Notes(w, Manager, "TaskOverdue"));

        var own = await w.Tasks.CreateAsync(new CreateWorkTaskDto { Title = "Own todo", AssigneeUserId = Manager }, Tenant, Manager);
        own = await w.Tasks.SubmitAsync(own.Id, new SubmitWorkTaskDto { CompletionNote = "done" }, Tenant, Manager);
        Assert.Equal("Done", own.Status);
    }
}
