namespace ERP.Shared.DTOs.HRM;

public class EmployeeSeparationDto
{
    public Guid Id { get; set; }
    public Guid EmployeeId { get; set; }
    public string? EmployeeName { get; set; }
    public string SeparationNumber { get; set; } = string.Empty;
    public string SeparationType { get; set; } = string.Empty;
    public DateTime NoticeDate { get; set; }
    public int NoticePeriodDays { get; set; }
    public DateTime LastWorkingDay { get; set; }
    /// <summary>Days of required notice not served (for final settlement).</summary>
    public int NoticeShortfallDays { get; set; }
    public string? Reason { get; set; }
    public string Status { get; set; } = string.Empty;
    public bool EligibleForRehire { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string? ExitInterviewNotes { get; set; }
    public string? Notes { get; set; }
    public int ClearancePending { get; set; }
    public List<SeparationClearanceItemDto> Clearance { get; set; } = new();
}

public class SeparationClearanceItemDto
{
    public Guid Id { get; set; }
    public int Sequence { get; set; }
    public string Department { get; set; } = string.Empty;
    public string Item { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? ClearedBy { get; set; }
    public DateTime? ClearedAt { get; set; }
    public string? Remarks { get; set; }
}

public class CreateSeparationDto
{
    public Guid EmployeeId { get; set; }
    public string SeparationType { get; set; } = "Resignation";
    public DateTime NoticeDate { get; set; }
    public int NoticePeriodDays { get; set; } = 30;
    /// <summary>Requested last working day; defaults to notice date + notice period.</summary>
    public DateTime? LastWorkingDay { get; set; }
    public string? Reason { get; set; }
    public string? Notes { get; set; }
}

public class SeparationDecisionDto
{
    public string? Comments { get; set; }
}

public class ClearSeparationItemDto
{
    /// <summary>Item to update; alternatively give <see cref="Department"/>.</summary>
    public Guid ItemId { get; set; }
    /// <summary>Clearance department (e.g. IT, Finance), used when no item id is given.</summary>
    public string? Department { get; set; }
    /// <summary>Cleared | NotApplicable | Pending</summary>
    public string Status { get; set; } = "Cleared";
    public string? Remarks { get; set; }
}

public class CompleteSeparationDto
{
    public bool EligibleForRehire { get; set; } = true;
    public string? ExitInterviewNotes { get; set; }
}

public class WithdrawSeparationDto
{
    public string? Reason { get; set; }
}
