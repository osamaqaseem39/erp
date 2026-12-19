namespace ERP.Shared.DTOs.HRM;

public class EmployeeDocumentDto
{
    public Guid Id { get; set; }
    public Guid EmployeeId { get; set; }
    public string? EmployeeName { get; set; }
    public string DocumentType { get; set; } = string.Empty;
    public string DocumentName { get; set; } = string.Empty;
    public string? DocumentNumber { get; set; }
    public bool HasFile { get; set; }
    public string? OriginalFileName { get; set; }
    public string? ContentType { get; set; }
    public long FileSize { get; set; }
    public DateTime UploadedAt { get; set; }
    public DateTime? IssueDate { get; set; }
    public DateTime? ExpiryDate { get; set; }
    public bool IsSensitive { get; set; }
    public string? Notes { get; set; }
    /// <summary>Valid, ExpiringSoon, Expired or NoExpiry.</summary>
    public string ExpiryStatus { get; set; } = "NoExpiry";
    public int? DaysToExpiry { get; set; }
}

public class SaveEmployeeDocumentDto
{
    public Guid EmployeeId { get; set; }
    public string DocumentType { get; set; } = string.Empty;
    public string DocumentName { get; set; } = string.Empty;
    public string? DocumentNumber { get; set; }
    public DateTime? IssueDate { get; set; }
    public DateTime? ExpiryDate { get; set; }
    public bool IsSensitive { get; set; }
    public string? Notes { get; set; }
}

public class EmployeeDocumentFile
{
    public byte[] Content { get; set; } = Array.Empty<byte>();
    public string FileName { get; set; } = "document";
    public string ContentType { get; set; } = "application/octet-stream";
}
