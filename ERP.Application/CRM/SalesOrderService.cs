using ERP.Application.Common;
using ERP.Application.Interfaces.CRM;
using ERP.Application.Interfaces.Finance;
using ERP.Application.Interfaces.Inventory;
using ERP.Application.SCM.Interfaces;
using ERP.Domain.CRM;
using ERP.Infrastructure.Interfaces.CRM;
using ERP.Infrastructure.Numbering;
using ERP.Shared.DTOs.CRM;
using ERP.Shared.DTOs.Finance;
using ERP.Shared.DTOs.Inventory;
using Microsoft.EntityFrameworkCore;
using IStockService = ERP.Application.Interfaces.IStockService;

namespace ERP.Application.CRM;

public class SalesOrderService : ISalesOrderService
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyCollection<string>> Transitions =
        new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Draft"] = new[] { "Approved", "Cancelled" },
            ["Approved"] = new[] { "Shipped", "Cancelled" },
            ["Shipped"] = new[] { "Invoiced" },
            ["Invoiced"] = Array.Empty<string>(),
            ["Cancelled"] = Array.Empty<string>()
        };

    private readonly IDocumentNumberService _numbers;
    private readonly ISalesOrderRepository _repository;
    private readonly ISalesOrderLineRepository _lineRepository;
    private readonly IInvoiceService _invoiceService;
    private readonly IStockService _stockService;
    private readonly IStockReservationService _reservations;
    private readonly IItemKitService _kits;
    private readonly IItemService _items;
    private readonly ERP.Infrastructure.Database.ERPDbContext? _db;

    public SalesOrderService(
        ISalesOrderRepository repository,
        ISalesOrderLineRepository lineRepository,
        IInvoiceService invoiceService,
        IDocumentNumberService numbers,
        IStockService stockService,
        IStockReservationService reservations,
        IItemKitService kits,
        IItemService items,
        ERP.Infrastructure.Database.ERPDbContext? db = null)
    {
        _db = db;
        _repository = repository;
        _lineRepository = lineRepository;
        _invoiceService = invoiceService;
        _numbers = numbers;
        _stockService = stockService;
        _reservations = reservations;
        _kits = kits;
        _items = items;
    }

    public async Task<SalesOrderDto?> GetByIdAsync(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return null;
        var entity = await _repository.GetByIdAsync(id, tenantId);
        return entity != null ? MapToDto(entity) : null;
    }

    public async Task<IEnumerable<SalesOrderDto>> GetAllAsync(Guid tenantId)
    {
        if (tenantId == Guid.Empty) return [];
        var entities = await _repository.GetAllAsync(tenantId);
        return entities.Select(MapToDto);
    }

    public async Task<Guid> CreateAsync(CreateSalesOrderDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) return Guid.Empty;
        // CRM-003: an order made from a quote needs the quote Accepted (same rule as Convert).
        if (dto.QuoteId is { } quoteId && quoteId != Guid.Empty && _db != null)
        {
            var quote = await _db.Quotes.AsNoTracking()
                .Where(q => q.Id == quoteId && q.TenantId == tenantId)
                .Select(q => new { q.QuoteNumber, q.Status }).FirstOrDefaultAsync()
                ?? throw new ERP.Shared.Exceptions.ValidationException("The quote for this sales order wasn't found.");
            if (!string.Equals(quote.Status, "Accepted", StringComparison.OrdinalIgnoreCase))
                throw new ERP.Shared.Exceptions.ValidationException(
                    $"Quote {quote.QuoteNumber} is {quote.Status}. Mark it Accepted before creating a sales order from it.");
        }
        var entity = MapToEntity(dto);
        entity.TenantId = tenantId;
        // ERP-FIX-5: always start Draft
        entity.Status = "Draft";
        entity.CreatedBy = userId != Guid.Empty ? userId.ToString() : dto.CreatedBy;
        if (string.IsNullOrWhiteSpace(entity.OrderNumber))
        {
            entity.OrderNumber = await _numbers.NextAsync("crm.salesOrder");
            entity.SalesOrderNumber = entity.OrderNumber;
        }

        ApplyLineTotals(entity, dto.SalesOrderLines);
        var orderId = await _repository.CreateAsync(entity);
        await SaveLinesAsync(orderId, tenantId, dto.SalesOrderLines);
        return orderId;
    }

    public async Task<bool> UpdateAsync(UpdateSalesOrderDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) return false;
        var entity = await _repository.GetByIdAsync(dto.Id, tenantId);
        if (entity == null) return false;
        if (!string.Equals(DocumentWorkflow.Normalize(entity.Status), "Draft", StringComparison.OrdinalIgnoreCase))
            return false;

        var previousStatus = entity.Status;
        MapToEntity(dto, entity);
        // ERP-FIX-5: status only via approve/reject/ship/invoice
        entity.Status = previousStatus;
        entity.UpdatedBy = userId != Guid.Empty ? userId.ToString() : dto.UpdatedBy;
        ApplyLineTotals(entity, dto.SalesOrderLines);
        await _lineRepository.DeleteBySalesOrderIdAsync(entity.Id, tenantId);
        await SaveLinesAsync(entity.Id, tenantId, dto.SalesOrderLines);
        return await _repository.UpdateAsync(entity);
    }

    public async Task<bool> DeleteAsync(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return false;
        var entity = await _repository.GetByIdAsync(id, tenantId);
        if (entity == null) return false;
        if (!string.Equals(DocumentWorkflow.Normalize(entity.Status), "Draft", StringComparison.OrdinalIgnoreCase))
            return false;

        await _lineRepository.DeleteBySalesOrderIdAsync(id, tenantId);
        return await _repository.DeleteAsync(id, tenantId);
    }

    public async Task<IEnumerable<SalesOrderDto>> GetByCustomerAsync(Guid customerId, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return [];
        var entities = await _repository.GetByCustomerAsync(customerId, tenantId);
        return entities.Select(MapToDto);
    }

    public async Task<IEnumerable<SalesOrderDto>> GetByStatusAsync(string status, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return [];
        var entities = await _repository.GetByStatusAsync(status, tenantId);
        return entities.Select(MapToDto);
    }

    public async Task<IEnumerable<SalesOrderDto>> GetByDateRangeAsync(DateTime startDate, DateTime endDate, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return [];
        var entities = await _repository.GetByDateRangeAsync(startDate, endDate, tenantId);
        return entities.Select(MapToDto);
    }

    public async Task<bool> ApproveAsync(Guid id, Guid tenantId, Guid userId)
    {
        var entity = await GetScopedAsync(id, tenantId);
        if (entity == null) return false;
        if (!DocumentWorkflow.CanTransition(entity.Status, "Approved", Transitions))
            throw new ERP.Shared.Exceptions.ValidationException($"Sales order {entity.OrderNumber} is {entity.Status}; only a Draft order can be approved.");
        // ERP-FIX-6 / SAL-005: the user who created an order can't approve it.
        DocumentWorkflow.EnsureNotSameActor(entity.CreatedBy, userId, "sales order");

        var lines = entity.SalesOrderLines?.Count > 0
            ? entity.SalesOrderLines.ToList()
            : (await _lineRepository.GetBySalesOrderIdAsync(id, tenantId)).ToList();

        // Approval reserves whatever is on hand; it doesn't wait for stock. The no-negative-stock rule
        // is enforced when the goods are dispatched (SAL-004).
        var reservationLines = await CapToAvailableAsync(await BuildReservationLinesAsync(lines, tenantId, id) ?? [], tenantId);
        if (reservationLines.Count > 0)
        {
            await _reservations.CreateAsync(new CreateStockReservationDto
            {
                SalesOrderId = id,
                Notes = $"SO {entity.OrderNumber}",
                Lines = reservationLines
            }, tenantId, userId);
        }

        entity.Status = "Approved";
        entity.ApprovedDate = DateTime.UtcNow;
        entity.UpdatedBy = userId.ToString();
        entity.UpdatedAt = DateTime.UtcNow;
        return await _repository.UpdateAsync(entity);
    }

    public async Task<bool> RejectAsync(Guid id, Guid tenantId, Guid userId)
    {
        var entity = await GetScopedAsync(id, tenantId);
        if (entity == null) return false;
        if (!DocumentWorkflow.CanTransition(entity.Status, "Cancelled", Transitions))
            return false;

        foreach (var res in await _reservations.GetBySalesOrderAsync(id, tenantId))
        {
            if (!string.Equals(res.Status, "Active", StringComparison.OrdinalIgnoreCase))
                continue;
            await _reservations.CancelAsync(res.Id, tenantId, userId);
        }

        entity.Status = "Cancelled";
        entity.UpdatedBy = userId.ToString();
        entity.UpdatedAt = DateTime.UtcNow;
        return await _repository.UpdateAsync(entity);
    }

    public async Task<bool> ShipAsync(Guid id, Guid tenantId, Guid userId)
    {
        var entity = await GetScopedAsync(id, tenantId);
        if (entity == null) return false;
        if (!DocumentWorkflow.CanTransition(entity.Status, "Shipped", Transitions))
            return false;

        var lines = entity.SalesOrderLines?.Count > 0
            ? entity.SalesOrderLines
            : (await _lineRepository.GetBySalesOrderIdAsync(id, tenantId)).ToList();

        var stockLines = await ExpandKitStockLinesAsync(
            lines
                .Where(l => l.ItemId.HasValue && l.ItemId != Guid.Empty && l.Quantity > 0)
                .Select(l => (l.ItemId!.Value, l.Quantity)),
            tenantId);

        // Release holds first so Available includes this order's soft allocation, then issue.
        // If issue fails, recreate an Active reservation so ATP stays honest.
        var activeReservations = (await _reservations.GetBySalesOrderAsync(id, tenantId))
            .Where(r => string.Equals(r.Status, "Active", StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var res in activeReservations)
            await _reservations.ReleaseAsync(res.Id, tenantId, userId);

        if (stockLines.Count > 0)
        {
            var issued = await _stockService.IssueStockAnyWarehouseAsync(
                entity.TenantId, stockLines, userId.ToString());
            if (!issued)
            {
                var rebuild = await BuildReservationLinesAsync(lines, tenantId, id);
                if (rebuild is { Count: > 0 })
                {
                    await _reservations.CreateAsync(new CreateStockReservationDto
                    {
                        SalesOrderId = id,
                        Notes = $"SO {entity.OrderNumber} (re-hold after failed ship)",
                        Lines = rebuild
                    }, tenantId, userId);
                }
                return false;
            }
        }

        entity.Status = "Shipped";
        entity.ShippedDate = DateTime.UtcNow;
        entity.UpdatedBy = userId.ToString();
        entity.UpdatedAt = DateTime.UtcNow;
        return await _repository.UpdateAsync(entity);
    }

    private async Task<List<CreateStockReservationLineDto>?> BuildReservationLinesAsync(
        IEnumerable<SalesOrderLine> lines, Guid tenantId, Guid salesOrderId)
    {
        var result = new List<CreateStockReservationLineDto>();
        foreach (var line in lines.Where(l => l.ItemId.HasValue && l.ItemId != Guid.Empty && l.Quantity > 0))
        {
            var exploded = await ExpandKitStockLinesAsync([(line.ItemId!.Value, line.Quantity)], tenantId);
            foreach (var (itemId, qty) in exploded)
            {
                var warehouseId = await ResolveWarehouseAsync(itemId, tenantId);
                if (warehouseId == Guid.Empty) return null;
                result.Add(new CreateStockReservationLineDto
                {
                    SalesOrderId = salesOrderId,
                    ItemId = itemId,
                    WarehouseId = warehouseId,
                    Quantity = qty
                });
            }
        }
        return result;
    }

    private async Task<List<(Guid ItemId, decimal Quantity)>> ExpandKitStockLinesAsync(
        IEnumerable<(Guid ItemId, decimal Quantity)> lines, Guid tenantId)
    {
        var result = new List<(Guid ItemId, decimal Quantity)>();
        foreach (var (itemId, qty) in lines)
        {
            var kit = await _kits.GetByKitItemIdAsync(itemId, tenantId);
            if (kit?.Components is { Count: > 0 })
            {
                foreach (var c in kit.Components.Where(c => c.ComponentItemId != Guid.Empty && c.Quantity > 0))
                    result.Add((c.ComponentItemId, qty * c.Quantity));
            }
            else
            {
                result.Add((itemId, qty));
            }
        }
        return result;
    }

    private async Task<List<CreateStockReservationLineDto>> CapToAvailableAsync(List<CreateStockReservationLineDto> lines, Guid tenantId)
    {
        var result = new List<CreateStockReservationLineDto>();
        foreach (var g in lines.GroupBy(l => (l.ItemId, l.WarehouseId)))
        {
            var balance = await _stockService.GetByItemAndWarehouseAsync(g.Key.ItemId, g.Key.WarehouseId, tenantId);
            var qty = Math.Min(g.Sum(l => l.Quantity), Math.Max(0, balance?.QuantityAvailable ?? 0));
            if (qty <= 0) continue;
            var first = g.First();
            first.Quantity = qty;
            result.Add(first);
        }
        return result;
    }

    private async Task<Guid> ResolveWarehouseAsync(Guid itemId, Guid tenantId)
    {
        var item = await _items.GetByIdAsync(itemId, tenantId);
        if (item?.DefaultWarehouseId is { } def && def != Guid.Empty)
            return def;

        var balances = (await _stockService.GetByItemAsync(itemId, tenantId))
            .Where(b => b.QuantityOnHand > 0 || b.QuantityAvailable > 0)
            .OrderByDescending(b => b.QuantityAvailable)
            .ToList();
        if (balances.Count > 0)
            return balances[0].WarehouseId;

        return Guid.Empty;
    }

    public async Task<bool> InvoiceAsync(Guid id, Guid tenantId, Guid userId)
    {
        var entity = await GetScopedAsync(id, tenantId);
        if (entity == null) return false;

        if (string.Equals(DocumentWorkflow.Normalize(entity.Status), "Invoiced", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!DocumentWorkflow.CanTransition(entity.Status, "Invoiced", Transitions))
            return false;

        if (entity.CustomerId == null || entity.CustomerId == Guid.Empty)
            return false;

        var invoiceDto = new InvoiceCreateDto
        {
            CustomerId = entity.CustomerId.Value,
            InvoiceNumber = $"INV-{entity.OrderNumber ?? entity.Id.ToString("N")[..8]}",
            InvoiceDate = DateTime.UtcNow,
            DueDate = DateTime.UtcNow.AddDays(30),
            CurrencyCode = "USD",
            SubTotal = entity.SubTotal,
            TaxAmount = entity.TaxAmount,
            TotalAmount = entity.TotalAmount,
            Status = "Draft",
            SalesOrderId = entity.Id
        };

        await _invoiceService.AddInvoiceAsync(invoiceDto, entity.TenantId, userId);

        entity.Status = "Invoiced";
        entity.InvoicedDate = DateTime.UtcNow;
        entity.UpdatedBy = userId.ToString();
        entity.UpdatedAt = DateTime.UtcNow;
        return await _repository.UpdateAsync(entity);
    }

    private async Task<SalesOrder?> GetScopedAsync(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return null;
        return await _repository.GetByIdAsync(id, tenantId);
    }

    private async Task SaveLinesAsync(Guid salesOrderId, Guid tenantId, IEnumerable<CreateSalesOrderLineDto> lines)
    {
        foreach (var lineDto in lines)
        {
            var line = CrmLineMapper.ToEntity(lineDto, salesOrderId, tenantId);
            await _lineRepository.CreateAsync(line);
        }
    }

    private static void ApplyLineTotals(SalesOrder entity, IEnumerable<CreateSalesOrderLineDto> lines)
    {
        var lineList = lines.ToList();
        if (lineList.Count == 0) return;

        var totals = CrmLineCalculator.CalculateTotals(lineList.Select(l =>
        (
            CrmLineCalculator.CalculateLineTotal(l.Quantity, l.UnitPrice, l.DiscountPercent ?? 0),
            l.Tax1Rate ?? l.TaxRate ?? 0,
            l.Tax2Rate ?? 0
        )));

        entity.SubTotal = totals.SubTotal;
        entity.Tax1Amount = totals.Tax1Amount;
        entity.Tax2Amount = totals.Tax2Amount;
        entity.TaxAmount = totals.TaxAmount;
        entity.TotalAmount = CrmLineCalculator.ApplyDocumentTotal(
            totals.TotalAmount, entity.Freight, entity.Overhead, entity.DiscountType, entity.DiscountAmount);
    }

    private static SalesOrderDto MapToDto(SalesOrder entity) => new()
    {
        Id = entity.Id,
        TenantId = entity.TenantId,
        CompanyId = entity.CompanyId,
        OrderNumber = entity.OrderNumber,
        SalesOrderNumber = entity.SalesOrderNumber,
        CustomerId = entity.CustomerId,
        QuoteId = entity.QuoteId,
        CustomerName = entity.Customer?.CompanyName ?? string.Empty,
        OrderDate = entity.OrderDate,
        RequiredDate = entity.RequiredDate,
        Status = entity.Status,
        SubTotal = entity.SubTotal,
        Tax1Amount = entity.Tax1Amount,
        Tax2Amount = entity.Tax2Amount,
        TaxAmount = entity.TaxAmount,
        TotalAmount = entity.TotalAmount,
        Currency = entity.Currency,
        Notes = entity.Notes,
        Terms = entity.Terms,
        ApprovedDate = entity.ApprovedDate,
        ShippedDate = entity.ShippedDate,
        InvoicedDate = entity.InvoicedDate,
        CreatedAt = entity.CreatedAt,
        UpdatedAt = entity.UpdatedAt,
        CreatedBy = entity.CreatedBy,
        UpdatedBy = entity.UpdatedBy,
        IsActive = entity.IsActive,
        ReferenceNo = entity.ReferenceNo,
        ReferenceDate = entity.ReferenceDate,
        CreditDays = entity.CreditDays,
        PaymentMode = entity.PaymentMode,
        PaymentTermId = entity.PaymentTermId,
        Freight = entity.Freight,
        Overhead = entity.Overhead,
        DiscountType = entity.DiscountType,
        DiscountAmount = entity.DiscountAmount,
        SalesOrderLines = entity.SalesOrderLines.Select(CrmLineMapper.ToDto).ToList()
    };

    private static SalesOrder MapToEntity(CreateSalesOrderDto dto) => new()
    {
        TenantId = dto.TenantId,
        CompanyId = dto.CompanyId,
        OrderNumber = dto.OrderNumber,
        SalesOrderNumber = string.IsNullOrWhiteSpace(dto.SalesOrderNumber) ? dto.OrderNumber : dto.SalesOrderNumber,
        CustomerId = dto.CustomerId,
        QuoteId = dto.QuoteId,
        OrderDate = dto.OrderDate,
        RequiredDate = dto.RequiredDate,
        Status = "Draft",
        SubTotal = dto.SubTotal,
        TaxAmount = dto.TaxAmount,
        TotalAmount = dto.TotalAmount,
        Currency = dto.Currency,
        Notes = dto.Notes,
        Terms = dto.Terms,
        ReferenceNo = dto.ReferenceNo,
        ReferenceDate = dto.ReferenceDate,
        CreditDays = dto.CreditDays,
        PaymentMode = dto.PaymentMode,
        PaymentTermId = dto.PaymentTermId,
        Freight = dto.Freight,
        Overhead = dto.Overhead,
        DiscountType = dto.DiscountType,
        DiscountAmount = dto.DiscountAmount,
        CreatedBy = dto.CreatedBy
    };

    private static void MapToEntity(UpdateSalesOrderDto dto, SalesOrder entity)
    {
        if (dto.CustomerId.HasValue) entity.CustomerId = dto.CustomerId;
        if (dto.QuoteId.HasValue) entity.QuoteId = dto.QuoteId;
        if (dto.OrderDate.HasValue) entity.OrderDate = dto.OrderDate.Value;
        if (dto.RequiredDate.HasValue) entity.RequiredDate = dto.RequiredDate;
        if (dto.SubTotal.HasValue) entity.SubTotal = dto.SubTotal.Value;
        if (dto.TaxAmount.HasValue) entity.TaxAmount = dto.TaxAmount.Value;
        if (dto.TotalAmount.HasValue) entity.TotalAmount = dto.TotalAmount.Value;
        if (!string.IsNullOrEmpty(dto.Currency)) entity.Currency = dto.Currency;
        entity.Notes = dto.Notes ?? entity.Notes;
        entity.Terms = dto.Terms ?? entity.Terms;
        entity.ReferenceNo = dto.ReferenceNo ?? entity.ReferenceNo;
        entity.ReferenceDate = dto.ReferenceDate ?? entity.ReferenceDate;
        if (dto.CreditDays.HasValue) entity.CreditDays = dto.CreditDays.Value;
        entity.PaymentMode = dto.PaymentMode ?? entity.PaymentMode;
        entity.PaymentTermId = dto.PaymentTermId ?? entity.PaymentTermId;
        if (dto.Freight.HasValue) entity.Freight = dto.Freight.Value;
        if (dto.Overhead.HasValue) entity.Overhead = dto.Overhead.Value;
        entity.DiscountType = dto.DiscountType ?? entity.DiscountType;
        if (dto.DiscountAmount.HasValue) entity.DiscountAmount = dto.DiscountAmount.Value;
        entity.UpdatedBy = dto.UpdatedBy;
        entity.UpdatedAt = DateTime.UtcNow;
    }
}
