using ERP.Domain;

namespace ERP.Domain.Core;

/// <summary>
/// Questech Approval &amp; Authorization Engine (QAAE, HRMS baseline MoM §5): one approval engine for every module.
/// A workflow is keyed by <see cref="DocumentType"/> (e.g. "hrm.promotion") and optionally scoped to a company.
/// </summary>
public class ApprovalWorkflow : BaseEntity
{
    public Guid? CompanyId { get; set; }
    public string DocumentType { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    /// <summary>Bumped on every step change; in-progress requests keep the version they started on (§5.7).</summary>
    public int Version { get; set; } = 1;
    /// <summary>Automatic-approval mode (§5.3): requests with an amount at or below this are approved by rule.</summary>
    public decimal? AutoApproveMaxAmount { get; set; }
    /// <summary>Hours a step may stay pending before it counts as overdue.</summary>
    public int? StepDueHours { get; set; }
    public ICollection<ApprovalWorkflowStep> Steps { get; set; } = new List<ApprovalWorkflowStep>();
}

public class ApprovalWorkflowStep : BaseEntity
{
    public Guid ApprovalWorkflowId { get; set; }
    public int Sequence { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>User (named approver) or Role (any holder of the role).</summary>
    public string ApproverType { get; set; } = "Role";
    public Guid? ApproverUserId { get; set; }
    public string? ApproverRole { get; set; }
    /// <summary>Conditional / amount-based step: applies only when the request amount is at least this.</summary>
    public decimal? MinAmount { get; set; }

    public ApprovalWorkflow ApprovalWorkflow { get; set; } = null!;
}

public class ApprovalRequest : BaseEntity
{
    public Guid? CompanyId { get; set; }
    public string DocumentType { get; set; } = string.Empty;
    public Guid DocumentId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Summary { get; set; }
    public decimal? Amount { get; set; }
    public Guid RequestedByUserId { get; set; }
    public Guid? ApprovalWorkflowId { get; set; }
    public int WorkflowVersion { get; set; }
    /// <summary>JSON snapshot of the steps that apply to this request, frozen at submission.</summary>
    public string StepsJson { get; set; } = "[]";
    public int CurrentStepIndex { get; set; }
    public string Status { get; set; } = "Pending"; // Pending, Approved, AutoApproved, Rejected, Returned, Cancelled
    public DateTime SubmittedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CurrentStepDueAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public ICollection<ApprovalAction> Actions { get; set; } = new List<ApprovalAction>();
}

public class ApprovalAction : BaseEntity
{
    public Guid ApprovalRequestId { get; set; }
    public int StepIndex { get; set; }
    public string? StepName { get; set; }
    public string Action { get; set; } = string.Empty; // Submitted, Approved, Rejected, Returned, Resubmitted, AutoApproved, Cancelled
    public Guid? ActorUserId { get; set; }
    /// <summary>Set when a delegate acted for the assigned approver (§5.7: delegated decisions identify the acting approver).</summary>
    public Guid? OnBehalfOfUserId { get; set; }
    public string? Comments { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;

    public ApprovalRequest ApprovalRequest { get; set; } = null!;
}

/// <summary>Temporary delegation of a user's approval authority (§5.2).</summary>
public class ApprovalDelegation : BaseEntity
{
    public Guid FromUserId { get; set; }
    public Guid ToUserId { get; set; }
    public DateTime StartsAt { get; set; }
    public DateTime EndsAt { get; set; }
    public string? Reason { get; set; }
}

/// <summary>
/// An in-app message for one user (QAAE §5: notify approvers when a step reaches them and the requester on the outcome).
/// Written in the same unit of work as the approval change; email delivery is attempted afterwards by a worker.
/// </summary>
public class UserNotification : BaseEntity
{
    public Guid UserId { get; set; }
    /// <summary>ApprovalPending, ApprovalApproved, ApprovalRejected, ApprovalReturned, ApprovalCancelled.</summary>
    public string Kind { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Body { get; set; }
    /// <summary>Portal route to open, e.g. /m/approvals/inbox.</summary>
    public string? Link { get; set; }
    public Guid? ApprovalRequestId { get; set; }
    public string? DocumentType { get; set; }
    public Guid? DocumentId { get; set; }
    public DateTime? ReadAt { get; set; }
    /// <summary>Pending, Sent, Skipped (no SMTP or no address), Failed.</summary>
    public string EmailStatus { get; set; } = "Pending";
    public int EmailAttempts { get; set; }
    public DateTime? EmailedAt { get; set; }
}
