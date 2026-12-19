using ERP.Application.HRM;
using ERP.Domain.Core;
using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Shared.Abstractions;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.HRM;

/// <summary>Questech HRMS §5 public career portal.</summary>
public class CareerPortalTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();
    private static readonly Guid Hr = Guid.NewGuid();
    private static readonly byte[] Pdf = "%PDF-1.7 test"u8.ToArray();

    private sealed class MemStore : IEmployeeDocumentStorage
    {
        public Dictionary<string, byte[]> Files { get; } = new();
        public Task<string> SaveAsync(Guid t, Guid id, string name, byte[] c, CancellationToken ct = default) { var p = $"{t}/{id}/{name}"; Files[p] = c; return Task.FromResult(p); }
        public Task<byte[]?> ReadAsync(Guid t, string p, CancellationToken ct = default) => Task.FromResult(Files.GetValueOrDefault(p));
        public Task DeleteAsync(Guid t, string p, CancellationToken ct = default) { Files.Remove(p); return Task.CompletedTask; }
    }

    private static async Task<(ERPDbContext db, CareerPortalService svc, MemStore store, JobOpening job)> SetupAsync(bool publishSite = true)
    {
        var db = new ERPDbContext(new DbContextOptionsBuilder<ERPDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Users.Add(new User { Id = Hr, TenantId = Tenant, Username = "hr", Email = "hr@x.test", PrimaryEmail = "hr@x.test", FirstName = "H", LastName = "R", FullName = "HR", PasswordSalt = "s" });
        var job = new JobOpening
        {
            Id = Guid.NewGuid(), TenantId = Tenant, Title = "Payroll Officer", Description = "Run payroll", Department = "Finance", Location = "Lahore",
            EmploymentType = "Full-time", Status = "Open", PostedDate = DateTime.UtcNow, PostedBy = Hr, IsActive = true
        };
        db.JobOpenings.Add(job);
        await db.SaveChangesAsync();
        var store = new MemStore();
        var svc = new CareerPortalService(db, store);
        await svc.SaveSiteAsync(new SaveCareerSiteDto { Slug = "acme", DisplayName = "Acme", IsPublished = publishSite, RetentionDays = 180 }, Tenant, Hr);
        return (db, svc, store, job);
    }

    private static PublicApplyDto Applicant(string email = "sara@mail.test") => new()
    {
        FirstName = "Sara", LastName = "Khan", Email = email, Consent = true, YearsOfExperience = 4, Source = "linkedin"
    };

    [Fact]
    public async Task Site_Setup_Validation_And_SlugUniqueness()
    {
        var (db, svc, _, _) = await SetupAsync();
        await Assert.ThrowsAsync<ValidationException>(() => svc.SaveSiteAsync(new SaveCareerSiteDto { Slug = "A B", DisplayName = "x" }, Tenant, Hr));
        await Assert.ThrowsAsync<ValidationException>(() => svc.SaveSiteAsync(new SaveCareerSiteDto { Slug = "api", DisplayName = "x" }, Tenant, Hr));
        await Assert.ThrowsAsync<ValidationException>(() => svc.SaveSiteAsync(new SaveCareerSiteDto { Slug = "acme", DisplayName = "x", LogoUrl = "http://x" }, Tenant, Hr));
        await Assert.ThrowsAsync<ConflictException>(() => svc.SaveSiteAsync(new SaveCareerSiteDto { Slug = "acme", DisplayName = "Other" }, Other, Hr));
        var site = await svc.GetSiteAsync(Tenant);
        Assert.Equal("/careers/acme", site.PublicPath);
        Assert.Contains("{Company}", site.ConsentText); // stored template; rendered publicly
    }

    [Fact]
    public async Task OnlyPublishedSites_AndPublishedOpenJobs_AreVisible()
    {
        var (_, svc, _, job) = await SetupAsync(publishSite: false);
        await Assert.ThrowsAsync<NotFoundException>(() => svc.PublicSiteAsync("acme"));
        await svc.SaveSiteAsync(new SaveCareerSiteDto { Slug = "acme", DisplayName = "Acme", IsPublished = true, RetentionDays = 180 }, Tenant, Hr);

        var site = await svc.PublicSiteAsync("ACME");
        Assert.Empty(site.Jobs); // not published yet
        Assert.Contains("Acme", site.ConsentText);
        Assert.Contains("180 days", site.ConsentText);

        await svc.SetJobPublishedAsync(job.Id, true, Tenant, Hr);
        Assert.Single((await svc.PublicSiteAsync("acme")).Jobs);
        Assert.Equal("Run payroll", (await svc.PublicJobAsync("acme", job.Id)).Description);
        await Assert.ThrowsAsync<NotFoundException>(() => svc.PublicJobAsync("acme", Guid.NewGuid()));
    }

    [Fact]
    public async Task Apply_CreatesCandidateAndApplication_TracksStatus_NotifiesHr()
    {
        var (db, svc, store, job) = await SetupAsync();
        await svc.SetJobPublishedAsync(job.Id, true, Tenant, Hr);

        var r = await svc.ApplyAsync("acme", job.Id, Applicant(), "Sara CV.pdf", Pdf);
        Assert.Equal(10, r.TrackingCode.Length);
        var app = db.JobApplications.Single();
        Assert.Equal("Career portal: linkedin", app.Source);
        Assert.NotNull(app.ConsentAt);
        Assert.True(app.RetainUntil > DateTime.UtcNow.AddDays(179));
        Assert.Single(store.Files);
        Assert.Equal("sara@mail.test", db.Candidates.Single().Email);
        Assert.Equal(1, db.UserNotifications.Count(n => n.UserId == Hr && n.Kind == "JobApplication"));

        Assert.Equal("Received", (await svc.TrackAsync("acme", r.TrackingCode.ToLowerInvariant())).Stage);
        app.Status = "Interview"; await db.SaveChangesAsync();
        Assert.Equal("Interview", (await svc.TrackAsync("acme", r.TrackingCode)).Stage);
        await Assert.ThrowsAsync<NotFoundException>(() => svc.TrackAsync("acme", "NOPE123456"));

        await Assert.ThrowsAsync<ConflictException>(() => svc.ApplyAsync("acme", job.Id, Applicant("SARA@mail.test"), "cv.pdf", Pdf));
        var (bytes, name) = await svc.GetResumeAsync(app.Id, Tenant);
        Assert.Equal(Pdf, bytes);
        Assert.Equal("Sara CV.pdf", name);

        var stats = await svc.AnalyticsAsync(Tenant, null, null);
        Assert.Equal(1, stats.FromPortal);
        Assert.Equal("Career portal: linkedin", stats.BySource.Single().Name);
    }

    [Fact]
    public async Task Apply_Guards_Consent_File_Honeypot()
    {
        var (db, svc, _, job) = await SetupAsync();
        await svc.SetJobPublishedAsync(job.Id, true, Tenant, Hr);
        var noConsent = Applicant(); noConsent.Consent = false;
        await Assert.ThrowsAsync<ValidationException>(() => svc.ApplyAsync("acme", job.Id, noConsent, "cv.pdf", Pdf));
        await Assert.ThrowsAsync<ValidationException>(() => svc.ApplyAsync("acme", job.Id, Applicant(), "cv.exe", Pdf));
        await Assert.ThrowsAsync<ValidationException>(() => svc.ApplyAsync("acme", job.Id, Applicant(), "cv.pdf", "MZ fake"u8.ToArray()));
        await Assert.ThrowsAsync<ValidationException>(() => svc.ApplyAsync("acme", job.Id, Applicant(), "cv.pdf", null));
        await Assert.ThrowsAsync<ValidationException>(() => svc.ApplyAsync("acme", job.Id, Applicant("not-an-email"), "cv.pdf", Pdf));

        var bot = Applicant(); bot.Website = "http://spam";
        var fake = await svc.ApplyAsync("acme", job.Id, bot, "cv.pdf", Pdf);
        Assert.False(string.IsNullOrEmpty(fake.TrackingCode));
        Assert.Empty(db.JobApplications.ToList()); // silently dropped

        job.Status = "Closed"; await db.SaveChangesAsync();
        await Assert.ThrowsAsync<NotFoundException>(() => svc.ApplyAsync("acme", job.Id, Applicant(), "cv.pdf", Pdf));
    }

    [Fact]
    public async Task Retention_ErasesExpired_ButKeepsHired()
    {
        var (db, svc, store, job) = await SetupAsync();
        await svc.SetJobPublishedAsync(job.Id, true, Tenant, Hr);
        await svc.ApplyAsync("acme", job.Id, Applicant("a@mail.test"), "cv.pdf", Pdf);
        await svc.ApplyAsync("acme", job.Id, Applicant("b@mail.test"), "cv.pdf", Pdf);
        var hired = db.JobApplications.Include(a => a.Candidate).Single(a => a.Candidate.Email == "b@mail.test");
        hired.Status = "Hired"; await db.SaveChangesAsync();

        Assert.Equal(0, await svc.EraseExpiredAsync(DateTime.UtcNow));
        Assert.Equal(1, await svc.EraseExpiredAsync(DateTime.UtcNow.AddDays(200)));
        var erased = db.JobApplications.Include(a => a.Candidate).Single(a => a.Id != hired.Id);
        Assert.NotNull(erased.ErasedAt);
        Assert.Equal("Erased", erased.Candidate.FirstName);
        Assert.DoesNotContain("a@mail.test", erased.Candidate.Email);
        Assert.Single(store.Files); // only the hired candidate's CV remains
        Assert.Equal("b@mail.test", db.Candidates.Single(c => c.Id == hired.CandidateId).Email);
        await Assert.ThrowsAsync<NotFoundException>(() => svc.TrackAsync("acme", erased.TrackingCode!));
    }
}
