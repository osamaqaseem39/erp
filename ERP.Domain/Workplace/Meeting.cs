namespace ERP.Domain.Workplace;

/// <summary>Questech baseline §9 intelligent meeting workflow: schedule → minutes → approval → tasks.</summary>
public class Meeting : BaseEntity
{
    public string MeetingNumber { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Agenda { get; set; }
    public DateTime ScheduledAt { get; set; }
    public int DurationMinutes { get; set; } = 60;
    public string? Location { get; set; }
    public Guid OrganizerUserId { get; set; }
    /// <summary>Scheduled, Held, MinutesPendingApproval, MinutesApproved, Cancelled.</summary>
    public string Status { get; set; } = "Scheduled";
    public string? Minutes { get; set; }
    public DateTime? MinutesSubmittedAt { get; set; }
    public DateTime? MinutesApprovedAt { get; set; }
    public ICollection<MeetingParticipant> Participants { get; set; } = new List<MeetingParticipant>();
    public ICollection<MeetingActionItem> ActionItems { get; set; } = new List<MeetingActionItem>();
}

public class MeetingParticipant : BaseEntity
{
    public Guid MeetingId { get; set; }
    public Guid UserId { get; set; }
    public bool? Attended { get; set; }
    public Meeting? Meeting { get; set; }
}

/// <summary>A decision with a responsible person and deadline; becomes a task when the minutes are approved.</summary>
public class MeetingActionItem : BaseEntity
{
    public Guid MeetingId { get; set; }
    public int Sequence { get; set; }
    public string Description { get; set; } = string.Empty;
    public Guid AssigneeUserId { get; set; }
    public DateTime? DueDate { get; set; }
    public string Priority { get; set; } = "Medium";
    public Guid? TaskId { get; set; }
    public Meeting? Meeting { get; set; }
}

/// <summary>Questech baseline §10 task management: assign, work, submit evidence, review, overdue reminders.</summary>
public class WorkTask : BaseEntity
{
    public string TaskNumber { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public Guid AssigneeUserId { get; set; }
    public Guid AssignedByUserId { get; set; }
    public Guid ReviewerUserId { get; set; }
    /// <summary>Low, Medium, High, Critical.</summary>
    public string Priority { get; set; } = "Medium";
    public DateTime? DueDate { get; set; }
    /// <summary>Open, InProgress, InReview, Done, Cancelled.</summary>
    public string Status { get; set; } = "Open";
    public Guid? MeetingId { get; set; }
    public Guid? MeetingActionItemId { get; set; }
    public string? CompletionNote { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? OverdueNotifiedAt { get; set; }
    /// <summary>When the current assignee received the task (reset on reassignment, for fair timeliness).</summary>
    public DateTime? AssignedAt { get; set; }
    public int ReopenCount { get; set; }
    public ICollection<WorkTaskComment> Comments { get; set; } = new List<WorkTaskComment>();
}

public class WorkTaskComment : BaseEntity
{
    public Guid TaskId { get; set; }
    public Guid UserId { get; set; }
    public string Text { get; set; } = string.Empty;
    public WorkTask? Task { get; set; }
}

/// <summary>
/// Transparent, auditable score of one verified task (Questech baseline §10 task scoring). Never edited: a revision
/// supersedes the row and records why.
/// </summary>
public class WorkTaskScore : BaseEntity
{
    public Guid TaskId { get; set; }
    public Guid UserId { get; set; }
    public decimal Timeliness { get; set; }
    public decimal Quality { get; set; }
    public decimal FirstPass { get; set; }
    public decimal Score { get; set; }
    /// <summary>Priority weight: Low 1, Medium 2, High 3, Critical 4.</summary>
    public int Weight { get; set; }
    public int QualityRating { get; set; }
    public int DaysLate { get; set; }
    public bool DelayExcused { get; set; }
    public string? ExcuseReason { get; set; }
    public int Reopens { get; set; }
    public string Explanation { get; set; } = string.Empty;
    public DateTime ScoredAt { get; set; }
    public Guid ScoredByUserId { get; set; }
    /// <summary>Current or Superseded.</summary>
    public string Status { get; set; } = "Current";
    public string? RevisionReason { get; set; }
    public Guid? SupersedesId { get; set; }
    public string? DisputeNote { get; set; }
    public DateTime? DisputedAt { get; set; }
}
