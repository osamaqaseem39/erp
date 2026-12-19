namespace ERP.Domain.HRM;

/// <summary>Reusable HR letter with {{Placeholders}} filled from the employee record (Questech HRMS §4).</summary>
public class LetterTemplate : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    /// <summary>Appointment | Experience | SalaryCertificate | Confirmation | Promotion | Warning | NOC | Relieving | Other</summary>
    public string LetterType { get; set; } = "Other";
    public string Subject { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    /// <summary>When set, generated letters go through the approval engine before they are issued.</summary>
    public bool RequiresApproval { get; set; } = true;
}

/// <summary>A letter generated for one employee; its text is frozen when generated.</summary>
public class HrLetter : BaseEntity
{
    public Guid EmployeeId { get; set; }
    public Guid? TemplateId { get; set; }
    public string LetterNumber { get; set; } = string.Empty;
    public string LetterType { get; set; } = "Other";
    public string Subject { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    /// <summary>PendingApproval | Issued | Rejected | Cancelled</summary>
    public string Status { get; set; } = "PendingApproval";
    public DateTime? IssuedAt { get; set; }
    public string? IssuedBy { get; set; }
    public string? Notes { get; set; }

    public Employee? Employee { get; set; }
}
