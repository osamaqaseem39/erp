using ERP.Application.Common;
using ERP.Application.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;
using ERP.Application.Interfaces.Inventory;
using ERP.Application.Interfaces.Sales;
using ERP.Domain.Sales;
using ERP.Infrastructure.Numbering;
using ERP.Infrastructure.Repositories.Sales;
using ERP.Shared.DTOs.Sales;
using IStockService = ERP.Application.Interfaces.IStockService;

namespace ERP.Application.Sales;

public class DispatchAdviceService : IDispatchAdviceService
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyCollection<string>> Transitions =
        new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Draft"] = new[] { "Approved", "Cancelled" },
            ["Approved"] = new[] { "Dispatched", "Cancelled" },
            ["Dispatched"] = Array.Empty<string>(),
            ["Cancelled"] = Array.Empty<string>()
        };

    private readonly IDispatchAdviceRepository _repo;
    private readonly IDocumentNumberService _numbers;
    private readonly IStockService _stock;
    private readonly IPickListService? _picks;
    private readonly IPackOrderService? _packs;
    private readonly IShipmentService? _shipments;
    private readonly ERPDbContext? _db;
    private readonly IDocumentPostingService? _posting;
    private readonly IStockReservationService? _reservations;

    public DispatchAdviceService(
        IDispatchAdviceRepository repo,
        IDocumentNumberService numbers,
        IStockService stock,
        IPickListService? picks = null,
        IPackOrderService? packs = null,
        IShipmentService? shipments = null,
        ERPDbContext? db = null,
        IDocumentPostingService? posting = null,
        IStockReservationService? reservations = null)
    {
        _db = db;
        _posting = posting;
        _reservations = reservations;
        _repo = repo;
        _numbers = numbers;
        _stock = stock;
        _picks = picks;
        _packs = packs;
        _shipments = shipments;
    }

    public async Task<DispatchAdviceDto?> GetByIdAsync(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return null;
        var e = await _repo.GetByIdAsync(id, tenantId, includeLines: true);
        return e == null ? null : Map(e);
    }

    public async Task<IEnumerable<DispatchAdviceDto>> GetAllAsync(Guid tenantId)
    {
        if (tenantId == Guid.Empty) return [];
        return (await _repo.GetAllAsync(tenantId)).Select(MapHeader);
    }

    public async Task<Guid> CreateAsync(CreateDispatchAdviceDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty || dto.CustomerId == Guid.Empty) return Guid.Empty;
        var lines = (dto.Lines ?? []).Where(l => l.ItemId != Guid.Empty && l.Quantity > 0).ToList();
        if (lines.Count == 0) return Guid.Empty;
        // SAL-006: a dispatch from a sales order needs the order approved first.
        if (dto.SalesOrderId is { } soId && soId != Guid.Empty && _db != null)
            await SalesOrderGate.EnsureApprovedAsync(_db, soId, tenantId, "dispatch");

        var entity = new DispatchAdvice
        {
            TenantId = tenantId,
            AdviceNumber = await _numbers.NextAsync("sales.dispatchAdvice"),
            SalesOrderId = dto.SalesOrderId,
            CustomerId = dto.CustomerId,
            WarehouseId = dto.WarehouseId,
            AdviceDate = dto.AdviceDate?.Date ?? DateTime.UtcNow.Date,
            Status = "Draft",
            Notes = dto.Notes,
            CreatedBy = userId.ToString(),
            Lines = lines.Select(l => new DispatchAdviceLine
            {
                TenantId = tenantId,
                SalesOrderLineId = l.SalesOrderLineId,
                ItemId = l.ItemId,
                Quantity = l.Quantity,
                Notes = l.Notes
            }).ToList()
        };
        return await _repo.CreateAsync(entity);
    }

    public async Task<bool> UpdateAsync(UpdateDispatchAdviceDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) return false;
        var entity = await _repo.GetByIdAsync(dto.Id, tenantId);
        if (entity == null) return false;
        if (!string.Equals(DocumentWorkflow.Normalize(entity.Status), "Draft", StringComparison.OrdinalIgnoreCase))
            return false;

        entity.SalesOrderId = dto.SalesOrderId;
        entity.CustomerId = dto.CustomerId;
        entity.WarehouseId = dto.WarehouseId;
        entity.AdviceDate = dto.AdviceDate?.Date ?? entity.AdviceDate;
        entity.Notes = dto.Notes;
        entity.UpdatedBy = userId.ToString();
        if (!await _repo.UpdateAsync(entity)) return false;

        var lines = (dto.Lines ?? []).Where(l => l.ItemId != Guid.Empty && l.Quantity > 0)
            .Select(l => new DispatchAdviceLine
            {
                TenantId = tenantId,
                SalesOrderLineId = l.SalesOrderLineId,
                ItemId = l.ItemId,
                Quantity = l.Quantity,
                Notes = l.Notes
            });
        await _repo.ReplaceLinesAsync(entity.Id, tenantId, lines);
        return true;
    }

    public async Task<bool> DeleteAsync(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return false;
        var entity = await _repo.GetByIdAsync(id, tenantId);
        if (entity == null) return false;
        if (!string.Equals(DocumentWorkflow.Normalize(entity.Status), "Draft", StringComparison.OrdinalIgnoreCase))
            return false;
        return await _repo.DeleteAsync(id, tenantId);
    }

    public async Task<bool> ApproveAsync(Guid id, Guid tenantId, Guid userId)
    {
        var entity = await _repo.GetByIdAsync(id, tenantId);
        if (entity == null || tenantId == Guid.Empty) return false;
        if (!DocumentWorkflow.CanTransition(entity.Status, "Approved", Transitions))
            throw new ValidationException($"Dispatch advice {entity.AdviceNumber} is {entity.Status}; only a Draft can be approved.");
        DocumentWorkflow.EnsureNotSameActor(entity.CreatedBy, userId, "dispatch advice");
        if (entity.SalesOrderId is { } soId && soId != Guid.Empty && _db != null)
            await SalesOrderGate.EnsureApprovedAsync(_db, soId, tenantId, "dispatch");
        entity.Status = "Approved";
        entity.UpdatedBy = userId.ToString();
        return await _repo.UpdateAsync(entity);
    }

    /// <summary>
    /// SAL-004: dispatching issues the stock (stock ledger), releases the order's reservation and posts
    /// Dr Cost of goods sold / Cr Inventory at the issue cost, all in one transaction.
    /// Stock never goes negative: a shortfall refuses the dispatch and names the item.
    /// </summary>
    public Task<bool> DispatchAsync(Guid id, Guid tenantId, Guid userId) =>
        LedgerTransaction.RunAsync(_db, () => DispatchCoreAsync(id, tenantId, userId), ok => ok);

    private async Task<bool> DispatchCoreAsync(Guid id, Guid tenantId, Guid userId)
    {
        var entity = await _repo.GetByIdAsync(id, tenantId, includeLines: true);
        if (entity == null || tenantId == Guid.Empty) return false;
        if (!DocumentWorkflow.CanTransition(entity.Status, "Dispatched", Transitions))
            throw new ValidationException($"Dispatch advice {entity.AdviceNumber} is {entity.Status}; it must be Approved before it can be dispatched.");

        var issueLines = entity.Lines
            .Where(l => l.ItemId != Guid.Empty && l.Quantity > 0)
            .Select(l => (l.ItemId, l.Quantity))
            .ToList();
        if (issueLines.Count == 0) throw new ValidationException("The dispatch advice has no lines to dispatch.");

        // The order's own reservation must not block its dispatch: release it first (rolled back on failure).
        if (_reservations != null && entity.SalesOrderId is { } soId && soId != Guid.Empty)
        {
            foreach (var res in (await _reservations.GetBySalesOrderAsync(soId, tenantId))
                         .Where(r => string.Equals(r.Status, "Active", StringComparison.OrdinalIgnoreCase)))
                await _reservations.ReleaseAsync(res.Id, tenantId, userId);
        }

        var issuedFrom = DateTime.UtcNow.AddSeconds(-1);
        // When bins are required: pick issued stock; pack+ship must also be done (no second debit).
        if (await _stock.IsBinRequiredAsync())
        {
            if (_picks == null || !await _picks.HasCompletedPickForDispatchAsync(entity.Id, tenantId))
                throw new ValidationException("Bins are required: complete the pick list for this dispatch first.");
            if (_packs != null && !await _packs.HasPackedForDispatchAsync(entity.Id, tenantId))
                throw new ValidationException("Bins are required: pack this dispatch first.");
            if (_shipments != null && !await _shipments.HasShippedForDispatchAsync(entity.Id, tenantId))
                throw new ValidationException("Bins are required: ship this dispatch first.");
        }
        else
        {
            await EnsureStockAsync(entity, issueLines, tenantId);
            var issued = entity.WarehouseId.HasValue && entity.WarehouseId != Guid.Empty
                ? await _stock.IssueStockAsync(tenantId, entity.WarehouseId.Value, issueLines, userId.ToString())
                : await _stock.IssueStockAnyWarehouseAsync(tenantId, issueLines, userId.ToString());
            if (!issued) throw new ValidationException("Not enough stock to dispatch. Stock can't go negative; receive the stock first.");
        }

        if (_posting != null && _db != null)
        {
            // Cost = value of the stock ledger rows this issue just wrote (moving average cost).
            var itemIds = issueLines.Select(l => l.ItemId).ToList();
            var uid = userId.ToString();
            var rows = await _db.StockLedgers
                .Where(r => r.TenantId == tenantId && r.TransactionType == "Issue" && r.CreatedBy == uid
                    && r.CreatedAt >= issuedFrom && itemIds.Contains(r.ItemId) && r.ReferenceDocType == null)
                .ToListAsync();
            foreach (var r in rows) r.ReferenceDocType = $"DispatchAdvice {entity.AdviceNumber}";
            await _db.SaveChangesAsync();
            var cost = Math.Round(rows.Sum(r => r.TotalValue), 2);
            await _posting.PostStockIssueAsync(DocumentPostingService.DispatchAdvices, entity.Id, entity.AdviceNumber,
                entity.AdviceDate == default ? DateTime.UtcNow.Date : entity.AdviceDate.Date, cost, tenantId, userId);
        }

        entity.Status = "Dispatched";
        entity.DispatchedAt = DateTime.UtcNow;
        entity.UpdatedBy = userId.ToString();
        return await _repo.UpdateAsync(entity);
    }

    private async Task EnsureStockAsync(DispatchAdvice entity, List<(Guid ItemId, decimal Quantity)> lines, Guid tenantId)
    {
        if (_db == null) return;
        foreach (var (itemId, qty) in lines.GroupBy(l => l.ItemId).Select(g => (g.Key, g.Sum(x => x.Quantity))))
        {
            var q = _db.StockBalances.AsNoTracking().Where(b => b.TenantId == tenantId && b.ItemId == itemId);
            if (entity.WarehouseId is { } wh && wh != Guid.Empty) q = q.Where(b => b.WarehouseId == wh);
            var available = await q.SumAsync(b => (decimal?)(b.CurrentQuantity - b.ReservedQuantity)) ?? 0m;
            if (available >= qty) continue;
            var item = await _db.Items.AsNoTracking().Where(i => i.Id == itemId).Select(i => i.ItemName).FirstOrDefaultAsync() ?? "An item";
            throw new ValidationException(
                $"Not enough stock for {item}: {qty:0.##} needed, {Math.Max(0, available):0.##} available. Stock can't go negative; receive the stock first.");
        }
    }

    public async Task<Guid> CreatePickAsync(Guid id, Guid tenantId, Guid userId)
    {
        if (_picks == null || tenantId == Guid.Empty) return Guid.Empty;
        var entity = await _repo.GetByIdAsync(id, tenantId, includeLines: true);
        if (entity == null) return Guid.Empty;
        if (!entity.WarehouseId.HasValue || entity.WarehouseId == Guid.Empty) return Guid.Empty;
        var lines = entity.Lines
            .Where(l => l.ItemId != Guid.Empty && l.Quantity > 0)
            .Select(l => (l.ItemId, l.Quantity));
        return await _picks.CreateFromDispatchAsync(
            entity.Id, entity.WarehouseId.Value, lines, tenantId, userId);
    }

    public async Task<bool> CancelAsync(Guid id, Guid tenantId, Guid userId)
    {
        var entity = await _repo.GetByIdAsync(id, tenantId);
        if (entity == null || tenantId == Guid.Empty) return false;
        if (!DocumentWorkflow.CanTransition(entity.Status, "Cancelled", Transitions)) return false;
        entity.Status = "Cancelled";
        entity.UpdatedBy = userId.ToString();
        return await _repo.UpdateAsync(entity);
    }

    private static DispatchAdviceDto Map(DispatchAdvice e)
    {
        var dto = MapHeader(e);
        dto.Lines = e.Lines.Select(l => new DispatchAdviceLineDto
        {
            Id = l.Id,
            SalesOrderLineId = l.SalesOrderLineId,
            ItemId = l.ItemId,
            Quantity = l.Quantity,
            Notes = l.Notes
        }).ToList();
        return dto;
    }

    private static DispatchAdviceDto MapHeader(DispatchAdvice e) => new()
    {
        Id = e.Id,
        TenantId = e.TenantId,
        AdviceNumber = e.AdviceNumber,
        SalesOrderId = e.SalesOrderId,
        CustomerId = e.CustomerId,
        WarehouseId = e.WarehouseId,
        AdviceDate = e.AdviceDate,
        Status = e.Status,
        DispatchedAt = e.DispatchedAt,
        Notes = e.Notes,
        IsActive = e.IsActive,
        CreatedAt = e.CreatedAt,
        UpdatedAt = e.UpdatedAt
    };
}
