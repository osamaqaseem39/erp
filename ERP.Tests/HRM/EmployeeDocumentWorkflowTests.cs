using ERP.Application.HRM;
using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Infrastructure.Storage;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.HRM;

public class EmployeeDocumentWorkflowTests : IDisposable
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid OtherTenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid EmployeeId = Guid.NewGuid();

    private readonly string _root = Path.Combine(Path.GetTempPath(), "erp-empdoc-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { /* best effort */ }
    }

    private static ERPDbContext Db() => new(new DbContextOptionsBuilder<ERPDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private EmployeeDocumentService Svc(ERPDbContext db) => new(db, new LocalEmployeeDocumentStorage(_root));

    private static async Task SeedAsync(ERPDbContext db)
    {
        db.Employees.Add(new Employee
        {
            Id = EmployeeId,
            TenantId = Tenant,
            EmployeeCode = "E-1",
            FirstName = "Ada",
            LastName = "Lovelace",
            WorkEmail = "ada@example.com",
            DateHired = new DateTime(2025, 1, 1),
            Status = "Active",
        });
        await db.SaveChangesAsync();
    }

    private static SaveEmployeeDocumentDto Cnic(DateTime? expiry = null) => new()
    {
        EmployeeId = EmployeeId,
        DocumentType = "CNIC",
        DocumentName = "National ID",
        DocumentNumber = " 35202-1234567-1 ",
        IssueDate = new DateTime(2020, 1, 1),
        ExpiryDate = expiry
    };

    [Fact]
    public async Task Create_then_list_by_employee()
    {
        using var db = Db();
        await SeedAsync(db);
        var svc = Svc(db);

        var doc = await svc.CreateAsync(Cnic(DateTime.UtcNow.Date.AddYears(2)), Tenant, User);

        Assert.Equal("35202-1234567-1", doc.DocumentNumber);
        Assert.Equal("Ada Lovelace", doc.EmployeeName);
        Assert.False(doc.HasFile);
        Assert.Equal("Valid", doc.ExpiryStatus);
        var list = await svc.ListAsync(Tenant, EmployeeId);
        Assert.Single(list);
    }

    [Fact]
    public async Task Rejects_unknown_or_foreign_employee_and_bad_dates()
    {
        using var db = Db();
        await SeedAsync(db);
        var svc = Svc(db);

        await Assert.ThrowsAsync<NotFoundException>(() => svc.CreateAsync(Cnic(), OtherTenant, User));
        var bad = Cnic(new DateTime(2019, 1, 1));
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateAsync(bad, Tenant, User));
        var noType = Cnic(); noType.DocumentType = " ";
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateAsync(noType, Tenant, User));
    }

    [Fact]
    public async Task Other_tenant_cannot_see_or_change()
    {
        using var db = Db();
        await SeedAsync(db);
        var svc = Svc(db);
        var doc = await svc.CreateAsync(Cnic(), Tenant, User);

        Assert.Null(await svc.GetAsync(doc.Id, OtherTenant));
        Assert.Empty(await svc.ListAsync(OtherTenant));
        await Assert.ThrowsAsync<NotFoundException>(() => svc.UpdateAsync(doc.Id, Cnic(), OtherTenant, User));
        await Assert.ThrowsAsync<NotFoundException>(() => svc.DeleteAsync(doc.Id, OtherTenant, User));
        Assert.Null(await svc.DownloadAsync(doc.Id, OtherTenant));
    }

    [Fact]
    public async Task Upload_download_and_replace_file()
    {
        using var db = Db();
        await SeedAsync(db);
        var svc = Svc(db);
        var doc = await svc.CreateAsync(Cnic(), Tenant, User);

        var first = await svc.UploadAsync(doc.Id, "cnic.pdf", "application/pdf", new byte[] { 1, 2, 3 }, Tenant, User);
        Assert.True(first.HasFile);
        Assert.Equal(3, first.FileSize);

        await svc.UploadAsync(doc.Id, "cnic-new.png", "image/png", new byte[] { 9, 9 }, Tenant, User);
        var file = await svc.DownloadAsync(doc.Id, Tenant);
        Assert.NotNull(file);
        Assert.Equal(new byte[] { 9, 9 }, file!.Content);
        Assert.Equal("cnic-new.png", file.FileName);
        Assert.Equal("image/png", file.ContentType);
    }

    [Fact]
    public async Task Upload_rejects_empty_disallowed_and_oversized_files()
    {
        using var db = Db();
        await SeedAsync(db);
        var svc = Svc(db);
        var doc = await svc.CreateAsync(Cnic(), Tenant, User);

        await Assert.ThrowsAsync<ValidationException>(() => svc.UploadAsync(doc.Id, "a.pdf", null, Array.Empty<byte>(), Tenant, User));
        await Assert.ThrowsAsync<ValidationException>(() => svc.UploadAsync(doc.Id, "a.exe", null, new byte[] { 1 }, Tenant, User));
        var big = new byte[EmployeeDocumentService.MaxFileBytes + 1];
        await Assert.ThrowsAsync<ValidationException>(() => svc.UploadAsync(doc.Id, "a.pdf", null, big, Tenant, User));
    }

    [Fact]
    public async Task Expiring_lists_expired_and_soon_only()
    {
        using var db = Db();
        await SeedAsync(db);
        var svc = Svc(db);
        var today = DateTime.UtcNow.Date;
        var expired = await svc.CreateAsync(Cnic(today.AddDays(-1)), Tenant, User);
        var soonDto = Cnic(today.AddDays(10)); soonDto.DocumentType = "Passport"; soonDto.IssueDate = null;
        var soon = await svc.CreateAsync(soonDto, Tenant, User);
        var laterDto = Cnic(today.AddDays(200)); laterDto.DocumentType = "License";
        await svc.CreateAsync(laterDto, Tenant, User);
        var noneDto = Cnic(); noneDto.DocumentType = "Degree";
        await svc.CreateAsync(noneDto, Tenant, User);

        var rows = await svc.ListExpiringAsync(Tenant, 30);

        Assert.Equal(new[] { expired.Id, soon.Id }, rows.Select(r => r.Id).ToArray());
        Assert.Equal("Expired", rows[0].ExpiryStatus);
        Assert.Equal("ExpiringSoon", rows[1].ExpiryStatus);
        Assert.Equal(10, rows[1].DaysToExpiry);
    }

    [Fact]
    public async Task Delete_hides_document_and_update_cannot_move_employee()
    {
        using var db = Db();
        await SeedAsync(db);
        var svc = Svc(db);
        var doc = await svc.CreateAsync(Cnic(), Tenant, User);

        var move = Cnic(); move.EmployeeId = Guid.NewGuid();
        await Assert.ThrowsAsync<ValidationException>(() => svc.UpdateAsync(doc.Id, move, Tenant, User));

        await svc.DeleteAsync(doc.Id, Tenant, User);
        Assert.Null(await svc.GetAsync(doc.Id, Tenant));
        Assert.Empty(await svc.ListAsync(Tenant));
    }

    [Theory]
    [InlineData(null, "NoExpiry")]
    [InlineData(-5, "Expired")]
    [InlineData(0, "ExpiringSoon")]
    [InlineData(30, "ExpiringSoon")]
    [InlineData(31, "Valid")]
    public void Expiry_status_boundaries(int? offset, string expected)
    {
        var today = new DateTime(2026, 6, 1);
        DateTime? expiry = offset.HasValue ? today.AddDays(offset.Value) : null;
        Assert.Equal(expected, EmployeeDocumentService.ExpiryOf(expiry, today).status);
    }
}
