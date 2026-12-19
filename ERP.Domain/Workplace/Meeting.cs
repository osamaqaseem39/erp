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
    public ICollection<WorkTaskComment> Comments { get; set; } = new List<WorkTaskComment>();
}

public class WorkTaskComment : BaseEntity
{
    public Guid TaskId { get; set; }
    public Guid UserId { get; set; }
    public string Text { get; set; } = string.Empty;
    public WorkTask? Task { get; set; }
}
