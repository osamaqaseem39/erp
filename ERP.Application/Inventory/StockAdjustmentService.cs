using ERP.Application.Common;
using ERP.Application.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;
using ERP.Application.Interfaces;
using ERP.Application.Interfaces.Inventory;
using ERP.Domain.SCM;
using ERP.Infrastructure.Repositories.SCM;
using ERP.Shared.DTOs.Inventory;
using IStockService = ERP.Application.Interfaces.IStockService;

namespace ERP.Application.Inventory;

public class StockAdjustmentService : IStockAdjustmentService
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyCollection<string>> Transitions =
        new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Draft"] = ["Posted", "Cancelled"],
            ["Posted"] = [],
            ["Cancelled"] = []
        };

    private readonly IStockAdjustmentRepository _repository;
    private readonly IStockService _stock;
    private readonly ERPDbContext? _db;
    private readonly IDocumentPostingService? _posting;

    public StockAdjustmentService(IStockAdjustmentRepository repository, IStockService stock,
        ERPDbContext? db = null, IDocumentPostingService? posting = null)
    {
        _repository = repository;
        _stock = stock;
        _db = db;
        _posting = posting;
    }

    /// <summary>Increase and Decrease take a quantity (and, to add stock, a unit cost); anything else is a Count of on hand vs counted.</summary>
    public static string NormalizeType(string? type) =>
        string.Equals(type?.Trim(), "Increase", StringComparison.OrdinalIgnoreCase) ? "Increase"
        : string.Equals(type?.Trim(), "Decrease", StringComparison.OrdinalIgnoreCase) ? "Decrease"
        : string.IsNullOrWhiteSpace(type) ? "Physical" : type.Trim();

    private static bool IsCount(string type) => type is not ("Increase" or "Decrease");

    private static StockAdjustmentLine BuildLine(string type, Guid tenantId, Guid adjustmentId, Guid itemId,
        decimal onHand, decimal counted, decimal? quantity, decimal? unitCost, Guid? locationId, string? notes, int lineNo)
    {
        if (itemId == Guid.Empty) throw ValidationException.ForField("details", $"Line {lineNo}: choose an item.");
        var cost = unitCost ?? 0m;
        if (cost < 0) throw ValidationException.ForField("details", $"Line {lineNo}: unit cost can't be negative.");
        decimal diff;
        if (IsCount(type))
        {
            if (counted < 0) throw ValidationException.ForField("details", $"Line {lineNo}: quantity counted can't be negative.");
            diff = counted - onHand;
        }
        else
        {
            var qty = Math.Abs(quantity ?? (counted != 0 ? counted : onHand));
            if (qty <= 0) throw ValidationException.ForField("details", $"Line {lineNo}: enter the quantity to {(type == "Increase" ? "add" : "remove")}.");
            if (type == "Increase" && cost <= 0)
                throw ValidationException.ForField("details", $"Line {lineNo}: enter the unit cost of the stock added.");
            diff = type == "Increase" ? qty : -qty;
            onHand = 0;
            counted = 0;
        }
        return new StockAdjustmentLine
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            StockAdjustmentId = adjustmentId,
            ItemId = itemId,
            QuantityOnHand = onHand,
            QuantityCounted = counted,
            QuantityDifference = diff,
            UnitCost = cost,
            WarehouseLocationId = locationId,
            Notes = notes,
            CreatedAt = DateTime.UtcNow,
            IsActive = true
        };
    }

    public async Task<StockAdjustmentDto?> GetByIdAsync(Guid id, Guid tenantId)
    {
        var e = await _repository.GetByIdAsync(id, tenantId);
        return e == null ? null : Map(e);
    }

    public async Task<IEnumerable<StockAdjustmentDto>> GetAllAsync(Guid tenantId)
        => (await _repository.GetAllAsync(tenantId)).Select(Map);

    public async Task<IEnumerable<StockAdjustmentDto>> GetByItemAsync(Guid itemId, Guid tenantId)
        => (await _repository.GetByItemAsync(itemId, tenantId)).Select(Map);

    public async Task<IEnumerable<StockAdjustmentDto>> GetByWarehouseAsync(Guid warehouseId, Guid tenantId)
        => (await _repository.GetByWarehouseAsync(warehouseId, tenantId)).Select(Map);

    public async Task<IEnumerable<StockAdjustmentDto>> GetByDateRangeAsync(DateTime startDate, DateTime endDate, Guid tenantId)
        => (await _repository.GetByDateRangeAsync(tenantId, startDate, endDate)).Select(Map);

    public async Task<Guid> CreateAsync(CreateStockAdjustmentDto dto, Guid tenantId, Guid userId)
    {
        if (dto.WarehouseId == Guid.Empty) throw ValidationException.ForField("warehouseId", "Choose a warehouse.");
        if (dto.Details == null || dto.Details.Count == 0) throw ValidationException.ForField("details", "Add at least one line.");
        var type = NormalizeType(dto.AdjustmentType);

        var id = Guid.NewGuid();
        var entity = new StockAdjustment
        {
            Id = id,
            TenantId = tenantId,
            AdjustmentNumber = string.IsNullOrWhiteSpace(dto.AdjustmentNumber)
                ? $"ADJ-{DateTime.UtcNow:yyyyMMddHHmmss}"
                : dto.AdjustmentNumber.Trim(),
            AdjustmentDate = dto.AdjustmentDate == default ? DateTime.UtcNow.Date : dto.AdjustmentDate,
            WarehouseId = dto.WarehouseId,
            AdjustmentType = type,
            Status = "Draft",
            Reference = dto.Reference,
            Notes = dto.Notes,
            CreatedBy = userId.ToString(),
            CreatedAt = DateTime.UtcNow,
            Lines = dto.Details.Select((d, i) => BuildLine(type, tenantId, id, d.ItemId, d.QuantityOnHand, d.QuantityCounted,
                d.Quantity, d.UnitCost, d.WarehouseLocationId, d.Notes, i + 1)).ToList()
        };

        return await _repository.CreateAsync(entity);
    }

    public async Task<bool> UpdateAsync(UpdateStockAdjustmentDto dto, Guid tenantId, Guid userId)
    {
        var entity = await _repository.GetByIdAsync(dto.Id, tenantId);
        if (entity == null) return false;
        if (!string.Equals(entity.Status, "Draft", StringComparison.OrdinalIgnoreCase))
            throw new ValidationException($"Adjustment {entity.AdjustmentNumber} is {entity.Status}; only a Draft can be edited.");
        if (dto.Details == null || dto.Details.Count == 0) throw ValidationException.ForField("details", "Add at least one line.");
        var type = NormalizeType(string.IsNullOrWhiteSpace(dto.AdjustmentType) ? entity.AdjustmentType : dto.AdjustmentType);
        var lines = dto.Details.Select((d, i) => BuildLine(type, tenantId, entity.Id, d.ItemId, d.QuantityOnHand, d.QuantityCounted,
            d.Quantity, d.UnitCost, d.WarehouseLocationId, d.Notes, i + 1)).ToList();

        entity.AdjustmentNumber = string.IsNullOrWhiteSpace(dto.AdjustmentNumber)
            ? entity.AdjustmentNumber
            : dto.AdjustmentNumber.Trim();
        entity.AdjustmentDate = dto.AdjustmentDate == default ? entity.AdjustmentDate : dto.AdjustmentDate;
        entity.WarehouseId = dto.WarehouseId == Guid.Empty ? entity.WarehouseId : dto.WarehouseId;
        entity.AdjustmentType = type;
        entity.Reference = dto.Reference;
        entity.Notes = dto.Notes;
        entity.UpdatedBy = userId.ToString();
        entity.UpdatedAt = DateTime.UtcNow;

        // Lines are replaced, never updated in place: re-using the old line ids made EF update rows it had
        // just deleted (409 on every edit, INV-004).
        entity.Lines.Clear();
        foreach (var l in lines) entity.Lines.Add(l);

        return await _repository.UpdateAsync(entity);
    }

    public async Task<bool> DeleteAsync(Guid id, Guid tenantId)
    {
        var entity = await _repository.GetByIdAsync(id, tenantId);
        if (entity == null) return false;
        if (!string.Equals(entity.Status, "Draft", StringComparison.OrdinalIgnoreCase))
            return false;
        return await _repository.DeleteAsync(id, tenantId);
    }

    /// <summary>
    /// Posts the adjustment: moves stock and writes the stock ledger (tagged with the adjustment number), then
    /// posts Dr Inventory / Cr Stock adjustments for stock added, or the reverse for stock removed, all in one
    /// transaction. A Count is measured against the stock on hand when posted. Stock never goes negative.
    /// </summary>
    public Task<bool> PostAsync(Guid id, Guid tenantId, Guid userId) =>
        LedgerTransaction.RunAsync(_db, () => PostCoreAsync(id, tenantId, userId), ok => ok);

    private async Task<bool> PostCoreAsync(Guid id, Guid tenantId, Guid userId)
    {
        var entity = await _repository.GetByIdAsync(id, tenantId);
        if (entity == null) return false;
        if (!DocumentWorkflow.CanTransition(entity.Status, "Posted", Transitions))
            throw new ValidationException($"Adjustment {entity.AdjustmentNumber} is {entity.Status}; only a Draft can be posted.");
        if (entity.Lines.Count == 0) throw new ValidationException("The adjustment has no lines.");

        if (await _stock.IsBinRequiredAsync()
            && entity.Lines.Any(l => !l.WarehouseLocationId.HasValue || l.WarehouseLocationId == Guid.Empty))
            throw new ValidationException("Bins are required: choose a bin on every line.");

        var type = NormalizeType(entity.AdjustmentType);
        if (_db != null)
        {
            foreach (var line in entity.Lines)
            {
                var onHand = await _db.StockBalances.AsNoTracking()
                    .Where(b => b.TenantId == tenantId && b.ItemId == line.ItemId && b.WarehouseId == entity.WarehouseId)
                    .SumAsync(b => (decimal?)b.CurrentQuantity) ?? 0m;
                if (IsCount(type))
                {
                    line.QuantityOnHand = onHand;
                    line.QuantityDifference = line.QuantityCounted - onHand;
                }
                if (onHand + line.QuantityDifference < 0)
                {
                    var item = await _db.Items.AsNoTracking().Where(i => i.Id == line.ItemId).Select(i => i.ItemName).FirstOrDefaultAsync() ?? "An item";
                    throw new ValidationException(
                        $"Not enough stock for {item}: removing {-line.QuantityDifference:0.##}, {onHand:0.##} on hand. Stock can't go negative.");
                }
            }
        }

        var reference = $"StockAdjustment {entity.AdjustmentNumber}";
        var stockDto = new StockAdjustmentDto
        {
            TenantId = tenantId,
            WarehouseId = entity.WarehouseId,
            Reference = reference,
            CreatedBy = userId.ToString(),
            UpdatedBy = userId.ToString(),
            Details = entity.Lines.Where(l => l.QuantityDifference != 0).Select(l => new StockAdjustmentDetailDto
            {
                ItemId = l.ItemId,
                QuantityOnHand = l.QuantityOnHand,
                QuantityCounted = l.QuantityCounted,
                QuantityDifference = l.QuantityDifference,
                UnitCost = l.UnitCost,
                WarehouseLocationId = l.WarehouseLocationId
            }).ToList()
        };

        if (stockDto.Details.Count > 0 && !await _stock.AdjustStockAsync(stockDto)) return false;

        if (_posting != null && _db != null && stockDto.Details.Count > 0)
        {
            await _db.SaveChangesAsync();
            var rows = await _db.StockLedgers.AsNoTracking()
                .Where(r => r.TenantId == tenantId && r.ReferenceDocType == reference)
                .Select(r => new { r.QuantityIn, r.TotalValue }).ToListAsync();
            var value = rows.Sum(r => r.QuantityIn > 0 ? r.TotalValue : -r.TotalValue);
            var date = entity.AdjustmentDate == default ? DateTime.UtcNow.Date : entity.AdjustmentDate.Date;
            await _posting.PostStockAdjustmentAsync(entity.Id, entity.AdjustmentNumber, date, value, tenantId, userId);
        }

        entity.Status = "Posted";
        entity.PostedBy = userId.ToString();
        entity.PostedAt = DateTime.UtcNow;
        entity.UpdatedBy = userId.ToString();
        entity.UpdatedAt = DateTime.UtcNow;
        return await _repository.UpdateAsync(entity);
    }

    public async Task<bool> CancelAsync(Guid id, Guid tenantId, Guid userId)
    {
        var entity = await _repository.GetByIdAsync(id, tenantId);
        if (entity == null) return false;
        if (!DocumentWorkflow.CanTransition(entity.Status, "Cancelled", Transitions)) return false;
        entity.Status = "Cancelled";
        entity.UpdatedBy = userId.ToString();
        entity.UpdatedAt = DateTime.UtcNow;
        return await _repository.UpdateAsync(entity);
    }

    private static StockAdjustmentDto Map(StockAdjustment e) => new()
    {
        Id = e.Id,
        TenantId = e.TenantId,
        AdjustmentNumber = e.AdjustmentNumber,
        AdjustmentDate = e.AdjustmentDate,
        WarehouseId = e.WarehouseId,
        WarehouseName = e.Warehouse?.WarehouseName ?? e.Warehouse?.Name,
        AdjustmentType = e.AdjustmentType,
        Status = e.Status,
        Reference = e.Reference,
        Notes = e.Notes,
        CreatedAt = e.CreatedAt,
        UpdatedAt = e.UpdatedAt,
        CreatedBy = e.CreatedBy,
        UpdatedBy = e.UpdatedBy,
        Details = e.Lines.Select(l => new StockAdjustmentDetailDto
        {
            Id = l.Id,
            StockAdjustmentId = l.StockAdjustmentId,
            ItemId = l.ItemId,
            ItemName = l.Item?.ItemName,
            QuantityOnHand = l.QuantityOnHand,
            QuantityCounted = l.QuantityCounted,
            QuantityDifference = l.QuantityDifference,
            Quantity = Math.Abs(l.QuantityDifference),
            UnitCost = l.UnitCost,
            WarehouseLocationId = l.WarehouseLocationId,
            Notes = l.Notes
        }).ToList()
    };
}
