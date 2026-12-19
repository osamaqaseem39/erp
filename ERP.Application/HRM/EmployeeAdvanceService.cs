using ERP.Application.Core;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Core;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;
using EmployeeAdvanceEntity = ERP.Domain.HRM.EmployeeAdvance;

namespace ERP.Application.HRM;

public interface IEmployeeAdvanceService
{
    Task<IReadOnlyList<EmployeeAdvanceDto>> ListAsync(Guid tenantId, Guid? employeeId = null);
    Task<EmployeeAdvanceDto?> GetAsync(Guid id, Guid tenantId);
    Task<EmployeeAdvanceDto> DisburseAsync(CreateEmployeeAdvanceDto dto, Guid tenantId, Guid userId);
    Task<EmployeeAdvanceDto> ApproveAsync(Guid id, string? comments, Guid tenantId, Guid userId);
    Task<EmployeeAdvanceDto> RejectAsync(Guid id, string? comments, Guid tenantId, Guid userId);
    Task<EmployeeAdvanceDto> RecoverAsync(Guid id, RecoverEmployeeAdvanceDto dto, Guid tenantId, Guid userId);
}

public class EmployeeAdvanceService : IEmployeeAdvanceService
{
    public const string AdvanceDocType = "hrm.advance";
    public const string PendingApproval = "PendingApproval";

    private readonly ERPDbContext _db;
    private readonly IApprovalEngine? _approvals;

    /// <param name="approvals">QAAE (baseline MoM §5). When present, an advance is paid out only once approved.</param>
    public EmployeeAdvanceService(ERPDbContext db, IApprovalEngine? approvals = null)
    {
        _db = db;
        _approvals = approvals;
    }

    public async Task<IReadOnlyList<EmployeeAdvanceDto>> ListAsync(Guid tenantId, Guid? employeeId = null)
    {
        if (tenantId == Guid.Empty) return Array.Empty<EmployeeAdvanceDto>();
        var q = _db.EmployeeAdvances.AsNoTracking().Where(a => a.TenantId == tenantId && a.IsActive);
        if (employeeId.HasValue && employeeId != Guid.Empty)
            q = q.Where(a => a.EmployeeId == employeeId);
        return (await q.OrderByDescending(a => a.AdvanceDate).ToListAsync()).Select(Map).ToList();
    }

    public async Task<EmployeeAdvanceDto?> GetAsync(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return null;
        var e = await _db.EmployeeAdvances.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == id && a.TenantId == tenantId);
        return e == null ? null : Map(e);
    }

    public async Task<EmployeeAdvanceDto> DisburseAsync(CreateEmployeeAdvanceDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
        if (dto.EmployeeId == Guid.Empty) throw new ValidationException("Employee is required.");
        if (dto.Amount <= 0) throw new ValidationException("Amount must be positive.");

        var emp = await _db.Employees.AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == dto.EmployeeId && e.TenantId == tenantId);
        if (emp == null) throw new NotFoundException("Employee not found.");

        var refNo = string.IsNullOrWhiteSpace(dto.ReferenceNo)
            ? $"ADV-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid():N}"[..20].ToUpperInvariant()
            : dto.ReferenceNo.Trim();

        var entity = new EmployeeAdvanceEntity
        {
            TenantId = tenantId,
            EmployeeId = dto.EmployeeId,
            ReferenceNo = refNo,
            AdvanceDate = dto.AdvanceDate == default ? DateTime.UtcNow.Date : dto.AdvanceDate.Date,
            Amount = dto.Amount,
            RecoveredAmount = 0,
            Status = _approvals == null ? "Disbursed" : PendingApproval,
            Notes = dto.Notes,
            DisbursedAt = _approvals == null ? DateTime.UtcNow : null,
            CreatedBy = userId.ToString()
        };
        _db.EmployeeAdvances.Add(entity);
        if (_approvals != null)
        {
            // Amount-based routing: a workflow can auto-approve small advances or add steps for large ones.
            await _approvals.StageAsync(new SubmitApprovalDto
            {
                DocumentType = AdvanceDocType,
                DocumentId = entity.Id,
                Title = $"Salary advance: {emp.FirstName} {emp.LastName} – {entity.Amount:0.##}".Trim(),
                Summary = entity.Notes,
                Amount = entity.Amount
            }, tenantId, userId);
        }
        await _db.SaveChangesAsync();
        return Map(entity);
    }

    public Task<EmployeeAdvanceDto> ApproveAsync(Guid id, string? comments, Guid tenantId, Guid userId) =>
        DecideAsync(id, "Approve", comments, tenantId, userId);

    public Task<EmployeeAdvanceDto> RejectAsync(Guid id, string? comments, Guid tenantId, Guid userId) =>
        DecideAsync(id, "Reject", comments, tenantId, userId);

    private async Task<EmployeeAdvanceDto> DecideAsync(Guid id, string decision, string? comments, Guid tenantId, Guid userId)
    {
        if (_approvals == null) throw new ConflictException("Approvals are not enabled.");
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
        if (!await _db.EmployeeAdvances.AnyAsync(a => a.Id == id && a.TenantId == tenantId))
            throw new NotFoundException("Advance not found.");
        await _approvals.DecideByDocumentAsync(AdvanceDocType, id,
            new ApprovalDecisionDto { Decision = decision, Comments = comments }, tenantId, userId);
        return (await GetAsync(id, tenantId))!;
    }

    public async Task<EmployeeAdvanceDto> RecoverAsync(Guid id, RecoverEmployeeAdvanceDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
        if (dto.Amount <= 0) throw new ValidationException("Recovery amount must be positive.");

        var entity = await _db.EmployeeAdvances
            .FirstOrDefaultAsync(a => a.Id == id && a.TenantId == tenantId)
            ?? throw new NotFoundException("Advance not found.");

        if (entity.Status is not ("Disbursed" or "PartiallyRecovered"))
            throw new ConflictException($"Only disbursed advances can be recovered (current: {entity.Status}).");

        var balance = entity.Amount - entity.RecoveredAmount;
        if (dto.Amount > balance + 0.01m)
            throw new ValidationException("Recovery exceeds outstanding balance.");

        entity.RecoveredAmount = Math.Round(entity.RecoveredAmount + dto.Amount, 2);
        if (entity.RecoveredAmount >= entity.Amount)
            entity.Status = "Recovered";
        else
            entity.Status = "PartiallyRecovered";
        if (dto.Notes != null)
            entity.Notes = string.IsNullOrWhiteSpace(entity.Notes) ? dto.Notes : $"{entity.Notes}\n{dto.Notes}";
        entity.UpdatedBy = userId.ToString();
        entity.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Map(entity);
    }

    private static EmployeeAdvanceDto Map(EmployeeAdvanceEntity e) => new()
    {
        Id = e.Id,
        TenantId = e.TenantId,
        EmployeeId = e.EmployeeId,
        ReferenceNo = e.ReferenceNo,
        AdvanceDate = e.AdvanceDate,
        Amount = e.Amount,
        RecoveredAmount = e.RecoveredAmount,
        Balance = Math.Round(e.Amount - e.RecoveredAmount, 2),
        Status = e.Status,
        Notes = e.Notes
    };
}

/// <summary>Applies QAAE decisions to salary advances (document type "hrm.advance").</summary>
public class EmployeeAdvanceApprovalHandler : IApprovalCompletionHandler
{
    private readonly ERPDbContext _db;
    public EmployeeAdvanceApprovalHandler(ERPDbContext db) => _db = db;
    public string DocumentType => EmployeeAdvanceService.AdvanceDocType;

    private async Task<EmployeeAdvanceEntity?> FindAsync(ERP.Domain.Core.ApprovalRequest r) =>
        _db.EmployeeAdvances.Local.FirstOrDefault(a => a.Id == r.DocumentId)
        ?? await _db.EmployeeAdvances.FirstOrDefaultAsync(a => a.Id == r.DocumentId && a.TenantId == r.TenantId);

    public async Task OnApprovedAsync(ERP.Domain.Core.ApprovalRequest request, Guid actorUserId)
    {
        var adv = await FindAsync(request) ?? throw new NotFoundException("Advance not found.");
        if (adv.Status != EmployeeAdvanceService.PendingApproval) throw new ConflictException($"Advance is already {adv.Status}.");
        await ApprovalSubjectGuard.EnsureNotSubjectAsync(_db, actorUserId, adv.EmployeeId);
        adv.Status = "Disbursed";
        adv.DisbursedAt = DateTime.UtcNow;
        adv.UpdatedAt = DateTime.UtcNow;
        adv.UpdatedBy = actorUserId == Guid.Empty ? "system:auto-approve" : actorUserId.ToString();
    }

    public async Task OnRejectedAsync(ERP.Domain.Core.ApprovalRequest request, Guid actorUserId, string? comments)
    {
        var adv = await FindAsync(request);
        if (adv == null || adv.Status != EmployeeAdvanceService.PendingApproval) return;
        var cancelled = request.Status == "Cancelled";
        if (!cancelled) await ApprovalSubjectGuard.EnsureNotSubjectAsync(_db, actorUserId, adv.EmployeeId);
        adv.Status = cancelled ? "Cancelled" : "Rejected";
        if (!string.IsNullOrWhiteSpace(comments))
            adv.Notes = string.IsNullOrWhiteSpace(adv.Notes) ? comments.Trim() : $"{adv.Notes}\n{adv.Status}: {comments.Trim()}";
        adv.UpdatedAt = DateTime.UtcNow;
        adv.UpdatedBy = actorUserId.ToString();
    }
}
