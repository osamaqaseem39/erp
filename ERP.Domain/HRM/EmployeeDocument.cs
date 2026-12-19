using ERP.Domain;

namespace ERP.Domain.HRM;

public class EmployeeDocument : BaseEntity
{
    public Guid EmployeeId { get; set; }
    public string DocumentType { get; set; } = string.Empty; // CNIC, Passport, Contract, Certificate, Other
    public string DocumentName { get; set; } = string.Empty;
    public string? DocumentNumber { get; set; }
    /// <summary>Relative storage path of the attached file (empty until a file is uploaded).</summary>
    public string FileUrl { get; set; } = string.Empty;
    public string? OriginalFileName { get; set; }
    public string? ContentType { get; set; }
    public long FileSize { get; set; }
    public Guid UploadedBy { get; set; }
    public DateTime UploadedAt { get; set; }
    public DateTime? IssueDate { get; set; }
    public DateTime? ExpiryDate { get; set; }
    public bool IsSensitive { get; set; }
    public string? Notes { get; set; }

    // Navigation property
    public Employee Employee { get; set; } = null!;
}
