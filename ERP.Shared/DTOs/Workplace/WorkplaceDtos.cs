namespace ERP.Shared.DTOs.Workplace;

public class MeetingParticipantDto
{
    public Guid UserId { get; set; }
    public string? UserName { get; set; }
    public bool? Attended { get; set; }
}

public class MeetingActionItemDto
{
    public Guid Id { get; set; }
    public int Sequence { get; set; }
    public string Description { get; set; } = string.Empty;
    public Guid AssigneeUserId { get; set; }
    public string? AssigneeName { get; set; }
    public DateTime? DueDate { get; set; }
    public string Priority { get; set; } = "Medium";
    public Guid? TaskId { get; set; }
}

public class MeetingDto
{
    public Guid Id { get; set; }
    public string MeetingNumber { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Agenda { get; set; }
    public DateTime ScheduledAt { get; set; }
    public int DurationMinutes { get; set; }
    public string? Location { get; set; }
    public Guid OrganizerUserId { get; set; }
    public string? OrganizerName { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? Minutes { get; set; }
    public DateTime? MinutesSubmittedAt { get; set; }
    public DateTime? MinutesApprovedAt { get; set; }
    public int ParticipantCount { get; set; }
    public int ActionItemCount { get; set; }
    public List<MeetingParticipantDto> Participants { get; set; } = new();
    public List<MeetingActionItemDto> ActionItems { get; set; } = new();
}

public class CreateMeetingDto
{
    public string Title { get; set; } = string.Empty;
    public string? Agenda { get; set; }
    public DateTime ScheduledAt { get; set; }
    public int DurationMinutes { get; set; } = 60;
    public string? Location { get; set; }
    public List<Guid> ParticipantUserIds { get; set; } = new();
}

public class SaveActionItemDto
{
    public string Description { get; set; } = string.Empty;
    public Guid AssigneeUserId { get; set; }
    public DateTime? DueDate { get; set; }
    public string? Priority { get; set; }
}

public class RecordMinutesDto
{
    public string Minutes { get; set; } = string.Empty;
    public List<SaveActionItemDto> ActionItems { get; set; } = new();
    /// <summary>Users who attended; when omitted attendance is left unrecorded.</summary>
    public List<Guid>? AttendedUserIds { get; set; }
}

public class MeetingNoteDto
{
    public string? Comments { get; set; }
}

public class WorkTaskCommentDto
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string? UserName { get; set; }
    public string Text { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}

public class WorkTaskDto
{
    public Guid Id { get; set; }
    public string TaskNumber { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public Guid AssigneeUserId { get; set; }
    public string? AssigneeName { get; set; }
    public Guid AssignedByUserId { get; set; }
    public string? AssignedByName { get; set; }
    public Guid ReviewerUserId { get; set; }
    public string? ReviewerName { get; set; }
    public string Priority { get; set; } = string.Empty;
    public DateTime? DueDate { get; set; }
    public string Status { get; set; } = string.Empty;
    public bool IsOverdue { get; set; }
    public Guid? MeetingId { get; set; }
    public string? MeetingTitle { get; set; }
    public string? CompletionNote { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<WorkTaskCommentDto> Comments { get; set; } = new();
}

public class CreateWorkTaskDto
{
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public Guid AssigneeUserId { get; set; }
    /// <summary>Defaults to the person assigning the task.</summary>
    public Guid? ReviewerUserId { get; set; }
    public string? Priority { get; set; }
    public DateTime? DueDate { get; set; }
}

public class SubmitWorkTaskDto
{
    /// <summary>Completion evidence: what was done, links or references.</summary>
    public string CompletionNote { get; set; } = string.Empty;
}

public class ReviewWorkTaskDto
{
    /// <summary>Accept or Reopen.</summary>
    public string Decision { get; set; } = "Accept";
    public string? Comments { get; set; }
    /// <summary>Required to accept: 1 (poor) … 5 (excellent). Feeds the task score.</summary>
    public int? QualityRating { get; set; }
    /// <summary>Delay caused by an external dependency: timeliness is not penalized (reason required).</summary>
    public bool ExcuseDelay { get; set; }
    public string? ExcuseReason { get; set; }
}

public class ReassignWorkTaskDto
{
    public Guid AssigneeUserId { get; set; }
    public string? Reason { get; set; }
}

public class AddTaskCommentDto
{
    public string Text { get; set; } = string.Empty;
}

public class TaskScoreDto
{
    public Guid Id { get; set; }
    public Guid TaskId { get; set; }
    public string? TaskNumber { get; set; }
    public string? TaskTitle { get; set; }
    public string? Priority { get; set; }
    public Guid UserId { get; set; }
    public string? UserName { get; set; }
    public decimal Score { get; set; }
    public decimal Timeliness { get; set; }
    public decimal Quality { get; set; }
    public decimal FirstPass { get; set; }
    public int Weight { get; set; }
    public int QualityRating { get; set; }
    public int DaysLate { get; set; }
    public bool DelayExcused { get; set; }
    public string? ExcuseReason { get; set; }
    public int Reopens { get; set; }
    public string Explanation { get; set; } = string.Empty;
    public DateTime ScoredAt { get; set; }
    public Guid ScoredByUserId { get; set; }
    public string? ScoredByName { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? RevisionReason { get; set; }
    public string? DisputeNote { get; set; }
    public DateTime? DisputedAt { get; set; }
}

public class ScorecardDto
{
    public Guid UserId { get; set; }
    public string? UserName { get; set; }
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    public int TasksScored { get; set; }
    /// <summary>Priority-weighted average of task scores (0–100).</summary>
    public decimal AverageScore { get; set; }
    public decimal OnTimePercent { get; set; }
    public decimal AverageQualityRating { get; set; }
    public int Reopens { get; set; }
    public int OpenOverdueTasks { get; set; }
    public string Level { get; set; } = string.Empty;
    public List<string> Badges { get; set; } = new();
    public int OpenDisputes { get; set; }
}

public class DisputeScoreDto
{
    public string Note { get; set; } = string.Empty;
}

public class ReviseScoreDto
{
    public int QualityRating { get; set; }
    public bool ExcuseDelay { get; set; }
    public string? ExcuseReason { get; set; }
    public string Reason { get; set; } = string.Empty;
}
