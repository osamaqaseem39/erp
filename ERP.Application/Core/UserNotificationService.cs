using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Core;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Application.Core;

public interface IUserNotificationService
{
    Task<IReadOnlyList<UserNotificationDto>> ListAsync(Guid tenantId, Guid userId, bool unreadOnly = false, int take = 50);
    Task<NotificationSummaryDto> SummaryAsync(Guid tenantId, Guid userId);
    Task MarkReadAsync(Guid id, Guid tenantId, Guid userId);
    Task<int> MarkAllReadAsync(Guid tenantId, Guid userId);
    /// <summary>Emails pending notifications through tenant SMTP. Returns how many were processed.</summary>
    Task<int> DispatchEmailsAsync(int batch = 50, CancellationToken ct = default);
}

public class UserNotificationService : IUserNotificationService
{
    public const int MaxEmailAttempts = 3;
    private readonly ERPDbContext _db;
    private readonly IApprovalEngine _engine;
    private readonly ITenantEmailSender? _email;
    private readonly ILogger<UserNotificationService>? _logger;

    public UserNotificationService(ERPDbContext db, IApprovalEngine engine, ITenantEmailSender? email = null,
        ILogger<UserNotificationService>? logger = null)
    {
        _db = db;
        _engine = engine;
        _email = email;
        _logger = logger;
    }

    public async Task<IReadOnlyList<UserNotificationDto>> ListAsync(Guid tenantId, Guid userId, bool unreadOnly = false, int take = 50)
    {
        var q = _db.UserNotifications.AsNoTracking().Where(n => n.TenantId == tenantId && n.UserId == userId);
        if (unreadOnly) q = q.Where(n => n.ReadAt == null);
        return await q.OrderByDescending(n => n.CreatedAt).Take(Math.Clamp(take, 1, 200))
            .Select(n => new UserNotificationDto
            {
                Id = n.Id, Kind = n.Kind, Title = n.Title, Body = n.Body, Link = n.Link,
                ApprovalRequestId = n.ApprovalRequestId, DocumentType = n.DocumentType, DocumentId = n.DocumentId,
                CreatedAt = n.CreatedAt, ReadAt = n.ReadAt
            }).ToListAsync();
    }

    public async Task<NotificationSummaryDto> SummaryAsync(Guid tenantId, Guid userId) => new()
    {
        Unread = await _db.UserNotifications.CountAsync(n => n.TenantId == tenantId && n.UserId == userId && n.ReadAt == null),
        PendingApprovals = (await _engine.InboxAsync(tenantId, userId, "pending")).Count
    };

    public async Task MarkReadAsync(Guid id, Guid tenantId, Guid userId)
    {
        var n = await _db.UserNotifications.FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && x.UserId == userId)
                ?? throw new NotFoundException("Notification not found.");
        if (n.ReadAt != null) return;
        n.ReadAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
    }

    public async Task<int> MarkAllReadAsync(Guid tenantId, Guid userId)
    {
        var rows = await _db.UserNotifications.Where(x => x.TenantId == tenantId && x.UserId == userId && x.ReadAt == null).ToListAsync();
        var now = DateTime.UtcNow;
        foreach (var n in rows) n.ReadAt = now;
        await _db.SaveChangesAsync();
        return rows.Count;
    }

    public async Task<int> DispatchEmailsAsync(int batch = 50, CancellationToken ct = default)
    {
        var rows = await _db.UserNotifications.Where(n => n.EmailStatus == "Pending")
            .OrderBy(n => n.CreatedAt).Take(batch).ToListAsync(ct);
        if (rows.Count == 0) return 0;
        var userIds = rows.Select(r => r.UserId).Distinct().ToList();
        var emails = await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.Email }).ToDictionaryAsync(u => u.Id, u => u.Email, ct);

        foreach (var n in rows)
        {
            if (n.ReadAt != null || _email == null || !emails.TryGetValue(n.UserId, out var to) || string.IsNullOrWhiteSpace(to))
            {
                n.EmailStatus = "Skipped";
                continue;
            }
            n.EmailAttempts++;
            try
            {
                var body = $"{n.Body}\n\nOpen the ERP portal and go to Approvals to act on it.";
                var sent = await _email.TrySendAsync(n.TenantId, to, n.Title, body, ct);
                n.EmailStatus = sent ? "Sent" : "Skipped"; // false = tenant has no SMTP configured
                if (sent) n.EmailedAt = DateTime.UtcNow;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogWarning(ex, "Notification email {Id} failed (attempt {Attempt}).", n.Id, n.EmailAttempts);
                if (n.EmailAttempts >= MaxEmailAttempts) n.EmailStatus = "Failed";
            }
        }
        await _db.SaveChangesAsync(ct);
        return rows.Count;
    }
}

/// <summary>Queues an in-app notification (emailed later by the worker). Tracked only: saves with the caller's unit of work.</summary>
public static class Notify
{
    public static void Add(ERPDbContext db, Guid tenantId, Guid userId, string kind, string title, string body, string? link,
        string? documentType = null, Guid? documentId = null, Guid? approvalRequestId = null, string createdBy = "system")
    {
        if (userId == Guid.Empty) return;
        db.UserNotifications.Add(new ERP.Domain.Core.UserNotification
        {
            Id = Guid.NewGuid(), TenantId = tenantId, UserId = userId, Kind = kind,
            Title = title.Length > 300 ? title[..300] : title,
            Body = body.Length > 2000 ? body[..2000] : body,
            Link = link, ApprovalRequestId = approvalRequestId, DocumentType = documentType, DocumentId = documentId, CreatedBy = createdBy
        });
    }
}
