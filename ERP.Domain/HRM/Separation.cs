namespace ERP.Domain.HRM;

/// <summary>Resignation or other separation, approved through QAAE, then exit clearance (Questech HRMS §4).</summary>
public class EmployeeSeparation : BaseEntity
{
    public Guid EmployeeId { get; set; }
    public string SeparationNumber { get; set; } = string.Empty;
    /// <summary>Resignation | Termination | Retirement | EndOfContract | Other</summary>
    public string SeparationType { get; set; } = "Resignation";
    public DateTime NoticeDate { get; set; }
    public int NoticePeriodDays { get; set; }
    public DateTime LastWorkingDay { get; set; }
    public string? Reason { get; set; }
    /// <summary>PendingApproval | Approved | Completed | Rejected | Withdrawn</summary>
    public string Status { get; set; } = "PendingApproval";
    public bool EligibleForRehire { get; set; } = true;
    public DateTime? ApprovedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string? ExitInterviewNotes { get; set; }
    public string? Notes { get; set; }

    public Employee? Employee { get; set; }
    public ICollection<SeparationClearanceItem> Clearance { get; set; } = new List<SeparationClearanceItem>();
}

public class SeparationClearanceItem : BaseEntity
{
    public Guid SeparationId { get; set; }
    public int Sequence { get; set; }
    public string Department { get; set; } = string.Empty;
    public string Item { get; set; } = string.Empty;
    /// <summary>Pending | Cleared | NotApplicable</summary>
    public string Status { get; set; } = "Pending";
    public string? ClearedBy { get; set; }
    public DateTime? ClearedAt { get; set; }
    public string? Remarks { get; set; }

    public EmployeeSeparation? Separation { get; set; }
}
