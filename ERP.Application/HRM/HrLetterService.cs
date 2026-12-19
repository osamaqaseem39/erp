using System.Globalization;
using System.Text.RegularExpressions;
using ERP.Application.Core;
using ERP.Domain.Core;
using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Core;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.HRM;

public interface IHrLetterService
{
    Task<IReadOnlyList<LetterTemplateDto>> ListTemplatesAsync(Guid tenantId);
    Task<LetterTemplateDto> SaveTemplateAsync(Guid? id, SaveLetterTemplateDto dto, Guid tenantId, Guid userId);
    Task<IReadOnlyList<HrLetterDto>> ListAsync(Guid tenantId, Guid? employeeId = null);
    Task<HrLetterDto?> GetAsync(Guid id, Guid tenantId);
    Task<HrLetterDto> GenerateAsync(GenerateHrLetterDto dto, Guid tenantId, Guid userId);
    Task<HrLetterDto> ApproveAsync(Guid id, string? comments, Guid tenantId, Guid userId);
    Task<HrLetterDto> RejectAsync(Guid id, string? comments, Guid tenantId, Guid userId);
}

/// <summary>
/// HR letters (Questech HRMS §4): templates with {{Placeholders}} are filled from the employee record; letters from
/// templates that require approval go through the central approval engine ("hrm.letter") before they are issued.
/// </summary>
public class HrLetterService : IHrLetterService
{
    public const string LetterDocType = "hrm.letter";
    public static readonly string[] LetterTypes =
        ["Appointment", "Experience", "SalaryCertificate", "Confirmation", "Promotion", "Warning", "NOC", "Relieving", "Other"];
    private static readonly Regex Placeholder = new(@"\{\{\s*([A-Za-z][A-Za-z0-9]*)\s*\}\}", RegexOptions.Compiled);

    private readonly ERPDbContext _db;
    private readonly IApprovalEngine _approvals;

    public HrLetterService(ERPDbContext db, IApprovalEngine approvals)
    {
        _db = db;
        _approvals = approvals;
    }

    public async Task<IReadOnlyList<LetterTemplateDto>> ListTemplatesAsync(Guid tenantId) =>
        tenantId == Guid.Empty ? Array.Empty<LetterTemplateDto>() :
        (await _db.LetterTemplates.AsNoTracking().Where(t => t.TenantId == tenantId).OrderBy(t => t.Name).ToListAsync()).Select(Map).ToList();

    public async Task<LetterTemplateDto> SaveTemplateAsync(Guid? id, SaveLetterTemplateDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
        if (string.IsNullOrWhiteSpace(dto.Name)) throw ValidationException.ForField("name", "Name is required.");
        if (string.IsNullOrWhiteSpace(dto.Subject)) throw ValidationException.ForField("subject", "Subject is required.");
        if (string.IsNullOrWhiteSpace(dto.Body)) throw ValidationException.ForField("body", "Letter text is required.");
        var type = LetterTypes.FirstOrDefault(t => t.Equals(dto.LetterType?.Trim(), StringComparison.OrdinalIgnoreCase))
                   ?? throw ValidationException.ForField("letterType", $"Letter type must be one of: {string.Join(", ", LetterTypes)}.");
        if (await _db.LetterTemplates.AnyAsync(t => t.TenantId == tenantId && t.Name == dto.Name.Trim() && t.Id != id))
            throw new ConflictException($"A letter template named '{dto.Name.Trim()}' already exists.");

        LetterTemplate t;
        if (id is Guid existing)
        {
            t = await _db.LetterTemplates.FirstOrDefaultAsync(x => x.Id == existing && x.TenantId == tenantId)
                ?? throw new NotFoundException("Letter template not found.");
            t.UpdatedAt = DateTime.UtcNow;
            t.UpdatedBy = userId.ToString();
        }
        else
        {
            t = new LetterTemplate { TenantId = tenantId, CreatedBy = userId.ToString() };
            _db.LetterTemplates.Add(t);
        }
        t.Name = dto.Name.Trim();
        t.LetterType = type;
        t.Subject = dto.Subject.Trim();
        t.Body = dto.Body;
        t.RequiresApproval = dto.RequiresApproval;
        t.IsActive = dto.IsActive;
        await _db.SaveChangesAsync();
        return Map(t);
    }

    public async Task<IReadOnlyList<HrLetterDto>> ListAsync(Guid tenantId, Guid? employeeId = null)
    {
        if (tenantId == Guid.Empty) return Array.Empty<HrLetterDto>();
        var q = _db.HrLetters.AsNoTracking().Include(l => l.Employee).Where(l => l.TenantId == tenantId);
        if (employeeId is Guid e && e != Guid.Empty) q = q.Where(l => l.EmployeeId == e);
        return (await q.OrderByDescending(l => l.CreatedAt).Take(1000).ToListAsync()).Select(Map).ToList();
    }

    public async Task<HrLetterDto?> GetAsync(Guid id, Guid tenantId)
    {
        var l = await _db.HrLetters.AsNoTracking().Include(x => x.Employee).FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId);
        return l == null ? null : Map(l);
    }

    public async Task<HrLetterDto> GenerateAsync(GenerateHrLetterDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
        var template = await _db.LetterTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == dto.TemplateId && t.TenantId == tenantId)
                       ?? throw new NotFoundException("Letter template not found.");
        if (!template.IsActive) throw new ConflictException($"Template '{template.Name}' is inactive.");
        var emp = await _db.Employees.AsNoTracking().Include(e => e.EmploymentContract)
                      .FirstOrDefaultAsync(e => e.Id == dto.EmployeeId && e.TenantId == tenantId && !e.IsDeleted)
                  ?? throw new NotFoundException("Employee not found.");

        var number = $"HRL-{DateTime.UtcNow:yyyyMM}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
        var values = await ValuesAsync(emp, tenantId, number);
        foreach (var kv in dto.Values ?? new()) values[kv.Key.Trim()] = kv.Value ?? string.Empty;
        foreach (var line in (dto.ValuesText ?? string.Empty).Split('\n'))
        {
            var i = line.IndexOf(':');
            if (i <= 0) continue;
            var key = line[..i].Trim().Trim('{', '}').Trim();
            if (key.Length > 0) values[key] = line[(i + 1)..].Trim();
        }

        var subject = Fill(template.Subject, values, out var missing1);
        var body = Fill(template.Body, values, out var missing2);
        var missing = missing1.Concat(missing2).Distinct().ToList();
        if (missing.Count > 0)
            throw ValidationException.ForField("values", $"Provide values for: {string.Join(", ", missing)}.");

        var letter = new HrLetter
        {
            TenantId = tenantId,
            EmployeeId = emp.Id,
            TemplateId = template.Id,
            LetterNumber = number,
            LetterType = template.LetterType,
            Subject = subject,
            Body = body,
            Notes = dto.Notes?.Trim(),
            CreatedBy = userId.ToString()
        };
        _db.HrLetters.Add(letter);
        if (template.RequiresApproval)
        {
            letter.Status = "PendingApproval";
            await _approvals.StageAsync(new SubmitApprovalDto
            {
                DocumentType = LetterDocType,
                DocumentId = letter.Id,
                CompanyId = emp.CompanyId == Guid.Empty ? null : emp.CompanyId,
                Title = $"Letter: {template.Name} for {emp.FirstName} {emp.LastName}".Trim(),
                Summary = subject
            }, tenantId, userId);
        }
        else
        {
            letter.Status = "Issued";
            letter.IssuedAt = DateTime.UtcNow;
            letter.IssuedBy = userId.ToString();
        }
        await _db.SaveChangesAsync();
        return (await GetAsync(letter.Id, tenantId))!;
    }

    public Task<HrLetterDto> ApproveAsync(Guid id, string? comments, Guid tenantId, Guid userId) => DecideAsync(id, "Approve", comments, tenantId, userId);
    public Task<HrLetterDto> RejectAsync(Guid id, string? comments, Guid tenantId, Guid userId) => DecideAsync(id, "Reject", comments, tenantId, userId);

    private async Task<HrLetterDto> DecideAsync(Guid id, string decision, string? comments, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
        if (!await _db.HrLetters.AnyAsync(l => l.Id == id && l.TenantId == tenantId)) throw new NotFoundException("Letter not found.");
        await _approvals.DecideByDocumentAsync(LetterDocType, id, new ApprovalDecisionDto { Decision = decision, Comments = comments }, tenantId, userId);
        return (await GetAsync(id, tenantId))!;
    }

    /// <summary>Placeholder values available to every template.</summary>
    private async Task<Dictionary<string, string>> ValuesAsync(Employee emp, Guid tenantId, string number)
    {
        var dept = emp.DepartmentId == null ? null
            : await _db.Departments.AsNoTracking().Where(d => d.Id == emp.DepartmentId).Select(d => d.Name).FirstOrDefaultAsync();
        var company = emp.CompanyId == null ? null
            : await _db.Companies.AsNoTracking().Where(c => c.Id == emp.CompanyId).Select(c => c.CompanyName).FirstOrDefaultAsync();
        company ??= await _db.Companies.AsNoTracking().Where(c => c.TenantId == tenantId).Select(c => c.CompanyName).FirstOrDefaultAsync();
        var inv = CultureInfo.InvariantCulture;
        string D(DateTime? d) => d?.ToString("dd MMMM yyyy", inv) ?? string.Empty;
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["EmployeeName"] = $"{emp.FirstName} {emp.LastName}".Trim(),
            ["FirstName"] = emp.FirstName,
            ["LastName"] = emp.LastName,
            ["Salutation"] = emp.Salutation ?? string.Empty,
            ["EmployeeCode"] = emp.EmployeeCode,
            ["JobTitle"] = emp.JobTitle ?? string.Empty,
            ["Department"] = dept ?? string.Empty,
            ["DateHired"] = D(emp.DateHired),
            ["DateTerminated"] = D(emp.DateTerminated),
            ["EmploymentType"] = emp.EmploymentType ?? string.Empty,
            ["BaseSalary"] = emp.EmploymentContract?.BaseSalary is > 0 ? emp.EmploymentContract.BaseSalary.ToString("#,0.00", inv) : string.Empty,
            ["Currency"] = emp.EmploymentContract?.Currency ?? string.Empty,
            ["CompanyName"] = company ?? string.Empty,
            ["Today"] = D(DateTime.UtcNow.Date),
            ["LetterNumber"] = number,
        };
    }

    /// <summary>Fills {{Name}} placeholders; names with no value (or an empty one) are reported as missing.</summary>
    public static string Fill(string text, IReadOnlyDictionary<string, string> values, out List<string> missing)
    {
        var miss = new List<string>();
        var result = Placeholder.Replace(text ?? string.Empty, m =>
        {
            var key = m.Groups[1].Value;
            if (values.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v)) return v;
            miss.Add(key);
            return m.Value;
        });
        missing = miss;
        return result;
    }

    private static LetterTemplateDto Map(LetterTemplate t) => new()
    {
        Id = t.Id, Name = t.Name, LetterType = t.LetterType, Subject = t.Subject, Body = t.Body,
        RequiresApproval = t.RequiresApproval, IsActive = t.IsActive
    };

    private static HrLetterDto Map(HrLetter l) => new()
    {
        Id = l.Id, EmployeeId = l.EmployeeId,
        EmployeeName = l.Employee == null ? null : $"{l.Employee.FirstName} {l.Employee.LastName}".Trim(),
        TemplateId = l.TemplateId, LetterNumber = l.LetterNumber, LetterType = l.LetterType, Subject = l.Subject, Body = l.Body,
        Status = l.Status, CreatedAt = l.CreatedAt, IssuedAt = l.IssuedAt, Notes = l.Notes
    };
}

/// <summary>Applies QAAE decisions to HR letters (document type "hrm.letter").</summary>
public class HrLetterApprovalHandler : IApprovalCompletionHandler
{
    private readonly ERPDbContext _db;
    public HrLetterApprovalHandler(ERPDbContext db) => _db = db;
    public string DocumentType => HrLetterService.LetterDocType;

    private async Task<HrLetter?> FindAsync(ApprovalRequest r) =>
        _db.HrLetters.Local.FirstOrDefault(l => l.Id == r.DocumentId)
        ?? await _db.HrLetters.FirstOrDefaultAsync(l => l.Id == r.DocumentId && l.TenantId == r.TenantId);

    public async Task OnApprovedAsync(ApprovalRequest request, Guid actorUserId)
    {
        var l = await FindAsync(request) ?? throw new NotFoundException("Letter not found.");
        if (l.Status != "PendingApproval") throw new ConflictException($"Letter is already {l.Status}.");
        await ApprovalSubjectGuard.EnsureNotSubjectAsync(_db, actorUserId, l.EmployeeId);
        l.Status = "Issued";
        l.IssuedAt = DateTime.UtcNow;
        l.IssuedBy = actorUserId == Guid.Empty ? "system:auto-approve" : actorUserId.ToString();
        l.UpdatedAt = DateTime.UtcNow;
        l.UpdatedBy = l.IssuedBy;
    }

    public async Task OnRejectedAsync(ApprovalRequest request, Guid actorUserId, string? comments)
    {
        var l = await FindAsync(request);
        if (l == null || l.Status != "PendingApproval") return;
        l.Status = request.Status == "Cancelled" ? "Cancelled" : "Rejected";
        if (!string.IsNullOrWhiteSpace(comments))
            l.Notes = string.IsNullOrWhiteSpace(l.Notes) ? $"{l.Status}: {comments.Trim()}" : $"{l.Notes}\n{l.Status}: {comments.Trim()}";
        l.UpdatedAt = DateTime.UtcNow;
        l.UpdatedBy = actorUserId.ToString();
    }
}
