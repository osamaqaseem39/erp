using ERP.Application.Core;
using ERP.Domain.Core;
using ERP.Domain.Workplace;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Core;
using ERP.Shared.DTOs.Workplace;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Workplace;

public interface IMeetingService
{
    Task<IReadOnlyList<MeetingDto>> ListAsync(Guid tenantId, Guid userId, bool mineOnly = false, string? status = null);
    Task<MeetingDto?> GetAsync(Guid id, Guid tenantId);
    Task<MeetingDto> CreateAsync(CreateMeetingDto dto, Guid tenantId, Guid userId);
    Task<MeetingDto> UpdateAsync(Guid id, CreateMeetingDto dto, Guid tenantId, Guid userId);
    Task<MeetingDto> RecordMinutesAsync(Guid id, RecordMinutesDto dto, Guid tenantId, Guid userId);
    Task<MeetingDto> SubmitMinutesAsync(Guid id, Guid tenantId, Guid userId);
    Task<MeetingDto> ApproveMinutesAsync(Guid id, MeetingNoteDto? dto, Guid tenantId, Guid userId);
    Task<MeetingDto> RejectMinutesAsync(Guid id, MeetingNoteDto dto, Guid tenantId, Guid userId);
    Task<MeetingDto> CancelAsync(Guid id, MeetingNoteDto dto, Guid tenantId, Guid userId);
}

/// <summary>
/// Questech baseline §9: manager schedules a meeting and invites participants; the organizer records minutes with
/// action items (responsible person + deadline); minutes are approved through QAAE ("workplace.minutes"); approved
/// decisions generate tasks that are then followed up.
/// </summary>
public class MeetingService : IMeetingService
{
    public const string MinutesDocType = "workplace.minutes";
    private const string Link = "/m/workplace/meetings";
    private readonly ERPDbContext _db;
    private readonly IApprovalEngine _engine;

    public MeetingService(ERPDbContext db, IApprovalEngine engine)
    {
        _db = db;
        _engine = engine;
    }

    public async Task<IReadOnlyList<MeetingDto>> ListAsync(Guid tenantId, Guid userId, bool mineOnly = false, string? status = null)
    {
        var q = _db.Meetings.AsNoTracking().Include(m => m.Participants).Include(m => m.ActionItems)
            .Where(m => m.TenantId == tenantId && m.IsActive);
        if (mineOnly) q = q.Where(m => m.OrganizerUserId == userId || m.Participants.Any(p => p.UserId == userId));
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(m => m.Status == status);
        var rows = await q.OrderByDescending(m => m.ScheduledAt).Take(500).ToListAsync();
        return await MapManyAsync(rows, detail: false);
    }

    public async Task<MeetingDto?> GetAsync(Guid id, Guid tenantId)
    {
        var m = await _db.Meetings.AsNoTracking().Include(x => x.Participants).Include(x => x.ActionItems)
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && x.IsActive);
        return m == null ? null : (await MapManyAsync(new List<Meeting> { m }, detail: true))[0];
    }

    public async Task<MeetingDto> CreateAsync(CreateMeetingDto dto, Guid tenantId, Guid userId)
    {
        Validate(dto);
        var invitees = dto.ParticipantUserIds.Where(u => u != userId).Distinct().ToList();
        await WorkTaskService.EnsureActiveUsersAsync(_db, tenantId, invitees);
        var m = new Meeting
        {
            Id = Guid.NewGuid(), TenantId = tenantId,
            MeetingNumber = $"MTG-{DateTime.UtcNow:yyyyMM}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
            Title = dto.Title.Trim(), Agenda = dto.Agenda?.Trim(), ScheduledAt = dto.ScheduledAt, DurationMinutes = dto.DurationMinutes,
            Location = dto.Location?.Trim(), OrganizerUserId = userId, Status = "Scheduled", CreatedBy = userId.ToString()
        };
        _db.Meetings.Add(m);
        foreach (var u in invitees.Append(userId)) AddParticipant(m, u);
        foreach (var u in invitees) Invite(m, u);
        await _db.SaveChangesAsync();
        return (await GetAsync(m.Id, tenantId))!;
    }

    public async Task<MeetingDto> UpdateAsync(Guid id, CreateMeetingDto dto, Guid tenantId, Guid userId)
    {
        Validate(dto);
        var m = await LoadAsync(id, tenantId);
        EnsureOrganizer(m, userId);
        if (m.Status != "Scheduled") throw new ConflictException("Only a scheduled meeting can be changed.");
        var invitees = dto.ParticipantUserIds.Where(u => u != userId).Distinct().ToList();
        await WorkTaskService.EnsureActiveUsersAsync(_db, tenantId, invitees);
        var moved = m.ScheduledAt != dto.ScheduledAt || !string.Equals(m.Location, dto.Location?.Trim());
        m.Title = dto.Title.Trim();
        m.Agenda = dto.Agenda?.Trim();
        m.ScheduledAt = dto.ScheduledAt;
        m.DurationMinutes = dto.DurationMinutes;
        m.Location = dto.Location?.Trim();
        var existing = m.Participants.Select(p => p.UserId).ToHashSet();
        foreach (var p in m.Participants.Where(p => p.UserId != userId && !invitees.Contains(p.UserId)).ToList())
        {
            _db.MeetingParticipants.Remove(p);
            Notify.Add(_db, tenantId, p.UserId, "MeetingCancelled", $"Removed from meeting: {m.Title}",
                $"You are no longer invited to {m.MeetingNumber}.", Link, "ws.meeting", m.Id);
        }
        foreach (var u in invitees.Where(u => !existing.Contains(u))) { AddParticipant(m, u); Invite(m, u); }
        if (moved)
            foreach (var u in invitees.Where(existing.Contains))
                Notify.Add(_db, tenantId, u, "MeetingUpdated", $"Meeting changed: {m.Title}",
                    $"{m.MeetingNumber} is now {When(m)}.", Link, "ws.meeting", m.Id);
        Touch(m, userId);
        await _db.SaveChangesAsync();
        return (await GetAsync(id, tenantId))!;
    }

    public async Task<MeetingDto> RecordMinutesAsync(Guid id, RecordMinutesDto dto, Guid tenantId, Guid userId)
    {
        var m = await LoadAsync(id, tenantId);
        EnsureOrganizer(m, userId);
        if (m.Status is not ("Scheduled" or "Held") && !await IsReturnedAsync(m))
            throw new ConflictException($"Minutes cannot be edited while the meeting is {m.Status}.");
        if (string.IsNullOrWhiteSpace(dto.Minutes)) throw new ValidationException("Minutes text is required.");
        foreach (var a in dto.ActionItems)
            if (string.IsNullOrWhiteSpace(a.Description)) throw new ValidationException("Every action item needs a description.");
        await WorkTaskService.EnsureActiveUsersAsync(_db, tenantId, dto.ActionItems.Select(a => a.AssigneeUserId));

        m.Minutes = dto.Minutes.Trim();
        m.Status = "Held";
        _db.MeetingActionItems.RemoveRange(m.ActionItems);
        var seq = 0;
        foreach (var a in dto.ActionItems)
            _db.MeetingActionItems.Add(new MeetingActionItem
            {
                Id = Guid.NewGuid(), TenantId = tenantId, MeetingId = m.Id, Sequence = ++seq, Description = a.Description.Trim(),
                AssigneeUserId = a.AssigneeUserId, DueDate = a.DueDate?.Date, Priority = WorkTaskService.NormalizePriority(a.Priority),
                CreatedBy = userId.ToString()
            });
        if (dto.AttendedUserIds != null)
            foreach (var p in m.Participants) p.Attended = dto.AttendedUserIds.Contains(p.UserId) || p.UserId == userId;
        Touch(m, userId);
        await _db.SaveChangesAsync();
        return (await GetAsync(id, tenantId))!;
    }

    public async Task<MeetingDto> SubmitMinutesAsync(Guid id, Guid tenantId, Guid userId)
    {
        var m = await LoadAsync(id, tenantId);
        EnsureOrganizer(m, userId);
        if (m.Status != "Held" || string.IsNullOrWhiteSpace(m.Minutes)) throw new ConflictException("Record the minutes before submitting them.");
        var latest = await _engine.GetLatestForDocumentAsync(MinutesDocType, m.Id, tenantId);
        if (latest?.Status == "Returned")
        {
            m.Status = "MinutesPendingApproval";
            m.MinutesSubmittedAt = DateTime.UtcNow;
            Touch(m, userId);
            await _engine.ResubmitAsync(latest.Id, new ResubmitApprovalDto
                { Summary = $"{m.ActionItems.Count} action item(s); meeting {m.ScheduledAt:yyyy-MM-dd}", Comments = "Minutes revised" }, tenantId, userId);
            return (await GetAsync(id, tenantId))!;
        }
        await _engine.StageAsync(new SubmitApprovalDto
        {
            DocumentType = MinutesDocType, DocumentId = m.Id, Title = $"Minutes: {m.Title} ({m.MeetingNumber})",
            Summary = $"{m.ActionItems.Count} action item(s); meeting {m.ScheduledAt:yyyy-MM-dd}"
        }, tenantId, userId);
        if (m.Status == "Held") m.Status = "MinutesPendingApproval"; // auto-approval may already have moved it on
        m.MinutesSubmittedAt = DateTime.UtcNow;
        Touch(m, userId);
        await _db.SaveChangesAsync();
        return (await GetAsync(id, tenantId))!;
    }

    public async Task<MeetingDto> ApproveMinutesAsync(Guid id, MeetingNoteDto? dto, Guid tenantId, Guid userId)
    {
        await _engine.DecideByDocumentAsync(MinutesDocType, id, new ApprovalDecisionDto { Decision = "Approve", Comments = dto?.Comments }, tenantId, userId);
        return (await GetAsync(id, tenantId))!;
    }

    public async Task<MeetingDto> RejectMinutesAsync(Guid id, MeetingNoteDto dto, Guid tenantId, Guid userId)
    {
        await _engine.DecideByDocumentAsync(MinutesDocType, id, new ApprovalDecisionDto { Decision = "Reject", Comments = dto.Comments }, tenantId, userId);
        return (await GetAsync(id, tenantId))!;
    }

    public async Task<MeetingDto> CancelAsync(Guid id, MeetingNoteDto dto, Guid tenantId, Guid userId)
    {
        var m = await LoadAsync(id, tenantId);
        EnsureOrganizer(m, userId);
        if (m.Status is not ("Scheduled" or "Held")) throw new ConflictException($"A meeting that is {m.Status} cannot be cancelled.");
        if (string.IsNullOrWhiteSpace(dto.Comments)) throw new ValidationException("A reason is required.");
        m.Status = "Cancelled";
        foreach (var p in m.Participants.Where(p => p.UserId != userId))
            Notify.Add(_db, tenantId, p.UserId, "MeetingCancelled", $"Meeting cancelled: {m.Title}",
                $"{m.MeetingNumber} on {When(m)} was cancelled: {dto.Comments.Trim()}", Link, "ws.meeting", m.Id);
        Touch(m, userId);
        await _db.SaveChangesAsync();
        return (await GetAsync(id, tenantId))!;
    }

    // ---------------- Helpers ----------------

    private static void Validate(CreateMeetingDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Title)) throw new ValidationException("Title is required.");
        if (dto.ScheduledAt == default) throw new ValidationException("Meeting date and time are required.");
        if (dto.DurationMinutes is < 5 or > 1440) throw new ValidationException("Duration must be between 5 minutes and 24 hours.");
    }

    private async Task<bool> IsReturnedAsync(Meeting m) =>
        m.Status == "MinutesPendingApproval"
        && (await _engine.GetLatestForDocumentAsync(MinutesDocType, m.Id, m.TenantId))?.Status == "Returned";

    private static void EnsureOrganizer(Meeting m, Guid userId)
    {
        if (m.OrganizerUserId != userId) throw new ForbiddenException("Only the organizer can do this.");
    }

    private static string When(Meeting m) => $"{m.ScheduledAt:yyyy-MM-dd HH:mm}" + (string.IsNullOrWhiteSpace(m.Location) ? "" : $" at {m.Location}");

    private void AddParticipant(Meeting m, Guid userId) =>
        _db.MeetingParticipants.Add(new MeetingParticipant { Id = Guid.NewGuid(), TenantId = m.TenantId, MeetingId = m.Id, UserId = userId, CreatedBy = m.OrganizerUserId.ToString() });

    private void Invite(Meeting m, Guid userId) =>
        Notify.Add(_db, m.TenantId, userId, "MeetingInvite", $"Meeting invite: {m.Title}",
            $"{m.MeetingNumber} on {When(m)} ({m.DurationMinutes} min)." + (string.IsNullOrWhiteSpace(m.Agenda) ? "" : $" Agenda: {m.Agenda}"),
            Link, "ws.meeting", m.Id);

    private async Task<Meeting> LoadAsync(Guid id, Guid tenantId) =>
        await _db.Meetings.Include(x => x.Participants).Include(x => x.ActionItems)
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && x.IsActive)
        ?? throw new NotFoundException("Meeting not found.");

    private static void Touch(Meeting m, Guid userId)
    {
        m.UpdatedAt = DateTime.UtcNow;
        m.UpdatedBy = userId.ToString();
    }

    private async Task<List<MeetingDto>> MapManyAsync(List<Meeting> rows, bool detail)
    {
        var ids = rows.Select(m => m.OrganizerUserId)
            .Concat(detail ? rows.SelectMany(m => m.Participants.Select(p => p.UserId).Concat(m.ActionItems.Select(a => a.AssigneeUserId))) : Enumerable.Empty<Guid>())
            .Distinct().ToList();
        var names = await UserNames.LoadAsync(_db, ids);
        return rows.Select(m => new MeetingDto
        {
            Id = m.Id, MeetingNumber = m.MeetingNumber, Title = m.Title, Agenda = m.Agenda, ScheduledAt = m.ScheduledAt,
            DurationMinutes = m.DurationMinutes, Location = m.Location, OrganizerUserId = m.OrganizerUserId,
            OrganizerName = names.GetValueOrDefault(m.OrganizerUserId), Status = m.Status,
            Minutes = detail ? m.Minutes : null, MinutesSubmittedAt = m.MinutesSubmittedAt, MinutesApprovedAt = m.MinutesApprovedAt,
            ParticipantCount = m.Participants.Count, ActionItemCount = m.ActionItems.Count,
            Participants = detail ? m.Participants.Select(p => new MeetingParticipantDto { UserId = p.UserId, UserName = names.GetValueOrDefault(p.UserId), Attended = p.Attended }).ToList() : new(),
            ActionItems = detail ? m.ActionItems.OrderBy(a => a.Sequence).Select(a => new MeetingActionItemDto
            {
                Id = a.Id, Sequence = a.Sequence, Description = a.Description, AssigneeUserId = a.AssigneeUserId,
                AssigneeName = names.GetValueOrDefault(a.AssigneeUserId), DueDate = a.DueDate, Priority = a.Priority, TaskId = a.TaskId
            }).ToList() : new()
        }).ToList();
    }
}

/// <summary>Approved minutes turn their action items into tasks; rejected minutes go back to the organizer for editing.</summary>
public class MinutesApprovalHandler : IApprovalCompletionHandler
{
    private readonly ERPDbContext _db;
    public MinutesApprovalHandler(ERPDbContext db) => _db = db;
    public string DocumentType => MeetingService.MinutesDocType;

    private async Task<Meeting?> FindAsync(ApprovalRequest r) =>
        _db.Meetings.Local.FirstOrDefault(m => m.Id == r.DocumentId) is { } local
            ? await LoadItemsAsync(local)
            : await _db.Meetings.Include(m => m.ActionItems).Include(m => m.Participants)
                .FirstOrDefaultAsync(m => m.Id == r.DocumentId && m.TenantId == r.TenantId);

    private async Task<Meeting> LoadItemsAsync(Meeting m)
    {
        await _db.Entry(m).Collection(x => x.ActionItems).LoadAsync();
        await _db.Entry(m).Collection(x => x.Participants).LoadAsync();
        return m;
    }

    public async Task OnApprovedAsync(ApprovalRequest request, Guid actorUserId)
    {
        var m = await FindAsync(request) ?? throw new NotFoundException("Meeting not found.");
        if (m.Status is not ("Held" or "MinutesPendingApproval")) throw new ConflictException($"Meeting is {m.Status}.");
        m.Status = "MinutesApproved";
        m.MinutesApprovedAt = DateTime.UtcNow;
        m.UpdatedAt = DateTime.UtcNow;
        foreach (var a in m.ActionItems.Where(a => a.TaskId == null).OrderBy(a => a.Sequence))
        {
            var t = WorkTaskService.Stage(_db, m.TenantId, a.Description, $"From the minutes of {m.Title} ({m.MeetingNumber}, {m.ScheduledAt:yyyy-MM-dd}).",
                a.AssigneeUserId, m.OrganizerUserId, m.OrganizerUserId, a.Priority, a.DueDate, m.Id, a.Id);
            a.TaskId = t.Id;
        }
        foreach (var p in m.Participants.Where(p => p.UserId != m.OrganizerUserId))
            Notify.Add(_db, m.TenantId, p.UserId, "MinutesApproved", $"Minutes approved: {m.Title}",
                $"The minutes of {m.MeetingNumber} were approved; {m.ActionItems.Count} task(s) were created.", "/m/workplace/meetings", "ws.meeting", m.Id);
    }

    public async Task OnRejectedAsync(ApprovalRequest request, Guid actorUserId, string? comments)
    {
        var m = await FindAsync(request);
        if (m == null || m.Status != "MinutesPendingApproval") return;
        m.Status = "Held"; // organizer edits and resubmits
        m.UpdatedAt = DateTime.UtcNow;
    }
}
