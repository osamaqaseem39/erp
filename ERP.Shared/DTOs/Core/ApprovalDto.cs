namespace ERP.Shared.DTOs.Core;

public class ApprovalStepDto
{
    public int Sequence { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>User or Role.</summary>
    public string ApproverType { get; set; } = "Role";
    public Guid? ApproverUserId { get; set; }
    public string? ApproverRole { get; set; }
    public decimal? MinAmount { get; set; }
}

public class ApprovalWorkflowDto
{
    public Guid Id { get; set; }
    public Guid? CompanyId { get; set; }
    public string DocumentType { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Version { get; set; }
    public decimal? AutoApproveMaxAmount { get; set; }
    public int? StepDueHours { get; set; }
    public bool IsActive { get; set; }
    public List<ApprovalStepDto> Steps { get; set; } = new();
}

public class SaveApprovalWorkflowDto
{
    public Guid? CompanyId { get; set; }
    public string DocumentType { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public decimal? AutoApproveMaxAmount { get; set; }
    public int? StepDueHours { get; set; }
    public bool IsActive { get; set; } = true;
    public List<ApprovalStepDto> Steps { get; set; } = new();
}

public class SubmitApprovalDto
{
    public string DocumentType { get; set; } = string.Empty;
    public Guid DocumentId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Summary { get; set; }
    public decimal? Amount { get; set; }
    public Guid? CompanyId { get; set; }
    /// <summary>Set by modules whose own pre-authorized rule already approved the request (§5.3 automatic approval).</summary>
    public string? PreApprovedReason { get; set; }
}

public class ApprovalDecisionDto
{
    /// <summary>Approve, Reject or Return.</summary>
    public string Decision { get; set; } = string.Empty;
    public string? Comments { get; set; }
}

public class ResubmitApprovalDto
{
    public decimal? Amount { get; set; }
    public string? Summary { get; set; }
    public string? Comments { get; set; }
}

public class ApprovalActionDto
{
    public int StepIndex { get; set; }
    public string? StepName { get; set; }
    public string Action { get; set; } = string.Empty;
    public Guid? ActorUserId { get; set; }
    public Guid? OnBehalfOfUserId { get; set; }
    public string? Comments { get; set; }
    public DateTime At { get; set; }
}

public class ApprovalRequestDto
{
    public Guid Id { get; set; }
    public Guid? CompanyId { get; set; }
    public string DocumentType { get; set; } = string.Empty;
    public Guid DocumentId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Summary { get; set; }
    public decimal? Amount { get; set; }
    public Guid RequestedByUserId { get; set; }
    public int WorkflowVersion { get; set; }
    public string Status { get; set; } = string.Empty;
    public int CurrentStepIndex { get; set; }
    public int TotalSteps { get; set; }
    public string? CurrentStepName { get; set; }
    public DateTime SubmittedAt { get; set; }
    public DateTime? CurrentStepDueAt { get; set; }
    public bool IsOverdue { get; set; }
    public DateTime? CompletedAt { get; set; }
    public List<ApprovalStepDto> Steps { get; set; } = new();
    public List<ApprovalActionDto> History { get; set; } = new();
}

public class ApprovalDelegationDto
{
    public Guid Id { get; set; }
    public Guid FromUserId { get; set; }
    public Guid ToUserId { get; set; }
    public DateTime StartsAt { get; set; }
    public DateTime EndsAt { get; set; }
    public string? Reason { get; set; }
    public bool IsActive { get; set; }
}

public class CreateApprovalDelegationDto
{
    public Guid ToUserId { get; set; }
    public DateTime StartsAt { get; set; }
    public DateTime EndsAt { get; set; }
    public string? Reason { get; set; }
}
