using ERP.Application.Core;
using ERP.Domain.Workplace;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Workplace;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Workplace;

public interface IWorkTaskService
{
    /// <summary>box = assigned (to me), review (waiting on me), created (assigned by me).</summary>
    Task<IReadOnlyList<WorkTaskDto>> MineAsync(Guid tenantId, Guid userId, string box = "assigned", bool includeClosed = false);
    Task<IReadOnlyList<WorkTaskDto>> ListAsync(Guid tenantId, string? status = null, Guid? assigneeUserId = null, Guid? meetingId = null);
    Task<WorkTaskDto> GetAsync(Guid id, Guid tenantId, Guid userId, bool canManage = false);
    Task<WorkTaskDto> CreateAsync(CreateWorkTaskDto dto, Guid tenantId, Guid userId);
    Task<WorkTaskDto> StartAsync(Guid id, Guid tenantId, Guid userId);
    Task<WorkTaskDto> SubmitAsync(Guid id, SubmitWorkTaskDto dto, Guid tenantId, Guid userId);
    Task<WorkTaskDto> ReviewAsync(Guid id, ReviewWorkTaskDto dto, Guid tenantId, Guid userId);
    Task<WorkTaskDto> ReassignAsync(Guid id, ReassignWorkTaskDto dto, Guid tenantId, Guid userId);
    Task<WorkTaskDto> CancelAsync(Guid id, string? reason, Guid tenantId, Guid userId);
    Task<WorkTaskDto> CommentAsync(Guid id, AddTaskCommentDto dto, Guid tenantId, Guid userId, bool canManage = false);
    /// <summary>Notifies assignee and assigner once per task that passed its due date. Returns tasks flagged.</summary>
    Task<int> NotifyOverdueAsync(DateTime utcNow, CancellationToken ct = default);
}

public class WorkTaskService : IWorkTaskService
{
    public static readonly string[] Priorities = { "Low", "Medium", "High", "Critical" };
    public static readonly string[] OpenStatuses = { "Open", "InProgress", "InReview" };
    private const string Link = "/m/workplace/my-tasks";
    private readonly ERPDbContext _db;
    public WorkTaskService(ERPDbContext db) => _db = db;

    // ---------------- Factory (used by minutes approval) ----------------

    /// <summary>Adds a task and its assignment notification to the unit of work (no save).</summary>
    public static WorkTask Stage(ERPDbContext db, Guid tenantId, string title, string? description, Guid assignee, Guid assignedBy,
        Guid reviewer, string priority, DateTime? dueDate, Guid? meetingId = null, Guid? actionItemId = null)
    {
        var t = new WorkTask
        {
            Id = Guid.NewGuid(), TenantId = tenantId,
            TaskNumber = $"TSK-{DateTime.UtcNow:yyyyMM}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
            Title = title.Length > 300 ? title[..300] : title, Description = description,
            AssigneeUserId = assignee, AssignedByUserId = assignedBy, ReviewerUserId = reviewer,
            Priority = priority, DueDate = dueDate?.Date, Status = "Open", MeetingId = meetingId, MeetingActionItemId = actionItemId,
            AssignedAt = DateTime.UtcNow,
            CreatedBy = assignedBy.ToString()
        };
        db.WorkTasks.Add(t);
        if (assignee != assignedBy)
            Notify.Add(db, tenantId, assignee, "TaskAssigned", $"New task: {t.Title}",
                $"{t.TaskNumber} was assigned to you" + (t.DueDate is { } d ? $", due {d:yyyy-MM-dd}" : "") + $" ({priority} priority).",
                Link, "ws.task", t.Id);
        return t;
    }

    public static string NormalizePriority(string? p) =>
        Priorities.FirstOrDefault(x => string.Equals(x, p?.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? (string.IsNullOrWhiteSpace(p) ? "Medium" : throw new ValidationException("Priority must be Low, Medium, High or Critical."));

    public static async Task EnsureActiveUsersAsync(ERPDbContext db, Guid tenantId, IEnumerable<Guid> ids)
    {
        var list = ids.Distinct().ToList();
        if (list.Any(i => i == Guid.Empty)) throw new ValidationException("A user is required.");
        var found = (await db.Users.AsNoTracking().Where(u => list.Contains(u.Id) && u.TenantId == tenantId)
                .Select(u => new { u.Id, Active = u.IsActive }).ToListAsync())
            .Where(u => u.Active).Select(u => u.Id).ToHashSet();
        if (list.Any(i => !found.Contains(i))) throw new ValidationException("One or more users were not found or are inactive.");
    }

    // ---------------- Queries ----------------

    public async Task<IReadOnlyList<WorkTaskDto>> MineAsync(Guid tenantId, Guid userId, string box = "assigned", bool includeClosed = false)
    {
        var q = _db.WorkTasks.AsNoTracking().Where(t => t.TenantId == tenantId && t.IsActive);
        q = (box ?? "assigned").ToLowerInvariant() switch
        {
            "review" => q.Where(t => t.ReviewerUserId == userId && t.Status == "InReview"),
            "created" => q.Where(t => t.AssignedByUserId == userId),
            _ => q.Where(t => t.AssigneeUserId == userId)
        };
        if (!includeClosed && box != "review") q = q.Where(t => OpenStatuses.Contains(t.Status));
        return await MapManyAsync(await q.OrderBy(t => t.DueDate == null).ThenBy(t => t.DueDate).ThenByDescending(t => t.CreatedAt).Take(500).ToListAsync());
    }

    public async Task<IReadOnlyList<WorkTaskDto>> ListAsync(Guid tenantId, string? status = null, Guid? assigneeUserId = null, Guid? meetingId = null)
    {
        var q = _db.WorkTasks.AsNoTracking().Where(t => t.TenantId == tenantId && t.IsActive);
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(t => t.Status == status);
        if (assigneeUserId.HasValue) q = q.Where(t => t.AssigneeUserId == assigneeUserId);
        if (meetingId.HasValue) q = q.Where(t => t.MeetingId == meetingId);
        return await MapManyAsync(await q.OrderByDescending(t => t.CreatedAt).Take(1000).ToListAsync());
    }

    public async Task<WorkTaskDto> GetAsync(Guid id, Guid tenantId, Guid userId, bool canManage = false)
    {
        var t = await _db.WorkTasks.AsNoTracking().Include(x => x.Comments).FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && x.IsActive)
                ?? throw new NotFoundException("Task not found.");
        if (!canManage && !IsParty(t, userId)) throw new ForbiddenException("You are not part of this task.");
        return (await MapManyAsync(new List<WorkTask> { t }, withComments: true))[0];
    }

    // ---------------- Lifecycle ----------------

    public async Task<WorkTaskDto> CreateAsync(CreateWorkTaskDto dto, Guid tenantId, Guid userId)
    {
        if (string.IsNullOrWhiteSpace(dto.Title)) throw new ValidationException("Title is required.");
        var reviewer = dto.ReviewerUserId is { } r && r != Guid.Empty ? r : userId;
        await EnsureActiveUsersAsync(_db, tenantId, new[] { dto.AssigneeUserId, reviewer });
        if (dto.DueDate is { } due && due.Date < DateTime.UtcNow.Date) throw new ValidationException("Due date cannot be in the past.");
        var t = Stage(_db, tenantId, dto.Title.Trim(), dto.Description?.Trim(), dto.AssigneeUserId, userId, reviewer,
            NormalizePriority(dto.Priority), dto.DueDate);
        await _db.SaveChangesAsync();
        return await GetAsync(t.Id, tenantId, userId, true);
    }

    public async Task<WorkTaskDto> StartAsync(Guid id, Guid tenantId, Guid userId)
    {
        var t = await LoadAsync(id, tenantId);
        if (t.AssigneeUserId != userId) throw new ForbiddenException("Only the assignee can start this task.");
        if (t.Status != "Open") throw new ConflictException($"Task is {t.Status}.");
        t.Status = "InProgress";
        t.StartedAt = DateTime.UtcNow;
        Touch(t, userId);
        await _db.SaveChangesAsync();
        return await GetAsync(id, tenantId, userId);
    }

    public async Task<WorkTaskDto> SubmitAsync(Guid id, SubmitWorkTaskDto dto, Guid tenantId, Guid userId)
    {
        var t = await LoadAsync(id, tenantId);
        if (t.AssigneeUserId != userId) throw new ForbiddenException("Only the assignee can submit this task.");
        if (t.Status is not ("Open" or "InProgress")) throw new ConflictException($"Task is {t.Status}.");
        if (string.IsNullOrWhiteSpace(dto.CompletionNote)) throw new ValidationException("Describe what was done (completion evidence).");
        t.CompletionNote = dto.CompletionNote.Trim();
        t.SubmittedAt = DateTime.UtcNow;
        t.StartedAt ??= t.SubmittedAt;
        if (t.ReviewerUserId == userId)
        {
            // Self-reviewed task: nobody else to verify it.
            t.Status = "Done";
            t.CompletedAt = DateTime.UtcNow;
        }
        else
        {
            t.Status = "InReview";
            Notify.Add(_db, tenantId, t.ReviewerUserId, "TaskReview", $"Review task: {t.Title}",
                $"{t.TaskNumber} was submitted as complete. Evidence: {t.CompletionNote}", "/m/workplace/review-tasks", "ws.task", t.Id);
        }
        Touch(t, userId);
        await _db.SaveChangesAsync();
        return await GetAsync(id, tenantId, userId);
    }

    public async Task<WorkTaskDto> ReviewAsync(Guid id, ReviewWorkTaskDto dto, Guid tenantId, Guid userId)
    {
        var t = await LoadAsync(id, tenantId);
        if (t.ReviewerUserId != userId) throw new ForbiddenException("Only the reviewer can review this task.");
        if (t.Status != "InReview") throw new ConflictException("Task is not waiting for review.");
        var decision = (dto.Decision ?? "").Trim();
        if (decision.Equals("Accept", StringComparison.OrdinalIgnoreCase))
        {
            if (dto.QualityRating is not { } rating) throw new ValidationException("Rate the quality of the work (1–5) to accept it.");
            var score = TaskScoring.Compute(t, rating, dto.ExcuseDelay, dto.ExcuseReason, userId, DateTime.UtcNow);
            _db.WorkTaskScores.Add(score);
            t.Status = "Done";
            t.CompletedAt = DateTime.UtcNow;
            Notify.Add(_db, tenantId, t.AssigneeUserId, "TaskAccepted", $"Task accepted: {t.Title}",
                $"{t.TaskNumber} was reviewed and closed. Score {score.Score:0.0}: {score.Explanation}" + (string.IsNullOrWhiteSpace(dto.Comments) ? "" : $" Comments: {dto.Comments.Trim()}"),
                Link, "ws.task", t.Id);
        }
        else if (decision.Equals("Reopen", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(dto.Comments)) throw new ValidationException("Say what still needs doing.");
            t.Status = "InProgress";
            t.SubmittedAt = null;
            t.ReopenCount++;
            Notify.Add(_db, tenantId, t.AssigneeUserId, "TaskReopened", $"Task reopened: {t.Title}",
                $"{t.TaskNumber} needs more work: {dto.Comments.Trim()}", Link, "ws.task", t.Id);
        }
        else throw new ValidationException("Decision must be Accept or Reopen.");
        if (!string.IsNullOrWhiteSpace(dto.Comments)) AddComment(t, userId, $"[{decision}] {dto.Comments.Trim()}");
        Touch(t, userId);
        await _db.SaveChangesAsync();
        return await GetAsync(id, tenantId, userId);
    }

    public async Task<WorkTaskDto> ReassignAsync(Guid id, ReassignWorkTaskDto dto, Guid tenantId, Guid userId)
    {
        var t = await LoadAsync(id, tenantId);
        if (!OpenStatuses.Contains(t.Status) || t.Status == "InReview") throw new ConflictException($"Task is {t.Status}; it cannot be reassigned.");
        if (dto.AssigneeUserId == t.AssigneeUserId) throw new ValidationException("The task is already assigned to this user.");
        await EnsureActiveUsersAsync(_db, tenantId, new[] { dto.AssigneeUserId });
        var previous = t.AssigneeUserId;
        t.AssigneeUserId = dto.AssigneeUserId;
        t.Status = "Open";
        t.StartedAt = null;
        t.OverdueNotifiedAt = null;
        t.AssignedAt = DateTime.UtcNow;
        t.ReopenCount = 0; // the new assignee is not charged for earlier reopens
        AddComment(t, userId, "Reassigned" + (string.IsNullOrWhiteSpace(dto.Reason) ? "." : $": {dto.Reason.Trim()}"));
        Notify.Add(_db, tenantId, dto.AssigneeUserId, "TaskAssigned", $"New task: {t.Title}",
            $"{t.TaskNumber} was reassigned to you" + (t.DueDate is { } d ? $", due {d:yyyy-MM-dd}" : "") + ".", Link, "ws.task", t.Id);
        if (previous != userId)
            Notify.Add(_db, tenantId, previous, "TaskReassigned", $"Task reassigned: {t.Title}",
                $"{t.TaskNumber} was moved to someone else.", Link, "ws.task", t.Id);
        Touch(t, userId);
        await _db.SaveChangesAsync();
        return await GetAsync(id, tenantId, userId, true);
    }

    public async Task<WorkTaskDto> CancelAsync(Guid id, string? reason, Guid tenantId, Guid userId)
    {
        var t = await LoadAsync(id, tenantId);
        if (!OpenStatuses.Contains(t.Status)) throw new ConflictException($"Task is {t.Status}.");
        if (string.IsNullOrWhiteSpace(reason)) throw new ValidationException("A reason is required to cancel a task.");
        t.Status = "Cancelled";
        AddComment(t, userId, $"Cancelled: {reason.Trim()}");
        if (t.AssigneeUserId != userId)
            Notify.Add(_db, tenantId, t.AssigneeUserId, "TaskCancelled", $"Task cancelled: {t.Title}", $"{t.TaskNumber}: {reason.Trim()}", Link, "ws.task", t.Id);
        Touch(t, userId);
        await _db.SaveChangesAsync();
        return await GetAsync(id, tenantId, userId, true);
    }

    public async Task<WorkTaskDto> CommentAsync(Guid id, AddTaskCommentDto dto, Guid tenantId, Guid userId, bool canManage = false)
    {
        var t = await LoadAsync(id, tenantId);
        if (!canManage && !IsParty(t, userId)) throw new ForbiddenException("You are not part of this task.");
        if (string.IsNullOrWhiteSpace(dto.Text)) throw new ValidationException("Comment text is required.");
        AddComment(t, userId, dto.Text.Trim());
        foreach (var u in new[] { t.AssigneeUserId, t.AssignedByUserId, t.ReviewerUserId }.Distinct().Where(u => u != userId))
            Notify.Add(_db, tenantId, u, "TaskComment", $"Comment on {t.TaskNumber}: {t.Title}", dto.Text.Trim(), Link, "ws.task", t.Id);
        await _db.SaveChangesAsync();
        return await GetAsync(id, tenantId, userId, true);
    }

    public async Task<int> NotifyOverdueAsync(DateTime utcNow, CancellationToken ct = default)
    {
        var today = utcNow.Date;
        var late = await _db.WorkTasks.Where(t => t.IsActive && t.OverdueNotifiedAt == null && t.DueDate != null && t.DueDate < today
                && (t.Status == "Open" || t.Status == "InProgress"))
            .Take(200).ToListAsync(ct);
        foreach (var t in late)
        {
            t.OverdueNotifiedAt = utcNow;
            var body = $"{t.TaskNumber} was due {t.DueDate:yyyy-MM-dd} and is still {t.Status}.";
            Notify.Add(_db, t.TenantId, t.AssigneeUserId, "TaskOverdue", $"Overdue: {t.Title}", body, Link, "ws.task", t.Id);
            if (t.AssignedByUserId != t.AssigneeUserId)
                Notify.Add(_db, t.TenantId, t.AssignedByUserId, "TaskOverdue", $"Overdue: {t.Title}", body, "/m/workplace/created-tasks", "ws.task", t.Id);
        }
        if (late.Count > 0) await _db.SaveChangesAsync(ct);
        return late.Count;
    }

    // ---------------- Helpers ----------------

    private static bool IsParty(WorkTask t, Guid userId) =>
        t.AssigneeUserId == userId || t.AssignedByUserId == userId || t.ReviewerUserId == userId;

    private async Task<WorkTask> LoadAsync(Guid id, Guid tenantId) =>
        await _db.WorkTasks.FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && x.IsActive)
        ?? throw new NotFoundException("Task not found.");

    private void AddComment(WorkTask t, Guid userId, string text) =>
        _db.WorkTaskComments.Add(new WorkTaskComment
        {
            Id = Guid.NewGuid(), TenantId = t.TenantId, TaskId = t.Id, UserId = userId,
            Text = text.Length > 2000 ? text[..2000] : text, CreatedBy = userId.ToString()
        });

    private static void Touch(WorkTask t, Guid userId)
    {
        t.UpdatedAt = DateTime.UtcNow;
        t.UpdatedBy = userId.ToString();
    }

    private async Task<List<WorkTaskDto>> MapManyAsync(List<WorkTask> rows, bool withComments = false)
    {
        var userIds = rows.SelectMany(t => new[] { t.AssigneeUserId, t.AssignedByUserId, t.ReviewerUserId })
            .Concat(rows.SelectMany(t => t.Comments.Select(c => c.UserId))).Distinct().ToList();
        var names = await UserNames.LoadAsync(_db, userIds);
        var meetingIds = rows.Where(t => t.MeetingId.HasValue).Select(t => t.MeetingId!.Value).Distinct().ToList();
        var meetings = meetingIds.Count == 0 ? new Dictionary<Guid, string>()
            : await _db.Meetings.AsNoTracking().Where(m => meetingIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.Title);
        var today = DateTime.UtcNow.Date;
        return rows.Select(t => new WorkTaskDto
        {
            Id = t.Id, TaskNumber = t.TaskNumber, Title = t.Title, Description = t.Description,
            AssigneeUserId = t.AssigneeUserId, AssigneeName = names.GetValueOrDefault(t.AssigneeUserId),
            AssignedByUserId = t.AssignedByUserId, AssignedByName = names.GetValueOrDefault(t.AssignedByUserId),
            ReviewerUserId = t.ReviewerUserId, ReviewerName = names.GetValueOrDefault(t.ReviewerUserId),
            Priority = t.Priority, DueDate = t.DueDate, Status = t.Status,
            IsOverdue = t.DueDate < today && (t.Status == "Open" || t.Status == "InProgress"),
            MeetingId = t.MeetingId, MeetingTitle = t.MeetingId is { } m ? meetings.GetValueOrDefault(m) : null,
            CompletionNote = t.CompletionNote, StartedAt = t.StartedAt, SubmittedAt = t.SubmittedAt, CompletedAt = t.CompletedAt,
            CreatedAt = t.CreatedAt,
            Comments = withComments
                ? t.Comments.OrderBy(c => c.CreatedAt).Select(c => new WorkTaskCommentDto
                    { Id = c.Id, UserId = c.UserId, UserName = names.GetValueOrDefault(c.UserId), Text = c.Text, CreatedAt = c.CreatedAt }).ToList()
                : new()
        }).ToList();
    }
}

internal static class UserNames
{
    public static async Task<Dictionary<Guid, string>> LoadAsync(ERPDbContext db, List<Guid> ids) =>
        ids.Count == 0 ? new Dictionary<Guid, string>()
            : await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => string.IsNullOrWhiteSpace(u.FullName) ? u.Username : u.FullName);
}
