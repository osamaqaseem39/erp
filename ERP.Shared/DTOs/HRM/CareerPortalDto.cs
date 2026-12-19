namespace ERP.Shared.DTOs.HRM;

public class CareerSiteDto
{
    public Guid? Id { get; set; }
    public string Slug { get; set; } = string.Empty;
    public bool IsPublished { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string? Headline { get; set; }
    public string? About { get; set; }
    public string? BrandColor { get; set; }
    public string? LogoUrl { get; set; }
    public string? ContactEmail { get; set; }
    public string ConsentText { get; set; } = string.Empty;
    public int RetentionDays { get; set; } = 365;
    /// <summary>Portal path once published, e.g. /careers/acme.</summary>
    public string? PublicPath { get; set; }
    public int PublishedJobs { get; set; }
}

public class SaveCareerSiteDto
{
    public string Slug { get; set; } = string.Empty;
    public bool IsPublished { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string? Headline { get; set; }
    public string? About { get; set; }
    public string? BrandColor { get; set; }
    public string? LogoUrl { get; set; }
    public string? ContactEmail { get; set; }
    public string? ConsentText { get; set; }
    public int RetentionDays { get; set; } = 365;
}

public class PublicJobDto
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Department { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public string EmploymentType { get; set; } = string.Empty;
    public string? ExperienceLevel { get; set; }
    public string? SalaryRange { get; set; }
    public DateTime? PostedAt { get; set; }
    public DateTime? ClosingDate { get; set; }
    public string? Description { get; set; }
    public string? Requirements { get; set; }
    public string? Responsibilities { get; set; }
    public string? Benefits { get; set; }
    public string? SkillsRequired { get; set; }
}

public class PublicCareerSiteDto
{
    public string Slug { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? Headline { get; set; }
    public string? About { get; set; }
    public string? BrandColor { get; set; }
    public string? LogoUrl { get; set; }
    public string? ContactEmail { get; set; }
    public string ConsentText { get; set; } = string.Empty;
    public int RetentionDays { get; set; }
    public List<PublicJobDto> Jobs { get; set; } = new();
}

public class PublicApplyDto
{
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? City { get; set; }
    public string? CurrentPosition { get; set; }
    public string? CurrentCompany { get; set; }
    public int? YearsOfExperience { get; set; }
    public string? LinkedInProfile { get; set; }
    public string? CoverLetter { get; set; }
    public bool Consent { get; set; }
    /// <summary>Campaign or channel (e.g. utm_source=linkedin).</summary>
    public string? Source { get; set; }
    /// <summary>Honeypot: real people leave this empty.</summary>
    public string? Website { get; set; }
}

public class PublicApplyResultDto
{
    public string TrackingCode { get; set; } = string.Empty;
    public string JobTitle { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

public class PublicApplicationStatusDto
{
    public string TrackingCode { get; set; } = string.Empty;
    public string JobTitle { get; set; } = string.Empty;
    public DateTime AppliedAt { get; set; }
    /// <summary>Received, Under review, Interview, Offer, Hired, Not selected, Withdrawn.</summary>
    public string Stage { get; set; } = string.Empty;
}

public class RecruitmentAnalyticsDto
{
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    public int Applications { get; set; }
    public int FromPortal { get; set; }
    public int Hired { get; set; }
    public decimal HireRatePercent { get; set; }
    public List<AnalyticsBucketDto> BySource { get; set; } = new();
    public List<AnalyticsBucketDto> ByJob { get; set; } = new();
    public List<AnalyticsBucketDto> ByStatus { get; set; } = new();
}

public class AnalyticsBucketDto
{
    public string Name { get; set; } = string.Empty;
    public int Applications { get; set; }
    public int Hired { get; set; }
}
