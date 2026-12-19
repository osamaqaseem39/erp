using ERP.Application.Core;
using ERP.Domain.Core;
using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.HRM;

/// <summary>Applies QAAE decisions to leave requests (document type "hrm.leave").</summary>
public class LeaveApprovalHandler : IApprovalCompletionHandler
{
    private readonly ERPDbContext _db;
    public LeaveApprovalHandler(ERPDbContext db) => _db = db;
    public string DocumentType => LeaveService.LeaveDocType;

    private async Task<LeaveRequest?> FindAsync(ApprovalRequest r) =>
        _db.LeaveRequests.Local.FirstOrDefault(l => l.Id == r.DocumentId)
        ?? await _db.LeaveRequests.FirstOrDefaultAsync(l => l.Id == r.DocumentId && l.TenantId == r.TenantId);

    private static bool IsPending(string? s) => string.IsNullOrWhiteSpace(s) || s.Trim().Equals("Pending", StringComparison.OrdinalIgnoreCase);

    public async Task OnApprovedAsync(ApprovalRequest request, Guid actorUserId)
    {
        var leave = await FindAsync(request) ?? throw new NotFoundException("Leave request not found.");
        if (!IsPending(leave.Status)) throw new ConflictException($"Leave request is already {leave.Status}.");
        await ApprovalSubjectGuard.EnsureNotSubjectAsync(_db, actorUserId, leave.EmployeeId);
        leave.Status = "Approved";
        leave.ApprovedBy = actorUserId == Guid.Empty ? null : actorUserId;
        leave.ApprovedAt = DateTime.UtcNow;
        leave.UpdatedAt = DateTime.UtcNow;
        leave.UpdatedBy = actorUserId == Guid.Empty ? "system:auto-approve" : actorUserId.ToString();
    }

    public async Task OnRejectedAsync(ApprovalRequest request, Guid actorUserId, string? comments)
    {
        var leave = await FindAsync(request);
        if (leave == null || !IsPending(leave.Status)) return;
        if (request.Status == "Cancelled")
        {
            leave.Status = "Cancelled";
            leave.Notes = string.IsNullOrWhiteSpace(leave.Notes) ? $"Cancelled: {comments}" : $"{leave.Notes}\nCancelled: {comments}";
        }
        else
        {
            await ApprovalSubjectGuard.EnsureNotSubjectAsync(_db, actorUserId, leave.EmployeeId);
            leave.Status = "Rejected";
            leave.RejectedBy = actorUserId;
            leave.RejectedAt = DateTime.UtcNow;
            leave.RejectionReason = comments;
        }
        leave.UpdatedAt = DateTime.UtcNow;
        leave.UpdatedBy = actorUserId.ToString();
    }
}
