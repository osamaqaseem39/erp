using ERP.Application.Core;
using ERP.Domain.Core;
using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Core;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.HRM;

public interface ISeparationService
{
    Task<IReadOnlyList<EmployeeSeparationDto>> ListAsync(Guid tenantId, Guid? employeeId = null);
    Task<EmployeeSeparationDto?> GetAsync(Guid id, Guid tenantId);
    Task<EmployeeSeparationDto> RequestAsync(CreateSeparationDto dto, Guid tenantId, Guid userId);
    Task<EmployeeSeparationDto> ApproveAsync(Guid id, string? comments, Guid tenantId, Guid userId);
    Task<EmployeeSeparationDto> RejectAsync(Guid id, string? comments, Guid tenantId, Guid userId);
    Task<EmployeeSeparationDto> ClearItemAsync(Guid id, ClearSeparationItemDto dto, Guid tenantId, Guid userId);
    Task<EmployeeSeparationDto> CompleteAsync(Guid id, CompleteSeparationDto dto, Guid tenantId, Guid userId);
    Task<EmployeeSeparationDto> WithdrawAsync(Guid id, string? reason, Guid tenantId, Guid userId);
}

/// <summary>
/// Resignation / separation (Questech HRMS §4): request → approval through QAAE ("hrm.separation") → notice period
/// with exit clearance → completion (employee marked Terminated). Final settlement is computed elsewhere.
/// </summary>
public class SeparationService : ISeparationService
{
    public const string SeparationDocType = "hrm.separation";
    public static readonly string[] SeparationTypes = ["Resignation", "Termination", "Retirement", "EndOfContract", "Other"];

    /// <summary>Default exit clearance checklist created when a separation is approved.</summary>
    public static readonly (string Department, string Item)[] DefaultClearance =
    [
        ("Line manager", "Handover of work and documents"),
        ("IT", "Laptop, accessories and system access revoked"),
        ("Admin", "ID card, keys and company assets returned"),
        ("Finance", "Advances, loans and expense claims settled"),
        ("HR", "Exit interview and personnel file closed"),
    ];

    private readonly ERPDbContext _db;
    private readonly IApprovalEngine _approvals;

    public SeparationService(ERPDbContext db, IApprovalEngine approvals)
    {
        _db = db;
        _approvals = approvals;
    }

    public async Task<IReadOnlyList<EmployeeSeparationDto>> ListAsync(Guid tenantId, Guid? employeeId = null)
    {
        if (tenantId == Guid.Empty) return Array.Empty<EmployeeSeparationDto>();
        var q = _db.EmployeeSeparations.AsNoTracking().Include(s => s.Employee).Include(s => s.Clearance).Where(s => s.TenantId == tenantId);
        if (employeeId is Guid e && e != Guid.Empty) q = q.Where(s => s.EmployeeId == e);
        return (await q.OrderByDescending(s => s.NoticeDate).ThenByDescending(s => s.CreatedAt).ToListAsync()).Select(Map).ToList();
    }

    public async Task<EmployeeSeparationDto?> GetAsync(Guid id, Guid tenantId)
    {
        var s = await _db.EmployeeSeparations.AsNoTracking().Include(x => x.Employee).Include(x => x.Clearance)
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId);
        return s == null ? null : Map(s);
    }

    public async Task<EmployeeSeparationDto> RequestAsync(CreateSeparationDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
        var type = SeparationTypes.FirstOrDefault(t => t.Equals(dto.SeparationType?.Trim(), StringComparison.OrdinalIgnoreCase))
                   ?? throw ValidationException.ForField("separationType", $"Type must be one of: {string.Join(", ", SeparationTypes)}.");
        if (dto.NoticePeriodDays is < 0 or > 365) throw ValidationException.ForField("noticePeriodDays", "Notice period must be 0–365 days.");
        var emp = await _db.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.Id == dto.EmployeeId && e.TenantId == tenantId && !e.IsDeleted)
                  ?? throw new NotFoundException("Employee not found.");
        if (emp.Status == "Terminated") throw new ConflictException("This employee has already left.");
        if (await _db.EmployeeSeparations.AnyAsync(s => s.TenantId == tenantId && s.EmployeeId == emp.Id && (s.Status == "PendingApproval" || s.Status == "Approved")))
            throw new ConflictException("This employee already has an open separation.");

        var notice = dto.NoticeDate == default ? DateTime.UtcNow.Date : dto.NoticeDate.Date;
        var lwd = (dto.LastWorkingDay ?? notice.AddDays(dto.NoticePeriodDays)).Date;
        if (lwd < notice) throw ValidationException.ForField("lastWorkingDay", "The last working day can't be before the notice date.");

        var sep = new EmployeeSeparation
        {
            TenantId = tenantId,
            EmployeeId = emp.Id,
            SeparationNumber = $"SEP-{DateTime.UtcNow:yyyyMM}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
            SeparationType = type,
            NoticeDate = notice,
            NoticePeriodDays = dto.NoticePeriodDays,
            LastWorkingDay = lwd,
            Reason = dto.Reason?.Trim(),
            Notes = dto.Notes?.Trim(),
            CreatedBy = userId.ToString()
        };
        _db.EmployeeSeparations.Add(sep);
        var shortfall = Shortfall(sep);
        await _approvals.StageAsync(new SubmitApprovalDto
        {
            DocumentType = SeparationDocType,
            DocumentId = sep.Id,
            CompanyId = emp.CompanyId == Guid.Empty ? null : emp.CompanyId,
            Title = $"{type}: {emp.FirstName} {emp.LastName} – last day {lwd:dd MMM yyyy}".Trim(),
            Summary = $"Notice {notice:dd MMM yyyy}, {dto.NoticePeriodDays} day(s) required" + (shortfall > 0 ? $", {shortfall} day(s) short." : ".") + (sep.Reason is null ? "" : $" Reason: {sep.Reason}")
        }, tenantId, userId);
        await _db.SaveChangesAsync();
        return (await GetAsync(sep.Id, tenantId))!;
    }

    public Task<EmployeeSeparationDto> ApproveAsync(Guid id, string? comments, Guid tenantId, Guid userId) => DecideAsync(id, "Approve", comments, tenantId, userId);
    public Task<EmployeeSeparationDto> RejectAsync(Guid id, string? comments, Guid tenantId, Guid userId) => DecideAsync(id, "Reject", comments, tenantId, userId);

    private async Task<EmployeeSeparationDto> DecideAsync(Guid id, string decision, string? comments, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
        if (!await _db.EmployeeSeparations.AnyAsync(s => s.Id == id && s.TenantId == tenantId)) throw new NotFoundException("Separation not found.");
        await _approvals.DecideByDocumentAsync(SeparationDocType, id, new ApprovalDecisionDto { Decision = decision, Comments = comments }, tenantId, userId);
        return (await GetAsync(id, tenantId))!;
    }

    public async Task<EmployeeSeparationDto> ClearItemAsync(Guid id, ClearSeparationItemDto dto, Guid tenantId, Guid userId)
    {
        var sep = await LoadAsync(id, tenantId);
        if (sep.Status != "Approved") throw new ConflictException($"Clearance is recorded on approved separations (this one is {sep.Status}).");
        var status = new[] { "Cleared", "NotApplicable", "Pending" }.FirstOrDefault(s => s.Equals(dto.Status?.Trim(), StringComparison.OrdinalIgnoreCase))
                     ?? throw ValidationException.ForField("status", "Status must be Cleared, NotApplicable or Pending.");
        var item = (dto.ItemId != Guid.Empty
                       ? sep.Clearance.FirstOrDefault(c => c.Id == dto.ItemId)
                       : sep.Clearance.FirstOrDefault(c => c.Department.Equals(dto.Department?.Trim(), StringComparison.OrdinalIgnoreCase)))
                   ?? throw new NotFoundException("Clearance item not found.");
        await ApprovalSubjectGuard.EnsureNotSubjectAsync(_db, userId, sep.EmployeeId);
        item.Status = status;
        item.Remarks = dto.Remarks?.Trim();
        item.ClearedBy = status == "Pending" ? null : userId.ToString();
        item.ClearedAt = status == "Pending" ? null : DateTime.UtcNow;
        item.UpdatedAt = DateTime.UtcNow;
        item.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return (await GetAsync(id, tenantId))!;
    }

    public async Task<EmployeeSeparationDto> CompleteAsync(Guid id, CompleteSeparationDto dto, Guid tenantId, Guid userId)
    {
        var sep = await LoadAsync(id, tenantId);
        if (sep.Status != "Approved") throw new ConflictException($"Only approved separations can be completed (this one is {sep.Status}).");
        var pending = sep.Clearance.Where(c => c.Status == "Pending").Select(c => c.Department).ToList();
        if (pending.Count > 0) throw new ConflictException($"Exit clearance is still pending: {string.Join(", ", pending)}.");
        if (DateTime.UtcNow.Date < sep.LastWorkingDay) throw new ConflictException($"The employee is serving notice until {sep.LastWorkingDay:dd MMM yyyy}.");
        await ApprovalSubjectGuard.EnsureNotSubjectAsync(_db, userId, sep.EmployeeId);

        var emp = await _db.Employees.FirstAsync(e => e.Id == sep.EmployeeId && e.TenantId == tenantId);
        emp.Status = "Terminated";
        emp.DateTerminated = sep.LastWorkingDay;
        emp.UpdatedAt = DateTime.UtcNow;
        emp.UpdatedBy = userId.ToString();
        sep.Status = "Completed";
        sep.CompletedAt = DateTime.UtcNow;
        sep.EligibleForRehire = dto.EligibleForRehire;
        sep.ExitInterviewNotes = dto.ExitInterviewNotes?.Trim();
        sep.UpdatedAt = DateTime.UtcNow;
        sep.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return (await GetAsync(id, tenantId))!;
    }

    public async Task<EmployeeSeparationDto> WithdrawAsync(Guid id, string? reason, Guid tenantId, Guid userId)
    {
        var sep = await LoadAsync(id, tenantId);
        if (sep.Status is not ("PendingApproval" or "Approved"))
            throw new ConflictException($"Only open separations can be withdrawn (this one is {sep.Status}).");
        if (sep.Status == "Approved")
        {
            var emp = await _db.Employees.FirstAsync(e => e.Id == sep.EmployeeId && e.TenantId == tenantId);
            if (emp.DateTerminated == sep.LastWorkingDay) emp.DateTerminated = null;
            emp.UpdatedAt = DateTime.UtcNow;
        }
        else
        {
            await _approvals.CloseForDocumentAsync(SeparationDocType, sep.Id, string.IsNullOrWhiteSpace(reason) ? "Withdrawn" : reason, tenantId, userId);
        }
        sep.Status = "Withdrawn";
        if (!string.IsNullOrWhiteSpace(reason))
            sep.Notes = string.IsNullOrWhiteSpace(sep.Notes) ? $"Withdrawn: {reason.Trim()}" : $"{sep.Notes}\nWithdrawn: {reason.Trim()}";
        sep.UpdatedAt = DateTime.UtcNow;
        sep.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return (await GetAsync(id, tenantId))!;
    }

    private async Task<EmployeeSeparation> LoadAsync(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
        return await _db.EmployeeSeparations.Include(s => s.Clearance).FirstOrDefaultAsync(s => s.Id == id && s.TenantId == tenantId)
               ?? throw new NotFoundException("Separation not found.");
    }

    public static int Shortfall(EmployeeSeparation s) =>
        Math.Max(0, s.NoticePeriodDays - (int)(s.LastWorkingDay.Date - s.NoticeDate.Date).TotalDays);

    private static EmployeeSeparationDto Map(EmployeeSeparation s) => new()
    {
        Id = s.Id, EmployeeId = s.EmployeeId,
        EmployeeName = s.Employee == null ? null : $"{s.Employee.FirstName} {s.Employee.LastName}".Trim(),
        SeparationNumber = s.SeparationNumber, SeparationType = s.SeparationType, NoticeDate = s.NoticeDate,
        NoticePeriodDays = s.NoticePeriodDays, LastWorkingDay = s.LastWorkingDay, NoticeShortfallDays = Shortfall(s),
        Reason = s.Reason, Status = s.Status, EligibleForRehire = s.EligibleForRehire, ApprovedAt = s.ApprovedAt,
        CompletedAt = s.CompletedAt, ExitInterviewNotes = s.ExitInterviewNotes, Notes = s.Notes,
        ClearancePending = s.Clearance.Count(c => c.Status == "Pending"),
        Clearance = s.Clearance.OrderBy(c => c.Sequence).Select(c => new SeparationClearanceItemDto
        {
            Id = c.Id, Sequence = c.Sequence, Department = c.Department, Item = c.Item, Status = c.Status,
            ClearedBy = c.ClearedBy, ClearedAt = c.ClearedAt, Remarks = c.Remarks
        }).ToList()
    };
}

/// <summary>Applies QAAE decisions to separations (document type "hrm.separation").</summary>
public class SeparationApprovalHandler : IApprovalCompletionHandler
{
    private readonly ERPDbContext _db;
    public SeparationApprovalHandler(ERPDbContext db) => _db = db;
    public string DocumentType => SeparationService.SeparationDocType;

    private async Task<EmployeeSeparation?> FindAsync(ApprovalRequest r) =>
        _db.EmployeeSeparations.Local.FirstOrDefault(s => s.Id == r.DocumentId)
        ?? await _db.EmployeeSeparations.Include(s => s.Clearance).FirstOrDefaultAsync(s => s.Id == r.DocumentId && s.TenantId == r.TenantId);

    public async Task OnApprovedAsync(ApprovalRequest request, Guid actorUserId)
    {
        var sep = await FindAsync(request) ?? throw new NotFoundException("Separation not found.");
        if (sep.Status != "PendingApproval") throw new ConflictException($"Separation is already {sep.Status}.");
        await ApprovalSubjectGuard.EnsureNotSubjectAsync(_db, actorUserId, sep.EmployeeId);
        sep.Status = "Approved";
        sep.ApprovedAt = DateTime.UtcNow;
        sep.UpdatedAt = DateTime.UtcNow;
        sep.UpdatedBy = actorUserId.ToString();
        var seq = 0;
        foreach (var (dept, item) in SeparationService.DefaultClearance)
        {
            var c = new SeparationClearanceItem
            {
                TenantId = sep.TenantId, SeparationId = sep.Id, Sequence = ++seq, Department = dept, Item = item, CreatedBy = actorUserId.ToString()
            };
            sep.Clearance.Add(c);
            _db.SeparationClearanceItems.Add(c);
        }
        // Payroll prorates the final month from the termination date; the employee stays Active until completion.
        var emp = await _db.Employees.FirstOrDefaultAsync(e => e.Id == sep.EmployeeId && e.TenantId == sep.TenantId);
        if (emp != null) { emp.DateTerminated = sep.LastWorkingDay; emp.UpdatedAt = DateTime.UtcNow; }
    }

    public async Task OnRejectedAsync(ApprovalRequest request, Guid actorUserId, string? comments)
    {
        var sep = await FindAsync(request);
        if (sep == null || sep.Status != "PendingApproval") return;
        sep.Status = request.Status == "Cancelled" ? "Withdrawn" : "Rejected";
        if (!string.IsNullOrWhiteSpace(comments))
            sep.Notes = string.IsNullOrWhiteSpace(sep.Notes) ? $"{sep.Status}: {comments.Trim()}" : $"{sep.Notes}\n{sep.Status}: {comments.Trim()}";
        sep.UpdatedAt = DateTime.UtcNow;
        sep.UpdatedBy = actorUserId.ToString();
    }
}
