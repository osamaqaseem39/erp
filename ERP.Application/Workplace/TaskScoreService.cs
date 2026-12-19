using ERP.Application.Core;
using ERP.Domain.Workplace;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Workplace;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Workplace;

/// <summary>
/// Task scoring (Questech baseline §10): every verified task gets a transparent score.
/// Score = 40% timeliness + 40% quality + 20% first-pass, each 0–100.
///   Timeliness: 100 − 10 per day late (0 floor); excused for external dependencies; reassigned work is measured
///   from when the current assignee received it, with the same time allowance the task originally had.
///   Quality: the reviewer's 1–5 rating × 20.  First-pass: 100 − 25 per reopen.
/// Scorecards weight tasks by priority (Low 1 … Critical 4).
/// </summary>
public static class TaskScoring
{
    public const decimal TimelinessWeight = 0.4m, QualityWeight = 0.4m, FirstPassWeight = 0.2m;

    public static int PriorityWeight(string? p) => p switch { "Low" => 1, "High" => 3, "Critical" => 4, _ => 2 };

    /// <summary>The due date that applies to the current assignee.</summary>
    public static DateTime? EffectiveDue(WorkTask t)
    {
        if (t.DueDate is not { } due) return null;
        if (t.AssignedAt is { } got && got.Date > t.CreatedAt.Date)
        {
            var allowance = due.Date - t.CreatedAt.Date;
            if (allowance < TimeSpan.Zero) allowance = TimeSpan.Zero;
            var fresh = got.Date + allowance;
            return fresh > due.Date ? fresh : due.Date;
        }
        return due.Date;
    }

    public static WorkTaskScore Compute(WorkTask t, int rating, bool excuse, string? excuseReason, Guid scoredBy, DateTime now)
    {
        if (rating is < 1 or > 5) throw new ValidationException("Quality rating must be from 1 to 5.");
        if (excuse && string.IsNullOrWhiteSpace(excuseReason)) throw new ValidationException("Say which external dependency caused the delay.");
        var finished = (t.SubmittedAt ?? now).Date;
        var due = EffectiveDue(t);
        var daysLate = due is { } d && finished > d ? (finished - d).Days : 0;
        var timeliness = excuse ? 100m : Math.Max(0m, 100m - 10m * daysLate);
        var quality = rating * 20m;
        var firstPass = Math.Max(0m, 100m - 25m * t.ReopenCount);
        var score = Math.Round(TimelinessWeight * timeliness + QualityWeight * quality + FirstPassWeight * firstPass, 1);

        var parts = new List<string>
        {
            due == null ? "Timeliness 100 (no due date)"
            : excuse ? $"Timeliness 100 ({daysLate} day(s) late, excused: {excuseReason!.Trim()})"
            : daysLate == 0 ? $"Timeliness 100 (on time for {due:yyyy-MM-dd})"
            : $"Timeliness {timeliness:0} ({daysLate} day(s) late for {due:yyyy-MM-dd})",
            $"Quality {quality:0} (rated {rating}/5)",
            $"First-pass {firstPass:0} ({t.ReopenCount} reopen(s))"
        };
        if (due != null && t.DueDate!.Value.Date != due.Value) parts.Add($"due date adjusted for reassignment from {t.DueDate:yyyy-MM-dd}");

        return new WorkTaskScore
        {
            Id = Guid.NewGuid(), TenantId = t.TenantId, TaskId = t.Id, UserId = t.AssigneeUserId,
            Timeliness = timeliness, Quality = quality, FirstPass = firstPass, Score = score,
            Weight = PriorityWeight(t.Priority), QualityRating = rating, DaysLate = daysLate, DelayExcused = excuse,
            ExcuseReason = excuse ? excuseReason!.Trim() : null, Reopens = t.ReopenCount,
            Explanation = $"Score {score:0.0} = 40% × timeliness + 40% × quality + 20% × first-pass. " + string.Join("; ", parts) + ".",
            ScoredAt = now, ScoredByUserId = scoredBy, Status = "Current", CreatedBy = scoredBy.ToString()
        };
    }

    public static string Level(decimal avg, int tasks) => tasks == 0 ? "Not yet scored"
        : avg >= 90 ? "Outstanding" : avg >= 80 ? "Excellent" : avg >= 70 ? "Good" : avg >= 60 ? "Satisfactory" : "Needs improvement";
}

public interface ITaskScoreService
{
    Task<IReadOnlyList<TaskScoreDto>> ListAsync(Guid tenantId, Guid? userId, DateTime? from, DateTime? to, bool includeSuperseded = false);
    Task<TaskScoreDto?> GetAsync(Guid id, Guid tenantId);
    Task<ScorecardDto> ScorecardAsync(Guid tenantId, Guid userId, DateTime? from, DateTime? to);
    Task<IReadOnlyList<ScorecardDto>> LeaderboardAsync(Guid tenantId, DateTime? from, DateTime? to);
    Task<TaskScoreDto> DisputeAsync(Guid taskId, DisputeScoreDto dto, Guid tenantId, Guid userId);
    Task<TaskScoreDto> ReviseAsync(Guid taskId, ReviseScoreDto dto, Guid tenantId, Guid userId);
}

public class TaskScoreService : ITaskScoreService
{
    private readonly ERPDbContext _db;
    public TaskScoreService(ERPDbContext db) => _db = db;

    private static (DateTime from, DateTime to) Range(DateTime? from, DateTime? to)
    {
        var t = (to ?? DateTime.UtcNow).Date.AddDays(1).AddTicks(-1);
        var f = (from ?? t.Date.AddDays(-89)).Date;
        if (f > t) throw new ValidationException("'From' must be before 'to'.");
        return (f, t);
    }

    public async Task<IReadOnlyList<TaskScoreDto>> ListAsync(Guid tenantId, Guid? userId, DateTime? from, DateTime? to, bool includeSuperseded = false)
    {
        var (f, t) = Range(from, to);
        var q = _db.WorkTaskScores.AsNoTracking().Where(s => s.TenantId == tenantId && s.ScoredAt >= f && s.ScoredAt <= t);
        if (userId.HasValue) q = q.Where(s => s.UserId == userId);
        if (!includeSuperseded) q = q.Where(s => s.Status == "Current");
        return await MapAsync(await q.OrderByDescending(s => s.ScoredAt).Take(1000).ToListAsync());
    }

    public async Task<TaskScoreDto?> GetAsync(Guid id, Guid tenantId)
    {
        var s = await _db.WorkTaskScores.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId);
        return s == null ? null : (await MapAsync(new List<WorkTaskScore> { s }))[0];
    }

    public async Task<ScorecardDto> ScorecardAsync(Guid tenantId, Guid userId, DateTime? from, DateTime? to)
    {
        var (f, t) = Range(from, to);
        var rows = await _db.WorkTaskScores.AsNoTracking()
            .Where(s => s.TenantId == tenantId && s.UserId == userId && s.Status == "Current" && s.ScoredAt >= f && s.ScoredAt <= t).ToListAsync();
        var card = await BuildAsync(tenantId, userId, rows, f, t);
        card.UserName = (await UserNames.LoadAsync(_db, new List<Guid> { userId })).GetValueOrDefault(userId);
        return card;
    }

    public async Task<IReadOnlyList<ScorecardDto>> LeaderboardAsync(Guid tenantId, DateTime? from, DateTime? to)
    {
        var (f, t) = Range(from, to);
        var rows = await _db.WorkTaskScores.AsNoTracking()
            .Where(s => s.TenantId == tenantId && s.Status == "Current" && s.ScoredAt >= f && s.ScoredAt <= t).ToListAsync();
        var names = await UserNames.LoadAsync(_db, rows.Select(r => r.UserId).Distinct().ToList());
        var cards = new List<ScorecardDto>();
        foreach (var g in rows.GroupBy(r => r.UserId))
        {
            var c = await BuildAsync(tenantId, g.Key, g.ToList(), f, t);
            c.UserName = names.GetValueOrDefault(g.Key);
            cards.Add(c);
        }
        return cards.OrderByDescending(c => c.AverageScore).ThenByDescending(c => c.TasksScored).ToList();
    }

    private async Task<ScorecardDto> BuildAsync(Guid tenantId, Guid userId, List<WorkTaskScore> rows, DateTime f, DateTime t)
    {
        var today = DateTime.UtcNow.Date;
        var overdue = await _db.WorkTasks.CountAsync(x => x.TenantId == tenantId && x.IsActive && x.AssigneeUserId == userId
            && (x.Status == "Open" || x.Status == "InProgress") && x.DueDate != null && x.DueDate < today);
        var n = rows.Count;
        var weight = rows.Sum(r => r.Weight);
        var avg = weight == 0 ? 0 : Math.Round(rows.Sum(r => r.Score * r.Weight) / weight, 1);
        var onTime = n == 0 ? 0 : Math.Round(100m * rows.Count(r => r.DaysLate == 0 || r.DelayExcused) / n, 1);
        var quality = n == 0 ? 0 : Math.Round((decimal)rows.Average(r => r.QualityRating), 2);
        var badges = new List<string>();
        if (n >= 5 && onTime == 100) badges.Add("On time, every time");
        if (n >= 5 && quality >= 4.5m) badges.Add("Quality star");
        if (n >= 5 && rows.All(r => r.Reopens == 0)) badges.Add("First-time right");
        if (rows.Any(r => r.Weight == 4 && r.Score >= 80)) badges.Add("Critical delivery");
        return new ScorecardDto
        {
            UserId = userId, From = f, To = t.Date, TasksScored = n, AverageScore = avg, OnTimePercent = onTime,
            AverageQualityRating = quality, Reopens = rows.Sum(r => r.Reopens), OpenOverdueTasks = overdue,
            Level = TaskScoring.Level(avg, n), Badges = badges, OpenDisputes = rows.Count(r => r.DisputedAt != null)
        };
    }

    public async Task<TaskScoreDto> DisputeAsync(Guid taskId, DisputeScoreDto dto, Guid tenantId, Guid userId)
    {
        var s = await CurrentAsync(taskId, tenantId);
        if (s.UserId != userId) throw new ForbiddenException("Only the person scored can dispute this score.");
        if (string.IsNullOrWhiteSpace(dto.Note)) throw new ValidationException("Explain what is wrong with the score.");
        if (s.DisputedAt != null) throw new ConflictException("This score is already under dispute.");
        s.DisputeNote = dto.Note.Trim();
        s.DisputedAt = DateTime.UtcNow;
        s.UpdatedAt = DateTime.UtcNow;
        s.UpdatedBy = userId.ToString();
        var task = await _db.WorkTasks.AsNoTracking().FirstAsync(x => x.Id == taskId);
        Notify.Add(_db, tenantId, s.ScoredByUserId, "ScoreDisputed", $"Score disputed: {task.Title}",
            $"{task.TaskNumber} scored {s.Score:0.0}. Dispute: {s.DisputeNote}", "/m/workplace/team-scores", "ws.task", taskId);
        await _db.SaveChangesAsync();
        return (await MapAsync(new List<WorkTaskScore> { s }))[0];
    }

    public async Task<TaskScoreDto> ReviseAsync(Guid taskId, ReviseScoreDto dto, Guid tenantId, Guid userId)
    {
        var old = await CurrentAsync(taskId, tenantId);
        var task = await _db.WorkTasks.FirstAsync(x => x.Id == taskId);
        if (task.ReviewerUserId != userId && old.ScoredByUserId != userId) throw new ForbiddenException("Only the reviewer can revise this score.");
        if (string.IsNullOrWhiteSpace(dto.Reason)) throw new ValidationException("A reason is required to revise a score.");
        var fresh = TaskScoring.Compute(task, dto.QualityRating, dto.ExcuseDelay, dto.ExcuseReason, userId, DateTime.UtcNow);
        fresh.UserId = old.UserId; // scored person stays the one who did the work
        fresh.SupersedesId = old.Id;
        fresh.RevisionReason = dto.Reason.Trim();
        fresh.Explanation = $"{fresh.Explanation} Revised from {old.Score:0.0}: {fresh.RevisionReason}";
        if (fresh.Explanation.Length > 1000) fresh.Explanation = fresh.Explanation[..1000];
        old.Status = "Superseded";
        old.UpdatedAt = DateTime.UtcNow;
        old.UpdatedBy = userId.ToString();
        _db.WorkTaskScores.Add(fresh);
        Notify.Add(_db, tenantId, old.UserId, "ScoreRevised", $"Score revised: {task.Title}",
            $"{task.TaskNumber}: {old.Score:0.0} → {fresh.Score:0.0}. Reason: {fresh.RevisionReason}", "/m/workplace/scores", "ws.task", taskId);
        await _db.SaveChangesAsync();
        return (await MapAsync(new List<WorkTaskScore> { fresh }))[0];
    }

    private async Task<WorkTaskScore> CurrentAsync(Guid taskId, Guid tenantId) =>
        await _db.WorkTaskScores.FirstOrDefaultAsync(s => s.TaskId == taskId && s.TenantId == tenantId && s.Status == "Current")
        ?? throw new NotFoundException("This task has no score.");

    private async Task<List<TaskScoreDto>> MapAsync(List<WorkTaskScore> rows)
    {
        var taskIds = rows.Select(r => r.TaskId).Distinct().ToList();
        var tasks = await _db.WorkTasks.AsNoTracking().Where(t => taskIds.Contains(t.Id))
            .Select(t => new { t.Id, t.TaskNumber, t.Title, t.Priority }).ToDictionaryAsync(t => t.Id);
        var names = await UserNames.LoadAsync(_db, rows.SelectMany(r => new[] { r.UserId, r.ScoredByUserId }).Distinct().ToList());
        return rows.Select(s => new TaskScoreDto
        {
            Id = s.Id, TaskId = s.TaskId, TaskNumber = tasks.GetValueOrDefault(s.TaskId)?.TaskNumber,
            TaskTitle = tasks.GetValueOrDefault(s.TaskId)?.Title, Priority = tasks.GetValueOrDefault(s.TaskId)?.Priority,
            UserId = s.UserId, UserName = names.GetValueOrDefault(s.UserId), Score = s.Score, Timeliness = s.Timeliness,
            Quality = s.Quality, FirstPass = s.FirstPass, Weight = s.Weight, QualityRating = s.QualityRating, DaysLate = s.DaysLate,
            DelayExcused = s.DelayExcused, ExcuseReason = s.ExcuseReason, Reopens = s.Reopens, Explanation = s.Explanation,
            ScoredAt = s.ScoredAt, ScoredByUserId = s.ScoredByUserId, ScoredByName = names.GetValueOrDefault(s.ScoredByUserId),
            Status = s.Status, RevisionReason = s.RevisionReason, DisputeNote = s.DisputeNote, DisputedAt = s.DisputedAt
        }).ToList();
    }
}
