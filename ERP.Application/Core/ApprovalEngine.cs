using System.Text.Json;
using ERP.Domain.Core;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Core;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Core;

/// <summary>
/// A module's reaction to a finished approval. Handlers change tracked entities only; the engine saves the
/// decision and the handler's changes in one SaveChanges, so a handler that throws aborts the decision.
/// </summary>
public interface IApprovalCompletionHandler
{
    string DocumentType { get; }
    Task OnApprovedAsync(ApprovalRequest request, Guid actorUserId);
    Task OnRejectedAsync(ApprovalRequest request, Guid actorUserId, string? comments);
}

/// <summary>
/// A module that keeps its own approval hierarchy as the record (e.g. the client's PO approval form) and only
/// mirrors it into the engine for the central inbox. Inbox decisions are forwarded here; the module applies its
/// own rules and reports the new state back through <see cref="IApprovalEngine.SyncExternalAsync"/>.
/// </summary>
public interface IExternalApprovalDelegate : IApprovalCompletionHandler
{
    /// <param name="decision">Approve, Reject or Return.</param>
    Task DecideCurrentStepAsync(ApprovalRequest request, string decision, string? comments, Guid userId);
}

/// <summary>State of a module-owned approval, mirrored into the engine.</summary>
public class ExternalApprovalSync
{
    public string DocumentType { get; set; } = string.Empty;
    public Guid DocumentId { get; set; }
    public Guid? CompanyId { get; set; }
    public string Title { get; set; } = string.Empty;
    public decimal? Amount { get; set; }
    public IReadOnlyList<string> StepNames { get; set; } = Array.Empty<string>();
    public int CurrentStepIndex { get; set; }
    /// <summary>Pending, Approved, Rejected or Returned.</summary>
    public string Status { get; set; } = "Pending";
    /// <summary>History entry: Submitted, Resubmitted, Approved, Rejected or Returned.</summary>
    public string Action { get; set; } = "Submitted";
    public Guid ActorUserId { get; set; }
    public string? Comments { get; set; }
}

public interface IApprovalEngine
{
    /// <summary>Mirrors a module-owned approval into the engine (no save; the module saves with its own changes).</summary>
    Task SyncExternalAsync(ExternalApprovalSync sync, Guid tenantId);
    /// <summary>Adds the request to the context without saving (lets callers save it with their own changes).</summary>
    Task<ApprovalRequest> StageAsync(SubmitApprovalDto dto, Guid tenantId, Guid userId);
    Task<ApprovalRequestDto> SubmitAsync(SubmitApprovalDto dto, Guid tenantId, Guid userId);
    Task<ApprovalRequestDto> DecideAsync(Guid requestId, ApprovalDecisionDto dto, Guid tenantId, Guid userId);
    Task<ApprovalRequestDto> DecideByDocumentAsync(string documentType, Guid documentId, ApprovalDecisionDto dto, Guid tenantId, Guid userId);
    Task<ApprovalRequestDto> ResubmitAsync(Guid requestId, ResubmitApprovalDto dto, Guid tenantId, Guid userId);
    Task<ApprovalRequestDto> CancelAsync(Guid requestId, string? comments, Guid tenantId, Guid userId);
    /// <summary>
    /// Closes a document's open request as Cancelled because the module withdrew the document itself
    /// (e.g. HR cancelled a leave). Changes tracked entities only, without calling handlers; the caller saves.
    /// </summary>
    Task<bool> CloseForDocumentAsync(string documentType, Guid documentId, string reason, Guid tenantId, Guid userId);
    Task<bool> HasOpenRequestAsync(string documentType, Guid documentId, Guid tenantId);
    Task<ApprovalRequestDto?> GetAsync(Guid requestId, Guid tenantId);
    Task<ApprovalRequestDto?> GetLatestForDocumentAsync(string documentType, Guid documentId, Guid tenantId);
    /// <summary>box: pending (awaiting me), overdue, submitted (raised by me), decided (I acted on).</summary>
    Task<IReadOnlyList<ApprovalRequestDto>> InboxAsync(Guid tenantId, Guid userId, string box = "pending");

    Task<IReadOnlyList<ApprovalWorkflowDto>> ListWorkflowsAsync(Guid tenantId);
    Task<ApprovalWorkflowDto> SaveWorkflowAsync(Guid? id, SaveApprovalWorkflowDto dto, Guid tenantId, Guid userId);

    Task<IReadOnlyList<ApprovalDelegationDto>> ListDelegationsAsync(Guid tenantId, Guid userId);
    Task<ApprovalDelegationDto> CreateDelegationAsync(CreateApprovalDelegationDto dto, Guid tenantId, Guid userId);
    Task RevokeDelegationAsync(Guid id, Guid tenantId, Guid userId);
}

/// <summary>Questech Approval &amp; Authorization Engine (QAAE) — HRMS baseline MoM §5.</summary>
public class ApprovalEngine : IApprovalEngine
{
    public const string Pending = "Pending";
    private static readonly string[] Decisions = { "Approve", "Reject", "Return" };
    private static readonly string[] ApproverTypes = { "User", "Role" };

    private readonly ERPDbContext _db;
    private readonly IReadOnlyDictionary<string, IApprovalCompletionHandler> _handlers;

    public ApprovalEngine(ERPDbContext db, IEnumerable<IApprovalCompletionHandler> handlers)
    {
        _db = db;
        _handlers = handlers.ToDictionary(h => h.DocumentType, StringComparer.OrdinalIgnoreCase);
    }

    private sealed record Step(string Name, string ApproverType, Guid? ApproverUserId, string? ApproverRole);

    /// <summary>Implicit single step used when no workflow is configured: any authorized user except the requester.</summary>
    private static readonly Step DefaultStep = new("Authorized approver", "Any", null, null);

    // ---------------- Submission ----------------

    public async Task<ApprovalRequest> StageAsync(SubmitApprovalDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
        if (userId == Guid.Empty) throw new ValidationException("Requester is required.");
        if (string.IsNullOrWhiteSpace(dto.DocumentType)) throw new ValidationException("Document type is required.");
        if (dto.DocumentId == Guid.Empty) throw new ValidationException("Document is required.");
        if (string.IsNullOrWhiteSpace(dto.Title)) throw new ValidationException("Title is required.");

        var open = await _db.ApprovalRequests.AnyAsync(r => r.TenantId == tenantId && r.DocumentType == dto.DocumentType
            && r.DocumentId == dto.DocumentId && (r.Status == Pending || r.Status == "Returned"));
        if (open || _db.ApprovalRequests.Local.Any(r => r.TenantId == tenantId && r.DocumentType == dto.DocumentType
                && r.DocumentId == dto.DocumentId && r.Status == Pending))
            throw new ConflictException("This document already has an open approval request.");

        var req = new ApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            CompanyId = dto.CompanyId,
            DocumentType = dto.DocumentType.Trim(),
            DocumentId = dto.DocumentId,
            Title = dto.Title.Trim(),
            Summary = dto.Summary?.Trim(),
            Amount = dto.Amount,
            RequestedByUserId = userId,
            SubmittedAt = DateTime.UtcNow,
            CreatedBy = userId.ToString()
        };
        _db.ApprovalRequests.Add(req);
        AddAction(req, "Submitted", userId, null, null);

        if (!string.IsNullOrWhiteSpace(dto.PreApprovedReason))
        {
            await CompleteAutoAsync(req, dto.PreApprovedReason!);
            return req;
        }
        await RouteAsync(req, userId);
        return req;
    }

    public async Task<ApprovalRequestDto> SubmitAsync(SubmitApprovalDto dto, Guid tenantId, Guid userId)
    {
        var req = await StageAsync(dto, tenantId, userId);
        await _db.SaveChangesAsync();
        return (await GetAsync(req.Id, tenantId))!;
    }

    /// <summary>Resolves the workflow, freezes the applicable steps, and auto-approves when a rule allows it.</summary>
    private async Task RouteAsync(ApprovalRequest req, Guid userId)
    {
        var workflows = await _db.ApprovalWorkflows.AsNoTracking().Include(w => w.Steps)
            .Where(w => w.TenantId == req.TenantId && w.IsActive && w.DocumentType == req.DocumentType)
            .ToListAsync();
        var wf = workflows.FirstOrDefault(w => w.CompanyId.HasValue && w.CompanyId == req.CompanyId)
                 ?? workflows.FirstOrDefault(w => w.CompanyId == null);

        req.ApprovalWorkflowId = wf?.Id;
        req.WorkflowVersion = wf?.Version ?? 0;
        req.CurrentStepIndex = 0;
        req.CompletedAt = null;

        if (wf?.AutoApproveMaxAmount is { } max && req.Amount.HasValue && req.Amount.Value <= max)
        {
            req.StepsJson = "[]";
            await CompleteAutoAsync(req, $"Amount {req.Amount:0.##} within auto-approve limit {max:0.##} of workflow '{wf.Name}'.");
            return;
        }

        var steps = wf == null
            ? new List<Step> { DefaultStep }
            : wf.Steps.Where(s => s.IsActive && (s.MinAmount == null || (req.Amount ?? 0) >= s.MinAmount))
                .OrderBy(s => s.Sequence)
                .Select(s => new Step(s.Name, s.ApproverType, s.ApproverUserId, s.ApproverRole)).ToList();
        if (steps.Count == 0) steps.Add(DefaultStep);

        req.StepsJson = JsonSerializer.Serialize(steps);
        req.Status = Pending;
        req.CurrentStepDueAt = wf?.StepDueHours is { } h ? DateTime.UtcNow.AddHours(h) : null;
        await NotifyStepAsync(req);
    }

    private async Task CompleteAutoAsync(ApprovalRequest req, string reason)
    {
        req.Status = "AutoApproved";
        req.CompletedAt = DateTime.UtcNow;
        req.CurrentStepDueAt = null;
        AddAction(req, "AutoApproved", null, null, reason);
        if (_handlers.TryGetValue(req.DocumentType, out var h)) await h.OnApprovedAsync(req, Guid.Empty);
    }

    // ---------------- Decisions ----------------

    public async Task<ApprovalRequestDto> DecideByDocumentAsync(string documentType, Guid documentId, ApprovalDecisionDto dto, Guid tenantId, Guid userId)
    {
        var id = await _db.ApprovalRequests.Where(r => r.TenantId == tenantId && r.DocumentType == documentType
                     && r.DocumentId == documentId && r.Status == Pending)
                     .Select(r => (Guid?)r.Id).FirstOrDefaultAsync()
                 ?? throw new ConflictException("This document has no pending approval request.");
        return await DecideAsync(id, dto, tenantId, userId);
    }

    public async Task<ApprovalRequestDto> DecideAsync(Guid requestId, ApprovalDecisionDto dto, Guid tenantId, Guid userId)
    {
        var decision = Decisions.FirstOrDefault(d => string.Equals(d, dto.Decision?.Trim(), StringComparison.OrdinalIgnoreCase))
                       ?? throw new ValidationException("Decision must be Approve, Reject or Return.");
        if (decision != "Approve" && string.IsNullOrWhiteSpace(dto.Comments))
            throw new ValidationException("Comments are required to reject or return a request.");

        var req = await LoadAsync(requestId, tenantId);
        if (req.Status != Pending) throw new ConflictException($"Request is {req.Status}; it cannot be decided.");

        if (_handlers.TryGetValue(req.DocumentType, out var owner) && owner is IExternalApprovalDelegate external)
        {
            // The module owns the hierarchy and its governance rules; it syncs the outcome back.
            try { await external.DecideCurrentStepAsync(req, decision, dto.Comments, userId); }
            catch { _db.ChangeTracker.Clear(); throw; }
            return (await GetAsync(req.Id, tenantId))!;
        }

        // §5.7 governance: self-approval restriction and maker-checker separation.
        if (req.RequestedByUserId == userId)
            throw new ForbiddenException("You cannot decide a request you submitted.");
        var cycleStart = req.Actions.Where(a => a.Action is "Submitted" or "Resubmitted").Max(a => a.At);
        if (decision == "Approve" && req.Actions.Any(a => a.Action == "Approved" && a.At >= cycleStart
                && (a.ActorUserId == userId || a.OnBehalfOfUserId == userId)))
            throw new ForbiddenException("You already approved an earlier step of this request; another approver must decide.");

        var steps = Steps(req);
        var step = steps[req.CurrentStepIndex];
        var (allowed, onBehalfOf) = await ResolveAuthorityAsync(step, userId, req);
        if (!allowed) throw new ForbiddenException($"You are not an approver for step '{step.Name}'.");

        try
        {
            await ApplyDecisionAsync(req, steps, decision, dto.Comments, userId, onBehalfOf);
            await _db.SaveChangesAsync();
        }
        catch
        {
            // A handler refused (e.g. stale data): nothing of this decision may survive in the unit of work.
            _db.ChangeTracker.Clear();
            throw;
        }
        return (await GetAsync(req.Id, tenantId))!;
    }

    private async Task ApplyDecisionAsync(ApprovalRequest req, List<Step> steps, string decision, string? comments, Guid userId, Guid? onBehalfOf)
    {
        var dto = new ApprovalDecisionDto { Decision = decision, Comments = comments };
        switch (decision)
        {
            case "Approve":
                AddAction(req, "Approved", userId, onBehalfOf, dto.Comments);
                if (req.CurrentStepIndex + 1 < steps.Count)
                {
                    req.CurrentStepIndex++;
                    var wf = req.ApprovalWorkflowId.HasValue
                        ? await _db.ApprovalWorkflows.AsNoTracking().FirstOrDefaultAsync(w => w.Id == req.ApprovalWorkflowId)
                        : null;
                    req.CurrentStepDueAt = wf?.StepDueHours is { } h ? DateTime.UtcNow.AddHours(h) : null;
                    await NotifyStepAsync(req);
                }
                else
                {
                    req.Status = "Approved";
                    req.CompletedAt = DateTime.UtcNow;
                    req.CurrentStepDueAt = null;
                    if (_handlers.TryGetValue(req.DocumentType, out var h)) await h.OnApprovedAsync(req, userId);
                    NotifyRequester(req, "Approved", userId, dto.Comments);
                }
                break;
            case "Reject":
                AddAction(req, "Rejected", userId, onBehalfOf, dto.Comments);
                req.Status = "Rejected";
                req.CompletedAt = DateTime.UtcNow;
                req.CurrentStepDueAt = null;
                if (_handlers.TryGetValue(req.DocumentType, out var rh)) await rh.OnRejectedAsync(req, userId, dto.Comments);
                NotifyRequester(req, "Rejected", userId, dto.Comments);
                break;
            case "Return":
                AddAction(req, "Returned", userId, onBehalfOf, dto.Comments);
                req.Status = "Returned";
                req.CurrentStepDueAt = null;
                NotifyRequester(req, "Returned", userId, dto.Comments);
                break;
        }

        req.UpdatedAt = DateTime.UtcNow;
        req.UpdatedBy = userId.ToString();
    }

    /// <summary>Requester resubmits a returned request; it restarts from the first step on the current workflow (material change → reapproval).</summary>
    public async Task<ApprovalRequestDto> ResubmitAsync(Guid requestId, ResubmitApprovalDto dto, Guid tenantId, Guid userId)
    {
        var req = await LoadAsync(requestId, tenantId);
        EnsureNotExternal(req, "resubmitted");
        if (req.Status != "Returned") throw new ConflictException("Only returned requests can be resubmitted.");
        if (req.RequestedByUserId != userId) throw new ForbiddenException("Only the requester can resubmit.");
        if (dto.Amount.HasValue) req.Amount = dto.Amount;
        if (dto.Summary != null) req.Summary = dto.Summary.Trim();
        AddAction(req, "Resubmitted", userId, null, dto.Comments);
        await RouteAsync(req, userId);
        req.UpdatedAt = DateTime.UtcNow;
        req.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return (await GetAsync(req.Id, tenantId))!;
    }

    public async Task<ApprovalRequestDto> CancelAsync(Guid requestId, string? comments, Guid tenantId, Guid userId)
    {
        var req = await LoadAsync(requestId, tenantId);
        EnsureNotExternal(req, "cancelled");
        if (req.Status is not (Pending or "Returned")) throw new ConflictException($"Request is {req.Status}; it cannot be cancelled.");
        if (req.RequestedByUserId != userId) throw new ForbiddenException("Only the requester can cancel.");
        AddAction(req, "Cancelled", userId, null, comments);
        req.Status = "Cancelled";
        req.CompletedAt = DateTime.UtcNow;
        req.CurrentStepDueAt = null;
        if (_handlers.TryGetValue(req.DocumentType, out var h)) await h.OnRejectedAsync(req, userId, comments ?? "Cancelled by requester");
        await _db.SaveChangesAsync();
        return (await GetAsync(req.Id, tenantId))!;
    }

    public async Task<bool> CloseForDocumentAsync(string documentType, Guid documentId, string reason, Guid tenantId, Guid userId)
    {
        var id = await _db.ApprovalRequests.Where(r => r.TenantId == tenantId && r.DocumentType == documentType
                && r.DocumentId == documentId && (r.Status == Pending || r.Status == "Returned"))
            .Select(r => (Guid?)r.Id).FirstOrDefaultAsync();
        if (id == null) return false;
        var req = await LoadAsync(id.Value, tenantId);
        AddAction(req, "Cancelled", userId == Guid.Empty ? null : userId, null, reason);
        req.Status = "Cancelled";
        req.CompletedAt = DateTime.UtcNow;
        req.CurrentStepDueAt = null;
        return true;
    }

    public Task<bool> HasOpenRequestAsync(string documentType, Guid documentId, Guid tenantId) =>
        _db.ApprovalRequests.AnyAsync(r => r.TenantId == tenantId && r.DocumentType == documentType
            && r.DocumentId == documentId && (r.Status == Pending || r.Status == "Returned"));

    private void EnsureNotExternal(ApprovalRequest req, string verb)
    {
        if (_handlers.TryGetValue(req.DocumentType, out var h) && h is IExternalApprovalDelegate)
            throw new ConflictException($"This request follows its document's own approval hierarchy; it is {verb} from the document itself.");
    }

    public async Task SyncExternalAsync(ExternalApprovalSync sync, Guid tenantId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
        var req = _db.ApprovalRequests.Local.FirstOrDefault(r => r.TenantId == tenantId && r.DocumentType == sync.DocumentType
                      && r.DocumentId == sync.DocumentId && (r.Status == Pending || r.Status == "Returned"))
                  ?? await _db.ApprovalRequests.Include(r => r.Actions).FirstOrDefaultAsync(r => r.TenantId == tenantId
                      && r.DocumentType == sync.DocumentType && r.DocumentId == sync.DocumentId
                      && (r.Status == Pending || r.Status == "Returned"));
        if (req == null)
        {
            if (sync.Action is not ("Submitted" or "Resubmitted")) return; // nothing mirrored (e.g. submitted before the bridge)
            req = new ApprovalRequest
            {
                Id = Guid.NewGuid(), TenantId = tenantId, CompanyId = sync.CompanyId, DocumentType = sync.DocumentType,
                DocumentId = sync.DocumentId, RequestedByUserId = sync.ActorUserId, SubmittedAt = DateTime.UtcNow,
                CreatedBy = sync.ActorUserId.ToString()
            };
            _db.ApprovalRequests.Add(req);
        }

        if (sync.Action is "Submitted" or "Resubmitted")
        {
            req.StepsJson = JsonSerializer.Serialize(sync.StepNames.Select(n => new Step(n, "Any", null, null)).ToList());
            req.SubmittedAt = DateTime.UtcNow;
            req.CurrentStepIndex = sync.CurrentStepIndex;
        }
        req.Title = sync.Title;
        req.Amount = sync.Amount;
        var stepCount = Steps(req).Count;
        // History records the step that was decided; then move to the module's current step.
        AddAction(req, sync.Action, sync.ActorUserId, null, sync.Comments);
        req.CurrentStepIndex = Math.Clamp(sync.CurrentStepIndex, 0, Math.Max(0, stepCount - 1));
        req.Summary = req.CurrentStepIndex < stepCount && sync.Status == Pending
            ? $"Step {req.CurrentStepIndex + 1} of {stepCount}: {Steps(req)[req.CurrentStepIndex].Name}"
            : req.Summary;
        req.Status = sync.Status;
        req.CompletedAt = sync.Status is Pending or "Returned" ? null : DateTime.UtcNow;
        if (sync.Status is "Approved" or "Rejected" or "Returned")
            NotifyRequester(req, sync.Status, sync.ActorUserId, sync.Comments);
        req.UpdatedAt = DateTime.UtcNow;
        req.UpdatedBy = sync.ActorUserId.ToString();
    }

    /// <summary>Authority from the database (not token claims): named user, role holder, or an active delegate of either.</summary>
    private async Task<(bool allowed, Guid? onBehalfOf)> ResolveAuthorityAsync(Step step, Guid userId, ApprovalRequest req)
    {
        if (step.ApproverType == "Any") return (userId != req.RequestedByUserId, null);

        var now = DateTime.UtcNow;
        var delegators = await _db.ApprovalDelegations.AsNoTracking()
            .Where(d => d.TenantId == req.TenantId && d.IsActive && d.ToUserId == userId && d.StartsAt <= now && d.EndsAt >= now)
            .Select(d => d.FromUserId).ToListAsync();
        delegators.Remove(req.RequestedByUserId); // a delegate cannot approve on behalf of the requester

        if (step.ApproverType == "User" && step.ApproverUserId.HasValue)
        {
            if (step.ApproverUserId == userId) return (true, null);
            return delegators.Contains(step.ApproverUserId.Value) ? (true, step.ApproverUserId) : (false, null);
        }

        if (step.ApproverType == "Role" && !string.IsNullOrWhiteSpace(step.ApproverRole))
        {
            var candidates = delegators.Append(userId).ToList();
            var holders = await RoleHoldersAsync(req.TenantId, step.ApproverRole!, candidates);
            if (holders.Contains(userId)) return (true, null);
            var via = delegators.FirstOrDefault(holders.Contains);
            return via != Guid.Empty ? (true, via) : (false, null);
        }
        return (false, null);
    }

    private async Task<HashSet<Guid>> RoleHoldersAsync(Guid tenantId, string role, List<Guid> users)
    {
        // Two plain queries: Role/UserRole re-declare IsActive with `new`, which breaks a joined LINQ translation.
        var roleIds = (await _db.Roles.AsNoTracking()
                .Where(r => (r.TenantId == tenantId || r.IsSystemRole) && r.RoleName == role)
                .Select(r => new { r.Id, Active = r.IsActive }).ToListAsync())
            .Where(r => r.Active).Select(r => r.Id).ToList();
        if (roleIds.Count == 0) return new HashSet<Guid>();
        // UserRole.IsActive/ExpiresAt are not mapped columns: an assignment row means the role is held.
        return (await _db.UserRoles.AsNoTracking()
                .Where(ur => users.Contains(ur.UserId) && roleIds.Contains(ur.RoleId))
                .Select(ur => ur.UserId).ToListAsync())
            .ToHashSet();
    }

    // ---------------- Queries ----------------

    public async Task<ApprovalRequestDto?> GetAsync(Guid requestId, Guid tenantId)
    {
        var req = await _db.ApprovalRequests.AsNoTracking().Include(r => r.Actions)
            .FirstOrDefaultAsync(r => r.Id == requestId && r.TenantId == tenantId);
        return req == null ? null : Map(req);
    }

    public async Task<ApprovalRequestDto?> GetLatestForDocumentAsync(string documentType, Guid documentId, Guid tenantId)
    {
        var req = await _db.ApprovalRequests.AsNoTracking().Include(r => r.Actions)
            .Where(r => r.TenantId == tenantId && r.DocumentType == documentType && r.DocumentId == documentId)
            .OrderByDescending(r => r.SubmittedAt).FirstOrDefaultAsync();
        return req == null ? null : Map(req);
    }

    public async Task<IReadOnlyList<ApprovalRequestDto>> InboxAsync(Guid tenantId, Guid userId, string box = "pending")
    {
        var q = _db.ApprovalRequests.AsNoTracking().Include(r => r.Actions).Where(r => r.TenantId == tenantId);
        List<ApprovalRequest> rows;
        switch ((box ?? "pending").ToLowerInvariant())
        {
            case "submitted":
                rows = await q.Where(r => r.RequestedByUserId == userId).OrderByDescending(r => r.SubmittedAt).Take(500).ToListAsync();
                break;
            case "decided":
                rows = await q.Where(r => r.Actions.Any(a => a.ActorUserId == userId && a.Action != "Submitted" && a.Action != "Resubmitted"))
                    .OrderByDescending(r => r.SubmittedAt).Take(500).ToListAsync();
                break;
            case "pending":
            case "overdue":
                var pending = await q.Where(r => r.Status == Pending && r.RequestedByUserId != userId)
                    .OrderBy(r => r.SubmittedAt).Take(1000).ToListAsync();
                rows = new List<ApprovalRequest>();
                foreach (var r in pending)
                {
                    var step = Steps(r)[r.CurrentStepIndex];
                    if (!(await ResolveAuthorityAsync(step, userId, r)).allowed) continue;
                    if (box.Equals("overdue", StringComparison.OrdinalIgnoreCase) && !(r.CurrentStepDueAt < DateTime.UtcNow)) continue;
                    rows.Add(r);
                }
                break;
            default:
                throw new ValidationException("Box must be pending, overdue, submitted or decided.");
        }
        return rows.Select(Map).ToList();
    }

    // ---------------- Workflow configuration ----------------

    public async Task<IReadOnlyList<ApprovalWorkflowDto>> ListWorkflowsAsync(Guid tenantId) =>
        (await _db.ApprovalWorkflows.AsNoTracking().Include(w => w.Steps).Where(w => w.TenantId == tenantId)
            .OrderBy(w => w.DocumentType).ToListAsync()).Select(Map).ToList();

    public async Task<ApprovalWorkflowDto> SaveWorkflowAsync(Guid? id, SaveApprovalWorkflowDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
        if (string.IsNullOrWhiteSpace(dto.DocumentType)) throw new ValidationException("Document type is required.");
        if (string.IsNullOrWhiteSpace(dto.Name)) throw new ValidationException("Name is required.");
        if (dto.Steps.Count == 0) throw new ValidationException("At least one step is required.");
        if (_handlers.TryGetValue(dto.DocumentType.Trim(), out var h) && h is IExternalApprovalDelegate)
            throw new ValidationException($"'{dto.DocumentType}' approvals follow their own fixed hierarchy and can't be configured here.");
        if (dto.AutoApproveMaxAmount is < 0) throw new ValidationException("Auto-approve limit cannot be negative.");
        if (dto.StepDueHours is <= 0) throw new ValidationException("Step due hours must be positive.");
        foreach (var s in dto.Steps)
        {
            if (string.IsNullOrWhiteSpace(s.Name)) throw new ValidationException("Every step needs a name.");
            if (!ApproverTypes.Contains(s.ApproverType)) throw new ValidationException("Approver type must be User or Role.");
            if (s.ApproverType == "User" && (s.ApproverUserId == null || s.ApproverUserId == Guid.Empty))
                throw new ValidationException($"Step '{s.Name}' needs an approver user.");
            if (s.ApproverType == "Role" && string.IsNullOrWhiteSpace(s.ApproverRole))
                throw new ValidationException($"Step '{s.Name}' needs an approver role.");
        }
        if (dto.Steps.Select(s => s.Sequence).Distinct().Count() != dto.Steps.Count)
            throw new ValidationException("Step sequences must be unique.");

        var docType = dto.DocumentType.Trim();
        var clash = await _db.ApprovalWorkflows.AnyAsync(w => w.TenantId == tenantId && w.Id != id && w.IsActive
            && w.DocumentType == docType && w.CompanyId == dto.CompanyId);
        if (dto.IsActive && clash) throw new ConflictException("An active workflow already exists for this document type and company.");

        ApprovalWorkflow wf;
        if (id.HasValue)
        {
            wf = await _db.ApprovalWorkflows.Include(w => w.Steps).FirstOrDefaultAsync(w => w.Id == id && w.TenantId == tenantId)
                 ?? throw new NotFoundException("Approval workflow not found.");
            _db.ApprovalWorkflowSteps.RemoveRange(wf.Steps);
            wf.Steps.Clear();
            wf.Version++; // in-progress requests keep their frozen steps
            wf.UpdatedAt = DateTime.UtcNow;
            wf.UpdatedBy = userId.ToString();
        }
        else
        {
            wf = new ApprovalWorkflow { Id = Guid.NewGuid(), TenantId = tenantId, CreatedBy = userId.ToString() };
            _db.ApprovalWorkflows.Add(wf);
        }

        wf.CompanyId = dto.CompanyId;
        wf.DocumentType = docType;
        wf.Name = dto.Name.Trim();
        wf.AutoApproveMaxAmount = dto.AutoApproveMaxAmount;
        wf.StepDueHours = dto.StepDueHours;
        wf.IsActive = dto.IsActive;
        foreach (var s in dto.Steps.OrderBy(s => s.Sequence))
        {
            var step = new ApprovalWorkflowStep
            {
                Id = Guid.NewGuid(), TenantId = tenantId, ApprovalWorkflowId = wf.Id, Sequence = s.Sequence,
                Name = s.Name.Trim(), ApproverType = s.ApproverType,
                ApproverUserId = s.ApproverType == "User" ? s.ApproverUserId : null,
                ApproverRole = s.ApproverType == "Role" ? s.ApproverRole!.Trim() : null,
                MinAmount = s.MinAmount, CreatedBy = userId.ToString()
            };
            wf.Steps.Add(step);
            _db.ApprovalWorkflowSteps.Add(step);
        }
        await _db.SaveChangesAsync();
        return Map(wf);
    }

    // ---------------- Delegation ----------------

    public async Task<IReadOnlyList<ApprovalDelegationDto>> ListDelegationsAsync(Guid tenantId, Guid userId) =>
        (await _db.ApprovalDelegations.AsNoTracking()
            .Where(d => d.TenantId == tenantId && (d.FromUserId == userId || d.ToUserId == userId))
            .OrderByDescending(d => d.StartsAt).ToListAsync()).Select(Map).ToList();

    public async Task<ApprovalDelegationDto> CreateDelegationAsync(CreateApprovalDelegationDto dto, Guid tenantId, Guid userId)
    {
        if (dto.ToUserId == Guid.Empty || dto.ToUserId == userId) throw new ValidationException("Choose another user to delegate to.");
        if (dto.EndsAt <= dto.StartsAt) throw new ValidationException("Delegation must end after it starts.");
        var target = await _db.Users.AsNoTracking().AnyAsync(u => u.Id == dto.ToUserId && u.TenantId == tenantId);
        if (!target) throw new NotFoundException("Delegate user not found.");
        var d = new ApprovalDelegation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, FromUserId = userId, ToUserId = dto.ToUserId,
            StartsAt = dto.StartsAt, EndsAt = dto.EndsAt, Reason = dto.Reason?.Trim(), CreatedBy = userId.ToString()
        };
        _db.ApprovalDelegations.Add(d);
        await _db.SaveChangesAsync();
        return Map(d);
    }

    public async Task RevokeDelegationAsync(Guid id, Guid tenantId, Guid userId)
    {
        var d = await _db.ApprovalDelegations.FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId)
                ?? throw new NotFoundException("Delegation not found.");
        if (d.FromUserId != userId) throw new ForbiddenException("Only the delegating user can revoke this delegation.");
        d.IsActive = false;
        d.UpdatedAt = DateTime.UtcNow;
        d.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
    }

    // ---------------- Notifications ----------------

    /// <summary>Tells everyone who can decide the current step (named user or role holders, and their active delegates).
    /// "Any" steps have no named audience: those approvers see the request in their inbox count instead.</summary>
    private async Task NotifyStepAsync(ApprovalRequest req)
    {
        var steps = Steps(req);
        if (req.CurrentStepIndex >= steps.Count) return;
        var step = steps[req.CurrentStepIndex];
        var principals = new HashSet<Guid>();
        if (step.ApproverType == "User" && step.ApproverUserId is { } uid) principals.Add(uid);
        else if (step.ApproverType == "Role" && !string.IsNullOrWhiteSpace(step.ApproverRole))
            principals.UnionWith(await AllRoleHoldersAsync(req.TenantId, step.ApproverRole!));
        if (principals.Count == 0) return;

        var now = DateTime.UtcNow;
        var list = principals.ToList();
        var delegates = await _db.ApprovalDelegations.AsNoTracking()
            .Where(d => d.TenantId == req.TenantId && d.IsActive && list.Contains(d.FromUserId) && d.StartsAt <= now && d.EndsAt >= now
                        && d.FromUserId != req.RequestedByUserId)
            .Select(d => d.ToUserId).ToListAsync();
        var recipients = principals.Concat(delegates).Where(u => u != req.RequestedByUserId).Distinct().ToList();
        var active = await ActiveUsersAsync(req.TenantId, recipients);

        var stepLabel = steps.Count > 1 ? $"step {req.CurrentStepIndex + 1} of {steps.Count} ({step.Name})" : step.Name;
        var body = $"{req.Title}{AmountText(req)} is waiting for your decision at {stepLabel}."
                   + (req.CurrentStepDueAt is { } due ? $" Due by {due:yyyy-MM-dd HH:mm} UTC." : "");
        foreach (var u in active)
            AddNotification(req, u, "ApprovalPending", $"Approval needed: {req.Title}", body);
    }

    private void NotifyRequester(ApprovalRequest req, string outcome, Guid actorUserId, string? comments)
    {
        if (req.RequestedByUserId == Guid.Empty || req.RequestedByUserId == actorUserId) return;
        var verb = outcome switch { "Approved" => "approved", "Rejected" => "rejected", _ => "returned to you for changes" };
        var body = $"{req.Title}{AmountText(req)} was {verb}."
                   + (string.IsNullOrWhiteSpace(comments) ? "" : $" Comments: {comments.Trim()}")
                   + (outcome == "Returned" ? " Update it and resubmit from your approvals." : "");
        AddNotification(req, req.RequestedByUserId, "Approval" + outcome, $"{outcome}: {req.Title}", body);
    }

    private void AddNotification(ApprovalRequest req, Guid userId, string kind, string title, string body) =>
        _db.UserNotifications.Add(new UserNotification
        {
            Id = Guid.NewGuid(), TenantId = req.TenantId, UserId = userId, Kind = kind,
            Title = title.Length > 300 ? title[..300] : title,
            Body = body.Length > 2000 ? body[..2000] : body,
            Link = kind == "ApprovalPending" ? "/m/approvals/inbox" : "/m/approvals/submitted", ApprovalRequestId = req.Id,
            DocumentType = req.DocumentType, DocumentId = req.DocumentId, CreatedBy = "approval-engine"
        });

    private static string AmountText(ApprovalRequest req) => req.Amount is { } a ? $" ({a:#,0.##})" : "";

    private async Task<List<Guid>> ActiveUsersAsync(Guid tenantId, List<Guid> ids)
    {
        if (ids.Count == 0) return ids;
        // User re-declares IsActive with `new`; project before filtering (see RoleHoldersAsync).
        return (await _db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && u.TenantId == tenantId)
                .Select(u => new { u.Id, Active = u.IsActive }).ToListAsync())
            .Where(u => u.Active).Select(u => u.Id).ToList();
    }

    private async Task<HashSet<Guid>> AllRoleHoldersAsync(Guid tenantId, string role)
    {
        var roleIds = (await _db.Roles.AsNoTracking()
                .Where(r => (r.TenantId == tenantId || r.IsSystemRole) && r.RoleName == role)
                .Select(r => new { r.Id, Active = r.IsActive }).ToListAsync())
            .Where(r => r.Active).Select(r => r.Id).ToList();
        if (roleIds.Count == 0) return new HashSet<Guid>();
        return (await _db.UserRoles.AsNoTracking().Where(ur => roleIds.Contains(ur.RoleId))
                .Select(ur => ur.UserId).ToListAsync()).ToHashSet();
    }

    // ---------------- Helpers ----------------

    private async Task<ApprovalRequest> LoadAsync(Guid id, Guid tenantId) =>
        await _db.ApprovalRequests.Include(r => r.Actions).FirstOrDefaultAsync(r => r.Id == id && r.TenantId == tenantId)
        ?? throw new NotFoundException("Approval request not found.");

    private void AddAction(ApprovalRequest req, string action, Guid? actor, Guid? onBehalfOf, string? comments)
    {
        var steps = Steps(req);
        var a = new ApprovalAction
        {
            Id = Guid.NewGuid(), TenantId = req.TenantId, ApprovalRequestId = req.Id, StepIndex = req.CurrentStepIndex,
            StepName = req.CurrentStepIndex < steps.Count ? steps[req.CurrentStepIndex].Name : null,
            Action = action, ActorUserId = actor == Guid.Empty ? null : actor, OnBehalfOfUserId = onBehalfOf,
            Comments = comments?.Trim(), At = DateTime.UtcNow, CreatedBy = actor?.ToString()
        };
        req.Actions.Add(a);
        _db.ApprovalActions.Add(a);
    }

    private static List<Step> Steps(ApprovalRequest r) =>
        JsonSerializer.Deserialize<List<Step>>(string.IsNullOrWhiteSpace(r.StepsJson) ? "[]" : r.StepsJson) ?? new List<Step>();

    private static ApprovalRequestDto Map(ApprovalRequest r)
    {
        var steps = Steps(r);
        return new ApprovalRequestDto
        {
            Id = r.Id, CompanyId = r.CompanyId, DocumentType = r.DocumentType, DocumentId = r.DocumentId, Title = r.Title,
            Summary = r.Summary, Amount = r.Amount, RequestedByUserId = r.RequestedByUserId, WorkflowVersion = r.WorkflowVersion,
            Status = r.Status, CurrentStepIndex = r.CurrentStepIndex, TotalSteps = steps.Count,
            CurrentStepName = r.Status == Pending && r.CurrentStepIndex < steps.Count ? steps[r.CurrentStepIndex].Name : null,
            SubmittedAt = r.SubmittedAt, CurrentStepDueAt = r.CurrentStepDueAt,
            IsOverdue = r.Status == Pending && r.CurrentStepDueAt < DateTime.UtcNow, CompletedAt = r.CompletedAt,
            Steps = steps.Select((s, i) => new ApprovalStepDto
            {
                Sequence = i + 1, Name = s.Name, ApproverType = s.ApproverType, ApproverUserId = s.ApproverUserId, ApproverRole = s.ApproverRole
            }).ToList(),
            History = r.Actions.OrderBy(a => a.At).Select(a => new ApprovalActionDto
            {
                StepIndex = a.StepIndex, StepName = a.StepName, Action = a.Action, ActorUserId = a.ActorUserId,
                OnBehalfOfUserId = a.OnBehalfOfUserId, Comments = a.Comments, At = a.At
            }).ToList()
        };
    }

    private static ApprovalWorkflowDto Map(ApprovalWorkflow w) => new()
    {
        Id = w.Id, CompanyId = w.CompanyId, DocumentType = w.DocumentType, Name = w.Name, Version = w.Version,
        AutoApproveMaxAmount = w.AutoApproveMaxAmount, StepDueHours = w.StepDueHours, IsActive = w.IsActive,
        Steps = w.Steps.OrderBy(s => s.Sequence).Select(s => new ApprovalStepDto
        {
            Sequence = s.Sequence, Name = s.Name, ApproverType = s.ApproverType, ApproverUserId = s.ApproverUserId,
            ApproverRole = s.ApproverRole, MinAmount = s.MinAmount
        }).ToList()
    };

    private static ApprovalDelegationDto Map(ApprovalDelegation d) => new()
    {
        Id = d.Id, FromUserId = d.FromUserId, ToUserId = d.ToUserId, StartsAt = d.StartsAt, EndsAt = d.EndsAt,
        Reason = d.Reason, IsActive = d.IsActive
    };
}
