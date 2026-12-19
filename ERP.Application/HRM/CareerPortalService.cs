using System.Security.Cryptography;
using System.Text.RegularExpressions;
using ERP.Application.Core;
using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Shared.Abstractions;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Application.HRM;

public interface ICareerPortalService
{
    Task<CareerSiteDto> GetSiteAsync(Guid tenantId);
    Task<CareerSiteDto> SaveSiteAsync(SaveCareerSiteDto dto, Guid tenantId, Guid userId);
    Task SetJobPublishedAsync(Guid jobId, bool published, Guid tenantId, Guid userId);
    Task<RecruitmentAnalyticsDto> AnalyticsAsync(Guid tenantId, DateTime? from, DateTime? to);
    Task<(byte[] content, string fileName)> GetResumeAsync(Guid applicationId, Guid tenantId);

    Task<PublicCareerSiteDto> PublicSiteAsync(string slug);
    Task<PublicJobDto> PublicJobAsync(string slug, Guid jobId);
    Task<PublicApplyResultDto> ApplyAsync(string slug, Guid jobId, PublicApplyDto dto, string? fileName, byte[]? cv);
    Task<PublicApplicationStatusDto> TrackAsync(string slug, string trackingCode);

    /// <summary>Erases personal data of applications past their retention date (hired candidates are kept).</summary>
    Task<int> EraseExpiredAsync(DateTime utcNow, CancellationToken ct = default);
}

/// <summary>
/// Public career portal (Questech HRMS §5): branded page per company, published vacancies, online applications with
/// CV upload and explicit consent, application tracking by code, source analytics, retention-based erasure.
/// </summary>
public class CareerPortalService : ICareerPortalService
{
    public const string PortalSource = "Career portal";
    public const int MaxCvBytes = 5 * 1024 * 1024;
    public const string DefaultConsent =
        "I agree that {Company} may store and process the personal data and CV I submit to assess my application. " +
        "My data will be kept for {Days} days and then erased unless I am hired.";
    private static readonly Regex SlugRx = new("^[a-z0-9](?:[a-z0-9-]{1,58}[a-z0-9])$", RegexOptions.Compiled);
    private static readonly Regex EmailRx = new(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.Compiled);
    private static readonly Regex ColorRx = new("^#[0-9a-fA-F]{6}$", RegexOptions.Compiled);
    private static readonly HashSet<string> CvExtensions = new(StringComparer.OrdinalIgnoreCase) { ".pdf", ".doc", ".docx" };
    private static readonly string[] ReservedSlugs = { "admin", "api", "login", "careers", "www", "app", "portal" };

    private readonly ERPDbContext _db;
    private readonly IEmployeeDocumentStorage? _storage;
    private readonly ITenantEmailSender? _email;
    private readonly ILogger<CareerPortalService>? _logger;

    public CareerPortalService(ERPDbContext db, IEmployeeDocumentStorage? storage = null, ITenantEmailSender? email = null,
        ILogger<CareerPortalService>? logger = null)
    {
        _db = db;
        _storage = storage;
        _email = email;
        _logger = logger;
    }

    // ---------------- Admin ----------------

    public async Task<CareerSiteDto> GetSiteAsync(Guid tenantId)
    {
        var site = await _db.CareerSites.AsNoTracking().FirstOrDefaultAsync(s => s.TenantId == tenantId);
        var published = await _db.JobOpenings.CountAsync(j => j.TenantId == tenantId && j.IsActive && j.IsPublished && j.Status == "Open");
        if (site == null)
            return new CareerSiteDto { ConsentText = DefaultConsent, RetentionDays = 365, PublishedJobs = published };
        return Map(site, published);
    }

    public async Task<CareerSiteDto> SaveSiteAsync(SaveCareerSiteDto dto, Guid tenantId, Guid userId)
    {
        var slug = (dto.Slug ?? "").Trim().ToLowerInvariant();
        if (!SlugRx.IsMatch(slug) || ReservedSlugs.Contains(slug))
            throw new ValidationException("Web address must be 3–60 lowercase letters, numbers or hyphens (e.g. acme-careers).");
        if (string.IsNullOrWhiteSpace(dto.DisplayName)) throw new ValidationException("Company name is required.");
        if (dto.RetentionDays is < 30 or > 3650) throw new ValidationException("Retention must be between 30 and 3650 days.");
        if (!string.IsNullOrWhiteSpace(dto.BrandColor) && !ColorRx.IsMatch(dto.BrandColor.Trim()))
            throw new ValidationException("Brand colour must look like #1E5EFF.");
        if (!string.IsNullOrWhiteSpace(dto.LogoUrl) && !dto.LogoUrl.Trim().StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new ValidationException("Logo URL must start with https://.");
        if (!string.IsNullOrWhiteSpace(dto.ContactEmail) && !EmailRx.IsMatch(dto.ContactEmail.Trim()))
            throw new ValidationException("Contact email is not valid.");
        if (await _db.CareerSites.AnyAsync(s => s.Slug == slug && s.TenantId != tenantId))
            throw new ConflictException("That web address is taken; choose another.");

        var site = await _db.CareerSites.FirstOrDefaultAsync(s => s.TenantId == tenantId);
        if (site == null)
        {
            site = new CareerSite { Id = Guid.NewGuid(), TenantId = tenantId, CreatedBy = userId.ToString() };
            _db.CareerSites.Add(site);
        }
        site.Slug = slug;
        site.IsPublished = dto.IsPublished;
        site.DisplayName = dto.DisplayName.Trim();
        site.Headline = dto.Headline?.Trim();
        site.About = dto.About?.Trim();
        site.BrandColor = string.IsNullOrWhiteSpace(dto.BrandColor) ? null : dto.BrandColor.Trim();
        site.LogoUrl = string.IsNullOrWhiteSpace(dto.LogoUrl) ? null : dto.LogoUrl.Trim();
        site.ContactEmail = string.IsNullOrWhiteSpace(dto.ContactEmail) ? null : dto.ContactEmail.Trim();
        site.ConsentText = string.IsNullOrWhiteSpace(dto.ConsentText) ? DefaultConsent : dto.ConsentText.Trim();
        site.RetentionDays = dto.RetentionDays;
        site.UpdatedAt = DateTime.UtcNow;
        site.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return await GetSiteAsync(tenantId);
    }

    public async Task SetJobPublishedAsync(Guid jobId, bool published, Guid tenantId, Guid userId)
    {
        var job = await _db.JobOpenings.FirstOrDefaultAsync(j => j.Id == jobId && j.TenantId == tenantId && j.IsActive)
                  ?? throw new NotFoundException("Job opening not found.");
        if (published && job.Status != "Open") throw new ConflictException("Only an open position can be published.");
        if (published && string.IsNullOrWhiteSpace(job.Description)) throw new ValidationException("Add a description before publishing.");
        job.IsPublished = published;
        job.PublishedAt = published ? job.PublishedAt ?? DateTime.UtcNow : job.PublishedAt;
        job.UpdatedAt = DateTime.UtcNow;
        job.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
    }

    public async Task<RecruitmentAnalyticsDto> AnalyticsAsync(Guid tenantId, DateTime? from, DateTime? to)
    {
        var t = (to ?? DateTime.UtcNow).Date.AddDays(1);
        var f = (from ?? t.AddDays(-90)).Date;
        var rows = await _db.JobApplications.AsNoTracking().Include(a => a.JobOpening)
            .Where(a => a.TenantId == tenantId && a.IsActive && a.AppliedDate >= f && a.AppliedDate < t)
            .Select(a => new { a.Source, a.Status, Job = a.JobOpening.Title }).ToListAsync();
        static bool IsHired(string s) => s.Equals("Hired", StringComparison.OrdinalIgnoreCase) || s.Equals("Hire", StringComparison.OrdinalIgnoreCase);
        List<AnalyticsBucketDto> By(Func<dynamic, string> key) => rows.GroupBy(r => (string)key(r))
            .Select(g => new AnalyticsBucketDto { Name = g.Key, Applications = g.Count(), Hired = g.Count(x => IsHired(x.Status)) })
            .OrderByDescending(b => b.Applications).ToList();
        var hired = rows.Count(r => IsHired(r.Status));
        return new RecruitmentAnalyticsDto
        {
            From = f, To = t.AddDays(-1), Applications = rows.Count, Hired = hired,
            FromPortal = rows.Count(r => r.Source != null && r.Source.StartsWith(PortalSource)),
            HireRatePercent = rows.Count == 0 ? 0 : Math.Round(100m * hired / rows.Count, 1),
            BySource = By(r => string.IsNullOrWhiteSpace((string?)r.Source) ? "Manual" : (string)r.Source),
            ByJob = By(r => (string)r.Job),
            ByStatus = By(r => (string)r.Status)
        };
    }

    public async Task<(byte[] content, string fileName)> GetResumeAsync(Guid applicationId, Guid tenantId)
    {
        var a = await _db.JobApplications.AsNoTracking().FirstOrDefaultAsync(x => x.Id == applicationId && x.TenantId == tenantId)
                ?? throw new NotFoundException("Application not found.");
        if (_storage == null || string.IsNullOrWhiteSpace(a.ResumePath)) throw new NotFoundException("No CV on file.");
        var bytes = await _storage.ReadAsync(tenantId, a.ResumePath) ?? throw new NotFoundException("CV file is missing.");
        return (bytes, a.ResumeFileName ?? "cv");
    }

    // ---------------- Public ----------------

    private async Task<CareerSite> PublishedSiteAsync(string slug)
    {
        var s = (slug ?? "").Trim().ToLowerInvariant();
        return await _db.CareerSites.AsNoTracking().FirstOrDefaultAsync(x => x.Slug == s && x.IsPublished && x.IsActive)
               ?? throw new NotFoundException("Career page not found.");
    }

    private IQueryable<JobOpening> LiveJobs(Guid tenantId)
    {
        var today = DateTime.UtcNow.Date;
        return _db.JobOpenings.AsNoTracking().Where(j => j.TenantId == tenantId && j.IsActive && j.IsPublished && j.Status == "Open"
                                                         && (j.ClosingDate == null || j.ClosingDate >= today));
    }

    public async Task<PublicCareerSiteDto> PublicSiteAsync(string slug)
    {
        var site = await PublishedSiteAsync(slug);
        var jobs = await LiveJobs(site.TenantId).OrderByDescending(j => j.PublishedAt).ToListAsync();
        return new PublicCareerSiteDto
        {
            Slug = site.Slug, DisplayName = site.DisplayName, Headline = site.Headline, About = site.About, BrandColor = site.BrandColor,
            LogoUrl = site.LogoUrl, ContactEmail = site.ContactEmail, RetentionDays = site.RetentionDays,
            ConsentText = Consent(site), Jobs = jobs.Select(j => MapJob(j, full: false)).ToList()
        };
    }

    public async Task<PublicJobDto> PublicJobAsync(string slug, Guid jobId)
    {
        var site = await PublishedSiteAsync(slug);
        var job = await LiveJobs(site.TenantId).FirstOrDefaultAsync(j => j.Id == jobId) ?? throw new NotFoundException("This vacancy is no longer open.");
        return MapJob(job, full: true);
    }

    public async Task<PublicApplyResultDto> ApplyAsync(string slug, Guid jobId, PublicApplyDto dto, string? fileName, byte[]? cv)
    {
        var site = await PublishedSiteAsync(slug);
        var job = await LiveJobs(site.TenantId).FirstOrDefaultAsync(j => j.Id == jobId) ?? throw new NotFoundException("This vacancy is no longer open.");

        // Bots fill every field; pretend success so they learn nothing.
        if (!string.IsNullOrWhiteSpace(dto.Website))
            return new PublicApplyResultDto { TrackingCode = NewCode(), JobTitle = job.Title, Message = "Thank you, your application was received." };

        if (!dto.Consent) throw new ValidationException("Please agree to the data-processing statement to apply.");
        var first = Clean(dto.FirstName, 100);
        var last = Clean(dto.LastName, 100);
        var email = Clean(dto.Email, 255)?.ToLowerInvariant();
        if (first == null || last == null) throw new ValidationException("First and last name are required.");
        if (email == null || !EmailRx.IsMatch(email)) throw new ValidationException("A valid email address is required.");
        if (dto.YearsOfExperience is < 0 or > 60) throw new ValidationException("Years of experience looks wrong.");
        if (cv == null || cv.Length == 0) throw new ValidationException("Please attach your CV.");
        if (cv.Length > MaxCvBytes) throw new ValidationException("CV must be 5 MB or smaller.");
        var ext = Path.GetExtension(fileName ?? "");
        if (!CvExtensions.Contains(ext)) throw new ValidationException("CV must be a PDF or Word document.");
        if (!LooksLikeDocument(cv, ext)) throw new ValidationException("The CV file does not look like a PDF or Word document.");

        var candidate = await _db.Candidates.FirstOrDefaultAsync(c => c.TenantId == site.TenantId && c.Email == email && c.IsActive);
        if (candidate != null && await _db.JobApplications.AnyAsync(a => a.CandidateId == candidate.Id && a.JobOpeningId == job.Id && a.IsActive && a.ErasedAt == null))
            throw new ConflictException("You have already applied for this position. Use your tracking code to check its status.");

        var now = DateTime.UtcNow;
        if (candidate == null)
        {
            candidate = new Candidate { Id = Guid.NewGuid(), TenantId = site.TenantId, Email = email, Status = "Active", CreatedBy = "career-portal", CreatedAt = now };
            _db.Candidates.Add(candidate);
        }
        candidate.FirstName = first;
        candidate.LastName = last;
        candidate.Phone = Clean(dto.Phone, 50) ?? candidate.Phone;
        candidate.City = Clean(dto.City, 100) ?? candidate.City;
        candidate.CurrentPosition = Clean(dto.CurrentPosition, 150) ?? candidate.CurrentPosition;
        candidate.CurrentCompany = Clean(dto.CurrentCompany, 200) ?? candidate.CurrentCompany;
        candidate.YearsOfExperience = dto.YearsOfExperience ?? candidate.YearsOfExperience;
        candidate.LinkedInProfile = Clean(dto.LinkedInProfile, 300) ?? candidate.LinkedInProfile;
        candidate.UpdatedAt = now;

        var app = new JobApplication
        {
            Id = Guid.NewGuid(), TenantId = site.TenantId, JobOpeningId = job.Id, CandidateId = candidate.Id, AppliedDate = now,
            Status = "Applied", CoverLetter = Clean(dto.CoverLetter, 4000) ?? string.Empty, ResumeUrl = string.Empty, ResumePath = string.Empty,
            ResumeFileName = Path.GetFileName(fileName)!.Length > 200 ? "cv" + ext : Path.GetFileName(fileName),
            Source = string.IsNullOrWhiteSpace(dto.Source) ? PortalSource : $"{PortalSource}: {Clean(dto.Source, 60)}",
            TrackingCode = NewCode(), ConsentAt = now, RetainUntil = now.AddDays(site.RetentionDays),
            CreatedAt = now, CreatedBy = "career-portal", IsActive = true
        };
        if (_storage != null) app.ResumePath = await _storage.SaveAsync(site.TenantId, app.Id, "cv" + ext.ToLowerInvariant(), cv);
        _db.JobApplications.Add(app);

        var recipients = new List<Guid>();
        if (job.PostedBy != Guid.Empty) recipients.Add(job.PostedBy);
        if (job.HiringManagerId is { } hm)
            recipients.AddRange(await _db.Users.AsNoTracking().Where(u => u.TenantId == site.TenantId && u.EmployeeId == hm).Select(u => u.Id).ToListAsync());
        foreach (var u in recipients.Distinct())
            Notify.Add(_db, site.TenantId, u, "JobApplication", $"New application: {job.Title}",
                $"{first} {last} applied via the career portal ({app.Source}).", "/m/hr/applications", "hrm.application", app.Id);

        await _db.SaveChangesAsync();

        if (_email != null)
        {
            try
            {
                await _email.TrySendAsync(site.TenantId, email, $"Application received: {job.Title}",
                    $"Dear {first},\n\nThank you for applying for {job.Title} at {site.DisplayName}.\n" +
                    $"Your tracking code is {app.TrackingCode}. Use it on our career page to check your application.\n\n{site.DisplayName}");
            }
            catch (Exception ex) { _logger?.LogWarning(ex, "Application confirmation email failed for {App}.", app.Id); }
        }

        return new PublicApplyResultDto
        {
            TrackingCode = app.TrackingCode!, JobTitle = job.Title,
            Message = $"Thank you, {first}. Your application was received. Keep your tracking code {app.TrackingCode} to check its status."
        };
    }

    public async Task<PublicApplicationStatusDto> TrackAsync(string slug, string trackingCode)
    {
        var site = await PublishedSiteAsync(slug);
        var code = (trackingCode ?? "").Trim().ToUpperInvariant();
        var a = await _db.JobApplications.AsNoTracking().Include(x => x.JobOpening)
                    .FirstOrDefaultAsync(x => x.TenantId == site.TenantId && x.TrackingCode == code && x.IsActive && x.ErasedAt == null)
                ?? throw new NotFoundException("No application found for that code.");
        return new PublicApplicationStatusDto { TrackingCode = code, JobTitle = a.JobOpening.Title, AppliedAt = a.AppliedDate, Stage = Stage(a.Status) };
    }

    public async Task<int> EraseExpiredAsync(DateTime utcNow, CancellationToken ct = default)
    {
        var due = await _db.JobApplications.Include(a => a.Candidate)
            .Where(a => a.RetainUntil != null && a.RetainUntil < utcNow && a.ErasedAt == null && a.Status != "Hired" && a.Status != "Hire")
            .Take(100).ToListAsync(ct);
        foreach (var a in due)
        {
            if (_storage != null && !string.IsNullOrWhiteSpace(a.ResumePath))
            {
                try { await _storage.DeleteAsync(a.TenantId, a.ResumePath, ct); }
                catch (Exception ex) { _logger?.LogWarning(ex, "Could not delete CV for application {Id}.", a.Id); }
            }
            a.ResumePath = string.Empty;
            a.ResumeFileName = null;
            a.CoverLetter = string.Empty;
            a.Notes = null;
            a.ErasedAt = utcNow;
            a.UpdatedAt = utcNow;
            a.UpdatedBy = "retention";
            var c = a.Candidate;
            var keep = await _db.JobApplications.AnyAsync(x => x.CandidateId == c.Id && x.Id != a.Id
                && (x.ErasedAt == null && (x.RetainUntil == null || x.RetainUntil >= utcNow) || x.Status == "Hired" || x.Status == "Hire"), ct);
            if (!keep && c.Status != "Hired")
            {
                c.FirstName = "Erased";
                c.LastName = "Applicant";
                c.Email = $"erased-{c.Id:N}@invalid.local";
                c.Phone = c.Address = c.City = c.State = c.ZipCode = c.Country = null;
                c.DateOfBirth = null;
                c.Gender = c.CurrentPosition = c.CurrentCompany = c.Skills = c.Education = c.Experience = c.LinkedInProfile = c.PortfolioUrl = c.Notes = null;
                c.YearsOfExperience = null;
                c.Status = "Inactive";
                c.UpdatedAt = utcNow;
                c.UpdatedBy = "retention";
            }
        }
        if (due.Count > 0) await _db.SaveChangesAsync(ct);
        return due.Count;
    }

    // ---------------- Helpers ----------------

    public static string Stage(string status) => status switch
    {
        "Applied" => "Received",
        "Screening" or "Shortlisted" => "Under review",
        "Interview" or "Interviewed" => "Interview",
        "Offer" => "Offer",
        "Hired" or "Hire" => "Hired",
        "Rejected" => "Not selected",
        "Withdrawn" => "Withdrawn",
        _ => "Under review"
    };

    private static string Consent(CareerSite s) =>
        s.ConsentText.Replace("{Company}", s.DisplayName).Replace("{Days}", s.RetentionDays.ToString());

    private static string? Clean(string? v, int max)
    {
        if (string.IsNullOrWhiteSpace(v)) return null;
        var t = v.Trim();
        return t.Length > max ? t[..max] : t;
    }

    private static string NewCode()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        Span<byte> b = stackalloc byte[10];
        RandomNumberGenerator.Fill(b);
        var chars = new char[10];
        for (var i = 0; i < 10; i++) chars[i] = alphabet[b[i] % alphabet.Length];
        return new string(chars);
    }

    /// <summary>Magic-byte check: PDF "%PDF", DOCX zip "PK", legacy DOC OLE header.</summary>
    private static bool LooksLikeDocument(byte[] c, string ext) => ext.ToLowerInvariant() switch
    {
        ".pdf" => c.Length > 4 && c[0] == 0x25 && c[1] == 0x50 && c[2] == 0x44 && c[3] == 0x46,
        ".docx" => c.Length > 4 && c[0] == 0x50 && c[1] == 0x4B,
        ".doc" => c.Length > 8 && c[0] == 0xD0 && c[1] == 0xCF && c[2] == 0x11 && c[3] == 0xE0,
        _ => false
    };

    private static CareerSiteDto Map(CareerSite s, int published) => new()
    {
        Id = s.Id, Slug = s.Slug, IsPublished = s.IsPublished, DisplayName = s.DisplayName, Headline = s.Headline, About = s.About,
        BrandColor = s.BrandColor, LogoUrl = s.LogoUrl, ContactEmail = s.ContactEmail, ConsentText = s.ConsentText,
        RetentionDays = s.RetentionDays, PublicPath = $"/careers/{s.Slug}", PublishedJobs = published
    };

    private static PublicJobDto MapJob(JobOpening j, bool full) => new()
    {
        Id = j.Id, Title = j.Title, Department = j.Department, Location = j.Location, EmploymentType = j.EmploymentType,
        ExperienceLevel = NullIfEmpty(j.ExperienceLevel), SalaryRange = NullIfEmpty(j.SalaryRange), PostedAt = j.PublishedAt ?? j.PostedDate,
        ClosingDate = j.ClosingDate, Description = full ? j.Description : Teaser(j.Description),
        Requirements = full ? j.Requirements : null, Responsibilities = full ? j.Responsibilities : null,
        Benefits = full ? j.Benefits : null, SkillsRequired = NullIfEmpty(j.SkillsRequired)
    };

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
    private static string? Teaser(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Length <= 240 ? s : s[..240].TrimEnd() + "…";
}
