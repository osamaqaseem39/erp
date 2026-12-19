using ERP.Application.Common;
using ERP.Application.Interfaces.Procurement;
using ERP.Domain.Manufacturing;
using ERP.Infrastructure.Database;
using ERP.Infrastructure.Numbering;
using ERP.Shared.DTOs.Manufacturing;
using ERP.Shared.DTOs.Procurement;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Manufacturing;

/// <summary>
/// Planning (client forms 1-3): sales forecast -> demand forecast -> 3-month production plan ->
/// material requirement (BOM explosion less stock and open POs) -> draft purchase requisition.
/// Each document: Draft -> Submitted -> Approved (by someone other than the preparer) or Returned.
/// </summary>
public interface IPlanningService
{
    Task<IReadOnlyList<SalesForecastDto>> GetSalesForecastsAsync(Guid tenantId);
    Task<SalesForecastDto> GetSalesForecastAsync(Guid id, Guid tenantId);
    Task<SalesForecastDto> CreateSalesForecastAsync(SaveSalesForecastDto dto, Guid tenantId, Guid userId);
    Task<SalesForecastDto> UpdateSalesForecastAsync(Guid id, SaveSalesForecastDto dto, Guid tenantId, Guid userId);
    Task DeleteSalesForecastAsync(Guid id, Guid tenantId);
    Task<SalesForecastDto> SubmitSalesForecastAsync(Guid id, Guid tenantId, Guid userId);
    Task<SalesForecastDto> DecideSalesForecastAsync(Guid id, PlanDecisionDto dto, Guid tenantId, Guid userId);

    Task<IReadOnlyList<DemandForecastDto>> GetDemandForecastsAsync(Guid tenantId);
    Task<DemandForecastDto> GetDemandForecastAsync(Guid id, Guid tenantId);
    Task<DemandForecastDto> CreateDemandForecastAsync(SaveDemandForecastDto dto, Guid tenantId, Guid userId);
    Task<DemandForecastDto> GenerateDemandForecastAsync(GenerateDemandForecastDto dto, Guid tenantId, Guid userId);
    Task<DemandForecastDto> UpdateDemandForecastAsync(Guid id, SaveDemandForecastDto dto, Guid tenantId, Guid userId);
    Task DeleteDemandForecastAsync(Guid id, Guid tenantId);
    Task<DemandForecastDto> SubmitDemandForecastAsync(Guid id, Guid tenantId, Guid userId);
    Task<DemandForecastDto> DecideDemandForecastAsync(Guid id, PlanDecisionDto dto, Guid tenantId, Guid userId);

    Task<IReadOnlyList<ProductionPlanDto>> GetProductionPlansAsync(Guid tenantId);
    Task<ProductionPlanDto> GetProductionPlanAsync(Guid id, Guid tenantId);
    Task<ProductionPlanDto> CreateProductionPlanAsync(SaveProductionPlanDto dto, Guid tenantId, Guid userId);
    Task<ProductionPlanDto> GenerateProductionPlanAsync(GenerateProductionPlanDto dto, Guid tenantId, Guid userId);
    Task<ProductionPlanDto> UpdateProductionPlanAsync(Guid id, SaveProductionPlanDto dto, Guid tenantId, Guid userId);
    Task DeleteProductionPlanAsync(Guid id, Guid tenantId);
    Task<ProductionPlanDto> SubmitProductionPlanAsync(Guid id, Guid tenantId, Guid userId);
    Task<ProductionPlanDto> DecideProductionPlanAsync(Guid id, PlanDecisionDto dto, Guid tenantId, Guid userId);
    Task<MaterialRequirementResultDto> GetMaterialRequirementAsync(Guid planId, Guid tenantId);
    Task<ProductionPlanDto> CreateRequisitionAsync(Guid planId, Guid tenantId, Guid userId);
}

public sealed class PlanningService : IPlanningService
{
    public static readonly string[] DemandMethods = ["Sales Forecast", "Sales History", "Manual"];
    private static readonly string[] Editable = ["Draft", "Returned"];
    private static readonly string[] SalesVoid = ["Draft", "Voided", "Cancelled"];
    private static readonly string[] OpenPo = ["Issued", "PartiallyReceived"];

    private readonly ERPDbContext _db;
    private readonly IPurchaseRequisitionService? _requisitions;

    public PlanningService(ERPDbContext db, IPurchaseRequisitionService? requisitions = null)
    {
        _db = db;
        _requisitions = requisitions;
    }

    // ================= shared =================

    public static DateTime MonthStart(DateTime d) => new(d.Year, d.Month, 1, 0, 0, 0, DateTimeKind.Utc);
    private static decimal R(decimal v) => Math.Round(v, 2);

    private sealed record ItemInfo(Guid Id, string Code, string Name, string? Category, Guid UomId, string? Uom, decimal ReorderLevel, Guid CompanyId);

    private async Task<Dictionary<Guid, ItemInfo>> ItemsAsync(IEnumerable<Guid> ids, Guid tenantId)
    {
        var set = ids.Where(i => i != Guid.Empty).Distinct().ToList();
        if (set.Count == 0) return new();
        var items = await _db.Items.AsNoTracking().Where(i => i.TenantId == tenantId && set.Contains(i.Id))
            .Select(i => new { i.Id, i.ItemCode, i.ItemName, i.CategoryId, i.UnitOfMeasureId, i.ReorderLevel, i.CompanyId }).ToListAsync();
        var catIds = items.Select(i => i.CategoryId).Distinct().ToList();
        var cats = await _db.ItemCategories.AsNoTracking().Where(c => catIds.Contains(c.Id))
            .Select(c => new { c.Id, Name = c.CategoryName != "" ? c.CategoryName : c.Name }).ToDictionaryAsync(c => c.Id, c => c.Name);
        var uomIds = items.Select(i => i.UnitOfMeasureId).Distinct().ToList();
        var uoms = await _db.UnitsOfMeasure.AsNoTracking().Where(u => uomIds.Contains(u.Id))
            .Select(u => new { u.Id, Code = u.UnitCode != "" ? u.UnitCode : u.Name }).ToDictionaryAsync(u => u.Id, u => u.Code);
        return items.ToDictionary(i => i.Id, i => new ItemInfo(i.Id, i.ItemCode, i.ItemName,
            cats.GetValueOrDefault(i.CategoryId), i.UnitOfMeasureId, uoms.GetValueOrDefault(i.UnitOfMeasureId), i.ReorderLevel, i.CompanyId));
    }

    private static void EnsureEditable(string status, string document)
    {
        if (!Editable.Contains(status))
            throw new ConflictException($"This {document} is {status}; only a draft or returned {document} can be changed.");
    }

    private static void ValidateItems(IReadOnlyList<Guid> itemIds, Dictionary<Guid, ItemInfo> items)
    {
        for (var i = 0; i < itemIds.Count; i++)
        {
            if (!items.ContainsKey(itemIds[i]))
                throw ValidationException.ForField($"lines[{i}].itemId", "Choose an item that exists.");
        }
        var dup = itemIds.GroupBy(x => x).FirstOrDefault(g => g.Count() > 1);
        if (dup != null)
            throw ValidationException.ForField("lines", $"Item {items[dup.Key].Code} appears more than once.");
    }

    private static void EnsureNotNegative(params decimal[] values)
    {
        if (values.Any(v => v < 0)) throw ValidationException.ForField("lines", "Quantities can't be negative.");
    }

    /// <summary>Submit: Draft/Returned -> Submitted, needs lines.</summary>
    private static void Submit(IPlanDocument doc, int lineCount, string document, Guid userId)
    {
        EnsureEditable(doc.Status, document);
        if (lineCount == 0) throw new ConflictException($"Add at least one line before submitting the {document}.");
        doc.Status = "Submitted";
        doc.UpdatedBy = userId.ToString();
        doc.UpdatedAt = DateTime.UtcNow;
    }

    private static void Decide(IPlanDocument doc, PlanDecisionDto dto, string document, Guid userId)
    {
        if (doc.Status != "Submitted")
            throw new ConflictException($"Only a submitted {document} can be approved or returned.");
        var decision = (dto.Decision ?? "").Trim();
        if (decision.Equals("Approve", StringComparison.OrdinalIgnoreCase) || decision.Equals("Approved", StringComparison.OrdinalIgnoreCase))
        {
            DocumentWorkflow.EnsureNotSameActor(doc.CreatedBy, userId, document);
            doc.Status = "Approved";
            doc.ApprovedBy = userId.ToString();
            doc.ApprovedAt = DateTime.UtcNow;
        }
        else if (decision.Equals("Return", StringComparison.OrdinalIgnoreCase) || decision.Equals("Returned", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(dto.Comments))
                throw ValidationException.ForField("comments", "Say why the document is returned.");
            doc.Status = "Returned";
            doc.Remarks = string.IsNullOrWhiteSpace(doc.Remarks) ? $"Returned: {dto.Comments!.Trim()}" : $"{doc.Remarks}\nReturned: {dto.Comments!.Trim()}";
        }
        else throw ValidationException.ForField("decision", "Decision must be Approve or Return.");
        doc.UpdatedBy = userId.ToString();
        doc.UpdatedAt = DateTime.UtcNow;
    }

    // ================= sales forecast =================

    public async Task<IReadOnlyList<SalesForecastDto>> GetSalesForecastsAsync(Guid tenantId)
    {
        var docs = await _db.SalesForecasts.AsNoTracking().Where(f => f.TenantId == tenantId).OrderByDescending(f => f.CreatedAt).ToListAsync();
        var ids = docs.Select(d => d.Id).ToList();
        var sums = await _db.SalesForecastLines.AsNoTracking().Where(l => ids.Contains(l.SalesForecastId))
            .GroupBy(l => l.SalesForecastId).Select(g => new { g.Key, N = g.Count(), Q = g.Sum(l => l.Month1 + l.Month2 + l.Month3) })
            .ToDictionaryAsync(g => g.Key);
        return docs.Select(d =>
        {
            var dto = Map(d, []);
            if (sums.TryGetValue(d.Id, out var s)) { dto.LineCount = s.N; dto.TotalQty = s.Q; }
            return dto;
        }).ToList();
    }

    public async Task<SalesForecastDto> GetSalesForecastAsync(Guid id, Guid tenantId)
    {
        var d = await LoadSalesAsync(id, tenantId, false);
        var lines = await _db.SalesForecastLines.AsNoTracking().Where(l => l.SalesForecastId == id).OrderBy(l => l.LineNo).ToListAsync();
        var items = await ItemsAsync(lines.Select(l => l.ItemId), tenantId);
        return Map(d, lines.Select(l => new SalesForecastLineDto
        {
            Id = l.Id, LineNo = l.LineNo, ItemId = l.ItemId, ItemCode = items.GetValueOrDefault(l.ItemId)?.Code,
            ItemName = items.GetValueOrDefault(l.ItemId)?.Name, PackSize = l.PackSize, Uom = l.Uom,
            Month1 = l.Month1, Month2 = l.Month2, Month3 = l.Month3, GrowthPercent = l.GrowthPercent, Total = l.Month1 + l.Month2 + l.Month3,
        }).ToList());
    }

    public async Task<SalesForecastDto> CreateSalesForecastAsync(SaveSalesForecastDto dto, Guid tenantId, Guid userId)
    {
        var d = new SalesForecast
        {
            TenantId = tenantId, CreatedBy = userId.ToString(),
            ForecastNumber = await DocumentNumberService.NextForTenantAsync(_db, tenantId, "planning.salesForecast", DateTime.UtcNow),
            StartMonth = MonthStart(dto.StartMonth ?? DateTime.UtcNow.AddMonths(1)),
        };
        _db.SalesForecasts.Add(d);
        await ApplySalesAsync(d, dto, tenantId, userId);
        await _db.SaveChangesAsync();
        return await GetSalesForecastAsync(d.Id, tenantId);
    }

    public async Task<SalesForecastDto> UpdateSalesForecastAsync(Guid id, SaveSalesForecastDto dto, Guid tenantId, Guid userId)
    {
        var d = await LoadSalesAsync(id, tenantId, true);
        EnsureEditable(d.Status, "sales forecast");
        if (dto.StartMonth is { } m) d.StartMonth = MonthStart(m);
        await ApplySalesAsync(d, dto, tenantId, userId);
        d.UpdatedBy = userId.ToString();
        d.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return await GetSalesForecastAsync(d.Id, tenantId);
    }

    private async Task ApplySalesAsync(SalesForecast d, SaveSalesForecastDto dto, Guid tenantId, Guid userId)
    {
        if (dto.Owner != null) d.Owner = dto.Owner.Trim();
        if (dto.PreparedDate is { } p) d.PreparedDate = p;
        if (dto.Notes != null) d.Remarks = dto.Notes.Trim();
        if (dto.Lines == null) return;
        var items = await ItemsAsync(dto.Lines.Select(l => l.ItemId), tenantId);
        ValidateItems(dto.Lines.Select(l => l.ItemId).ToList(), items);
        foreach (var l in dto.Lines) EnsureNotNegative(l.Month1, l.Month2, l.Month3);
        _db.SalesForecastLines.RemoveRange(await _db.SalesForecastLines.Where(l => l.SalesForecastId == d.Id).ToListAsync());
        _db.SalesForecastLines.AddRange(dto.Lines.Select((l, i) => new SalesForecastLine
        {
            TenantId = tenantId, CreatedBy = userId.ToString(), SalesForecastId = d.Id, LineNo = i + 1, ItemId = l.ItemId,
            PackSize = l.PackSize?.Trim(), Uom = string.IsNullOrWhiteSpace(l.Uom) ? items[l.ItemId].Uom : l.Uom.Trim(),
            Month1 = R(l.Month1), Month2 = R(l.Month2), Month3 = R(l.Month3), GrowthPercent = R(l.GrowthPercent),
        }));
    }

    public async Task DeleteSalesForecastAsync(Guid id, Guid tenantId)
    {
        var d = await LoadSalesAsync(id, tenantId, true);
        EnsureEditable(d.Status, "sales forecast");
        if (await _db.DemandForecasts.AnyAsync(f => f.SalesForecastId == id))
            throw new ConflictException("A demand forecast was built from this sales forecast.");
        _db.SalesForecastLines.RemoveRange(await _db.SalesForecastLines.Where(l => l.SalesForecastId == id).ToListAsync());
        _db.SalesForecasts.Remove(d);
        await _db.SaveChangesAsync();
    }

    public async Task<SalesForecastDto> SubmitSalesForecastAsync(Guid id, Guid tenantId, Guid userId)
    {
        var d = await LoadSalesAsync(id, tenantId, true);
        Submit(d, await _db.SalesForecastLines.CountAsync(l => l.SalesForecastId == id), "sales forecast", userId);
        await _db.SaveChangesAsync();
        return await GetSalesForecastAsync(id, tenantId);
    }

    public async Task<SalesForecastDto> DecideSalesForecastAsync(Guid id, PlanDecisionDto dto, Guid tenantId, Guid userId)
    {
        var d = await LoadSalesAsync(id, tenantId, true);
        Decide(d, dto, "sales forecast", userId);
        await _db.SaveChangesAsync();
        return await GetSalesForecastAsync(id, tenantId);
    }

    private async Task<SalesForecast> LoadSalesAsync(Guid id, Guid tenantId, bool track)
    {
        var q = track ? _db.SalesForecasts : _db.SalesForecasts.AsNoTracking();
        return await q.FirstOrDefaultAsync(f => f.Id == id && f.TenantId == tenantId) ?? throw new NotFoundException("Sales forecast not found.");
    }

    private static SalesForecastDto Map(SalesForecast d, List<SalesForecastLineDto> lines) => new()
    {
        Id = d.Id, ForecastNumber = d.ForecastNumber, StartMonth = d.StartMonth, Owner = d.Owner, PreparedDate = d.PreparedDate,
        Status = d.Status, ApprovedBy = d.ApprovedBy, ApprovedAt = d.ApprovedAt, Notes = d.Remarks, CreatedBy = d.CreatedBy,
        Lines = lines, LineCount = lines.Count, TotalQty = lines.Sum(l => l.Total),
    };

    // ================= demand forecast =================

    public async Task<IReadOnlyList<DemandForecastDto>> GetDemandForecastsAsync(Guid tenantId)
    {
        var docs = await _db.DemandForecasts.AsNoTracking().Where(f => f.TenantId == tenantId).OrderByDescending(f => f.CreatedAt).ToListAsync();
        var ids = docs.Select(d => d.Id).ToList();
        var sums = await _db.DemandForecastLines.AsNoTracking().Where(l => ids.Contains(l.DemandForecastId))
            .GroupBy(l => l.DemandForecastId).Select(g => new { g.Key, N = g.Count(), Q = g.Sum(l => l.Month1 + l.Month2 + l.Month3) })
            .ToDictionaryAsync(g => g.Key);
        var sfIds = docs.Where(d => d.SalesForecastId != null).Select(d => d.SalesForecastId!.Value).Distinct().ToList();
        var sfNos = await _db.SalesForecasts.AsNoTracking().Where(s => sfIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.ForecastNumber);
        return docs.Select(d =>
        {
            var dto = Map(d, [], d.SalesForecastId is { } s0 ? sfNos.GetValueOrDefault(s0) : null);
            if (sums.TryGetValue(d.Id, out var s)) { dto.LineCount = s.N; dto.TotalQty = s.Q; }
            return dto;
        }).ToList();
    }

    public async Task<DemandForecastDto> GetDemandForecastAsync(Guid id, Guid tenantId)
    {
        var d = await LoadDemandAsync(id, tenantId, false);
        var lines = await _db.DemandForecastLines.AsNoTracking().Where(l => l.DemandForecastId == id).OrderBy(l => l.LineNo).ToListAsync();
        var items = await ItemsAsync(lines.Select(l => l.ItemId), tenantId);
        string? sfNo = d.SalesForecastId is { } sf
            ? await _db.SalesForecasts.AsNoTracking().Where(s => s.Id == sf).Select(s => s.ForecastNumber).FirstOrDefaultAsync() : null;
        return Map(d, lines.Select(l => new DemandForecastLineDto
        {
            Id = l.Id, LineNo = l.LineNo, ItemId = l.ItemId, ItemCode = items.GetValueOrDefault(l.ItemId)?.Code,
            ItemName = items.GetValueOrDefault(l.ItemId)?.Name, SubCategory = l.SubCategory, BaseMonthSales = l.BaseMonthSales,
            GrowthPercent = l.GrowthPercent, Month1 = l.Month1, Month2 = l.Month2, Month3 = l.Month3, Remarks = l.Remarks,
        }).ToList(), sfNo);
    }

    public async Task<DemandForecastDto> CreateDemandForecastAsync(SaveDemandForecastDto dto, Guid tenantId, Guid userId)
    {
        var d = await NewDemandAsync(tenantId, userId, dto.StartMonth ?? DateTime.UtcNow.AddMonths(1), "Manual", null);
        await ApplyDemandAsync(d, dto, tenantId, userId);
        await _db.SaveChangesAsync();
        return await GetDemandForecastAsync(d.Id, tenantId);
    }

    private async Task<DemandForecast> NewDemandAsync(Guid tenantId, Guid userId, DateTime start, string method, Guid? salesForecastId)
    {
        var d = new DemandForecast
        {
            TenantId = tenantId, CreatedBy = userId.ToString(), StartMonth = MonthStart(start), ForecastMethod = method,
            SalesForecastId = salesForecastId,
            ForecastNumber = await DocumentNumberService.NextForTenantAsync(_db, tenantId, "planning.demandForecast", DateTime.UtcNow),
        };
        _db.DemandForecasts.Add(d);
        return d;
    }

    /// <summary>Month n = base month sales x (1 + growth%)^n.</summary>
    public static (decimal M1, decimal M2, decimal M3) Project(decimal baseSales, decimal growthPercent)
    {
        var f = 1 + growthPercent / 100m;
        return (R(baseSales * f), R(baseSales * f * f), R(baseSales * f * f * f));
    }

    public async Task<DemandForecastDto> GenerateDemandForecastAsync(GenerateDemandForecastDto dto, Guid tenantId, Guid userId)
    {
        var method = DemandMethods.FirstOrDefault(m => m.Equals((dto.ForecastMethod ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
        if (method is null or "Manual")
            throw ValidationException.ForField("forecastMethod", "Method must be Sales Forecast or Sales History.");
        var growth = R(dto.GrowthPercent ?? 0);
        var historyMonths = Math.Clamp(dto.HistoryMonths ?? 3, 1, 24);

        DemandForecast d;
        List<DemandForecastLine> lines;
        if (method == "Sales Forecast")
        {
            if (dto.SalesForecastId is not Guid sfId) throw ValidationException.ForField("salesForecastId", "Choose the sales forecast.");
            var sf = await LoadSalesAsync(sfId, tenantId, false);
            if (sf.Status != "Approved") throw new ConflictException("Only an approved sales forecast can feed a demand forecast.");
            var sfLines = await _db.SalesForecastLines.AsNoTracking().Where(l => l.SalesForecastId == sfId).OrderBy(l => l.LineNo).ToListAsync();
            var history = await SalesHistoryAsync(tenantId, sf.StartMonth, historyMonths);
            d = await NewDemandAsync(tenantId, userId, sf.StartMonth, method, sfId);
            var f = 1 + growth / 100m;
            lines = sfLines.Select(l => new DemandForecastLine
            {
                ItemId = l.ItemId, BaseMonthSales = R(history.GetValueOrDefault(l.ItemId)), GrowthPercent = growth,
                Month1 = R(l.Month1 * f), Month2 = R(l.Month2 * f), Month3 = R(l.Month3 * f),
            }).ToList();
        }
        else
        {
            var start = MonthStart(dto.StartMonth ?? DateTime.UtcNow.AddMonths(1));
            var history = await SalesHistoryAsync(tenantId, start, historyMonths);
            if (history.Count == 0)
                throw new ConflictException($"No posted sales in the {historyMonths} month(s) before {start:MMM yyyy} to forecast from.");
            d = await NewDemandAsync(tenantId, userId, start, method, null);
            lines = history.Select(h =>
            {
                var (m1, m2, m3) = Project(h.Value, growth);
                return new DemandForecastLine { ItemId = h.Key, BaseMonthSales = R(h.Value), GrowthPercent = growth, Month1 = m1, Month2 = m2, Month3 = m3 };
            }).ToList();
        }

        d.Planner = dto.Planner?.Trim();
        var items = await ItemsAsync(lines.Select(l => l.ItemId), tenantId);
        lines = lines.Where(l => items.ContainsKey(l.ItemId)).OrderBy(l => items[l.ItemId].Code).ToList();
        for (var i = 0; i < lines.Count; i++)
        {
            lines[i].TenantId = tenantId;
            lines[i].CreatedBy = userId.ToString();
            lines[i].DemandForecastId = d.Id;
            lines[i].LineNo = i + 1;
            lines[i].SubCategory = items[lines[i].ItemId].Category;
        }
        _db.DemandForecastLines.AddRange(lines);
        await _db.SaveChangesAsync();
        return await GetDemandForecastAsync(d.Id, tenantId);
    }

    /// <summary>Average monthly quantity sold per item over the months before <paramref name="start"/> (posted invoices).</summary>
    private async Task<Dictionary<Guid, decimal>> SalesHistoryAsync(Guid tenantId, DateTime start, int months)
    {
        var from = start.AddMonths(-months);
        var invoices = await _db.SalesInvoices.AsNoTracking()
            .Where(i => i.TenantId == tenantId && i.InvoiceDate >= from && i.InvoiceDate < start && !SalesVoid.Contains(i.Status))
            .Select(i => i.Id).ToListAsync();
        if (invoices.Count == 0) return new();
        var qty = await _db.SalesInvoiceLines.AsNoTracking()
            .Where(l => invoices.Contains(l.SalesInvoiceId) && l.ItemId != Guid.Empty)
            .GroupBy(l => l.ItemId).Select(g => new { g.Key, Q = g.Sum(l => l.Quantity) }).ToListAsync();
        return qty.Where(q => q.Q > 0).ToDictionary(q => q.Key, q => q.Q / months);
    }

    public async Task<DemandForecastDto> UpdateDemandForecastAsync(Guid id, SaveDemandForecastDto dto, Guid tenantId, Guid userId)
    {
        var d = await LoadDemandAsync(id, tenantId, true);
        EnsureEditable(d.Status, "demand forecast");
        if (dto.StartMonth is { } m) d.StartMonth = MonthStart(m);
        await ApplyDemandAsync(d, dto, tenantId, userId);
        d.UpdatedBy = userId.ToString();
        d.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return await GetDemandForecastAsync(id, tenantId);
    }

    private async Task ApplyDemandAsync(DemandForecast d, SaveDemandForecastDto dto, Guid tenantId, Guid userId)
    {
        if (dto.Planner != null) d.Planner = dto.Planner.Trim();
        if (dto.Notes != null) d.Remarks = dto.Notes.Trim();
        if (dto.Lines == null) return;
        var items = await ItemsAsync(dto.Lines.Select(l => l.ItemId), tenantId);
        ValidateItems(dto.Lines.Select(l => l.ItemId).ToList(), items);
        _db.DemandForecastLines.RemoveRange(await _db.DemandForecastLines.Where(l => l.DemandForecastId == d.Id).ToListAsync());
        _db.DemandForecastLines.AddRange(dto.Lines.Select((l, i) =>
        {
            EnsureNotNegative(l.BaseMonthSales, l.Month1, l.Month2, l.Month3);
            var (m1, m2, m3) = l.Month1 == 0 && l.Month2 == 0 && l.Month3 == 0 && l.BaseMonthSales > 0
                ? Project(l.BaseMonthSales, l.GrowthPercent) : (R(l.Month1), R(l.Month2), R(l.Month3));
            return new DemandForecastLine
            {
                TenantId = tenantId, CreatedBy = userId.ToString(), DemandForecastId = d.Id, LineNo = i + 1, ItemId = l.ItemId,
                SubCategory = string.IsNullOrWhiteSpace(l.SubCategory) ? items[l.ItemId].Category : l.SubCategory.Trim(),
                BaseMonthSales = R(l.BaseMonthSales), GrowthPercent = R(l.GrowthPercent), Month1 = m1, Month2 = m2, Month3 = m3,
                Remarks = l.Remarks?.Trim(),
            };
        }));
    }

    public async Task DeleteDemandForecastAsync(Guid id, Guid tenantId)
    {
        var d = await LoadDemandAsync(id, tenantId, true);
        EnsureEditable(d.Status, "demand forecast");
        if (await _db.ProductionPlans.AnyAsync(p => p.DemandForecastId == id))
            throw new ConflictException("A production plan was built from this demand forecast.");
        _db.DemandForecastLines.RemoveRange(await _db.DemandForecastLines.Where(l => l.DemandForecastId == id).ToListAsync());
        _db.DemandForecasts.Remove(d);
        await _db.SaveChangesAsync();
    }

    public async Task<DemandForecastDto> SubmitDemandForecastAsync(Guid id, Guid tenantId, Guid userId)
    {
        var d = await LoadDemandAsync(id, tenantId, true);
        Submit(d, await _db.DemandForecastLines.CountAsync(l => l.DemandForecastId == id), "demand forecast", userId);
        await _db.SaveChangesAsync();
        return await GetDemandForecastAsync(id, tenantId);
    }

    public async Task<DemandForecastDto> DecideDemandForecastAsync(Guid id, PlanDecisionDto dto, Guid tenantId, Guid userId)
    {
        var d = await LoadDemandAsync(id, tenantId, true);
        Decide(d, dto, "demand forecast", userId);
        await _db.SaveChangesAsync();
        return await GetDemandForecastAsync(id, tenantId);
    }

    private async Task<DemandForecast> LoadDemandAsync(Guid id, Guid tenantId, bool track)
    {
        var q = track ? _db.DemandForecasts : _db.DemandForecasts.AsNoTracking();
        return await q.FirstOrDefaultAsync(f => f.Id == id && f.TenantId == tenantId) ?? throw new NotFoundException("Demand forecast not found.");
    }

    private static DemandForecastDto Map(DemandForecast d, List<DemandForecastLineDto> lines, string? sfNo) => new()
    {
        Id = d.Id, ForecastNumber = d.ForecastNumber, StartMonth = d.StartMonth, SalesForecastId = d.SalesForecastId,
        SalesForecastNumber = sfNo, ForecastMethod = d.ForecastMethod, Planner = d.Planner, Status = d.Status,
        ApprovedBy = d.ApprovedBy, ApprovedAt = d.ApprovedAt, Notes = d.Remarks, CreatedBy = d.CreatedBy,
        Lines = lines, LineCount = lines.Count, TotalQty = lines.Sum(l => l.Month1 + l.Month2 + l.Month3),
    };

    // ================= production plan =================

    /// <summary>Net production = demand + target closing - opening (never below 0); next opening = opening + net - demand.</summary>
    public static void Recalculate(ProductionPlanLine l)
    {
        var opening = l.OpeningStock;
        l.Month1NetProduction = R(Math.Max(0, l.Month1Demand + l.Month1TargetClosing - opening));
        opening = opening + l.Month1NetProduction - l.Month1Demand;
        l.Month2NetProduction = R(Math.Max(0, l.Month2Demand + l.Month2TargetClosing - opening));
        opening = opening + l.Month2NetProduction - l.Month2Demand;
        l.Month3NetProduction = R(Math.Max(0, l.Month3Demand + l.Month3TargetClosing - opening));
    }

    public async Task<IReadOnlyList<ProductionPlanDto>> GetProductionPlansAsync(Guid tenantId)
    {
        var docs = await _db.ProductionPlans.AsNoTracking().Where(f => f.TenantId == tenantId).OrderByDescending(f => f.CreatedAt).ToListAsync();
        var ids = docs.Select(d => d.Id).ToList();
        var sums = await _db.ProductionPlanLines.AsNoTracking().Where(l => ids.Contains(l.ProductionPlanId))
            .GroupBy(l => l.ProductionPlanId)
            .Select(g => new { g.Key, N = g.Count(), Q = g.Sum(l => l.Month1NetProduction + l.Month2NetProduction + l.Month3NetProduction) })
            .ToDictionaryAsync(g => g.Key);
        var dfIds = docs.Where(d => d.DemandForecastId != null).Select(d => d.DemandForecastId!.Value).Distinct().ToList();
        var dfNos = await _db.DemandForecasts.AsNoTracking().Where(s => dfIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.ForecastNumber);
        return docs.Select(d =>
        {
            var dto = Map(d, [], d.DemandForecastId is { } x ? dfNos.GetValueOrDefault(x) : null);
            if (sums.TryGetValue(d.Id, out var s)) { dto.LineCount = s.N; dto.TotalNetProduction = s.Q; }
            return dto;
        }).ToList();
    }

    public async Task<ProductionPlanDto> GetProductionPlanAsync(Guid id, Guid tenantId)
    {
        var d = await LoadPlanAsync(id, tenantId, false);
        var lines = await _db.ProductionPlanLines.AsNoTracking().Where(l => l.ProductionPlanId == id).OrderBy(l => l.LineNo).ToListAsync();
        var items = await ItemsAsync(lines.Select(l => l.ItemId), tenantId);
        string? dfNo = d.DemandForecastId is { } df
            ? await _db.DemandForecasts.AsNoTracking().Where(s => s.Id == df).Select(s => s.ForecastNumber).FirstOrDefaultAsync() : null;
        return Map(d, lines.Select(l => new ProductionPlanLineDto
        {
            Id = l.Id, LineNo = l.LineNo, ItemId = l.ItemId, ItemCode = items.GetValueOrDefault(l.ItemId)?.Code,
            ItemName = items.GetValueOrDefault(l.ItemId)?.Name, Uom = l.Uom, OpeningStock = l.OpeningStock,
            Month1Demand = l.Month1Demand, Month1TargetClosing = l.Month1TargetClosing, Month1NetProduction = l.Month1NetProduction,
            Month2Demand = l.Month2Demand, Month2TargetClosing = l.Month2TargetClosing, Month2NetProduction = l.Month2NetProduction,
            Month3Demand = l.Month3Demand, Month3TargetClosing = l.Month3TargetClosing, Month3NetProduction = l.Month3NetProduction,
            TotalNetProduction = l.Month1NetProduction + l.Month2NetProduction + l.Month3NetProduction, ProductionLine = l.ProductionLine,
        }).ToList(), dfNo);
    }

    public async Task<ProductionPlanDto> CreateProductionPlanAsync(SaveProductionPlanDto dto, Guid tenantId, Guid userId)
    {
        var d = await NewPlanAsync(tenantId, userId, dto.StartMonth ?? DateTime.UtcNow.AddMonths(1), null);
        await ApplyPlanAsync(d, dto, tenantId, userId);
        await _db.SaveChangesAsync();
        return await GetProductionPlanAsync(d.Id, tenantId);
    }

    private async Task<ProductionPlan> NewPlanAsync(Guid tenantId, Guid userId, DateTime start, Guid? demandId)
    {
        var d = new ProductionPlan
        {
            TenantId = tenantId, CreatedBy = userId.ToString(), StartMonth = MonthStart(start), DemandForecastId = demandId,
            PlanNumber = await DocumentNumberService.NextForTenantAsync(_db, tenantId, "planning.productionPlan", DateTime.UtcNow),
        };
        _db.ProductionPlans.Add(d);
        return d;
    }

    private async Task<Dictionary<Guid, decimal>> StockAsync(IEnumerable<Guid> itemIds, Guid tenantId)
    {
        var ids = itemIds.Distinct().ToList();
        return (await _db.StockBalances.AsNoTracking().Where(s => s.TenantId == tenantId && ids.Contains(s.ItemId))
            .GroupBy(s => s.ItemId).Select(g => new { g.Key, Q = g.Sum(s => s.CurrentQuantity) }).ToListAsync())
            .ToDictionary(x => x.Key, x => x.Q);
    }

    public async Task<ProductionPlanDto> GenerateProductionPlanAsync(GenerateProductionPlanDto dto, Guid tenantId, Guid userId)
    {
        var df = await LoadDemandAsync(dto.DemandForecastId, tenantId, false);
        if (df.Status != "Approved") throw new ConflictException("Only an approved demand forecast can feed a production plan.");
        var dLines = await _db.DemandForecastLines.AsNoTracking().Where(l => l.DemandForecastId == df.Id).OrderBy(l => l.LineNo).ToListAsync();
        if (dLines.Count == 0) throw new ConflictException("The demand forecast has no lines.");
        var cover = Math.Max(0, dto.CoverMonths ?? 0);
        var items = await ItemsAsync(dLines.Select(l => l.ItemId), tenantId);
        var stock = await StockAsync(dLines.Select(l => l.ItemId), tenantId);

        var d = await NewPlanAsync(tenantId, userId, df.StartMonth, df.Id);
        d.Planner = dto.Planner?.Trim() ?? df.Planner;
        var n = 0;
        foreach (var l in dLines.Where(l => items.ContainsKey(l.ItemId)))
        {
            var item = items[l.ItemId];
            decimal Closing(decimal nextDemand) => cover > 0 ? R(nextDemand * cover) : item.ReorderLevel;
            var line = new ProductionPlanLine
            {
                TenantId = tenantId, CreatedBy = userId.ToString(), ProductionPlanId = d.Id, LineNo = ++n, ItemId = l.ItemId, Uom = item.Uom,
                OpeningStock = R(stock.GetValueOrDefault(l.ItemId)),
                Month1Demand = l.Month1, Month1TargetClosing = Closing(l.Month2),
                Month2Demand = l.Month2, Month2TargetClosing = Closing(l.Month3),
                Month3Demand = l.Month3, Month3TargetClosing = Closing(l.Month3),
            };
            Recalculate(line);
            _db.ProductionPlanLines.Add(line);
        }
        await _db.SaveChangesAsync();
        return await GetProductionPlanAsync(d.Id, tenantId);
    }

    public async Task<ProductionPlanDto> UpdateProductionPlanAsync(Guid id, SaveProductionPlanDto dto, Guid tenantId, Guid userId)
    {
        var d = await LoadPlanAsync(id, tenantId, true);
        EnsureEditable(d.Status, "production plan");
        if (dto.StartMonth is { } m) d.StartMonth = MonthStart(m);
        await ApplyPlanAsync(d, dto, tenantId, userId);
        d.UpdatedBy = userId.ToString();
        d.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return await GetProductionPlanAsync(id, tenantId);
    }

    private async Task ApplyPlanAsync(ProductionPlan d, SaveProductionPlanDto dto, Guid tenantId, Guid userId)
    {
        if (dto.Planner != null) d.Planner = dto.Planner.Trim();
        if (dto.Notes != null) d.Remarks = dto.Notes.Trim();
        if (dto.Lines == null) return;
        var items = await ItemsAsync(dto.Lines.Select(l => l.ItemId), tenantId);
        ValidateItems(dto.Lines.Select(l => l.ItemId).ToList(), items);
        _db.ProductionPlanLines.RemoveRange(await _db.ProductionPlanLines.Where(l => l.ProductionPlanId == d.Id).ToListAsync());
        _db.ProductionPlanLines.AddRange(dto.Lines.Select((l, i) =>
        {
            EnsureNotNegative(l.OpeningStock, l.Month1Demand, l.Month1TargetClosing, l.Month2Demand, l.Month2TargetClosing, l.Month3Demand, l.Month3TargetClosing);
            var line = new ProductionPlanLine
            {
                TenantId = tenantId, CreatedBy = userId.ToString(), ProductionPlanId = d.Id, LineNo = i + 1, ItemId = l.ItemId,
                Uom = string.IsNullOrWhiteSpace(l.Uom) ? items[l.ItemId].Uom : l.Uom.Trim(), OpeningStock = R(l.OpeningStock),
                Month1Demand = R(l.Month1Demand), Month1TargetClosing = R(l.Month1TargetClosing),
                Month2Demand = R(l.Month2Demand), Month2TargetClosing = R(l.Month2TargetClosing),
                Month3Demand = R(l.Month3Demand), Month3TargetClosing = R(l.Month3TargetClosing),
                ProductionLine = l.ProductionLine?.Trim(),
            };
            Recalculate(line);
            return line;
        }));
    }

    public async Task DeleteProductionPlanAsync(Guid id, Guid tenantId)
    {
        var d = await LoadPlanAsync(id, tenantId, true);
        EnsureEditable(d.Status, "production plan");
        _db.ProductionPlanLines.RemoveRange(await _db.ProductionPlanLines.Where(l => l.ProductionPlanId == id).ToListAsync());
        _db.ProductionPlans.Remove(d);
        await _db.SaveChangesAsync();
    }

    public async Task<ProductionPlanDto> SubmitProductionPlanAsync(Guid id, Guid tenantId, Guid userId)
    {
        var d = await LoadPlanAsync(id, tenantId, true);
        Submit(d, await _db.ProductionPlanLines.CountAsync(l => l.ProductionPlanId == id), "production plan", userId);
        await _db.SaveChangesAsync();
        return await GetProductionPlanAsync(id, tenantId);
    }

    public async Task<ProductionPlanDto> DecideProductionPlanAsync(Guid id, PlanDecisionDto dto, Guid tenantId, Guid userId)
    {
        var d = await LoadPlanAsync(id, tenantId, true);
        Decide(d, dto, "production plan", userId);
        await _db.SaveChangesAsync();
        return await GetProductionPlanAsync(id, tenantId);
    }

    public async Task<MaterialRequirementResultDto> GetMaterialRequirementAsync(Guid planId, Guid tenantId)
    {
        var plan = await LoadPlanAsync(planId, tenantId, false);
        var lines = await _db.ProductionPlanLines.AsNoTracking().Where(l => l.ProductionPlanId == planId).ToListAsync();
        var result = new MaterialRequirementResultDto { ProductionPlanId = plan.Id, PlanNumber = plan.PlanNumber };

        var fgIds = lines.Select(l => l.ItemId).Distinct().ToList();
        var boms = await _db.BillOfMaterials.AsNoTracking()
            .Where(b => b.TenantId == tenantId && fgIds.Contains(b.FinishedGoodItemId) && b.Status == "Active")
            .ToListAsync();
        var bomByFg = boms.GroupBy(b => b.FinishedGoodItemId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(b => b.IsDefault).ThenByDescending(b => b.EffectiveFrom ?? DateTime.MinValue).First());
        var bomIds = bomByFg.Values.Select(b => b.Id).ToList();
        var bomLines = (await _db.BillOfMaterialLines.AsNoTracking().Where(l => bomIds.Contains(l.BillOfMaterialId)).ToListAsync())
            .GroupBy(l => l.BillOfMaterialId).ToDictionary(g => g.Key, g => g.ToList());

        var need = new Dictionary<Guid, (decimal Qty, int Month)>();
        var fgItems = await ItemsAsync(fgIds, tenantId);
        foreach (var l in lines)
        {
            var monthly = new[] { l.Month1NetProduction, l.Month2NetProduction, l.Month3NetProduction };
            if (monthly.All(q => q <= 0)) continue;
            if (!bomByFg.TryGetValue(l.ItemId, out var bom))
            {
                result.ItemsWithoutBom.Add(fgItems.GetValueOrDefault(l.ItemId)?.Code ?? l.ItemId.ToString());
                continue;
            }
            for (var m = 0; m < 3; m++)
            {
                if (monthly[m] <= 0) continue;
                foreach (var c in bomLines.GetValueOrDefault(bom.Id) ?? [])
                {
                    var q = monthly[m] * c.QuantityPer * (1 + c.ScrapPercent / 100m);
                    need[c.ComponentItemId] = need.TryGetValue(c.ComponentItemId, out var x)
                        ? (x.Qty + q, Math.Min(x.Month, m + 1)) : (q, m + 1);
                }
            }
        }

        var compIds = need.Keys.ToList();
        var items = await ItemsAsync(compIds, tenantId);
        var stock = await StockAsync(compIds, tenantId);
        var openPos = await _db.PurchaseOrders.AsNoTracking().Where(p => p.TenantId == tenantId && OpenPo.Contains(p.Status)).Select(p => p.Id).ToListAsync();
        var onOrder = (await _db.PurchaseOrderDetails.AsNoTracking()
                .Where(d => openPos.Contains(d.POId) && compIds.Contains(d.ItemId))
                .Select(d => new { d.ItemId, Open = d.QuantityOrdered - d.ReceivedQuantity }).ToListAsync())
            .Where(x => x.Open > 0).GroupBy(x => x.ItemId).ToDictionary(g => g.Key, g => g.Sum(x => x.Open));

        result.Materials = need.Select(n =>
        {
            var item = items.GetValueOrDefault(n.Key);
            var required = Math.Round(n.Value.Qty, 4);
            var onHand = stock.GetValueOrDefault(n.Key);
            var open = onOrder.GetValueOrDefault(n.Key);
            return new MaterialRequirementDto
            {
                ItemId = n.Key, ItemCode = item?.Code, ItemName = item?.Name, SubCategory = item?.Category,
                UnitOfMeasureId = item?.UomId, Uom = item?.Uom, RequiredQty = required, StockOnHand = onHand, OpenPoQty = open,
                NetRequirement = Math.Round(Math.Max(0, required - onHand - open), 4),
                NeededInMonth = n.Value.Month, RequiredByDate = plan.StartMonth.AddMonths(n.Value.Month - 1),
            };
        }).OrderBy(m => m.NeededInMonth).ThenBy(m => m.ItemCode).ToList();
        return result;
    }

    public async Task<ProductionPlanDto> CreateRequisitionAsync(Guid planId, Guid tenantId, Guid userId)
    {
        var plan = await LoadPlanAsync(planId, tenantId, true);
        if (plan.Status != "Approved") throw new ConflictException("Only an approved production plan can raise a purchase requisition.");
        if (plan.PurchaseRequisitionId != null) throw new ConflictException("A purchase requisition was already raised from this plan.");
        if (_requisitions == null) throw new ConflictException("Purchase requisitions aren't available.");
        var req = await GetMaterialRequirementAsync(planId, tenantId);
        var toBuy = req.Materials.Where(m => m.NetRequirement > 0).ToList();
        if (toBuy.Count == 0) throw new ConflictException("Stock on hand and open POs already cover the plan; nothing to requisition.");

        var companyId = await _db.Items.AsNoTracking().Where(i => i.Id == toBuy[0].ItemId).Select(i => i.CompanyId).FirstOrDefaultAsync();
        var prId = await _requisitions.CreateAsync(new CreatePurchaseRequisitionDto
        {
            CompanyId = companyId == Guid.Empty ? null : companyId,
            RequestedById = userId,
            RequestDate = DateTime.UtcNow,
            RequiredDate = toBuy.Min(m => m.RequiredByDate),
            Remarks = $"Production plan {plan.PlanNumber}",
            Details = toBuy.Select(m => new CreatePurchaseRequisitionDetailDto
            {
                ItemId = m.ItemId, Quantity = m.NetRequirement, UnitOfMeasureId = m.UnitOfMeasureId,
                Notes = $"Plan {plan.PlanNumber}: required {m.RequiredQty:0.####}, stock {m.StockOnHand:0.####}, open PO {m.OpenPoQty:0.####}, needed by {m.RequiredByDate:MMM yyyy}",
            }).ToList(),
        }, tenantId, userId);
        plan.PurchaseRequisitionId = prId;
        plan.UpdatedBy = userId.ToString();
        plan.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return await GetProductionPlanAsync(planId, tenantId);
    }

    private async Task<ProductionPlan> LoadPlanAsync(Guid id, Guid tenantId, bool track)
    {
        var q = track ? _db.ProductionPlans : _db.ProductionPlans.AsNoTracking();
        return await q.FirstOrDefaultAsync(f => f.Id == id && f.TenantId == tenantId) ?? throw new NotFoundException("Production plan not found.");
    }

    private static ProductionPlanDto Map(ProductionPlan d, List<ProductionPlanLineDto> lines, string? dfNo) => new()
    {
        Id = d.Id, PlanNumber = d.PlanNumber, StartMonth = d.StartMonth, DemandForecastId = d.DemandForecastId,
        DemandForecastNumber = dfNo, Planner = d.Planner, Status = d.Status, ApprovedBy = d.ApprovedBy, ApprovedAt = d.ApprovedAt,
        PurchaseRequisitionId = d.PurchaseRequisitionId, Notes = d.Remarks, CreatedBy = d.CreatedBy,
        Lines = lines, LineCount = lines.Count, TotalNetProduction = lines.Sum(l => l.TotalNetProduction),
    };
}
