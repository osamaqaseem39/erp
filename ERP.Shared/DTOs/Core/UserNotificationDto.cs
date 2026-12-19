namespace ERP.Shared.DTOs.Core;

public class UserNotificationDto
{
    public Guid Id { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Body { get; set; }
    public string? Link { get; set; }
    public Guid? ApprovalRequestId { get; set; }
    public string? DocumentType { get; set; }
    public Guid? DocumentId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ReadAt { get; set; }
    public bool IsRead => ReadAt.HasValue;
}

/// <summary>Bell badge: unread notifications plus requests currently waiting on the user.</summary>
public class NotificationSummaryDto
{
    public int Unread { get; set; }
    public int PendingApprovals { get; set; }
}
