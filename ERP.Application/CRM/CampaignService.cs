using Microsoft.EntityFrameworkCore;
using ERP.Application.Common;
using ERP.Application.Interfaces.CRM;
using ERP.Domain.CRM;
using ERP.Infrastructure.Interfaces.CRM;
using ERP.Shared.DTOs.CRM;

namespace ERP.Application.CRM;

public class CampaignService : ICampaignService
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyCollection<string>> Transitions =
        new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Draft"] = new[] { "Active", "Cancelled" },
            ["Active"] = new[] { "Paused", "Completed", "Cancelled" },
            ["Paused"] = new[] { "Active", "Completed", "Cancelled" },
            ["Completed"] = Array.Empty<string>(),
            ["Cancelled"] = Array.Empty<string>()
        };

    private readonly ICampaignRepository _repository;
    private readonly ERP.Infrastructure.Database.ERPDbContext? _db;

    public CampaignService(ICampaignRepository repository, ERP.Infrastructure.Database.ERPDbContext? db = null)
    {
        _repository = repository;
        _db = db;
    }

    private static readonly string[] WonStatuses = ["Won", "Converted"];

    /// <summary>Fills lead / opportunity counts, won revenue and ROI from records tagged with each campaign.</summary>
    private async Task<List<CampaignDto>> WithResultsAsync(IEnumerable<CampaignDto> campaigns, Guid tenantId)
    {
        var list = campaigns.ToList();
        if (_db == null || list.Count == 0) return list;
        var ids = list.Select(c => c.Id).ToList();
        var leads = await _db.Leads.AsNoTracking()
            .Where(l => l.TenantId == tenantId && l.CampaignId != null && ids.Contains(l.CampaignId.Value))
            .Select(l => new { l.CampaignId, l.Status }).ToListAsync();
        var opps = await _db.Opportunities.AsNoTracking()
            .Where(o => o.TenantId == tenantId && o.CampaignId != null && ids.Contains(o.CampaignId.Value))
            .Select(o => new { o.CampaignId, o.Status, o.Amount }).ToListAsync();
        foreach (var c in list)
        {
            var ls = leads.Where(l => l.CampaignId == c.Id).ToList();
            var os = opps.Where(o => o.CampaignId == c.Id).ToList();
            c.LeadCount = ls.Count;
            c.ConvertedLeadCount = ls.Count(l => string.Equals(l.Status, "Converted", StringComparison.OrdinalIgnoreCase));
            c.OpportunityCount = os.Count;
            var won = os.Where(o => WonStatuses.Contains(o.Status, StringComparer.OrdinalIgnoreCase)).ToList();
            c.WonCount = won.Count;
            c.WonRevenue = won.Sum(o => o.Amount);
            c.PipelineValue = os.Where(o => string.Equals(o.Status, "Open", StringComparison.OrdinalIgnoreCase)).Sum(o => o.Amount);
            // Leads generated is the count of leads tagged with the campaign, not a typed figure.
            c.ActualResponse = c.LeadCount;
            c.CostPerResponse = c.ActualCost is { } spend && c.LeadCount > 0 ? Math.Round(spend / c.LeadCount, 2) : null;
            c.ResponseRatePercent = c.ExpectedResponse is > 0 ? Math.Round(c.LeadCount * 100m / c.ExpectedResponse.Value, 1) : null;
            c.RoiPercent = c.ActualCost is > 0 ? Math.Round((c.WonRevenue - c.ActualCost.Value) * 100m / c.ActualCost.Value, 1) : null;
        }
        return list;
    }

    public async Task<CampaignDto?> GetByIdAsync(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return null;
        var entity = await _repository.GetByIdAsync(id, tenantId);
        return entity != null ? (await WithResultsAsync([MapToDto(entity)], tenantId))[0] : null;
    }

    public async Task<IEnumerable<CampaignDto>> GetAllAsync(Guid tenantId)
    {
        if (tenantId == Guid.Empty) return [];
        var entities = await _repository.GetAllAsync(tenantId);
        return await WithResultsAsync(entities.Select(MapToDto), tenantId);
    }

    public async Task<Guid> CreateAsync(CreateCampaignDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) return Guid.Empty;
        var entity = MapToEntity(dto);
        entity.TenantId = tenantId;
        // ERP-FIX-5: always start Draft
        entity.Status = "Draft";
        // Nothing has been spent or received before the campaign runs.
        entity.ActualCost = null;
        entity.ActualResponse = null;
        if (entity.OwnerUserId is null && userId != Guid.Empty) entity.OwnerUserId = userId;
        ValidateAmounts(entity);
        entity.CreatedBy = userId != Guid.Empty ? userId.ToString() : dto.CreatedBy;
        return await _repository.CreateAsync(entity);
    }

    public async Task<bool> UpdateAsync(UpdateCampaignDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) return false;
        var entity = await _repository.GetByIdAsync(dto.Id, tenantId);
        if (entity == null) return false;
        var status = DocumentWorkflow.Normalize(entity.Status);
        if (string.Equals(status, "Cancelled", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.Equals(status, "Draft", StringComparison.OrdinalIgnoreCase))
        {
            // Once launched, only the results and the owner can still be recorded.
            entity.ActualCost = dto.ActualCost;
            entity.OwnerUserId = dto.OwnerUserId ?? entity.OwnerUserId;
            ValidateAmounts(entity);
            entity.UpdatedBy = userId != Guid.Empty ? userId.ToString() : dto.UpdatedBy;
            entity.UpdatedAt = DateTime.UtcNow;
            return await _repository.UpdateAsync(entity);
        }

        var previousStatus = entity.Status;
        MapToEntity(dto, entity);
        ValidateAmounts(entity);
        // ERP-FIX-5: status only via launch/pause/complete/cancel
        entity.Status = previousStatus;
        entity.UpdatedBy = userId != Guid.Empty ? userId.ToString() : dto.UpdatedBy;
        return await _repository.UpdateAsync(entity);
    }

    public async Task<bool> DeleteAsync(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return false;
        var entity = await _repository.GetByIdAsync(id, tenantId);
        if (entity == null) return false;
        if (!string.Equals(DocumentWorkflow.Normalize(entity.Status), "Draft", StringComparison.OrdinalIgnoreCase))
            return false;
        return await _repository.DeleteAsync(id, tenantId);
    }

    public async Task<IEnumerable<CampaignDto>> GetByStatusAsync(string status, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return [];
        var entities = await _repository.GetByStatusAsync(status, tenantId);
        return entities.Select(MapToDto);
    }

    public async Task<IEnumerable<CampaignDto>> GetByTypeAsync(string campaignType, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return [];
        var entities = await _repository.GetByTypeAsync(campaignType, tenantId);
        return entities.Select(MapToDto);
    }

    public async Task<IEnumerable<CampaignDto>> GetByDateRangeAsync(DateTime startDate, DateTime endDate, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return [];
        var entities = await _repository.GetAllAsync(tenantId);
        return entities
            .Where(c => c.StartDate >= startDate && c.StartDate <= endDate)
            .Select(MapToDto);
    }

    public async Task<bool> LaunchAsync(Guid id, Guid tenantId, Guid userId)
    {
        var entity = await GetScopedAsync(id, tenantId);
        if (entity == null) return false;
        if (!DocumentWorkflow.CanTransition(entity.Status, "Active", Transitions))
            return false;

        entity.Status = "Active";
        entity.LaunchDate = DateTime.UtcNow;
        entity.UpdatedBy = userId.ToString();
        entity.UpdatedAt = DateTime.UtcNow;
        return await _repository.UpdateAsync(entity);
    }

    public async Task<bool> PauseAsync(Guid id, Guid tenantId, Guid userId)
    {
        var entity = await GetScopedAsync(id, tenantId);
        if (entity == null) return false;
        if (!DocumentWorkflow.CanTransition(entity.Status, "Paused", Transitions))
            return false;

        entity.Status = "Paused";
        entity.PausedDate = DateTime.UtcNow;
        entity.UpdatedBy = userId.ToString();
        entity.UpdatedAt = DateTime.UtcNow;
        return await _repository.UpdateAsync(entity);
    }

    public async Task<bool> CompleteAsync(Guid id, Guid tenantId, Guid userId)
    {
        var entity = await GetScopedAsync(id, tenantId);
        if (entity == null) return false;
        if (!DocumentWorkflow.CanTransition(entity.Status, "Completed", Transitions))
            return false;

        entity.Status = "Completed";
        entity.CompletedDate = DateTime.UtcNow;
        entity.UpdatedBy = userId.ToString();
        entity.UpdatedAt = DateTime.UtcNow;
        return await _repository.UpdateAsync(entity);
    }

    public async Task<bool> CancelAsync(Guid id, Guid tenantId, Guid userId)
    {
        var entity = await GetScopedAsync(id, tenantId);
        if (entity == null) return false;
        if (!DocumentWorkflow.CanTransition(entity.Status, "Cancelled", Transitions))
            return false;

        entity.Status = "Cancelled";
        entity.UpdatedBy = userId.ToString();
        entity.UpdatedAt = DateTime.UtcNow;
        return await _repository.UpdateAsync(entity);
    }

    private async Task<Campaign?> GetScopedAsync(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return null;
        return await _repository.GetByIdAsync(id, tenantId);
    }

    private static CampaignDto MapToDto(Campaign entity)
    {
        return new CampaignDto
        {
            Id = entity.Id,
            TenantId = entity.TenantId,
            CompanyId = entity.CompanyId,
            CampaignName = entity.CampaignName,
            Description = entity.Description,
            CampaignType = entity.CampaignType,
            Status = entity.Status,
            StartDate = entity.StartDate,
            EndDate = entity.EndDate,
            Budget = entity.Budget,
            Currency = entity.Currency,
            TargetAudience = entity.TargetAudience,
            Goals = entity.Goals,
            ExpectedResponse = entity.ExpectedResponse,
            ActualCost = entity.ActualCost,
            ActualResponse = entity.ActualResponse,
            OwnerUserId = entity.OwnerUserId,
            CostPerResponse = entity.ActualCost is { } c && entity.ActualResponse is > 0
                ? Math.Round(c / entity.ActualResponse.Value, 2) : null,
            BudgetUsedPercent = entity.ActualCost is { } a && entity.Budget is > 0
                ? Math.Round(a * 100m / entity.Budget.Value, 1) : null,
            ResponseRatePercent = entity.ActualResponse is { } r && entity.ExpectedResponse is > 0
                ? Math.Round(r * 100m / entity.ExpectedResponse.Value, 1) : null,
            LaunchDate = entity.LaunchDate,
            PausedDate = entity.PausedDate,
            CompletedDate = entity.CompletedDate,
            CreatedAt = entity.CreatedAt,
            UpdatedAt = entity.UpdatedAt,
            CreatedBy = entity.CreatedBy,
            UpdatedBy = entity.UpdatedBy,
            IsActive = entity.IsActive
        };
    }

    private static Campaign MapToEntity(CreateCampaignDto dto)
    {
        return new Campaign
        {
            TenantId = dto.TenantId,
            CompanyId = dto.CompanyId ?? Guid.Empty,
            CampaignName = dto.CampaignName ?? string.Empty,
            Description = dto.Description,
            CampaignType = dto.CampaignType ?? string.Empty,
            Status = "Draft",
            StartDate = dto.StartDate ?? DateTime.UtcNow,
            EndDate = dto.EndDate,
            Budget = dto.Budget,
            Currency = dto.Currency,
            TargetAudience = dto.TargetAudience,
            Goals = dto.Goals,
            ExpectedResponse = dto.ExpectedResponse,
            OwnerUserId = dto.OwnerUserId,
            CreatedBy = !string.IsNullOrEmpty(dto.CreatedBy) ? dto.CreatedBy : null
        };
    }

    private static void MapToEntity(UpdateCampaignDto dto, Campaign entity)
    {
        if (dto.CampaignName != null) entity.CampaignName = dto.CampaignName;
        entity.Description = dto.Description;
        if (dto.CampaignType != null) entity.CampaignType = dto.CampaignType;
        if (dto.StartDate.HasValue) entity.StartDate = dto.StartDate.Value;
        entity.EndDate = dto.EndDate;
        entity.Budget = dto.Budget;
        entity.Currency = dto.Currency;
        entity.TargetAudience = dto.TargetAudience;
        entity.Goals = dto.Goals;
        entity.ExpectedResponse = dto.ExpectedResponse;
        entity.ActualCost = dto.ActualCost;
        entity.OwnerUserId = dto.OwnerUserId ?? entity.OwnerUserId;
        entity.UpdatedBy = !string.IsNullOrEmpty(dto.UpdatedBy) ? dto.UpdatedBy : null;
        entity.UpdatedAt = DateTime.UtcNow;
    }

    private static void ValidateAmounts(Campaign c)
    {
        var problems = new List<string>();
        if (c.Budget is < 0) problems.Add("Budget cannot be negative.");
        if (c.ActualCost is < 0) problems.Add("Actual spend cannot be negative.");
        if (c.ExpectedResponse is < 0 || c.ActualResponse is < 0) problems.Add("Responses cannot be negative.");
        if (c.EndDate.HasValue && c.EndDate.Value.Date < c.StartDate.Date) problems.Add("End date cannot be before the start date.");
        if (problems.Count > 0) throw new ERP.Shared.Exceptions.ValidationException("Campaign is invalid", problems);
    }
}
