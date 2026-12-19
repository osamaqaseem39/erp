using ERP.Application.Workplace;
using ERP.Domain.Core;
using ERP.Domain.Workplace;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Workplace;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Workplace;

/// <summary>Questech baseline §10: transparent, auditable, reviewable task scoring that is fair to reassigned and blocked work.</summary>
public class TaskScoringTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Manager = Guid.NewGuid();
    private static readonly Guid Ali = Guid.NewGuid();
    private static readonly Guid Sara = Guid.NewGuid();

    private static async Task<(ERPDbContext db, WorkTaskService tasks, TaskScoreService scores)> SetupAsync()
    {
        var db = new ERPDbContext(new DbContextOptionsBuilder<ERPDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        foreach (var u in new[] { Manager, Ali, Sara })
            db.Users.Add(new User { Id = u, TenantId = Tenant, Username = u.ToString("N"), Email = $"{u:N}@x.test", PrimaryEmail = $"{u:N}@x.test", FirstName = "T", LastName = "U", FullName = "T U", PasswordSalt = "s" });
        await db.SaveChangesAsync();
        return (db, new WorkTaskService(db), new TaskScoreService(db));
    }

    private static WorkTask Task(DateTime created, DateTime? due, DateTime? assigned = null, int reopens = 0, string priority = "Medium") => new()
    {
        Id = Guid.NewGuid(), TenantId = Tenant, AssigneeUserId = Ali, Priority = priority, CreatedAt = created, DueDate = due,
        AssignedAt = assigned ?? created, ReopenCount = reopens
    };

    [Fact]
    public void Compute_OnTime_Late_Excused_Reopened()
    {
        var d0 = new DateTime(2026, 12, 1);
        var onTime = Task(d0, d0.AddDays(5)); onTime.SubmittedAt = d0.AddDays(5);
        var s = TaskScoring.Compute(onTime, 5, false, null, Manager, d0.AddDays(6));
        Assert.Equal(100m, s.Score);

        var late = Task(d0, d0.AddDays(5), reopens: 1); late.SubmittedAt = d0.AddDays(8);
        s = TaskScoring.Compute(late, 3, false, null, Manager, d0.AddDays(9));
        Assert.Equal(3, s.DaysLate);
        Assert.Equal(70m, s.Timeliness);
        Assert.Equal(60m, s.Quality);
        Assert.Equal(75m, s.FirstPass);
        Assert.Equal(67m, s.Score); // .4*70 + .4*60 + .2*75
        Assert.Contains("3 day(s) late", s.Explanation);

        s = TaskScoring.Compute(late, 3, true, "Vendor API outage", Manager, d0.AddDays(9));
        Assert.Equal(100m, s.Timeliness);
        Assert.Contains("Vendor API outage", s.Explanation);
        Assert.Throws<ValidationException>(() => TaskScoring.Compute(late, 3, true, " ", Manager, d0));
        Assert.Throws<ValidationException>(() => TaskScoring.Compute(late, 6, false, null, Manager, d0));
    }

    [Fact]
    public void ReassignedWork_GetsTheOriginalAllowance()
    {
        var d0 = new DateTime(2026, 12, 1);
        // 10-day task handed to Ali on day 9: he gets 10 days from then, not 1.
        var t = Task(d0, d0.AddDays(10), assigned: d0.AddDays(9));
        Assert.Equal(d0.AddDays(19), TaskScoring.EffectiveDue(t));
        t.SubmittedAt = d0.AddDays(15);
        var s = TaskScoring.Compute(t, 4, false, null, Manager, d0.AddDays(16));
        Assert.Equal(0, s.DaysLate);
        Assert.Contains("adjusted for reassignment", s.Explanation);
    }

    [Fact]
    public async Task Accept_Scores_Dispute_Revise_KeepsHistory_AndScorecard()
    {
        var (db, tasks, scores) = await SetupAsync();
        var t = await tasks.CreateAsync(new CreateWorkTaskDto { Title = "Ship report", AssigneeUserId = Ali, Priority = "Critical", DueDate = DateTime.UtcNow.AddDays(2) }, Tenant, Manager);
        await tasks.SubmitAsync(t.Id, new SubmitWorkTaskDto { CompletionNote = "Sent" }, Tenant, Ali);
        await tasks.ReviewAsync(t.Id, new ReviewWorkTaskDto { Decision = "Accept", QualityRating = 3 }, Tenant, Manager);

        var mine = Assert.Single(await scores.ListAsync(Tenant, Ali, null, null));
        Assert.Equal(84m, mine.Score); // 40 + 24 + 20
        Assert.Equal(4, mine.Weight);

        await Assert.ThrowsAsync<ForbiddenException>(() => scores.DisputeAsync(t.Id, new DisputeScoreDto { Note = "x" }, Tenant, Sara));
        await scores.DisputeAsync(t.Id, new DisputeScoreDto { Note = "Client praised it" }, Tenant, Ali);
        Assert.Equal(1, db.UserNotifications.Count(n => n.UserId == Manager && n.Kind == "ScoreDisputed"));

        await Assert.ThrowsAsync<ForbiddenException>(() => scores.ReviseAsync(t.Id, new ReviseScoreDto { QualityRating = 5, Reason = "x" }, Tenant, Ali));
        var revised = await scores.ReviseAsync(t.Id, new ReviseScoreDto { QualityRating = 5, Reason = "Client feedback" }, Tenant, Manager);
        Assert.Equal(100m, revised.Score);
        Assert.Contains("Revised from 84.0", revised.Explanation);
        Assert.Equal(2, (await scores.ListAsync(Tenant, Ali, null, null, includeSuperseded: true)).Count);
        Assert.Single(await scores.ListAsync(Tenant, Ali, null, null));

        var card = await scores.ScorecardAsync(Tenant, Ali, null, null);
        Assert.Equal(1, card.TasksScored);
        Assert.Equal(100m, card.AverageScore);
        Assert.Equal("Outstanding", card.Level);
        Assert.Contains("Critical delivery", card.Badges);
        Assert.Single(await scores.LeaderboardAsync(Tenant, null, null));
    }

    [Fact]
    public async Task Reassign_ResetsReopens_SelfReviewed_IsNotScored()
    {
        var (db, tasks, scores) = await SetupAsync();
        var t = await tasks.CreateAsync(new CreateWorkTaskDto { Title = "Fix", AssigneeUserId = Ali }, Tenant, Manager);
        await tasks.SubmitAsync(t.Id, new SubmitWorkTaskDto { CompletionNote = "v1" }, Tenant, Ali);
        await tasks.ReviewAsync(t.Id, new ReviewWorkTaskDto { Decision = "Reopen", Comments = "Wrong" }, Tenant, Manager);
        await tasks.ReassignAsync(t.Id, new ReassignWorkTaskDto { AssigneeUserId = Sara }, Tenant, Manager);
        await tasks.SubmitAsync(t.Id, new SubmitWorkTaskDto { CompletionNote = "v2" }, Tenant, Sara);
        await tasks.ReviewAsync(t.Id, new ReviewWorkTaskDto { Decision = "Accept", QualityRating = 5 }, Tenant, Manager);
        var s = Assert.Single(await scores.ListAsync(Tenant, Sara, null, null));
        Assert.Equal(0, s.Reopens);
        Assert.Empty(await scores.ListAsync(Tenant, Ali, null, null));

        var own = await tasks.CreateAsync(new CreateWorkTaskDto { Title = "Own", AssigneeUserId = Manager }, Tenant, Manager);
        await tasks.SubmitAsync(own.Id, new SubmitWorkTaskDto { CompletionNote = "done" }, Tenant, Manager);
        Assert.Empty(await scores.ListAsync(Tenant, Manager, null, null)); // unverified work is not scored
    }
}
