using ERP.Application.Common;
using ERP.Application.Core.Settings;
using ERP.Domain.Procurement;
using ERP.Infrastructure.Database;
using ERP.Infrastructure.Numbering;
using ERP.Shared.DTOs.Procurement;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Procurement;

/// <summary>
/// PO controls (client audit forms): 6-step PO approval hierarchy, delivery schedule, PR / selected quotation
/// to PO conversion log, send-to-vendor dispatch with acknowledgement, and chemical / packaging print layouts.
/// With procurement.poControls on, a PO can only be issued through the approval hierarchy, and submission
/// needs a PO type, a material category (no chemical + packaging mix) and a delivery schedule covering the
/// ordered quantity when the schedule type isn't one-time.
/// </summary>
public interface IPoControlService
{
    Task<IReadOnlyList<PoApprovalStepDto>> GetApprovalStepsAsync(Guid tenantId, Guid? purchaseOrderId);
    Task<IReadOnlyList<PoApprovalStepDto>> SubmitForApprovalAsync(Guid purchaseOrderId, Guid tenantId, Guid userId);
    Task<PoApprovalStepDto> DecideStepAsync(Guid stepId, PoApprovalDecisionDto dto, Guid tenantId, Guid userId);
    /// <summary>Called by the plain PO approve: blocks it while the PO is in (or, with the setting on, must go through) the hierarchy.</summary>
    Task EnsureDirectApproveAllowedAsync(PurchaseOrder po);
    /// <summary>Blocks editing a PO that is waiting in the approval hierarchy.</summary>
    void EnsureEditable(PurchaseOrder po);

    Task<IReadOnlyList<PoScheduleDto>> GetSchedulesAsync(Guid tenantId, Guid? purchaseOrderId);
    Task<PoScheduleDto> GetScheduleAsync(Guid id, Guid tenantId);
    Task<PoScheduleDto> CreateScheduleAsync(SavePoScheduleDto dto, Guid tenantId, Guid userId);
    Task<PoScheduleDto> UpdateScheduleAsync(Guid id, SavePoScheduleDto dto, Guid tenantId, Guid userId);
    Task DeleteScheduleAsync(Guid id, Guid tenantId);

    Task<IReadOnlyList<PoConversionDto>> GetConversionsAsync(Guid tenantId);
    Task<PoConversionDto> GetConversionAsync(Guid id, Guid tenantId);
    Task<PoConversionDto> ConvertAsync(ConvertToPoDto dto, Guid tenantId, Guid userId);

    Task<IReadOnlyList<PoDispatchDto>> GetDispatchesAsync(Guid tenantId);
    Task<PoDispatchDto> GetDispatchAsync(Guid id, Guid tenantId);
    Task<PoDispatchDto> CreateDispatchAsync(SavePoDispatchDto dto, Guid tenantId, Guid userId);
    Task<PoDispatchDto> UpdateDispatchAsync(Guid id, SavePoDispatchDto dto, Guid tenantId, Guid userId);
    Task DeleteDispatchAsync(Guid id, Guid tenantId);
    Task<PoDispatchDto> SendDispatchAsync(Guid id, Guid tenantId, Guid userId);
    Task<PoDispatchDto> AcknowledgeDispatchAsync(Guid id, PoAcknowledgeDto dto, Guid tenantId, Guid userId);

    /// <summary>Print title and lines for the client's chemical / packaging / general PO layout.</summary>
    Task<(string Title, IReadOnlyList<string> Lines)> BuildPrintAsync(Guid purchaseOrderId, Guid tenantId);
}

public sealed class PoControlService : IPoControlService
{
    /// <summary>Client approval hierarchy. Step 6 applies to registered POs only.</summary>
    public static readonly (int Seq, string Role, string Rule)[] ApprovalSteps =
    [
        (1, "Requesting Department / Production", "Confirms need, specification, quantity and budget reference"),
        (2, "Procurement Manager", "Validates approved supplier, quotation, commercial comparison and PO terms"),
        (3, "Department Head / HOD", "Confirms operational requirement and cost centre"),
        (4, "Finance Manager", "Checks budget, tax treatment, payment terms and financial controls"),
        (5, "Authorized Signatory / CEO", "Final approval according to delegated financial authority"),
        (6, "Tax / Compliance", "Verifies vendor tax status, tax details and required statutory documents (registered POs)"),
    ];

    public static readonly string[] PoTypes = ["Registered", "Unregistered"];
    public static readonly string[] MaterialCategories = ["Chemical", "Packaging"];
    public static readonly string[] ScheduleTypes =
        ["Immediate / One-time", "Fixed Delivery Dates", "Weekly Schedule", "Monthly Schedule", "Call-off / Blanket", "Partial Deliveries"];
    public static readonly string[] DeliveryTypes = ["One-time", "Weekly", "Monthly", "Partial", "Call-off"];
    public static readonly string[] Confirmations = ["Pending", "Confirmed", "Revised", "Declined"];
    public static readonly string[] SendMethods = ["Email", "Supplier Portal", "Hand Delivery", "Courier", "Other"];
    public static readonly string[] Acknowledgements = ["Acknowledged", "Acknowledged with Changes", "Rejected by Vendor", "No Response"];
    public const string SourcePr = "Approved PR";
    public const string SourceQuote = "Approved RFQ / Quotation";

    private static readonly string[] Decisions = ["Approved", "Rejected", "Returned for Revision"];
    private static readonly string[] IssuedStatuses = ["Issued", "PartiallyReceived", "Completed"];

    private readonly ERPDbContext _db;
    private readonly ICoreSettingsService _settings;
    private readonly IVendorSelectionService? _vendorSelection;
    private readonly ERP.Application.Core.IApprovalEngine? _approvals;

    /// <summary>Document type under which PO approvals are mirrored into the central approval inbox (QAAE).</summary>
    public const string PoDocType = "proc.po";

    public PoControlService(ERPDbContext db, ICoreSettingsService settings, IVendorSelectionService? vendorSelection = null,
        ERP.Application.Core.IApprovalEngine? approvals = null)
    {
        _db = db;
        _settings = settings;
        _vendorSelection = vendorSelection;
        _approvals = approvals;
    }

    /// <summary>
    /// Mirrors the PO's approval round into the central approval inbox. The hierarchy here stays the record;
    /// the engine only lists the PO for whoever can decide its current step.
    /// </summary>
    private async Task SyncInboxAsync(PurchaseOrder po, List<PurchaseOrderApprovalStep> round, string status, string action,
        Guid userId, string? comments)
    {
        if (_approvals == null) return;
        var applicable = round.Where(s => s.Decision != "Not Required").OrderBy(s => s.Sequence).ToList();
        var current = applicable.FindIndex(s => s.Decision == "Pending");
        await _approvals.SyncExternalAsync(new ERP.Application.Core.ExternalApprovalSync
        {
            DocumentType = PoDocType,
            DocumentId = po.Id,
            CompanyId = po.CompanyId == Guid.Empty ? null : po.CompanyId,
            Title = $"Purchase order {po.PurchaseOrderNumber}",
            Amount = po.TotalAmount,
            StepNames = applicable.Select(s => s.Role).ToList(),
            CurrentStepIndex = current < 0 ? Math.Max(0, applicable.Count - 1) : current,
            Status = status,
            Action = action,
            ActorUserId = userId,
            Comments = comments
        }, po.TenantId);
    }

    // ================= approval hierarchy =================

    public async Task<IReadOnlyList<PoApprovalStepDto>> GetApprovalStepsAsync(Guid tenantId, Guid? purchaseOrderId)
    {
        var q = _db.Set<PurchaseOrderApprovalStep>().AsNoTracking().Where(s => s.TenantId == tenantId);
        if (purchaseOrderId is Guid id) q = q.Where(s => s.PurchaseOrderId == id);
        var steps = await q.ToListAsync();
        return await ToStepDtosAsync(steps, tenantId);
    }

    public async Task<IReadOnlyList<PoApprovalStepDto>> SubmitForApprovalAsync(Guid purchaseOrderId, Guid tenantId, Guid userId)
    {
        var po = await LoadPoAsync(purchaseOrderId, tenantId, tracked: true);
        if (!string.Equals(DocumentWorkflow.Normalize(po.Status), "Draft", StringComparison.OrdinalIgnoreCase))
            throw new ConflictException($"Only a draft PO can be submitted for approval (this one is {po.Status}).");

        var problems = await SubmissionProblemsAsync(po);
        if (problems.Count > 0)
            throw new ConflictException($"Purchase order {po.PurchaseOrderNumber} can't be submitted: {string.Join("; ", problems)}.");

        var round = (await _db.Set<PurchaseOrderApprovalStep>()
            .Where(s => s.PurchaseOrderId == po.Id && s.TenantId == tenantId)
            .MaxAsync(s => (int?)s.Round) ?? 0) + 1;
        var registered = string.Equals(po.PoType, "Registered", StringComparison.OrdinalIgnoreCase);
        var steps = ApprovalSteps.Select(a => new PurchaseOrderApprovalStep
        {
            TenantId = tenantId,
            PurchaseOrderId = po.Id,
            Round = round,
            Sequence = a.Seq,
            Role = a.Role,
            Rule = a.Rule,
            Decision = a.Seq == 6 && !registered ? "Not Required" : "Pending",
            CreatedBy = userId.ToString(),
        }).ToList();
        _db.Set<PurchaseOrderApprovalStep>().AddRange(steps);

        po.Status = "PendingApproval";
        po.ApprovalStatus = "Pending";
        po.UpdatedBy = userId.ToString();
        po.UpdatedAt = DateTime.UtcNow;
        await SyncInboxAsync(po, steps, "Pending", round == 1 ? "Submitted" : "Resubmitted", userId, null);
        await _db.SaveChangesAsync();
        return await ToStepDtosAsync(steps, tenantId);
    }

    public async Task<PoApprovalStepDto> DecideStepAsync(Guid stepId, PoApprovalDecisionDto dto, Guid tenantId, Guid userId)
    {
        var decision = Decisions.FirstOrDefault(d => d.Equals(dto.Decision?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw ValidationException.ForField("decision", "Decision must be Approved, Rejected or Returned for Revision.");
        if (decision != "Approved" && string.IsNullOrWhiteSpace(dto.Comments))
            throw ValidationException.ForField("comments", "Give the reason for rejecting or returning the PO.");

        var step = await _db.Set<PurchaseOrderApprovalStep>().FirstOrDefaultAsync(s => s.Id == stepId && s.TenantId == tenantId)
            ?? throw new NotFoundException("Approval step not found.");
        var po = await LoadPoAsync(step.PurchaseOrderId, tenantId, tracked: true);
        if (!string.Equals(po.Status, "PendingApproval", StringComparison.OrdinalIgnoreCase))
            throw new ConflictException($"Purchase order {po.PurchaseOrderNumber} is not waiting for approval.");

        var round = await _db.Set<PurchaseOrderApprovalStep>()
            .Where(s => s.PurchaseOrderId == po.Id && s.TenantId == tenantId && s.Round == step.Round)
            .OrderBy(s => s.Sequence).ToListAsync();
        var current = round.FirstOrDefault(s => s.Decision == "Pending");
        if (current == null || current.Id != step.Id)
            throw new ConflictException(current == null
                ? "This approval round is already complete."
                : $"Step {current.Sequence} ({current.Role}) must be decided first.");

        var uid = userId.ToString();
        if (step.Sequence >= 2)
        {
            DocumentWorkflow.EnsureNotSameActor(po.CreatedBy, userId, "purchase order");
            if (round.Any(s => s.Id != step.Id && s.Sequence >= 2 && s.ApproverUserId == uid))
                throw new ConflictException("You already decided another step of this PO; each approval level needs a different person.");
        }

        step.Decision = decision;
        step.ApproverUserId = uid;
        step.ApproverName = await UserNameAsync(userId);
        step.DecisionDate = DateTime.UtcNow;
        step.Comments = dto.Comments?.Trim();
        step.EvidenceRef = dto.EvidenceRef?.Trim();
        step.UpdatedBy = uid;
        step.UpdatedAt = DateTime.UtcNow;

        switch (decision)
        {
            case "Rejected":
                po.Status = "Cancelled";
                po.ApprovalStatus = "Rejected";
                break;
            case "Returned for Revision":
                po.Status = "Draft";
                po.ApprovalStatus = "Returned for Revision";
                break;
            default:
                if (round.All(s => s.Decision is "Approved" or "Not Required"))
                {
                    // Final level: issue the PO (vendor / sample gate still applies).
                    if (_vendorSelection != null)
                    {
                        var items = await _db.PurchaseOrderDetails.AsNoTracking()
                            .Where(d => d.POId == po.Id && d.TenantId == tenantId).Select(d => d.ItemId).ToListAsync();
                        await _vendorSelection.EnsurePoMayIssueAsync(po, items);
                    }
                    po.Status = "Issued";
                    po.ApprovalStatus = "Approved";
                    po.ApprovedBy = uid;
                }
                break;
        }
        po.UpdatedBy = uid;
        po.UpdatedAt = DateTime.UtcNow;
        var (inboxStatus, inboxAction) = decision switch
        {
            "Rejected" => ("Rejected", "Rejected"),
            "Returned for Revision" => ("Returned", "Returned"),
            _ => (po.ApprovalStatus == "Approved" ? "Approved" : "Pending", "Approved")
        };
        await SyncInboxAsync(po, round, inboxStatus, inboxAction, userId, step.Comments);
        await _db.SaveChangesAsync();
        return (await ToStepDtosAsync([step], tenantId))[0];
    }

    public async Task EnsureDirectApproveAllowedAsync(PurchaseOrder po)
    {
        if (string.Equals(po.Status, "PendingApproval", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(po.ApprovalStatus, "Not Submitted", StringComparison.OrdinalIgnoreCase))
            throw new ConflictException($"Purchase order {po.PurchaseOrderNumber} is in the approval hierarchy; it is issued when the last level approves.");
        if (await GateOnAsync())
            throw new ConflictException($"Purchase order {po.PurchaseOrderNumber} must go through the approval hierarchy: submit it for approval.");
    }

    public void EnsureEditable(PurchaseOrder po)
    {
        if (string.Equals(po.Status, "PendingApproval", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(po.ApprovalStatus, "Not Submitted", StringComparison.OrdinalIgnoreCase))
            throw new ConflictException($"Purchase order {po.PurchaseOrderNumber} is waiting for approval; it can be changed after it is returned for revision.");
    }

    /// <summary>Submission rules: PO type, material category without mixing, lines, and schedule coverage.</summary>
    private async Task<List<string>> SubmissionProblemsAsync(PurchaseOrder po)
    {
        var problems = new List<string>();
        var lines = await _db.PurchaseOrderDetails.AsNoTracking()
            .Where(d => d.POId == po.Id && d.TenantId == po.TenantId).ToListAsync();
        if (lines.Count == 0) problems.Add("it has no lines");
        if (!PoTypes.Contains(po.PoType ?? "", StringComparer.OrdinalIgnoreCase))
            problems.Add("choose the PO type (Registered or Unregistered)");
        if (!MaterialCategories.Contains(po.MaterialCategory ?? "", StringComparer.OrdinalIgnoreCase))
            problems.Add("choose the material category (Chemical or Packaging)");
        else
        {
            var mixed = await MixedItemsAsync(po.TenantId, po.MaterialCategory!, lines.Select(l => l.ItemId));
            if (mixed.Count > 0)
                problems.Add($"chemicals and packaging can't be combined in one PO ({string.Join(", ", mixed)} look like {Other(po.MaterialCategory!)})");
        }

        if (!string.IsNullOrWhiteSpace(po.ScheduleType) && !po.ScheduleType.StartsWith("Immediate", StringComparison.OrdinalIgnoreCase))
        {
            var scheduled = (await _db.Set<PurchaseOrderSchedule>().AsNoTracking()
                    .Where(s => s.PurchaseOrderId == po.Id && s.TenantId == po.TenantId && s.Status != "Cancelled").ToListAsync())
                .GroupBy(s => s.ItemId).ToDictionary(g => g.Key, g => g.Sum(s => s.ScheduledQty));
            var names = await ItemNamesAsync(po.TenantId, lines.Select(l => l.ItemId));
            var gaps = lines.GroupBy(l => l.ItemId)
                .Where(g => (scheduled.TryGetValue(g.Key, out var q) ? q : 0) != g.Sum(l => l.QuantityOrdered))
                .Select(g => names.TryGetValue(g.Key, out var n) ? n.Code : g.Key.ToString()).ToList();
            if (gaps.Count > 0)
                problems.Add($"the delivery schedule must cover the ordered quantity for {string.Join(", ", gaps)}");
        }
        return problems;
    }

    private static string Other(string category) =>
        category.Equals("Chemical", StringComparison.OrdinalIgnoreCase) ? "packaging" : "chemicals";

    /// <summary>
    /// Items that look like the other category: their item category name says so, or their supplier sample
    /// was recorded as the other material type.
    /// </summary>
    private async Task<List<string>> MixedItemsAsync(Guid tenantId, string category, IEnumerable<Guid> itemIds)
    {
        var ids = itemIds.Distinct().ToList();
        var chemical = category.Equals("Chemical", StringComparison.OrdinalIgnoreCase);
        var raw = await _db.Items.AsNoTracking().Where(i => ids.Contains(i.Id) && i.TenantId == tenantId)
            .Select(i => new { i.Id, i.ItemCode, i.CategoryId }).ToListAsync();
        var catIds = raw.Select(i => i.CategoryId).Distinct().ToList();
        var cats = await _db.ItemCategories.AsNoTracking().Where(c => catIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.CategoryName + " " + c.Name);
        var items = raw.Select(i => new { i.Id, i.ItemCode, Cat = cats.TryGetValue(i.CategoryId, out var c) ? c : "" }).ToList();
        var otherType = chemical ? "Packaging" : "Chemical";
        var sampled = await _db.SupplierSamples.AsNoTracking()
            .Where(s => s.TenantId == tenantId && ids.Contains(s.ItemId) && s.MaterialType == otherType)
            .Select(s => s.ItemId).Distinct().ToListAsync();
        return items.Where(i =>
                sampled.Contains(i.Id)
                || (chemical ? i.Cat.Contains("packag", StringComparison.OrdinalIgnoreCase)
                             : i.Cat.Contains("chemical", StringComparison.OrdinalIgnoreCase)))
            .Select(i => i.ItemCode).ToList();
    }

    // ================= delivery schedule =================

    public async Task<IReadOnlyList<PoScheduleDto>> GetSchedulesAsync(Guid tenantId, Guid? purchaseOrderId)
    {
        var q = _db.Set<PurchaseOrderSchedule>().AsNoTracking().Where(s => s.TenantId == tenantId);
        if (purchaseOrderId is Guid id) q = q.Where(s => s.PurchaseOrderId == id);
        return await ToScheduleDtosAsync(await q.ToListAsync(), tenantId);
    }

    public async Task<PoScheduleDto> GetScheduleAsync(Guid id, Guid tenantId) =>
        (await ToScheduleDtosAsync([await LoadScheduleAsync(id, tenantId, false)], tenantId))[0];

    public async Task<PoScheduleDto> CreateScheduleAsync(SavePoScheduleDto dto, Guid tenantId, Guid userId)
    {
        await ValidateScheduleAsync(dto, tenantId, null);
        var next = (await _db.Set<PurchaseOrderSchedule>()
            .Where(s => s.PurchaseOrderId == dto.PurchaseOrderId && s.TenantId == tenantId)
            .MaxAsync(s => (int?)s.LineNo) ?? 0) + 1;
        var row = new PurchaseOrderSchedule { TenantId = tenantId, PurchaseOrderId = dto.PurchaseOrderId, LineNo = next, CreatedBy = userId.ToString() };
        ApplySchedule(row, dto);
        _db.Set<PurchaseOrderSchedule>().Add(row);
        await _db.SaveChangesAsync();
        return await GetScheduleAsync(row.Id, tenantId);
    }

    public async Task<PoScheduleDto> UpdateScheduleAsync(Guid id, SavePoScheduleDto dto, Guid tenantId, Guid userId)
    {
        var row = await LoadScheduleAsync(id, tenantId, true);
        dto.PurchaseOrderId = row.PurchaseOrderId;
        await ValidateScheduleAsync(dto, tenantId, row.Id);
        ApplySchedule(row, dto);
        row.UpdatedBy = userId.ToString();
        row.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return await GetScheduleAsync(row.Id, tenantId);
    }

    public async Task DeleteScheduleAsync(Guid id, Guid tenantId)
    {
        var row = await LoadScheduleAsync(id, tenantId, true);
        if (row.ReceivedQty > 0)
            throw new ConflictException("A schedule line with received quantity can't be deleted; cancel it instead.");
        _db.Set<PurchaseOrderSchedule>().Remove(row);
        await _db.SaveChangesAsync();
    }

    private async Task ValidateScheduleAsync(SavePoScheduleDto dto, Guid tenantId, Guid? selfId)
    {
        var po = await _db.PurchaseOrders.AsNoTracking().FirstOrDefaultAsync(p => p.Id == dto.PurchaseOrderId && p.TenantId == tenantId)
            ?? throw ValidationException.ForField("purchaseOrderId", "Choose the purchase order.");
        if (string.Equals(po.Status, "Cancelled", StringComparison.OrdinalIgnoreCase))
            throw new ConflictException("The purchase order is cancelled.");
        var ordered = await _db.PurchaseOrderDetails.AsNoTracking()
            .Where(d => d.POId == po.Id && d.TenantId == tenantId && d.ItemId == dto.ItemId)
            .SumAsync(d => (decimal?)d.QuantityOrdered);
        if (ordered is null)
            throw ValidationException.ForField("itemId", "The item is not on this purchase order.");
        if (dto.ScheduledQty <= 0)
            throw ValidationException.ForField("scheduledQty", "Scheduled quantity must be more than zero.");
        if (dto.ReceivedQty < 0)
            throw ValidationException.ForField("receivedQty", "Received quantity can't be negative.");
        if (dto.ScheduledDate == default)
            throw ValidationException.ForField("scheduledDate", "Enter the scheduled delivery date.");
        if (!string.IsNullOrWhiteSpace(dto.DeliveryType) && !DeliveryTypes.Contains(dto.DeliveryType, StringComparer.OrdinalIgnoreCase))
            throw ValidationException.ForField("deliveryType", $"Delivery type must be one of: {string.Join(", ", DeliveryTypes)}.");
        if (!string.IsNullOrWhiteSpace(dto.SupplierConfirmation) && !Confirmations.Contains(dto.SupplierConfirmation, StringComparer.OrdinalIgnoreCase))
            throw ValidationException.ForField("supplierConfirmation", $"Supplier confirmation must be one of: {string.Join(", ", Confirmations)}.");

        if (!string.Equals(dto.Status, "Cancelled", StringComparison.OrdinalIgnoreCase))
        {
            var others = await _db.Set<PurchaseOrderSchedule>().AsNoTracking()
                .Where(s => s.PurchaseOrderId == po.Id && s.TenantId == tenantId && s.ItemId == dto.ItemId
                            && s.Status != "Cancelled" && (selfId == null || s.Id != selfId))
                .SumAsync(s => (decimal?)s.ScheduledQty) ?? 0;
            if (others + dto.ScheduledQty > ordered.Value)
                throw ValidationException.ForField("scheduledQty",
                    $"Scheduled quantity would exceed the ordered {ordered.Value:0.####} (already scheduled {others:0.####}).");
        }
    }

    private static void ApplySchedule(PurchaseOrderSchedule row, SavePoScheduleDto dto)
    {
        row.ItemId = dto.ItemId;
        row.DeliveryType = DeliveryTypes.FirstOrDefault(t => t.Equals(dto.DeliveryType, StringComparison.OrdinalIgnoreCase)) ?? "One-time";
        row.ScheduledDate = dto.ScheduledDate;
        row.ScheduledQty = dto.ScheduledQty;
        row.Uom = dto.Uom?.Trim();
        row.DeliveryLocation = dto.DeliveryLocation?.Trim();
        row.SupplierConfirmation = Confirmations.FirstOrDefault(t => t.Equals(dto.SupplierConfirmation, StringComparison.OrdinalIgnoreCase)) ?? "Pending";
        row.ActualDeliveryDate = dto.ActualDeliveryDate;
        row.ReceivedQty = dto.ReceivedQty;
        row.Remarks = dto.Remarks?.Trim();
        row.Status = string.Equals(dto.Status, "Cancelled", StringComparison.OrdinalIgnoreCase) ? "Cancelled" : "Planned";
    }

    /// <summary>Planned / Confirmed / Partially Delivered / Delivered / Delayed, from quantities and dates.</summary>
    public static string ScheduleStatusOf(PurchaseOrderSchedule s, DateTime today)
    {
        if (s.Status == "Cancelled") return "Cancelled";
        if (s.ReceivedQty >= s.ScheduledQty) return "Delivered";
        if (s.ScheduledDate.Date < today.Date) return "Delayed";
        if (s.ReceivedQty > 0) return "Partially Delivered";
        return s.SupplierConfirmation == "Confirmed" ? "Confirmed" : "Planned";
    }

    // ================= PR / quotation -> PO conversion =================

    public async Task<IReadOnlyList<PoConversionDto>> GetConversionsAsync(Guid tenantId) =>
        await ToConversionDtosAsync(await _db.Set<PoConversion>().AsNoTracking()
            .Where(c => c.TenantId == tenantId).OrderByDescending(c => c.ConversionDate).ToListAsync(), tenantId);

    public async Task<PoConversionDto> GetConversionAsync(Guid id, Guid tenantId)
    {
        var row = await _db.Set<PoConversion>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == id && c.TenantId == tenantId)
            ?? throw new NotFoundException("Conversion not found.");
        return (await ToConversionDtosAsync([row], tenantId))[0];
    }

    public async Task<PoConversionDto> ConvertAsync(ConvertToPoDto dto, Guid tenantId, Guid userId)
    {
        var type = dto.SourceType?.Trim();
        if (string.Equals(type, "PR", StringComparison.OrdinalIgnoreCase) || string.Equals(type, SourcePr, StringComparison.OrdinalIgnoreCase)) type = SourcePr;
        else if (string.Equals(type, "Quotation", StringComparison.OrdinalIgnoreCase) || string.Equals(type, SourceQuote, StringComparison.OrdinalIgnoreCase)) type = SourceQuote;
        else throw ValidationException.ForField("sourceType", $"Source must be {SourcePr} or {SourceQuote}.");
        if (!string.IsNullOrWhiteSpace(dto.PoType) && !PoTypes.Contains(dto.PoType, StringComparer.OrdinalIgnoreCase))
            throw ValidationException.ForField("poType", "PO type must be Registered or Unregistered.");
        if (!string.IsNullOrWhiteSpace(dto.MaterialCategory) && !MaterialCategories.Contains(dto.MaterialCategory, StringComparer.OrdinalIgnoreCase))
            throw ValidationException.ForField("materialCategory", "Material category must be Chemical or Packaging.");

        var log = new PoConversion
        {
            TenantId = tenantId,
            SourceType = type,
            ConvertedBy = await UserNameAsync(userId),
            CreatedBy = userId.ToString(),
        };
        var lines = new List<(Guid ItemId, decimal Qty, decimal Price, string? Spec)>();
        string? reason = null;
        Guid companyId = Guid.Empty;
        Guid? rfqId = null, prId = null;
        string? currency = null, paymentTerms = null, category = dto.MaterialCategory;
        DateTime expected = DateTime.UtcNow.AddDays(14);

        if (type == SourcePr)
        {
            var id = dto.PurchaseRequisitionId ?? throw ValidationException.ForField("purchaseRequisitionId", "Choose the purchase requisition.");
            var pr = await _db.PurchaseRequisitions.FirstOrDefaultAsync(p => p.Id == id && p.TenantId == tenantId)
                ?? throw new NotFoundException("Purchase requisition not found.");
            var vendorId = dto.VendorId ?? throw ValidationException.ForField("vendorId", "Choose the vendor for the PO.");
            await RequireVendorAsync(vendorId, tenantId);
            log.SourceId = pr.Id;
            log.SourceNumber = $"PR {pr.RequestDate:yyyy-MM-dd}";
            log.VendorId = vendorId;
            prId = pr.Id;
            companyId = pr.CompanyId;
            if (pr.RequiredByDate > DateTime.UtcNow) expected = pr.RequiredByDate;
            lines = (await _db.PurchaseRequisitionDetails.AsNoTracking().Where(d => d.PRId == pr.Id && d.TenantId == tenantId).ToListAsync())
                .Select(d => (d.ItemId, d.QuantityRequested, d.EstimatedUnitPrice, (string?)null)).ToList();

            if (!string.Equals(pr.Status, "Approved", StringComparison.OrdinalIgnoreCase))
                reason = $"the requisition is {pr.Status}; only an approved PR converts to a PO";
            else if (lines.Count == 0)
                reason = "the requisition has no lines";
            else if (await AlreadyConvertedAsync(tenantId, [pr.Id]) is string po1)
                reason = $"already converted to PO {po1}";
            else
                pr.Status = "ConvertedToPO";
        }
        else
        {
            var id = dto.SupplierSampleId ?? throw ValidationException.ForField("supplierSampleId", "Choose the selected quotation.");
            var sample = await _db.SupplierSamples.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id && s.TenantId == tenantId)
                ?? throw new NotFoundException("Quotation not found.");
            log.SourceId = sample.Id;
            log.SourceNumber = sample.SampleNumber;
            log.VendorId = sample.VendorId;
            rfqId = sample.RfqId;
            currency = sample.Currency;
            paymentTerms = sample.PaymentTerms;
            category ??= sample.MaterialType;
            if (sample.LeadTimeDays > 0) expected = DateTime.UtcNow.AddDays(sample.LeadTimeDays);

            // Every selected quotation of this vendor on the same RFQ goes on one PO.
            var group = sample.RfqId is Guid rq
                ? await _db.SupplierSamples.AsNoTracking()
                    .Where(s => s.TenantId == tenantId && s.RfqId == rq && s.VendorId == sample.VendorId && s.SelectionDecision == "Selected")
                    .ToListAsync()
                : [sample];
            if (!group.Any(s => s.Id == sample.Id)) group.Add(sample);
            var rfqQty = sample.RfqId is Guid r2
                ? (await _db.RFQDetails.AsNoTracking().Where(d => d.RFQId == r2).ToListAsync())
                    .GroupBy(d => d.ItemId).ToDictionary(g => g.Key, g => (Qty: g.Sum(d => d.QuantityRequested), Spec: g.First().Specifications))
                : [];
            lines = group.Select(s =>
            {
                var hit = rfqQty.TryGetValue(s.ItemId, out var rq2) ? rq2 : (Qty: 0m, Spec: (string?)null);
                var qty = hit.Qty > 0 ? hit.Qty : s.Moq > 0 ? s.Moq : 1m;
                return (s.ItemId, qty, s.QuotedUnitPrice, hit.Spec);
            }).ToList();
            if (sample.RfqId is Guid r3)
                companyId = await _db.RequestForQuotations.Where(q => q.Id == r3).Select(q => q.CompanyId ?? Guid.Empty).FirstOrDefaultAsync();

            if (!string.Equals(sample.SelectionDecision, "Selected", StringComparison.OrdinalIgnoreCase))
                reason = "the quotation isn't selected in the bid comparison";
            else if (await AlreadyConvertedAsync(tenantId, group.Select(s => s.Id)) is string po2)
                reason = $"already converted to PO {po2}";
        }

        var names = await ItemNamesAsync(tenantId, lines.Select(l => l.ItemId));
        log.Scope = string.Join(", ", lines.Select(l => names.TryGetValue(l.ItemId, out var n) ? n.Code : l.ItemId.ToString()));
        log.SourceQty = lines.Sum(l => l.Qty);
        log.SourceValue = Math.Round(lines.Sum(l => l.Qty * l.Price), 2);
        log.ConversionNumber = await DocumentNumberService.NextForTenantAsync(_db, tenantId, "procurement.poConversion", DateTime.UtcNow);

        if (reason == null && companyId == Guid.Empty)
            companyId = await _db.Companies.Where(c => c.TenantId == tenantId).OrderBy(c => c.CreatedAt).Select(c => c.Id).FirstOrDefaultAsync();
        if (reason == null && companyId == Guid.Empty)
            reason = "no company is set up for this tenant";

        if (reason != null)
        {
            log.Status = "Blocked";
            log.ExceptionReason = reason;
        }
        else
        {
            var vendor = await _db.Vendors.AsNoTracking().FirstAsync(v => v.Id == log.VendorId);
            var po = new PurchaseOrder
            {
                TenantId = tenantId,
                CompanyId = companyId,
                RFQId = rfqId,
                VendorId = vendor.Id,
                PurchaseOrderNumber = $"PO-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid():N}"[..20].ToUpperInvariant(),
                OrderDate = DateTime.UtcNow,
                ExpectedDeliveryDate = expected,
                Currency = string.IsNullOrWhiteSpace(currency) ? "PKR" : currency,
                PaymentTerms = paymentTerms ?? vendor.PaymentTerms ?? string.Empty,
                Status = "Draft",
                CreatedBy = userId.ToString(),
                PoType = PoTypes.FirstOrDefault(t => t.Equals(dto.PoType, StringComparison.OrdinalIgnoreCase)),
                MaterialCategory = MaterialCategories.FirstOrDefault(t => t.Equals(category, StringComparison.OrdinalIgnoreCase)),
                VendorTaxStatus = vendor.TaxType,
                PurchaseRequisitionId = prId,
                Remarks = dto.Remarks?.Trim(),
            };
            var details = lines.Select(l => new PurchaseOrderDetail
            {
                TenantId = tenantId,
                POId = po.Id,
                ItemId = l.ItemId,
                QuantityOrdered = l.Qty,
                UnitPrice = l.Price,
                NetAmount = Math.Round(l.Qty * l.Price, 2),
                Specification = l.Spec,
                CreatedBy = userId.ToString(),
            }).ToList();
            po.TotalAmount = details.Sum(d => d.NetAmount);
            _db.PurchaseOrders.Add(po);
            _db.PurchaseOrderDetails.AddRange(details);
            log.PurchaseOrderId = po.Id;
            log.Status = "Converted";
        }

        _db.Set<PoConversion>().Add(log);
        await _db.SaveChangesAsync();
        return await GetConversionAsync(log.Id, tenantId);
    }

    private async Task<string?> AlreadyConvertedAsync(Guid tenantId, IEnumerable<Guid> sourceIds)
    {
        var ids = sourceIds.ToList();
        var poId = await _db.Set<PoConversion>().AsNoTracking()
            .Where(c => c.TenantId == tenantId && ids.Contains(c.SourceId) && c.Status == "Converted" && c.PurchaseOrderId != null)
            .Select(c => c.PurchaseOrderId).FirstOrDefaultAsync();
        if (poId == null) return null;
        // A converted PO that was later cancelled frees the source again.
        var po = await _db.PurchaseOrders.AsNoTracking().FirstOrDefaultAsync(p => p.Id == poId);
        return po == null || po.Status == "Cancelled" ? null : po.PurchaseOrderNumber;
    }

    // ================= send PO to vendor =================

    public async Task<IReadOnlyList<PoDispatchDto>> GetDispatchesAsync(Guid tenantId) =>
        await ToDispatchDtosAsync(await _db.Set<PoDispatch>().AsNoTracking()
            .Where(d => d.TenantId == tenantId).OrderByDescending(d => d.CreatedAt).ToListAsync(), tenantId);

    public async Task<PoDispatchDto> GetDispatchAsync(Guid id, Guid tenantId) =>
        (await ToDispatchDtosAsync([await LoadDispatchAsync(id, tenantId, false)], tenantId))[0];

    public async Task<PoDispatchDto> CreateDispatchAsync(SavePoDispatchDto dto, Guid tenantId, Guid userId)
    {
        var po = await _db.PurchaseOrders.AsNoTracking().Include(p => p.Vendor)
            .FirstOrDefaultAsync(p => p.Id == dto.PurchaseOrderId && p.TenantId == tenantId)
            ?? throw ValidationException.ForField("purchaseOrderId", "Choose the purchase order.");
        if (!IssuedStatuses.Contains(po.Status, StringComparer.OrdinalIgnoreCase))
            throw new ConflictException($"Only an approved (issued) PO can be sent to the vendor; {po.PurchaseOrderNumber} is {po.Status}.");
        var row = new PoDispatch
        {
            TenantId = tenantId,
            PurchaseOrderId = po.Id,
            DispatchNumber = await DocumentNumberService.NextForTenantAsync(_db, tenantId, "procurement.poDispatch", DateTime.UtcNow),
            CreatedBy = userId.ToString(),
        };
        ApplyDispatch(row, dto);
        row.VendorEmail ??= NullIfBlank(po.Vendor?.Email);
        row.VendorContact ??= NullIfBlank(po.Vendor?.ContactPerson);
        row.Subject ??= $"Purchase Order {po.PurchaseOrderNumber}";
        row.AttachmentRef ??= $"PO-{po.PurchaseOrderNumber}.pdf";
        _db.Set<PoDispatch>().Add(row);
        await _db.SaveChangesAsync();
        return await GetDispatchAsync(row.Id, tenantId);
    }

    public async Task<PoDispatchDto> UpdateDispatchAsync(Guid id, SavePoDispatchDto dto, Guid tenantId, Guid userId)
    {
        var row = await LoadDispatchAsync(id, tenantId, true);
        if (row.Status != "Draft")
        {
            // After sending only the follow-up date and remarks change.
            row.FollowUpDate = dto.FollowUpDate ?? row.FollowUpDate;
            row.Remarks = dto.Remarks?.Trim() ?? row.Remarks;
        }
        else ApplyDispatch(row, dto);
        row.UpdatedBy = userId.ToString();
        row.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return await GetDispatchAsync(row.Id, tenantId);
    }

    public async Task DeleteDispatchAsync(Guid id, Guid tenantId)
    {
        var row = await LoadDispatchAsync(id, tenantId, true);
        if (row.Status != "Draft") throw new ConflictException("A sent dispatch can't be deleted.");
        _db.Set<PoDispatch>().Remove(row);
        await _db.SaveChangesAsync();
    }

    public async Task<PoDispatchDto> SendDispatchAsync(Guid id, Guid tenantId, Guid userId)
    {
        var row = await LoadDispatchAsync(id, tenantId, true);
        if (row.Status != "Draft") throw new ConflictException("This dispatch was already sent.");
        if (row.SendMethod == "Email" && string.IsNullOrWhiteSpace(row.VendorEmail))
            throw ValidationException.ForField("vendorEmail", "Enter the vendor email to send by email.");
        row.Status = "Sent";
        row.DispatchDate = DateTime.UtcNow;
        row.SentBy = await UserNameAsync(userId);
        row.Acknowledgement = "Awaiting Acknowledgement";
        row.UpdatedBy = userId.ToString();
        row.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return await GetDispatchAsync(row.Id, tenantId);
    }

    public async Task<PoDispatchDto> AcknowledgeDispatchAsync(Guid id, PoAcknowledgeDto dto, Guid tenantId, Guid userId)
    {
        var ack = Acknowledgements.FirstOrDefault(a => a.Equals(dto.Acknowledgement?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw ValidationException.ForField("acknowledgement", $"Acknowledgement must be one of: {string.Join(", ", Acknowledgements)}.");
        var row = await LoadDispatchAsync(id, tenantId, true);
        if (row.Status is "Draft" or "Closed") throw new ConflictException("Send the PO before recording the vendor's acknowledgement.");
        row.Acknowledgement = ack;
        row.AcknowledgementDate = dto.AcknowledgementDate ?? DateTime.UtcNow;
        row.AcknowledgementRef = dto.AcknowledgementRef?.Trim();
        row.FollowUpDate = dto.FollowUpDate ?? row.FollowUpDate;
        if (!string.IsNullOrWhiteSpace(dto.Remarks)) row.Remarks = dto.Remarks.Trim();
        row.Status = ack.StartsWith("Acknowledged") ? "Acknowledged" : "Follow-up Required";
        row.UpdatedBy = userId.ToString();
        row.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return await GetDispatchAsync(row.Id, tenantId);
    }

    private static void ApplyDispatch(PoDispatch row, SavePoDispatchDto dto)
    {
        if (!string.IsNullOrWhiteSpace(dto.SendMethod) && !SendMethods.Contains(dto.SendMethod, StringComparer.OrdinalIgnoreCase))
            throw ValidationException.ForField("sendMethod", $"Send method must be one of: {string.Join(", ", SendMethods)}.");
        row.SendMethod = SendMethods.FirstOrDefault(m => m.Equals(dto.SendMethod, StringComparison.OrdinalIgnoreCase)) ?? "Email";
        row.VendorEmail = NullIfBlank(dto.VendorEmail);
        row.VendorContact = NullIfBlank(dto.VendorContact);
        row.AttachmentRef = NullIfBlank(dto.AttachmentRef);
        row.Subject = NullIfBlank(dto.Subject);
        row.Message = NullIfBlank(dto.Message);
        row.FollowUpDate = dto.FollowUpDate;
        row.Remarks = NullIfBlank(dto.Remarks);
    }

    // ================= print =================

    public async Task<(string Title, IReadOnlyList<string> Lines)> BuildPrintAsync(Guid purchaseOrderId, Guid tenantId)
    {
        var po = await _db.PurchaseOrders.AsNoTracking().Include(p => p.Vendor)
            .FirstOrDefaultAsync(p => p.Id == purchaseOrderId && p.TenantId == tenantId)
            ?? throw new NotFoundException("Purchase order not found.");
        var company = await _db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == po.CompanyId);
        var details = await _db.PurchaseOrderDetails.AsNoTracking()
            .Where(d => d.POId == po.Id && d.TenantId == tenantId).OrderBy(d => d.CreatedAt).ToListAsync();
        var ids = details.Select(d => d.ItemId).Distinct().ToList();
        var rawItems = await _db.Items.AsNoTracking().Where(i => ids.Contains(i.Id))
            .Select(i => new { i.Id, i.ItemCode, i.ItemName, i.UnitOfMeasureId, i.CategoryId }).ToListAsync();
        var uomIds = rawItems.Select(i => i.UnitOfMeasureId).Distinct().ToList();
        var catIds = rawItems.Select(i => i.CategoryId).Distinct().ToList();
        var uoms = await _db.UnitsOfMeasure.AsNoTracking().Where(u => uomIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.UnitCode);
        var cats = await _db.ItemCategories.AsNoTracking().Where(c => catIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.CategoryName);
        var items = rawItems.ToDictionary(i => i.Id, i => new
        {
            i.ItemCode, i.ItemName,
            Uom = uoms.TryGetValue(i.UnitOfMeasureId, out var u) ? u : "",
            Cat = cats.TryGetValue(i.CategoryId, out var c) ? c : "",
        });
        var chemical = string.Equals(po.MaterialCategory, "Chemical", StringComparison.OrdinalIgnoreCase);
        var packaging = string.Equals(po.MaterialCategory, "Packaging", StringComparison.OrdinalIgnoreCase);
        var title = chemical ? "Purchase Order - Chemical" : packaging ? "Purchase Order - Packaging" : "Purchase Order";

        var lines = new List<string>();
        if (company != null)
        {
            lines.Add(company.CompanyName);
            var address = string.Join(", ", new[] { company.AddressLine1, company.AddressLine2, company.City, company.Country }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (address.Length > 0) lines.Add(address);
            lines.Add($"Phone: {company.Phone}   Email: {company.Email}   Tax Reg. No.: {FirstNonBlank(company.TaxNumber, company.TaxId)}");
            lines.Add("");
        }
        var v = po.Vendor;
        lines.Add($"PO Number: {po.PurchaseOrderNumber}   PO Date: {po.OrderDate:dd-MMM-yyyy}   PO Type: {po.PoType ?? "-"}");
        lines.Add($"Vendor: {v?.VendorName}   Code: {v?.VendorCode}   Tax Status: {po.VendorTaxStatus ?? v?.TaxType ?? "-"}");
        if (v != null)
        {
            lines.Add($"Contact: {v.ContactPerson}   {v.PhoneNumber}   {v.Email}");
            var vAddr = string.Join(", ", new[] { v.AddressLine1, v.AddressLine2, v.City }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (vAddr.Length > 0) lines.Add($"Address: {vAddr}");
        }
        lines.Add($"Currency: {po.Currency}   Payment Terms: {Dash(po.PaymentTerms)}   Delivery Terms: {Dash(po.DeliveryTerms)}");
        lines.Add($"Ship To / Store: {Dash(po.ShipTo)}   Schedule: {Dash(po.ScheduleType)}" +
                  (po.ScheduleStartDate.HasValue ? $" ({po.ScheduleStartDate:dd-MMM-yyyy} to {po.ScheduleEndDate:dd-MMM-yyyy})" : ""));
        if (po.AdvancePaymentPercent > 0) lines.Add($"Advance payment: {po.AdvancePaymentPercent:0.##}%");
        lines.Add("");
        lines.Add("ORDER DETAILS");

        var n = 0;
        foreach (var d in details)
        {
            n++;
            items.TryGetValue(d.ItemId, out var it);
            var attrs = new List<string>();
            if (!string.IsNullOrWhiteSpace(it?.Cat)) attrs.Add(it!.Cat);
            if (!string.IsNullOrWhiteSpace(d.Specification)) attrs.Add((chemical ? "Grade: " : "Spec: ") + d.Specification);
            if (chemical && !string.IsNullOrWhiteSpace(d.Origin)) attrs.Add("Origin: " + d.Origin);
            if (chemical && !string.IsNullOrWhiteSpace(d.Brand)) attrs.Add("Brand: " + d.Brand);
            if (!string.IsNullOrWhiteSpace(d.Packing)) attrs.Add("Packing: " + d.Packing);
            if (!string.IsNullOrWhiteSpace(d.BatchWeight)) attrs.Add("Batch wt: " + d.BatchWeight);
            lines.Add($"{n}. {it?.ItemCode} {it?.ItemName}  {d.QuantityOrdered:0.####} {it?.Uom} x {d.UnitPrice:N2} = {d.NetAmount:N2}");
            if (attrs.Count > 0) lines.Add("    " + string.Join(" | ", attrs));
        }
        lines.Add($"PO Total: {po.Currency} {po.TotalAmount:N2}");
        lines.Add("");
        lines.Add("NOTES / TERMS & CONDITIONS");
        lines.AddRange(TermsFor(po.MaterialCategory));
        lines.Add("");

        var steps = (await _db.Set<PurchaseOrderApprovalStep>().AsNoTracking()
                .Where(s => s.PurchaseOrderId == po.Id && s.TenantId == tenantId).ToListAsync())
            .GroupBy(s => s.Round).OrderByDescending(g => g.Key).FirstOrDefault()?.OrderBy(s => s.Sequence).ToList();
        if (steps is { Count: > 0 })
        {
            lines.Add("APPROVALS");
            foreach (var s in steps)
                lines.Add($"{s.Sequence}. {s.Role}: {s.Decision}" +
                          (s.ApproverName != null ? $" - {s.ApproverName} {s.DecisionDate:dd-MMM-yyyy}" : ""));
            lines.Add("");
        }
        var signatures = chemical
            ? "Prepared By (Procurement Officer) | Checked By (Procurement Manager) | Technical / QA Approval (QA/QC Manager) | Approved By (HOD / GM) | Vendor Acceptance"
            : "Prepared By (Procurement Officer) | Checked By (Procurement Manager) | Approved By (HOD / GM) | Vendor Acceptance";
        lines.Add(signatures);
        lines.Add("Name / Signature / Date");
        return (title, lines);
    }

    public static IReadOnlyList<string> TermsFor(string? category) =>
        string.Equals(category, "Chemical", StringComparison.OrdinalIgnoreCase)
            ?
            [
                "1. Chemicals / raw materials must match the approved sample, grade, formulation requirement and technical specification.",
                "2. Chemical Purchase Order must be issued separately. Do not combine chemicals with packaging materials in one PO.",
                "3. Supplier must provide batch-wise COA, SDS and TDS where applicable, including batch number and manufacturing / expiry or retest dates.",
                "4. Batch weight, packing type, quantity, delivery, QC inspection, rejection/replacement, taxes and payment terms are governed by this PO and approved quotation.",
            ]
            : string.Equals(category, "Packaging", StringComparison.OrdinalIgnoreCase)
                ?
                [
                    "1. Packaging materials must match the approved sample, artwork, drawing and technical specification.",
                    "2. Packaging Purchase Order must be issued separately. Do not combine packaging materials with chemicals in one PO.",
                    "3. Supplier must identify batch / lot and provide relevant quality documents where applicable.",
                    "4. Quantity, delivery, inspection, rejection/replacement, taxes and payment terms are governed by this PO and approved quotation.",
                ]
                :
                [
                    "Goods must match approved sample/specification. Delivery, inspection, warranty, tax and payment terms are as stated above and in the approved quotation.",
                ];

    // ================= helpers =================

    private async Task<bool> GateOnAsync()
    {
        var raw = await _settings.GetValueAsync(SettingsCatalog.PoControlsKey);
        return bool.TryParse(raw, out var on) && on;
    }

    private async Task<PurchaseOrder> LoadPoAsync(Guid id, Guid tenantId, bool tracked)
    {
        var q = _db.PurchaseOrders.Where(p => p.Id == id && p.TenantId == tenantId);
        if (!tracked) q = q.AsNoTracking();
        return await q.FirstOrDefaultAsync() ?? throw new NotFoundException("Purchase order not found.");
    }

    private async Task<PurchaseOrderSchedule> LoadScheduleAsync(Guid id, Guid tenantId, bool tracked)
    {
        var q = _db.Set<PurchaseOrderSchedule>().Where(s => s.Id == id && s.TenantId == tenantId);
        if (!tracked) q = q.AsNoTracking();
        return await q.FirstOrDefaultAsync() ?? throw new NotFoundException("Delivery schedule line not found.");
    }

    private async Task<PoDispatch> LoadDispatchAsync(Guid id, Guid tenantId, bool tracked)
    {
        var q = _db.Set<PoDispatch>().Where(s => s.Id == id && s.TenantId == tenantId);
        if (!tracked) q = q.AsNoTracking();
        return await q.FirstOrDefaultAsync() ?? throw new NotFoundException("PO dispatch not found.");
    }

    private async Task RequireVendorAsync(Guid vendorId, Guid tenantId)
    {
        if (vendorId == Guid.Empty || !await _db.Vendors.AnyAsync(v => v.Id == vendorId && v.TenantId == tenantId))
            throw ValidationException.ForField("vendorId", "Choose the vendor.");
    }

    private async Task<string> UserNameAsync(Guid userId)
    {
        var u = await _db.Users.AsNoTracking().Where(x => x.Id == userId)
            .Select(x => new { x.FirstName, x.LastName, x.Username }).FirstOrDefaultAsync();
        if (u == null) return userId.ToString();
        var full = $"{u.FirstName} {u.LastName}".Trim();
        return full.Length > 0 ? full : u.Username;
    }

    private async Task<Dictionary<Guid, (string Code, string Name)>> ItemNamesAsync(Guid tenantId, IEnumerable<Guid> ids)
    {
        var list = ids.Distinct().ToList();
        return (await _db.Items.AsNoTracking().Where(i => list.Contains(i.Id) && i.TenantId == tenantId)
                .Select(i => new { i.Id, i.ItemCode, i.ItemName }).ToListAsync())
            .ToDictionary(i => i.Id, i => (i.ItemCode, i.ItemName));
    }

    private async Task<Dictionary<Guid, PurchaseOrder>> PosAsync(Guid tenantId, IEnumerable<Guid> ids)
    {
        var list = ids.Distinct().ToList();
        return await _db.PurchaseOrders.AsNoTracking().Include(p => p.Vendor)
            .Where(p => list.Contains(p.Id) && p.TenantId == tenantId).ToDictionaryAsync(p => p.Id);
    }

    private async Task<List<PoApprovalStepDto>> ToStepDtosAsync(List<PurchaseOrderApprovalStep> steps, Guid tenantId)
    {
        var pos = await PosAsync(tenantId, steps.Select(s => s.PurchaseOrderId));
        // Current step = lowest pending step of the latest round of a PO that is waiting for approval.
        var latest = steps.GroupBy(s => s.PurchaseOrderId).ToDictionary(g => g.Key, g => g.Max(s => s.Round));
        var allLatest = await _db.Set<PurchaseOrderApprovalStep>().AsNoTracking()
            .Where(s => s.TenantId == tenantId && latest.Keys.Contains(s.PurchaseOrderId) && s.Decision == "Pending")
            .ToListAsync();
        var current = allLatest.GroupBy(s => s.PurchaseOrderId)
            .Select(g => g.Where(s => s.Round == g.Max(x => x.Round)).OrderBy(s => s.Sequence).First())
            .Where(s => pos.TryGetValue(s.PurchaseOrderId, out var p) && p.Status == "PendingApproval")
            .Select(s => s.Id).ToHashSet();
        return steps.OrderByDescending(s => pos.TryGetValue(s.PurchaseOrderId, out var p) ? p.OrderDate : DateTime.MinValue)
            .ThenBy(s => s.PurchaseOrderId).ThenByDescending(s => s.Round).ThenBy(s => s.Sequence)
            .Select(s =>
            {
                pos.TryGetValue(s.PurchaseOrderId, out var po);
                return new PoApprovalStepDto
                {
                    Id = s.Id,
                    PurchaseOrderId = s.PurchaseOrderId,
                    PurchaseOrderNumber = po?.PurchaseOrderNumber,
                    PoType = po?.PoType,
                    MaterialCategory = po?.MaterialCategory,
                    VendorName = po?.Vendor?.VendorName,
                    PoValue = po?.TotalAmount ?? 0,
                    Round = s.Round,
                    Sequence = s.Sequence,
                    Role = s.Role,
                    Rule = s.Rule,
                    Decision = s.Decision,
                    IsCurrent = current.Contains(s.Id),
                    ApproverName = s.ApproverName,
                    DecisionDate = s.DecisionDate,
                    Comments = s.Comments,
                    EvidenceRef = s.EvidenceRef,
                };
            }).ToList();
    }

    private async Task<List<PoScheduleDto>> ToScheduleDtosAsync(List<PurchaseOrderSchedule> rows, Guid tenantId)
    {
        var pos = await PosAsync(tenantId, rows.Select(r => r.PurchaseOrderId));
        var names = await ItemNamesAsync(tenantId, rows.Select(r => r.ItemId));
        var today = DateTime.UtcNow;
        return rows.OrderBy(r => pos.TryGetValue(r.PurchaseOrderId, out var p) ? p.PurchaseOrderNumber : "")
            .ThenBy(r => r.LineNo)
            .Select(r => new PoScheduleDto
            {
                Id = r.Id,
                PurchaseOrderId = r.PurchaseOrderId,
                PurchaseOrderNumber = pos.TryGetValue(r.PurchaseOrderId, out var p) ? p.PurchaseOrderNumber : null,
                LineNo = r.LineNo,
                ItemId = r.ItemId,
                ItemCode = names.TryGetValue(r.ItemId, out var n) ? n.Code : null,
                ItemName = names.TryGetValue(r.ItemId, out var n2) ? n2.Name : null,
                DeliveryType = r.DeliveryType,
                ScheduledDate = r.ScheduledDate,
                ScheduledQty = r.ScheduledQty,
                Uom = r.Uom,
                DeliveryLocation = r.DeliveryLocation,
                SupplierConfirmation = r.SupplierConfirmation,
                ActualDeliveryDate = r.ActualDeliveryDate,
                ReceivedQty = r.ReceivedQty,
                BalanceQty = Math.Max(0, r.ScheduledQty - r.ReceivedQty),
                Status = ScheduleStatusOf(r, today),
                Remarks = r.Remarks,
            }).ToList();
    }

    private async Task<List<PoConversionDto>> ToConversionDtosAsync(List<PoConversion> rows, Guid tenantId)
    {
        var pos = await PosAsync(tenantId, rows.Where(r => r.PurchaseOrderId != null).Select(r => r.PurchaseOrderId!.Value));
        var vendorIds = rows.Where(r => r.VendorId != null).Select(r => r.VendorId!.Value).Distinct().ToList();
        var vendors = await _db.Vendors.AsNoTracking().Where(v => vendorIds.Contains(v.Id))
            .ToDictionaryAsync(v => v.Id, v => v.VendorName);
        return rows.Select(r => new PoConversionDto
        {
            Id = r.Id,
            ConversionNumber = r.ConversionNumber,
            SourceType = r.SourceType,
            SourceId = r.SourceId,
            SourceNumber = r.SourceNumber,
            VendorId = r.VendorId,
            VendorName = r.VendorId is Guid vid && vendors.TryGetValue(vid, out var vn) ? vn : null,
            Scope = r.Scope,
            SourceQty = r.SourceQty,
            SourceValue = r.SourceValue,
            PurchaseOrderId = r.PurchaseOrderId,
            PurchaseOrderNumber = r.PurchaseOrderId is Guid pid && pos.TryGetValue(pid, out var p) ? p.PurchaseOrderNumber : null,
            ConversionDate = r.ConversionDate,
            ConvertedBy = r.ConvertedBy,
            Status = r.Status,
            ExceptionReason = r.ExceptionReason,
        }).ToList();
    }

    private async Task<List<PoDispatchDto>> ToDispatchDtosAsync(List<PoDispatch> rows, Guid tenantId)
    {
        var pos = await PosAsync(tenantId, rows.Select(r => r.PurchaseOrderId));
        return rows.Select(r =>
        {
            pos.TryGetValue(r.PurchaseOrderId, out var po);
            return new PoDispatchDto
            {
                Id = r.Id,
                DispatchNumber = r.DispatchNumber,
                PurchaseOrderId = r.PurchaseOrderId,
                PurchaseOrderNumber = po?.PurchaseOrderNumber,
                PoDate = po?.OrderDate,
                PoType = po?.PoType,
                VendorName = po?.Vendor?.VendorName,
                SendMethod = r.SendMethod,
                VendorEmail = r.VendorEmail,
                VendorContact = r.VendorContact,
                AttachmentRef = r.AttachmentRef,
                Subject = r.Subject,
                Message = r.Message,
                SentBy = r.SentBy,
                DispatchDate = r.DispatchDate,
                Acknowledgement = r.Acknowledgement,
                AcknowledgementDate = r.AcknowledgementDate,
                AcknowledgementRef = r.AcknowledgementRef,
                Status = r.Status,
                FollowUpDate = r.FollowUpDate,
                Remarks = r.Remarks,
            };
        }).ToList();
    }

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static string Dash(string? s) => string.IsNullOrWhiteSpace(s) ? "-" : s;
    private static string FirstNonBlank(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "-";
}

/// <summary>
/// Lets the central approval inbox decide a PO's current hierarchy step (document type "proc.po").
/// The PO hierarchy (client PO Approval Workflow form) stays the record and enforces its own rules.
/// </summary>
public sealed class PoApprovalBridge : ERP.Application.Core.IExternalApprovalDelegate
{
    private readonly IServiceProvider _services;
    private readonly ERPDbContext _db;

    // IPoControlService depends on the engine, which depends on this handler: resolve it lazily.
    public PoApprovalBridge(IServiceProvider services, ERPDbContext db)
    {
        _services = services;
        _db = db;
    }

    public string DocumentType => PoControlService.PoDocType;

    public async Task DecideCurrentStepAsync(ERP.Domain.Core.ApprovalRequest request, string decision, string? comments, Guid userId)
    {
        var steps = await _db.Set<PurchaseOrderApprovalStep>().AsNoTracking()
            .Where(s => s.PurchaseOrderId == request.DocumentId && s.TenantId == request.TenantId).ToListAsync();
        var latest = steps.Count == 0 ? 0 : steps.Max(s => s.Round);
        var current = steps.Where(s => s.Round == latest && s.Decision == "Pending").OrderBy(s => s.Sequence).FirstOrDefault()
            ?? throw new ConflictException("This purchase order has no approval step waiting for a decision.");
        var poDecision = decision switch
        {
            "Approve" => "Approved",
            "Reject" => "Rejected",
            _ => "Returned for Revision"
        };
        var svc = (IPoControlService)_services.GetService(typeof(IPoControlService))!;
        await svc.DecideStepAsync(current.Id, new PoApprovalDecisionDto { Decision = poDecision, Comments = comments }, request.TenantId, userId);
    }

    // The PO service applies outcomes itself; nothing to do when the engine completes.
    public Task OnApprovedAsync(ERP.Domain.Core.ApprovalRequest request, Guid actorUserId) => Task.CompletedTask;
    public Task OnRejectedAsync(ERP.Domain.Core.ApprovalRequest request, Guid actorUserId, string? comments) => Task.CompletedTask;
}
