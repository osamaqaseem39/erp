namespace ERP.Shared.DTOs.HRM;

public class LetterTemplateDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string LetterType { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public bool RequiresApproval { get; set; }
    public bool IsActive { get; set; }
}

public class SaveLetterTemplateDto
{
    public string Name { get; set; } = string.Empty;
    public string LetterType { get; set; } = "Other";
    public string Subject { get; set; } = string.Empty;
    /// <summary>Text with placeholders such as {{EmployeeName}}, {{JobTitle}}, {{DateHired}}, {{BaseSalary}}.</summary>
    public string Body { get; set; } = string.Empty;
    public bool RequiresApproval { get; set; } = true;
    public bool IsActive { get; set; } = true;
}

public class HrLetterDto
{
    public Guid Id { get; set; }
    public Guid EmployeeId { get; set; }
    public string? EmployeeName { get; set; }
    public Guid? TemplateId { get; set; }
    public string LetterNumber { get; set; } = string.Empty;
    public string LetterType { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime? IssuedAt { get; set; }
    public string? Notes { get; set; }
}

public class GenerateHrLetterDto
{
    public Guid TemplateId { get; set; }
    public Guid EmployeeId { get; set; }
    /// <summary>Extra values for custom placeholders, e.g. {"Reason": "..."} fills {{Reason}}.</summary>
    public Dictionary<string, string>? Values { get; set; }
    /// <summary>Custom placeholder values as "Key: value" lines, e.g. "Reason: Visa application" fills {{Reason}}.</summary>
    public string? ValuesText { get; set; }
    public string? Notes { get; set; }
}

public class HrLetterDecisionDto
{
    public string? Comments { get; set; }
}
