namespace ERP.Domain.HRM;

/// <summary>
/// A company's public career portal (Questech HRMS §5): branded page, published vacancies, online applications,
/// consent and retention. Off until HR publishes it under a slug: /careers/{slug}.
/// </summary>
public class CareerSite : BaseEntity
{
    public string Slug { get; set; } = string.Empty;
    public bool IsPublished { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string? Headline { get; set; }
    public string? About { get; set; }
    public string? BrandColor { get; set; }
    public string? LogoUrl { get; set; }
    public string? ContactEmail { get; set; }
    public string ConsentText { get; set; } = string.Empty;
    /// <summary>How long applicants' personal data is kept (days) before it is erased; hired candidates are kept.</summary>
    public int RetentionDays { get; set; } = 365;
}
