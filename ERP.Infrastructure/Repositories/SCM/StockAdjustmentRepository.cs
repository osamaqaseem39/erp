using ERP.Domain.SCM;
using ERP.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace ERP.Infrastructure.Repositories.SCM;

public class StockAdjustmentRepository : IStockAdjustmentRepository
{
    private readonly ERPDbContext _db;

    public StockAdjustmentRepository(ERPDbContext db) => _db = db;

    public async Task<StockAdjustment?> GetByIdAsync(Guid id, Guid tenantId)
        => await _db.StockAdjustments
            .Include(a => a.Warehouse)
            .Include(a => a.Lines).ThenInclude(l => l.Item)
            .FirstOrDefaultAsync(a => a.Id == id && a.TenantId == tenantId);

    public async Task<IEnumerable<StockAdjustment>> GetAllAsync(Guid tenantId)
        => await _db.StockAdjustments.AsNoTracking()
            .Include(a => a.Warehouse)
            .Include(a => a.Lines)
            .Where(a => a.TenantId == tenantId)
            .OrderByDescending(a => a.AdjustmentDate)
            .ToListAsync();

    public async Task<IEnumerable<StockAdjustment>> GetByWarehouseAsync(Guid warehouseId, Guid tenantId)
        => await _db.StockAdjustments.AsNoTracking()
            .Include(a => a.Lines)
            .Where(a => a.TenantId == tenantId && a.WarehouseId == warehouseId)
            .OrderByDescending(a => a.AdjustmentDate)
            .ToListAsync();

    public async Task<IEnumerable<StockAdjustment>> GetByItemAsync(Guid itemId, Guid tenantId)
        => await _db.StockAdjustments.AsNoTracking()
            .Include(a => a.Lines)
            .Where(a => a.TenantId == tenantId && a.Lines.Any(l => l.ItemId == itemId))
            .OrderByDescending(a => a.AdjustmentDate)
            .ToListAsync();

    public async Task<IEnumerable<StockAdjustment>> GetByDateRangeAsync(Guid tenantId, DateTime start, DateTime end)
        => await _db.StockAdjustments.AsNoTracking()
            .Include(a => a.Lines)
            .Where(a => a.TenantId == tenantId && a.AdjustmentDate >= start && a.AdjustmentDate <= end)
            .OrderByDescending(a => a.AdjustmentDate)
            .ToListAsync();

    public async Task<Guid> CreateAsync(StockAdjustment entity)
    {
        _db.StockAdjustments.Add(entity);
        await _db.SaveChangesAsync();
        return entity.Id;
    }

    public async Task<bool> UpdateAsync(StockAdjustment entity)
    {
        // INV-004: replaced lines arrive with their id already set, which EF reads as "this row exists" and turns
        // into an UPDATE of a row that was never inserted (409 on every edit). Mark them Added before any change
        // detection runs; even _db.Entry() detects changes. A loaded (tracked) adjustment needs no Update().
        var auto = _db.ChangeTracker.AutoDetectChangesEnabled;
        _db.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            if (_db.Entry(entity).State == EntityState.Detached)
                _db.StockAdjustments.Update(entity);
            else
                foreach (var line in entity.Lines)
                    if (_db.Entry(line).State == EntityState.Detached) _db.Entry(line).State = EntityState.Added;
            _db.ChangeTracker.DetectChanges();
        }
        finally { _db.ChangeTracker.AutoDetectChangesEnabled = auto; }
        return await _db.SaveChangesAsync() > 0;
    }

    public async Task<bool> DeleteAsync(Guid id, Guid tenantId)
    {
        var entity = await _db.StockAdjustments
            .Include(a => a.Lines)
            .FirstOrDefaultAsync(a => a.Id == id && a.TenantId == tenantId);
        if (entity == null) return false;
        if (!string.Equals(entity.Status, "Draft", StringComparison.OrdinalIgnoreCase)) return false;
        _db.StockAdjustmentLines.RemoveRange(entity.Lines);
        _db.StockAdjustments.Remove(entity);
        return await _db.SaveChangesAsync() > 0;
    }
}
