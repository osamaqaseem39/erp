using ERP.Infrastructure.Database;
using ERP.Shared.Abstractions;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;
using EmployeeDocumentEntity = ERP.Domain.HRM.EmployeeDocument;

namespace ERP.Application.HRM;

public interface IEmployeeDocumentService
{
    Task<IReadOnlyList<EmployeeDocumentDto>> ListAsync(Guid tenantId, Guid? employeeId = null, string? documentType = null);
    Task<IReadOnlyList<EmployeeDocumentDto>> ListExpiringAsync(Guid tenantId, int withinDays = 30);
    Task<EmployeeDocumentDto?> GetAsync(Guid id, Guid tenantId);
    Task<EmployeeDocumentDto> CreateAsync(SaveEmployeeDocumentDto dto, Guid tenantId, Guid userId);
    Task<EmployeeDocumentDto> UpdateAsync(Guid id, SaveEmployeeDocumentDto dto, Guid tenantId, Guid userId);
    Task<EmployeeDocumentDto> UploadAsync(Guid id, string fileName, string? contentType, byte[] content, Guid tenantId, Guid userId);
    Task<EmployeeDocumentFile?> DownloadAsync(Guid id, Guid tenantId);
    Task DeleteAsync(Guid id, Guid tenantId, Guid userId);
}

public class EmployeeDocumentService : IEmployeeDocumentService
{
    public const int ExpiringSoonDays = 30;
    public const long MaxFileBytes = 10 * 1024 * 1024;

    public static readonly string[] DocumentTypes =
        { "CNIC", "Passport", "Contract", "OfferLetter", "Certificate", "Degree", "Medical", "License", "Other" };

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".pdf", ".png", ".jpg", ".jpeg", ".doc", ".docx", ".xls", ".xlsx", ".txt" };

    private readonly ERPDbContext _db;
    private readonly IEmployeeDocumentStorage _storage;

    public EmployeeDocumentService(ERPDbContext db, IEmployeeDocumentStorage storage)
    {
        _db = db;
        _storage = storage;
    }

    public async Task<IReadOnlyList<EmployeeDocumentDto>> ListAsync(Guid tenantId, Guid? employeeId = null, string? documentType = null)
    {
        if (tenantId == Guid.Empty) return Array.Empty<EmployeeDocumentDto>();
        var q = Query(tenantId);
        if (employeeId.HasValue && employeeId != Guid.Empty) q = q.Where(d => d.EmployeeId == employeeId);
        if (!string.IsNullOrWhiteSpace(documentType)) q = q.Where(d => d.DocumentType == documentType);
        var rows = await q.OrderBy(d => d.Employee.FirstName).ThenBy(d => d.DocumentType).ToListAsync();
        return rows.Select(Map).ToList();
    }

    public async Task<IReadOnlyList<EmployeeDocumentDto>> ListExpiringAsync(Guid tenantId, int withinDays = ExpiringSoonDays)
    {
        if (tenantId == Guid.Empty) return Array.Empty<EmployeeDocumentDto>();
        if (withinDays < 0) withinDays = 0;
        var cutoff = DateTime.UtcNow.Date.AddDays(withinDays);
        var rows = await Query(tenantId)
            .Where(d => d.ExpiryDate != null && d.ExpiryDate <= cutoff)
            .OrderBy(d => d.ExpiryDate)
            .ToListAsync();
        return rows.Select(Map).ToList();
    }

    public async Task<EmployeeDocumentDto?> GetAsync(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return null;
        var e = await Query(tenantId).FirstOrDefaultAsync(d => d.Id == id);
        return e == null ? null : Map(e);
    }

    public async Task<EmployeeDocumentDto> CreateAsync(SaveEmployeeDocumentDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
        Validate(dto);
        var empExists = await _db.Employees.AnyAsync(e => e.Id == dto.EmployeeId && e.TenantId == tenantId);
        if (!empExists) throw new NotFoundException("Employee not found.");

        var entity = new EmployeeDocumentEntity
        {
            TenantId = tenantId,
            EmployeeId = dto.EmployeeId,
            UploadedBy = userId,
            UploadedAt = DateTime.UtcNow,
            CreatedBy = userId.ToString()
        };
        Apply(entity, dto);
        _db.EmployeeDocuments.Add(entity);
        await _db.SaveChangesAsync();
        return (await GetAsync(entity.Id, tenantId))!;
    }

    public async Task<EmployeeDocumentDto> UpdateAsync(Guid id, SaveEmployeeDocumentDto dto, Guid tenantId, Guid userId)
    {
        var entity = await Load(id, tenantId);
        if (dto.EmployeeId == Guid.Empty) dto.EmployeeId = entity.EmployeeId;
        Validate(dto);
        if (dto.EmployeeId != entity.EmployeeId)
            throw new ValidationException("A document cannot be moved to another employee.");
        Apply(entity, dto);
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return (await GetAsync(id, tenantId))!;
    }

    public async Task<EmployeeDocumentDto> UploadAsync(Guid id, string fileName, string? contentType, byte[] content, Guid tenantId, Guid userId)
    {
        if (content == null || content.Length == 0) throw new ValidationException("File is required.");
        if (content.Length > MaxFileBytes) throw new ValidationException("File is larger than 10 MB.");
        var safeName = Path.GetFileName(string.IsNullOrWhiteSpace(fileName) ? "document" : fileName.Trim());
        var ext = Path.GetExtension(safeName);
        if (!AllowedExtensions.Contains(ext))
            throw new ValidationException($"File type '{ext}' is not allowed. Allowed: {string.Join(", ", AllowedExtensions)}.");

        var entity = await Load(id, tenantId);
        var oldPath = entity.FileUrl;

        entity.FileUrl = await _storage.SaveAsync(tenantId, id, safeName, content);
        entity.OriginalFileName = safeName;
        entity.ContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType;
        entity.FileSize = content.LongLength;
        entity.UploadedBy = userId;
        entity.UploadedAt = DateTime.UtcNow;
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();

        if (!string.IsNullOrWhiteSpace(oldPath) && oldPath != entity.FileUrl)
            await _storage.DeleteAsync(tenantId, oldPath);

        return (await GetAsync(id, tenantId))!;
    }

    public async Task<EmployeeDocumentFile?> DownloadAsync(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return null;
        var entity = await _db.EmployeeDocuments.AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == id && d.TenantId == tenantId && d.IsActive);
        if (entity == null || string.IsNullOrWhiteSpace(entity.FileUrl)) return null;
        var bytes = await _storage.ReadAsync(tenantId, entity.FileUrl);
        if (bytes == null) return null;
        return new EmployeeDocumentFile
        {
            Content = bytes,
            FileName = entity.OriginalFileName ?? "document",
            ContentType = entity.ContentType ?? "application/octet-stream"
        };
    }

    public async Task DeleteAsync(Guid id, Guid tenantId, Guid userId)
    {
        var entity = await Load(id, tenantId);
        entity.IsActive = false;
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
    }

    private IQueryable<EmployeeDocumentEntity> Query(Guid tenantId) =>
        _db.EmployeeDocuments.AsNoTracking().Include(d => d.Employee)
            .Where(d => d.TenantId == tenantId && d.IsActive);

    private async Task<EmployeeDocumentEntity> Load(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
        return await _db.EmployeeDocuments.FirstOrDefaultAsync(d => d.Id == id && d.TenantId == tenantId && d.IsActive)
               ?? throw new NotFoundException("Employee document not found.");
    }

    private static void Validate(SaveEmployeeDocumentDto dto)
    {
        if (dto.EmployeeId == Guid.Empty) throw new ValidationException("Employee is required.");
        if (string.IsNullOrWhiteSpace(dto.DocumentType)) throw new ValidationException("Document type is required.");
        if (dto.DocumentType.Trim().Length > 50) throw new ValidationException("Document type is too long.");
        if (dto.IssueDate.HasValue && dto.ExpiryDate.HasValue && dto.ExpiryDate.Value.Date < dto.IssueDate.Value.Date)
            throw new ValidationException("Expiry date cannot be before issue date.");
    }

    private static void Apply(EmployeeDocumentEntity e, SaveEmployeeDocumentDto dto)
    {
        e.DocumentType = dto.DocumentType.Trim();
        e.DocumentName = string.IsNullOrWhiteSpace(dto.DocumentName) ? e.DocumentType : dto.DocumentName.Trim();
        e.DocumentNumber = string.IsNullOrWhiteSpace(dto.DocumentNumber) ? null : dto.DocumentNumber.Trim();
        e.IssueDate = dto.IssueDate?.Date;
        e.ExpiryDate = dto.ExpiryDate?.Date;
        e.IsSensitive = dto.IsSensitive;
        e.Notes = string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim();
    }

    public static (string status, int? days) ExpiryOf(DateTime? expiry, DateTime today)
    {
        if (expiry == null) return ("NoExpiry", null);
        var days = (int)(expiry.Value.Date - today.Date).TotalDays;
        if (days < 0) return ("Expired", days);
        return days <= ExpiringSoonDays ? ("ExpiringSoon", days) : ("Valid", days);
    }

    private static EmployeeDocumentDto Map(EmployeeDocumentEntity e)
    {
        var (status, days) = ExpiryOf(e.ExpiryDate, DateTime.UtcNow);
        return new EmployeeDocumentDto
        {
            Id = e.Id,
            EmployeeId = e.EmployeeId,
            EmployeeName = e.Employee == null ? null : $"{e.Employee.FirstName} {e.Employee.LastName}".Trim(),
            DocumentType = e.DocumentType,
            DocumentName = e.DocumentName,
            DocumentNumber = e.DocumentNumber,
            HasFile = !string.IsNullOrWhiteSpace(e.FileUrl),
            OriginalFileName = e.OriginalFileName,
            ContentType = e.ContentType,
            FileSize = e.FileSize,
            UploadedAt = e.UploadedAt,
            IssueDate = e.IssueDate,
            ExpiryDate = e.ExpiryDate,
            IsSensitive = e.IsSensitive,
            Notes = e.Notes,
            ExpiryStatus = status,
            DaysToExpiry = days
        };
    }
}
