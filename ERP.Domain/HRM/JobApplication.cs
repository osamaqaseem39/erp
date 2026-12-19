using ERP.Domain;

namespace ERP.Domain.HRM;

public class JobApplication : BaseEntity
{
    public Guid JobOpeningId { get; set; }
    public Guid CandidateId { get; set; }
    public string ResumePath { get; set; } = string.Empty;
    public string ResumeUrl { get; set; } = string.Empty;
    public DateTime AppliedDate { get; set; }
    public string Status { get; set; } = "Applied"; // Applied, Shortlisted, Interviewed, Rejected, Hired
    public string CoverLetter { get; set; } = string.Empty;
    public string? Notes { get; set; }
    /// <summary>Where the application came from: "Career portal", a campaign tag (utm_source), "Referral", "Manual".</summary>
    public string? Source { get; set; }
    /// <summary>Code the candidate uses to check their application status on the portal.</summary>
    public string? TrackingCode { get; set; }
    public string? ResumeFileName { get; set; }
    public DateTime? ConsentAt { get; set; }
    /// <summary>Personal data is erased after this date unless the candidate was hired.</summary>
    public DateTime? RetainUntil { get; set; }
    public DateTime? ErasedAt { get; set; }
    
    // Navigation properties
    public JobOpening JobOpening { get; set; } = null!;
    public Candidate Candidate { get; set; } = null!;
    public ICollection<Interview> Interviews { get; set; } = new List<Interview>();
}
