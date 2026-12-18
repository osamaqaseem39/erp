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
/// Vendor selection: supplier quotation &amp; sample receipt -> sample QC -> weighted vendor scorecard with
/// mandatory gates -> approved-sample bid comparison and selection. With procurement.vendorApprovalGate on,
/// a PO can only be approved for an approved vendor with an approved sample of every item
/// (control principle: no purchase order before vendor/sample approval).
/// </summary>
public interface IVendorSelectionService
{
    Task<IReadOnlyList<SupplierSampleDto>> GetSamplesAsync(Guid tenantId);
    Task<SupplierSampleDto> GetSampleAsync(Guid id, Guid tenantId);
    Task<SupplierSampleDto> CreateSampleAsync(SaveSupplierSampleDto dto, Guid tenantId, Guid userId);
    Task<SupplierSampleDto> UpdateSampleAsync(Guid id, SaveSupplierSampleDto dto, Guid tenantId, Guid userId);
    Task DeleteSampleAsync(Guid id, Guid tenantId);
    Task<SupplierSampleDto> SendSampleToQcAsync(Guid id, SendSampleToQcDto dto, Guid tenantId, Guid userId);
    Task<SupplierSampleDto> DecideSampleAsync(Guid id, SampleDecisionDto dto, Guid tenantId, Guid userId);

    Task<IReadOnlyList<VendorEvaluationDto>> GetEvaluationsAsync(Guid tenantId);
    Task<VendorEvaluationDto> GetEvaluationAsync(Guid id, Guid tenantId);
    Task<VendorEvaluationDto> CreateEvaluationAsync(SaveVendorEvaluationDto dto, Guid tenantId, Guid userId);
    Task<VendorEvaluationDto> UpdateEvaluationAsync(Guid id, SaveVendorEvaluationDto dto, Guid tenantId, Guid userId);
    Task DeleteEvaluationAsync(Guid id, Guid tenantId);
    Task<VendorEvaluationDto> SubmitEvaluationAsync(Guid id, Guid tenantId, Guid userId);
    Task<VendorEvaluationDto> ApproveEvaluationAsync(Guid id, Guid tenantId, Guid userId);
    Task<VendorEvaluationDto> RejectEvaluationAsync(Guid id, Guid tenantId, Guid userId);

    Task<IReadOnlyList<BidComparisonRowDto>> GetBidComparisonAsync(Guid tenantId, Guid? rfqId);
    Task<BidComparisonRowDto> SelectBidAsync(Guid sampleId, SelectVendorDto dto, Guid tenantId, Guid userId);

    /// <summary>Throws when the vendor gate is on and the PO's vendor or an item's sample isn't approved.</summary>
    Task EnsurePoMayIssueAsync(PurchaseOrder po, IEnumerable<Guid> itemIds);
}

public sealed class VendorSelectionService : IVendorSelectionService
{
    /// <summary>Client scorecard weights (sum 100).</summary>
    public static readonly (string Name, int Weight)[] Weights =
    [
        ("Quality", 30), ("Commercial", 20), ("Delivery", 15), ("Technical", 10),
        ("Capacity", 10), ("Compliance", 5), ("Service", 5), ("Risk", 5),
    ];

    private readonly ERPDbContext _db;
    private readonly ICoreSettingsService _settings;

    public VendorSelectionService(ERPDbContext db, ICoreSettingsService settings)
    {
        _db = db;
        _settings = settings;
    }

    // ================= supplier quotation & sample =================

    public async Task<IReadOnlyList<SupplierSampleDto>> GetSamplesAsync(Guid tenantId)
    {
        var rows = await _db.SupplierSamples.AsNoTracking().Include(s => s.Tests)
            .Where(s => s.TenantId == tenantId).OrderByDescending(s => s.ReceivedDate).ToListAsync();
        return await ToDtosAsync(rows, tenantId);
    }

    public async Task<SupplierSampleDto> GetSampleAsync(Guid id, Guid tenantId)
    {
        var row = await _db.SupplierSamples.AsNoTracking().Include(s => s.Tests)
            .FirstOrDefaultAsync(s => s.Id == id && s.TenantId == tenantId)
            ?? throw new NotFoundException("Supplier sample not found.");
        return (await ToDtosAsync([row], tenantId))[0];
    }

    public async Task<SupplierSampleDto> CreateSampleAsync(SaveSupplierSampleDto dto, Guid tenantId, Guid userId)
    {
        await ValidateSampleAsync(dto, tenantId);
        var received = dto.ReceivedDate ?? DateTime.UtcNow;
        var sample = new SupplierSample
        {
            TenantId = tenantId,
            SampleNumber = await DocumentNumberService.NextForTenantAsync(_db, tenantId, "procurement.supplierSample", received),
            ReceivedDate = received,
            Status = "Received",
            CreatedBy = userId.ToString(),
        };
        Apply(sample, dto);
        SetTests(sample, dto.Tests, tenantId, userId);
        _db.SupplierSamples.Add(sample);
        await _db.SaveChangesAsync();
        return await GetSampleAsync(sample.Id, tenantId);
    }

    public async Task<SupplierSampleDto> UpdateSampleAsync(Guid id, SaveSupplierSampleDto dto, Guid tenantId, Guid userId)
    {
        var sample = await LoadSampleAsync(id, tenantId);
        if (sample.Status is "Approved" or "Rejected")
            throw new ConflictException($"Sample {sample.SampleNumber} is {sample.Status} and can no longer be changed.");
        await ValidateSampleAsync(dto, tenantId);
        Apply(sample, dto);
        if (dto.ReceivedDate.HasValue) sample.ReceivedDate = dto.ReceivedDate.Value;
        if (dto.Tests != null)
        {
            _db.SupplierSampleTests.RemoveRange(sample.Tests);
            sample.Tests.Clear();
            SetTests(sample, dto.Tests, tenantId, userId);
            _db.SupplierSampleTests.AddRange(sample.Tests); // parent is tracked: new rows must be marked Added
        }
        sample.UpdatedAt = DateTime.UtcNow;
        sample.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return await GetSampleAsync(id, tenantId);
    }

    public async Task DeleteSampleAsync(Guid id, Guid tenantId)
    {
        var sample = await LoadSampleAsync(id, tenantId);
        if (sample.Status != "Received")
            throw new ConflictException($"Sample {sample.SampleNumber} is {sample.Status}; only samples not yet sent to QC can be deleted.");
        _db.SupplierSamples.Remove(sample);
        await _db.SaveChangesAsync();
    }

    public async Task<SupplierSampleDto> SendSampleToQcAsync(Guid id, SendSampleToQcDto dto, Guid tenantId, Guid userId)
    {
        var sample = await LoadSampleAsync(id, tenantId);
        if (sample.Status != "Received")
            throw new ConflictException($"Sample {sample.SampleNumber} is {sample.Status}; it can only be sent to QC once, after receipt.");
        sample.Status = "SentToQc";
        sample.SentToQcAt = DateTime.UtcNow;
        sample.SentBy = userId.ToString();
        sample.QcOwner = dto.QcOwner;
        sample.RequiredTests = dto.RequiredTests;
        sample.AcceptanceCriteria = dto.AcceptanceCriteria;
        sample.UpdatedAt = DateTime.UtcNow;
        sample.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return await GetSampleAsync(id, tenantId);
    }

    public async Task<SupplierSampleDto> DecideSampleAsync(Guid id, SampleDecisionDto dto, Guid tenantId, Guid userId)
    {
        var sample = await LoadSampleAsync(id, tenantId);
        if (sample.Status is not ("SentToQc" or "Conditional"))
            throw new ConflictException($"Sample {sample.SampleNumber} is {sample.Status}; QC decides after the sample is sent to QC.");

        var decision = (dto.Decision ?? "").Trim().ToLowerInvariant() switch
        {
            "approved" => "Approved",
            "rejected" => "Rejected",
            "conditional" => "Conditional",
            _ => throw ValidationException.ForField("decision", "Decision must be Approved, Rejected or Conditional."),
        };
        if (decision == "Approved")
        {
            var problems = new List<string>();
            if (sample.Tests.Count == 0) problems.Add("Record at least one test result.");
            var untested = sample.Tests.Where(t => t.Passed == null).Select(t => t.Parameter).ToList();
            if (untested.Count > 0) problems.Add($"Not yet tested: {string.Join(", ", untested)}.");
            var failed = sample.Tests.Where(t => t.Passed == false).Select(t => t.Parameter).ToList();
            if (failed.Count > 0) problems.Add($"Failed: {string.Join(", ", failed)}.");
            if (sample.MaterialType == "Chemical" && !sample.DocumentsReceived)
                problems.Add("TDS / COA / SDS must be received before a chemical sample is approved.");
            if (problems.Count > 0)
                throw new ValidationException("The sample cannot be approved: " + string.Join(" ", problems), problems);
        }
        sample.Status = decision;
        sample.DecidedAt = DateTime.UtcNow;
        sample.DecidedBy = userId.ToString();
        if (dto.QcReportRef != null) sample.QcReportRef = dto.QcReportRef;
        if (dto.DeviationCapaRef != null) sample.DeviationCapaRef = dto.DeviationCapaRef;
        if (dto.Remarks != null) sample.Remarks = dto.Remarks;
        sample.UpdatedAt = DateTime.UtcNow;
        sample.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return await GetSampleAsync(id, tenantId);
    }

    // ================= vendor evaluation =================

    public async Task<IReadOnlyList<VendorEvaluationDto>> GetEvaluationsAsync(Guid tenantId)
    {
        var rows = await _db.VendorEvaluations.AsNoTracking().Where(e => e.TenantId == tenantId)
            .OrderByDescending(e => e.EvaluationDate).ToListAsync();
        var vendors = await VendorNamesAsync(tenantId, rows.Select(r => r.VendorId));
        return rows.Select(r => ToDto(r, vendors)).ToList();
    }

    public async Task<VendorEvaluationDto> GetEvaluationAsync(Guid id, Guid tenantId)
    {
        var row = await _db.VendorEvaluations.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id && e.TenantId == tenantId)
            ?? throw new NotFoundException("Vendor evaluation not found.");
        return ToDto(row, await VendorNamesAsync(tenantId, [row.VendorId]));
    }

    public async Task<VendorEvaluationDto> CreateEvaluationAsync(SaveVendorEvaluationDto dto, Guid tenantId, Guid userId)
    {
        await RequireVendorAsync(dto.VendorId, tenantId);
        var date = dto.EvaluationDate ?? DateTime.UtcNow;
        var e = new VendorEvaluation
        {
            TenantId = tenantId,
            EvaluationNumber = await DocumentNumberService.NextForTenantAsync(_db, tenantId, "procurement.vendorEvaluation", date),
            EvaluationDate = date,
            Status = "Draft",
            CreatedBy = userId.ToString(),
        };
        Apply(e, dto);
        _db.VendorEvaluations.Add(e);
        await _db.SaveChangesAsync();
        return await GetEvaluationAsync(e.Id, tenantId);
    }

    public async Task<VendorEvaluationDto> UpdateEvaluationAsync(Guid id, SaveVendorEvaluationDto dto, Guid tenantId, Guid userId)
    {
        var e = await LoadEvaluationAsync(id, tenantId);
        if (e.Status is not ("Draft" or "Rejected"))
            throw new ConflictException($"Evaluation {e.EvaluationNumber} is {e.Status}; only drafts can be changed.");
        await RequireVendorAsync(dto.VendorId, tenantId);
        Apply(e, dto);
        if (dto.EvaluationDate.HasValue) e.EvaluationDate = dto.EvaluationDate.Value;
        e.Status = "Draft";
        e.UpdatedAt = DateTime.UtcNow;
        e.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return await GetEvaluationAsync(id, tenantId);
    }

    public async Task DeleteEvaluationAsync(Guid id, Guid tenantId)
    {
        var e = await LoadEvaluationAsync(id, tenantId);
        if (e.Status == "Approved")
            throw new ConflictException($"Evaluation {e.EvaluationNumber} is approved and is kept as evidence.");
        _db.VendorEvaluations.Remove(e);
        await _db.SaveChangesAsync();
    }

    public async Task<VendorEvaluationDto> SubmitEvaluationAsync(Guid id, Guid tenantId, Guid userId)
    {
        var e = await LoadEvaluationAsync(id, tenantId);
        if (e.Status != "Draft")
            throw new ConflictException($"Evaluation {e.EvaluationNumber} is {e.Status}; only drafts can be submitted.");
        var unscored = Scores(e).Where(s => s.Score is < 1 or > 5).Select(s => s.Name).ToList();
        if (unscored.Count > 0)
            throw new ValidationException($"Score every category from 1 to 5 before submitting. Missing: {string.Join(", ", unscored)}.");
        e.Status = "Submitted";
        e.UpdatedAt = DateTime.UtcNow;
        e.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return await GetEvaluationAsync(id, tenantId);
    }

    public async Task<VendorEvaluationDto> ApproveEvaluationAsync(Guid id, Guid tenantId, Guid userId)
    {
        var e = await LoadEvaluationAsync(id, tenantId);
        if (e.Status != "Submitted")
            throw new ConflictException($"Evaluation {e.EvaluationNumber} is {e.Status}; only submitted evaluations can be approved.");
        DocumentWorkflow.EnsureNotSameActor(e.CreatedBy, userId, "vendor evaluation");
        if (!GatesPass(e))
            throw new ConflictException("A mandatory gate (Quality, Capacity or Compliance) is No, so this supplier cannot be approved.");
        if (e.Recommendation == "Not Approved")
            throw new ConflictException($"The weighted score {e.WeightedScore:0.##} is below the approval threshold.");
        e.Status = "Approved";
        e.ApprovedBy = userId.ToString();
        e.ApprovedAt = DateTime.UtcNow;
        e.UpdatedAt = DateTime.UtcNow;
        e.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return await GetEvaluationAsync(id, tenantId);
    }

    public async Task<VendorEvaluationDto> RejectEvaluationAsync(Guid id, Guid tenantId, Guid userId)
    {
        var e = await LoadEvaluationAsync(id, tenantId);
        if (e.Status != "Submitted")
            throw new ConflictException($"Evaluation {e.EvaluationNumber} is {e.Status}; only submitted evaluations can be rejected.");
        e.Status = "Rejected";
        e.UpdatedAt = DateTime.UtcNow;
        e.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return await GetEvaluationAsync(id, tenantId);
    }

    /// <summary>Score out of 100: each 1–5 score scaled by its category weight.</summary>
    public static decimal WeightedScoreOf(VendorEvaluation e) =>
        Math.Round(Scores(e).Sum(s => Math.Clamp(s.Score, 0, 5) * s.Weight / 5m), 2);

    /// <summary>
    /// Any failed mandatory gate means Not Approved. Otherwise: 85+ Preferred, 70+ Approved, 55+ Conditional.
    /// (Thresholds are ours; the client's sheet gives the weights and gates but no bands.)
    /// </summary>
    public static string RecommendationOf(VendorEvaluation e)
    {
        if (!GatesPass(e)) return "Not Approved";
        return WeightedScoreOf(e) switch
        {
            >= 85 => "Preferred",
            >= 70 => "Approved",
            >= 55 => "Conditional",
            _ => "Not Approved",
        };
    }

    private static bool GatesPass(VendorEvaluation e) => e.QualityGate && e.CapacityGate && e.ComplianceGate;

    private static IEnumerable<(string Name, int Score, int Weight)> Scores(VendorEvaluation e)
    {
        int[] s = [e.QualityScore, e.CommercialScore, e.DeliveryScore, e.TechnicalScore, e.CapacityScore, e.ComplianceScore, e.ServiceScore, e.RiskScore];
        return Weights.Select((w, i) => (w.Name, s[i], w.Weight));
    }

    // ================= bid comparison & selection =================

    public async Task<IReadOnlyList<BidComparisonRowDto>> GetBidComparisonAsync(Guid tenantId, Guid? rfqId)
    {
        var query = _db.SupplierSamples.AsNoTracking().Where(s => s.TenantId == tenantId && s.QuotedUnitPrice > 0);
        if (rfqId.HasValue) query = query.Where(s => s.RfqId == rfqId);
        var samples = await query.ToListAsync();

        var rfqIds = samples.Select(s => s.RfqId).OfType<Guid>().Distinct().ToList();
        var rfqs = await _db.RequestForQuotations.AsNoTracking().Where(r => rfqIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => r.RFQNumber);
        var rfqQty = (await _db.RFQDetails.AsNoTracking().Where(d => rfqIds.Contains(d.RFQId)).ToListAsync())
            .GroupBy(d => (d.RFQId, d.ItemId)).ToDictionary(g => g.Key, g => g.Sum(d => d.QuantityRequested));
        var vendorIds = samples.Select(s => s.VendorId).Distinct().ToList();
        var vendors = await VendorNamesAsync(tenantId, vendorIds);
        var items = await ItemNamesAsync(tenantId, samples.Select(s => s.ItemId));
        var evaluations = await LatestApprovedEvaluationsAsync(tenantId, vendorIds);
        var today = DateTime.UtcNow.Date;

        var rows = samples.Select(s =>
        {
            var qty = s.RfqId is Guid r && rfqQty.TryGetValue((r, s.ItemId), out var q) && q > 0 ? q : 1m;
            evaluations.TryGetValue(s.VendorId, out var eval);
            var reasons = new List<string>();
            if (s.Status != "Approved") reasons.Add($"sample {s.Status}");
            if (eval == null) reasons.Add("vendor not approved");
            else if (!GatesPass(eval)) reasons.Add("mandatory gate failed");
            if (s.QuoteValidUntil is DateTime v && v.Date < today) reasons.Add("quote expired");
            items.TryGetValue(s.ItemId, out var item);
            return new BidComparisonRowDto
            {
                Id = s.Id,
                SampleNumber = s.SampleNumber,
                RfqId = s.RfqId,
                RfqNumber = s.RfqId is Guid rid ? rfqs.GetValueOrDefault(rid) : null,
                ItemId = s.ItemId,
                ItemCode = item.Code,
                ItemName = item.Name,
                VendorId = s.VendorId,
                VendorName = vendors.GetValueOrDefault(s.VendorId),
                SampleQcDecision = s.Status,
                QuoteRef = s.QuoteRef,
                UnitPrice = s.QuotedUnitPrice,
                Currency = s.Currency,
                FreightCost = s.FreightCost,
                Quantity = qty,
                TotalEvaluatedCost = Math.Round(s.QuotedUnitPrice * qty + s.FreightCost, 2),
                Moq = s.Moq,
                LeadTimeDays = s.LeadTimeDays,
                PaymentTerms = s.PaymentTerms,
                QuoteValidUntil = s.QuoteValidUntil,
                WeightedVendorScore = eval?.WeightedScore,
                MandatoryGatesPass = eval != null && GatesPass(eval),
                GreenLight = reasons.Count == 0 ? "GREEN" : "HOLD",
                HoldReason = reasons.Count == 0 ? null : string.Join(", ", reasons),
                SelectionDecision = s.SelectionDecision,
                SelectionReason = s.SelectionReason,
            };
        }).ToList();

        // Rank green-lit bids per RFQ and item: lowest evaluated cost first, then higher vendor score.
        foreach (var group in rows.Where(r => r.GreenLight == "GREEN").GroupBy(r => (r.RfqId, r.ItemId)))
        {
            var rank = 1;
            foreach (var row in group.OrderBy(r => r.TotalEvaluatedCost).ThenByDescending(r => r.WeightedVendorScore))
                row.Rank = rank++;
        }
        return rows.OrderBy(r => r.RfqNumber).ThenBy(r => r.ItemName).ThenBy(r => r.Rank ?? int.MaxValue).ToList();
    }

    public async Task<BidComparisonRowDto> SelectBidAsync(Guid sampleId, SelectVendorDto dto, Guid tenantId, Guid userId)
    {
        var sample = await LoadSampleAsync(sampleId, tenantId);
        var row = (await GetBidComparisonAsync(tenantId, sample.RfqId)).FirstOrDefault(r => r.Id == sampleId)
            ?? throw new ConflictException("This sample has no quotation to compare.");
        if (row.GreenLight != "GREEN")
            throw new ConflictException($"Only green-lit bids can be selected. On hold: {row.HoldReason}.");
        if (row.Rank != 1 && string.IsNullOrWhiteSpace(dto.Reason))
            throw ValidationException.ForField("reason", "Give a reason for choosing a bid other than the lowest evaluated cost.");

        var rivals = await _db.SupplierSamples
            .Where(s => s.TenantId == tenantId && s.RfqId == sample.RfqId && s.ItemId == sample.ItemId && s.Id != sample.Id)
            .ToListAsync();
        foreach (var r in rivals.Where(r => r.QuotedUnitPrice > 0))
        {
            r.SelectionDecision = "NotSelected";
            r.UpdatedAt = DateTime.UtcNow;
        }
        sample.SelectionDecision = "Selected";
        sample.SelectionReason = dto.Reason ?? $"Rank {row.Rank}: lowest evaluated cost among green-lit bids";
        sample.UpdatedAt = DateTime.UtcNow;
        sample.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return (await GetBidComparisonAsync(tenantId, sample.RfqId)).First(r => r.Id == sampleId);
    }

    // ================= PO gate =================

    public async Task EnsurePoMayIssueAsync(PurchaseOrder po, IEnumerable<Guid> itemIds)
    {
        var raw = await _settings.GetValueAsync(SettingsCatalog.VendorApprovalGateKey);
        if (!bool.TryParse(raw, out var on) || !on) return;

        var problems = new List<string>();
        var evals = await LatestApprovedEvaluationsAsync(po.TenantId, [po.VendorId]);
        if (!evals.ContainsKey(po.VendorId))
            problems.Add("the vendor has no approved evaluation");

        var items = itemIds.Distinct().ToList();
        var approved = await _db.SupplierSamples.AsNoTracking()
            .Where(s => s.TenantId == po.TenantId && s.VendorId == po.VendorId && s.Status == "Approved" && items.Contains(s.ItemId))
            .Select(s => s.ItemId).Distinct().ToListAsync();
        var missing = items.Except(approved).ToList();
        if (missing.Count > 0)
        {
            var names = await ItemNamesAsync(po.TenantId, missing);
            problems.Add("no approved sample from this vendor for " +
                string.Join(", ", missing.Select(m => names.TryGetValue(m, out var n) ? n.Code : m.ToString())));
        }
        if (problems.Count > 0)
            throw new ConflictException($"Purchase order {po.PurchaseOrderNumber} can't be approved yet: {string.Join("; ", problems)}.");
    }

    // ================= helpers =================

    private async Task<Dictionary<Guid, VendorEvaluation>> LatestApprovedEvaluationsAsync(Guid tenantId, IEnumerable<Guid> vendorIds)
    {
        var ids = vendorIds.Distinct().ToList();
        return (await _db.VendorEvaluations.AsNoTracking()
                .Where(e => e.TenantId == tenantId && ids.Contains(e.VendorId) && e.Status == "Approved")
                .ToListAsync())
            .GroupBy(e => e.VendorId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.ApprovedAt).First());
    }

    private async Task<SupplierSample> LoadSampleAsync(Guid id, Guid tenantId) =>
        await _db.SupplierSamples.Include(s => s.Tests).FirstOrDefaultAsync(s => s.Id == id && s.TenantId == tenantId)
        ?? throw new NotFoundException("Supplier sample not found.");

    private async Task<VendorEvaluation> LoadEvaluationAsync(Guid id, Guid tenantId) =>
        await _db.VendorEvaluations.FirstOrDefaultAsync(e => e.Id == id && e.TenantId == tenantId)
        ?? throw new NotFoundException("Vendor evaluation not found.");

    private async Task RequireVendorAsync(Guid vendorId, Guid tenantId)
    {
        if (vendorId == Guid.Empty || !await _db.Vendors.AnyAsync(v => v.Id == vendorId && v.TenantId == tenantId))
            throw ValidationException.ForField("vendorId", "Choose the vendor.");
    }

    private async Task ValidateSampleAsync(SaveSupplierSampleDto dto, Guid tenantId)
    {
        await RequireVendorAsync(dto.VendorId, tenantId);
        if (dto.ItemId == Guid.Empty || !await _db.Items.AnyAsync(i => i.Id == dto.ItemId && i.TenantId == tenantId))
            throw ValidationException.ForField("itemId", "Choose the item / product.");
        if (dto.RfqId is Guid r && !await _db.RequestForQuotations.AnyAsync(q => q.Id == r && q.TenantId == tenantId))
            throw ValidationException.ForField("rfqId", "RFQ not found.");
        if (dto.QuotedUnitPrice < 0 || dto.FreightCost < 0 || dto.Moq < 0 || dto.SampleQty < 0 || dto.LeadTimeDays < 0)
            throw new ValidationException("Prices, quantities and lead time cannot be negative.");
    }

    private static void Apply(SupplierSample s, SaveSupplierSampleDto dto)
    {
        s.RfqId = dto.RfqId;
        s.VendorId = dto.VendorId;
        s.ItemId = dto.ItemId;
        s.MaterialType = string.Equals(dto.MaterialType, "Packaging", StringComparison.OrdinalIgnoreCase) ? "Packaging" : "Chemical";
        s.QuoteRef = dto.QuoteRef;
        s.QuoteDate = dto.QuoteDate;
        s.QuotedUnitPrice = dto.QuotedUnitPrice;
        s.Currency = string.IsNullOrWhiteSpace(dto.Currency) ? s.Currency : dto.Currency.Trim().ToUpperInvariant();
        s.FreightCost = dto.FreightCost;
        s.Moq = dto.Moq;
        s.LeadTimeDays = dto.LeadTimeDays;
        s.PaymentTerms = dto.PaymentTerms;
        s.QuoteValidUntil = dto.QuoteValidUntil;
        s.SampleQty = dto.SampleQty;
        s.Uom = dto.Uom;
        s.BatchLotNumber = dto.BatchLotNumber;
        s.SampleCondition = dto.SampleCondition;
        s.DocumentsReceived = dto.DocumentsReceived;
        s.QcReportRef = dto.QcReportRef ?? s.QcReportRef;
        s.DeviationCapaRef = dto.DeviationCapaRef ?? s.DeviationCapaRef;
        s.Remarks = dto.Remarks;
    }

    private static void SetTests(SupplierSample s, List<SaveSupplierSampleTestDto>? tests, Guid tenantId, Guid userId)
    {
        foreach (var t in (tests ?? []).Where(t => !string.IsNullOrWhiteSpace(t.Parameter)))
        {
            s.Tests.Add(new SupplierSampleTest
            {
                TenantId = tenantId,
                SampleId = s.Id,
                Parameter = t.Parameter.Trim(),
                AcceptanceCriteria = t.AcceptanceCriteria,
                Result = t.Result,
                Passed = t.Outcome?.Trim().ToLowerInvariant() switch
                {
                    "pass" => true,
                    "fail" => false,
                    null or "" => null,
                    _ => throw ValidationException.ForField("tests", "Outcome must be Pass, Fail or blank."),
                },
                CreatedBy = userId.ToString(),
            });
        }
    }

    private static void Apply(VendorEvaluation e, SaveVendorEvaluationDto dto)
    {
        int[] scores = [dto.QualityScore, dto.CommercialScore, dto.DeliveryScore, dto.TechnicalScore,
            dto.CapacityScore, dto.ComplianceScore, dto.ServiceScore, dto.RiskScore];
        if (scores.Any(s => s is < 0 or > 5))
            throw new ValidationException("Scores run from 1 (Poor) to 5 (Excellent); leave 0 for not yet scored.");
        e.VendorId = dto.VendorId;
        e.SupplierCategory = string.Equals(dto.SupplierCategory, "Packaging", StringComparison.OrdinalIgnoreCase) ? "Packaging" : "Chemical";
        e.MaterialProduct = dto.MaterialProduct;
        e.RfqId = dto.RfqId;
        e.EvaluatedBy = dto.EvaluatedBy;
        e.QualityScore = dto.QualityScore;
        e.CommercialScore = dto.CommercialScore;
        e.DeliveryScore = dto.DeliveryScore;
        e.TechnicalScore = dto.TechnicalScore;
        e.CapacityScore = dto.CapacityScore;
        e.ComplianceScore = dto.ComplianceScore;
        e.ServiceScore = dto.ServiceScore;
        e.RiskScore = dto.RiskScore;
        e.QualityGate = dto.QualityGate;
        e.CapacityGate = dto.CapacityGate;
        e.ComplianceGate = dto.ComplianceGate;
        e.Evidence = dto.Evidence;
        e.WeightedScore = WeightedScoreOf(e);
        e.Recommendation = RecommendationOf(e);
    }

    private async Task<Dictionary<Guid, string>> VendorNamesAsync(Guid tenantId, IEnumerable<Guid> ids)
    {
        var list = ids.Distinct().ToList();
        return await _db.Vendors.AsNoTracking().Where(v => list.Contains(v.Id) && v.TenantId == tenantId)
            .ToDictionaryAsync(v => v.Id, v => v.VendorName);
    }

    private async Task<Dictionary<Guid, (string Code, string Name)>> ItemNamesAsync(Guid tenantId, IEnumerable<Guid> ids)
    {
        var list = ids.Distinct().ToList();
        return (await _db.Items.AsNoTracking().Where(i => list.Contains(i.Id) && i.TenantId == tenantId)
                .Select(i => new { i.Id, i.ItemCode, i.ItemName }).ToListAsync())
            .ToDictionary(i => i.Id, i => (i.ItemCode, i.ItemName));
    }

    private async Task<List<SupplierSampleDto>> ToDtosAsync(List<SupplierSample> rows, Guid tenantId)
    {
        var vendors = await VendorNamesAsync(tenantId, rows.Select(r => r.VendorId));
        var items = await ItemNamesAsync(tenantId, rows.Select(r => r.ItemId));
        var rfqIds = rows.Select(r => r.RfqId).OfType<Guid>().Distinct().ToList();
        var rfqs = await _db.RequestForQuotations.AsNoTracking().Where(r => rfqIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => r.RFQNumber);
        return rows.Select(s =>
        {
            items.TryGetValue(s.ItemId, out var item);
            return new SupplierSampleDto
            {
                Id = s.Id,
                SampleNumber = s.SampleNumber,
                RfqId = s.RfqId,
                RfqNumber = s.RfqId is Guid r ? rfqs.GetValueOrDefault(r) : null,
                VendorId = s.VendorId,
                VendorName = vendors.GetValueOrDefault(s.VendorId),
                ItemId = s.ItemId,
                ItemCode = item.Code,
                ItemName = item.Name,
                MaterialType = s.MaterialType,
                QuoteRef = s.QuoteRef,
                QuoteDate = s.QuoteDate,
                QuotedUnitPrice = s.QuotedUnitPrice,
                Currency = s.Currency,
                FreightCost = s.FreightCost,
                Moq = s.Moq,
                LeadTimeDays = s.LeadTimeDays,
                PaymentTerms = s.PaymentTerms,
                QuoteValidUntil = s.QuoteValidUntil,
                ReceivedDate = s.ReceivedDate,
                SampleQty = s.SampleQty,
                Uom = s.Uom,
                BatchLotNumber = s.BatchLotNumber,
                SampleCondition = s.SampleCondition,
                DocumentsReceived = s.DocumentsReceived,
                SentToQcAt = s.SentToQcAt,
                SentBy = s.SentBy,
                QcOwner = s.QcOwner,
                RequiredTests = s.RequiredTests,
                AcceptanceCriteria = s.AcceptanceCriteria,
                Status = s.Status,
                QcReportRef = s.QcReportRef,
                DecidedAt = s.DecidedAt,
                DecidedBy = s.DecidedBy,
                DeviationCapaRef = s.DeviationCapaRef,
                SelectionDecision = s.SelectionDecision,
                SelectionReason = s.SelectionReason,
                Remarks = s.Remarks,
                Tests = s.Tests.OrderBy(t => t.CreatedAt).Select(t => new SupplierSampleTestDto
                {
                    Id = t.Id,
                    Parameter = t.Parameter,
                    AcceptanceCriteria = t.AcceptanceCriteria,
                    Result = t.Result,
                    Passed = t.Passed,
                    Outcome = t.Passed switch { true => "Pass", false => "Fail", null => "" },
                }).ToList(),
            };
        }).ToList();
    }

    private static VendorEvaluationDto ToDto(VendorEvaluation e, Dictionary<Guid, string> vendors) => new()
    {
        Id = e.Id,
        EvaluationNumber = e.EvaluationNumber,
        VendorId = e.VendorId,
        VendorName = vendors.GetValueOrDefault(e.VendorId),
        SupplierCategory = e.SupplierCategory,
        MaterialProduct = e.MaterialProduct,
        RfqId = e.RfqId,
        EvaluationDate = e.EvaluationDate,
        EvaluatedBy = e.EvaluatedBy,
        QualityScore = e.QualityScore,
        CommercialScore = e.CommercialScore,
        DeliveryScore = e.DeliveryScore,
        TechnicalScore = e.TechnicalScore,
        CapacityScore = e.CapacityScore,
        ComplianceScore = e.ComplianceScore,
        ServiceScore = e.ServiceScore,
        RiskScore = e.RiskScore,
        QualityGate = e.QualityGate,
        CapacityGate = e.CapacityGate,
        ComplianceGate = e.ComplianceGate,
        MandatoryGatesPass = GatesPass(e),
        WeightedScore = e.WeightedScore,
        Recommendation = e.Recommendation,
        Status = e.Status,
        ApprovedBy = e.ApprovedBy,
        ApprovedAt = e.ApprovedAt,
        Evidence = e.Evidence,
    };
}
