using ERP.Shared.DTOs;

namespace ERP.Shared.DTOs.HRM;

public class JobApplicationDto : BaseDto
{
    public Guid JobOpeningId { get; set; }
    public Guid CandidateId { get; set; }
    public string Status { get; set; } = "Applied";
    public DateTime AppliedDate { get; set; }
    public string CoverLetter { get; set; } = string.Empty;
    public string ResumePath { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public string? Source { get; set; }
    public string? TrackingCode { get; set; }
    public string? ResumeFileName { get; set; }
    public DateTime? ConsentAt { get; set; }
    public DateTime? RetainUntil { get; set; }
    public DateTime? ErasedAt { get; set; }
    public bool HasCv => !string.IsNullOrWhiteSpace(ResumePath);
}

public class CreateJobApplicationDto : CreateDto
{
    public Guid JobOpeningId { get; set; }
    public Guid CandidateId { get; set; }
    public string Status { get; set; } = "Applied";
    public DateTime AppliedDate { get; set; }
    public string CoverLetter { get; set; } = string.Empty;
    public string ResumePath { get; set; } = string.Empty;
    public string? Notes { get; set; }
}

public class UpdateJobApplicationDto : UpdateDto
{
    public Guid? JobOpeningId { get; set; }
    public Guid? CandidateId { get; set; }
    public string? Status { get; set; }
    public DateTime? AppliedDate { get; set; }
    public string? CoverLetter { get; set; }
    public string? ResumePath { get; set; }
    public string? Notes { get; set; }
}