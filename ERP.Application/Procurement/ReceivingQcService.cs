using ERP.Application.Core.Settings;
using ERP.Domain.Procurement;
using ERP.Infrastructure.Database;
using ERP.Infrastructure.Numbering;
using ERP.Shared.DTOs.Procurement;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Procurement;

/// <summary>
/// Receiving &amp; incoming QC: inward gate pass -> supply arrival against PO -> quarantine ->
/// chemical/packaging inspection -> QA release, which raises a draft GRN for the approved quantity.
/// With setting procurement.incomingQcGate on, only such GRNs can be posted
/// (control principle: no stock release before QC disposition and GRN).
/// </summary>
public interface IReceivingQcService
{
    Task<IReadOnlyList<InwardGatePassDto>> GetGatePassesAsync(Guid tenantId);
    Task<InwardGatePassDto> GetGatePassAsync(Guid id, Guid tenantId);
    Task<InwardGatePassDto> CreateGatePassAsync(SaveInwardGatePassDto dto, Guid tenantId, Guid userId);
    Task<InwardGatePassDto> UpdateGatePassAsync(Guid id, SaveInwardGatePassDto dto, Guid tenantId, Guid userId);
    Task DeleteGatePassAsync(Guid id, Guid tenantId);
    Task<InwardGatePassDto> RecordArrivalAsync(Guid id, RecordArrivalDto dto, Guid tenantId, Guid userId);
    Task<IReadOnlyList<QuarantineReceiptDto>> SendToQuarantineAsync(Guid id, SendToQuarantineDto dto, Guid tenantId, Guid userId);

    Task<IReadOnlyList<QuarantineReceiptDto>> GetQuarantineReceiptsAsync(Guid tenantId, string? status);
    Task<QuarantineReceiptDto> GetQuarantineReceiptAsync(Guid id, Guid tenantId);
    Task<QuarantineReceiptDto> ReleaseAsync(Guid id, ReleaseQuarantineDto dto, Guid tenantId, Guid userId);

    Task<IReadOnlyList<QcParameterDto>> GetQcParametersAsync(Guid tenantId, string? materialType);
    Task<QcParameterDto> CreateQcParameterAsync(SaveQcParameterDto dto, Guid tenantId, Guid userId);
    Task<QcParameterDto> UpdateQcParameterAsync(Guid id, SaveQcParameterDto dto, Guid tenantId, Guid userId);
    Task DeleteQcParameterAsync(Guid id, Guid tenantId);
    /// <summary>Adds the standard packaging and chemical parameters the tenant doesn't have yet. Returns how many were added.</summary>
    Task<int> SeedQcParametersAsync(Guid tenantId, Guid userId);

    Task<IReadOnlyList<IncomingInspectionDto>> GetInspectionsAsync(Guid tenantId);
    Task<IncomingInspectionDto> GetInspectionAsync(Guid id, Guid tenantId);
    Task<IncomingInspectionDto> CreateInspectionAsync(CreateIncomingInspectionDto dto, Guid tenantId, Guid userId);
    Task<IncomingInspectionDto> UpdateInspectionAsync(Guid id, UpdateIncomingInspectionDto dto, Guid tenantId, Guid userId);
    Task<IncomingInspectionDto> DecideInspectionAsync(Guid id, InspectionDecisionDto dto, Guid tenantId, Guid userId);

    Task<IReadOnlyList<WarehousePutawayDto>> GetPutawaysAsync(Guid tenantId, string? status);
    Task<WarehousePutawayDto> GetPutawayAsync(Guid id, Guid tenantId);
    Task<WarehousePutawayDto> CreatePutawayAsync(CreateWarehousePutawayDto dto, Guid tenantId, Guid userId);
    Task<WarehousePutawayDto> ConfirmPutawayAsync(Guid id, ConfirmPutawayDto dto, Guid tenantId, Guid userId);

    /// <summary>Throws when the QC gate is on and the GRN was not raised by QA release.</summary>
    Task EnsureGrnMayPostAsync(GoodsReceiptNote grn);
}

public sealed class ReceivingQcService : IReceivingQcService
{
    private static readonly string[] Categories = ["Chemical", "Packaging", "Other"];

    private readonly ERPDbContext _db;
    private readonly ICoreSettingsService _settings;

    public ReceivingQcService(ERPDbContext db, ICoreSettingsService settings)
    {
        _db = db;
        _settings = settings;
    }

    // ================= gate pass =================

    public async Task<IReadOnlyList<InwardGatePassDto>> GetGatePassesAsync(Guid tenantId)
    {
        var passes = await _db.InwardGatePasses.AsNoTracking().Include(g => g.Lines)
            .Where(g => g.TenantId == tenantId).OrderByDescending(g => g.GateInAt).ToListAsync();
        var names = await LookupsAsync(tenantId, passes.Select(p => p.PurchaseOrderId), passes.Select(p => p.VendorId),
            passes.SelectMany(p => p.Lines).Select(l => l.ItemId));
        return passes.Select(p => ToDto(p, names)).ToList();
    }

    public async Task<InwardGatePassDto> GetGatePassAsync(Guid id, Guid tenantId)
    {
        var pass = await LoadGatePassAsync(id, tenantId, tracking: false);
        var names = await LookupsAsync(tenantId, [pass.PurchaseOrderId], [pass.VendorId], pass.Lines.Select(l => l.ItemId));
        return ToDto(pass, names);
    }

    public async Task<InwardGatePassDto> CreateGatePassAsync(SaveInwardGatePassDto dto, Guid tenantId, Guid userId)
    {
        var po = await LoadPurchaseOrderAsync(dto.PurchaseOrderId, tenantId);
        RequireText(dto.VehicleNumber, "vehicleNumber", "Vehicle number is required.");
        RequireText(dto.DriverName, "driverName", "Driver name is required.");

        var gateInAt = dto.GateInAt ?? DateTime.UtcNow;
        var pass = new InwardGatePass
        {
            TenantId = tenantId,
            GatePassNumber = await DocumentNumberService.NextForTenantAsync(_db, tenantId, "procurement.gatePass", gateInAt),
            PurchaseOrderId = po.Id,
            VendorId = po.VendorId,
            GateInAt = gateInAt,
            CreatedBy = userId.ToString(),
        };
        Apply(pass, dto);
        await SetLinesAsync(pass, dto.Lines, po, tenantId);
        _db.InwardGatePasses.Add(pass);
        await _db.SaveChangesAsync();
        return await GetGatePassAsync(pass.Id, tenantId);
    }

    public async Task<InwardGatePassDto> UpdateGatePassAsync(Guid id, SaveInwardGatePassDto dto, Guid tenantId, Guid userId)
    {
        var pass = await LoadGatePassAsync(id, tenantId, tracking: true);
        if (pass.Status != "GateIn")
            throw new ConflictException($"Gate pass {pass.GatePassNumber} is {pass.Status}; only passes at the gate can be edited.");
        RequireText(dto.VehicleNumber, "vehicleNumber", "Vehicle number is required.");
        RequireText(dto.DriverName, "driverName", "Driver name is required.");
        Apply(pass, dto);
        if (dto.GateInAt.HasValue) pass.GateInAt = dto.GateInAt.Value;
        if (dto.Lines != null)
        {
            var po = await LoadPurchaseOrderAsync(pass.PurchaseOrderId ?? Guid.Empty, tenantId);
            _db.InwardGatePassLines.RemoveRange(pass.Lines);
            pass.Lines.Clear();
            await SetLinesAsync(pass, dto.Lines, po, tenantId);
            _db.InwardGatePassLines.AddRange(pass.Lines); // parent is tracked: new rows must be marked Added
        }
        pass.UpdatedAt = DateTime.UtcNow;
        pass.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return await GetGatePassAsync(id, tenantId);
    }

    public async Task DeleteGatePassAsync(Guid id, Guid tenantId)
    {
        var pass = await LoadGatePassAsync(id, tenantId, tracking: true);
        if (pass.Status is not ("GateIn" or "Refused"))
            throw new ConflictException($"Gate pass {pass.GatePassNumber} is {pass.Status} and can no longer be deleted.");
        _db.InwardGatePasses.Remove(pass);
        await _db.SaveChangesAsync();
    }

    public async Task<InwardGatePassDto> RecordArrivalAsync(Guid id, RecordArrivalDto dto, Guid tenantId, Guid userId)
    {
        var pass = await LoadGatePassAsync(id, tenantId, tracking: true);
        if (pass.Status != "GateIn")
            throw new ConflictException($"Gate pass {pass.GatePassNumber} is {pass.Status}; arrival can only be recorded once, after gate-in.");
        foreach (var input in dto.Lines ?? [])
        {
            var line = FindLine(pass, input.LineId, input.ItemId)
                ?? throw ValidationException.ForField("lines", "A line does not belong to this gate pass.");
            if (input.DeliveredQty < 0) throw ValidationException.ForField("lines", "Delivered quantity cannot be negative.");
            line.DeliveredQty = input.DeliveredQty;
            line.InitialCondition = input.InitialCondition ?? line.InitialCondition;
        }
        foreach (var line in pass.Lines)
        {
            line.ShortQty = Math.Max(0, line.PoQty - line.DeliveredQty);
            line.ExcessQty = Math.Max(0, line.DeliveredQty - line.PoQty);
        }
        if (pass.Lines.All(l => l.DeliveredQty <= 0))
            throw ValidationException.ForField("lines", "Enter the delivered quantity for at least one line.");
        pass.ArrivedAt = dto.ArrivedAt ?? DateTime.UtcNow;
        pass.ReceivingOfficer = dto.ReceivingOfficer;
        pass.Status = "Arrived";
        pass.UpdatedAt = DateTime.UtcNow;
        pass.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return await GetGatePassAsync(id, tenantId);
    }

    public async Task<IReadOnlyList<QuarantineReceiptDto>> SendToQuarantineAsync(Guid id, SendToQuarantineDto dto, Guid tenantId, Guid userId)
    {
        var pass = await LoadGatePassAsync(id, tenantId, tracking: true);
        if (pass.Status != "Arrived")
            throw new ConflictException($"Gate pass {pass.GatePassNumber} is {pass.Status}; record the arrival first.");

        var created = new List<QuarantineReceipt>();
        var now = DateTime.UtcNow;
        foreach (var line in pass.Lines.Where(l => l.DeliveredQty > 0))
        {
            var input = dto.Lines?.FirstOrDefault(i => i.LineId == line.Id)
                ?? dto.Lines?.FirstOrDefault(i => i.LineId is null && i.ItemId == line.ItemId);
            var receipt = new QuarantineReceipt
            {
                TenantId = tenantId,
                QuarantineNumber = await DocumentNumberService.NextForTenantAsync(_db, tenantId, "procurement.quarantine", now),
                GatePassId = pass.Id,
                GatePassLineId = line.Id,
                PurchaseOrderId = pass.PurchaseOrderId,
                VendorId = pass.VendorId,
                ItemId = line.ItemId,
                MaterialCategory = line.MaterialCategory,
                ReceivedQty = line.DeliveredQty,
                Uom = line.Uom,
                QuarantineLocation = dto.QuarantineLocation,
                QuarantineDate = now,
                Storekeeper = dto.Storekeeper,
                BatchLotNumber = input?.BatchLotNumber,
                ExpiryRetestDate = input?.ExpiryRetestDate,
                LabelTagNumber = input?.LabelTagNumber,
                Status = "Quarantined",
                CreatedBy = userId.ToString(),
            };
            _db.QuarantineReceipts.Add(receipt);
            created.Add(receipt);
        }
        pass.Status = "Quarantined";
        pass.UpdatedAt = now;
        pass.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();

        var names = await LookupsAsync(tenantId, [pass.PurchaseOrderId], [pass.VendorId], created.Select(c => c.ItemId));
        return created.Select(c => ToDto(c, names, pass.GatePassNumber, null)).ToList();
    }

    // ================= quarantine =================

    public async Task<IReadOnlyList<QuarantineReceiptDto>> GetQuarantineReceiptsAsync(Guid tenantId, string? status)
    {
        var query = _db.QuarantineReceipts.AsNoTracking().Where(q => q.TenantId == tenantId);
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(q => q.Status == status);
        var rows = await query.OrderByDescending(q => q.QuarantineDate).ToListAsync();
        return await ToDtosAsync(rows, tenantId);
    }

    public async Task<QuarantineReceiptDto> GetQuarantineReceiptAsync(Guid id, Guid tenantId)
    {
        var row = await _db.QuarantineReceipts.AsNoTracking().FirstOrDefaultAsync(q => q.Id == id && q.TenantId == tenantId)
            ?? throw new NotFoundException("Quarantine receipt not found.");
        return (await ToDtosAsync([row], tenantId))[0];
    }

    public async Task<QuarantineReceiptDto> ReleaseAsync(Guid id, ReleaseQuarantineDto dto, Guid tenantId, Guid userId)
    {
        var receipt = await _db.QuarantineReceipts.FirstOrDefaultAsync(q => q.Id == id && q.TenantId == tenantId)
            ?? throw new NotFoundException("Quarantine receipt not found.");
        if (receipt.Status != "Approved")
            throw new ConflictException($"{receipt.QuarantineNumber} is {receipt.Status}; only lots QC has approved can be released to the warehouse.");
        if (receipt.ApprovedQty <= 0)
            throw new ConflictException($"{receipt.QuarantineNumber} has no approved quantity to release.");
        if (receipt.PurchaseOrderId is not Guid poId)
            throw new ConflictException($"{receipt.QuarantineNumber} has no purchase order, so no GRN can be raised.");
        if (!await _db.Warehouses.AnyAsync(w => w.Id == dto.WarehouseId && w.TenantId == tenantId))
            throw ValidationException.ForField("warehouseId", "Choose the destination warehouse.");

        var po = await LoadPurchaseOrderAsync(poId, tenantId);
        var poLine = await _db.PurchaseOrderDetails.AsNoTracking()
            .FirstOrDefaultAsync(d => d.POId == poId && d.ItemId == receipt.ItemId);
        var unitPrice = poLine?.UnitPrice ?? 0m;
        var now = DateTime.UtcNow;

        var grn = new GoodsReceiptNote
        {
            TenantId = tenantId,
            CompanyId = po.CompanyId,
            POId = poId,
            VendorId = receipt.VendorId ?? po.VendorId,
            GRNNumber = $"GRN-{now:yyyyMMdd}-{Guid.NewGuid():N}"[..20].ToUpperInvariant(),
            ReceivedDate = now,
            WarehouseId = dto.WarehouseId,
            ReceivedByUserId = userId,
            Status = "Draft",
            Remarks = string.IsNullOrWhiteSpace(dto.Remarks)
                ? $"QA release of {receipt.QuarantineNumber}" + (receipt.BatchLotNumber is { Length: > 0 } b ? $", batch {b}" : "")
                : dto.Remarks!,
            QuarantineReceiptId = receipt.Id,
            CreatedBy = userId.ToString(),
            CreatedAt = now,
        };
        grn.Details.Add(new GoodsReceiptNoteDetail
        {
            TenantId = tenantId,
            GRNId = grn.Id,
            ItemId = receipt.ItemId,
            QuantityReceived = receipt.ApprovedQty,
            UnitPrice = unitPrice,
            TotalAmount = Math.Round(receipt.ApprovedQty * unitPrice, 2),
            CreatedBy = userId.ToString(),
        });
        _db.GoodsReceiptNotes.Add(grn);

        receipt.Status = "Released";
        receipt.DestinationWarehouseId = dto.WarehouseId;
        receipt.DestinationLocationId = dto.WarehouseLocationId;
        receipt.ReleasedAt = now;
        receipt.ReleasedBy = userId.ToString();
        receipt.GoodsReceiptNoteId = grn.Id;
        receipt.UpdatedAt = now;
        receipt.UpdatedBy = userId.ToString();
        _db.WarehousePutaways.Add(await NewPutawayAsync(receipt, dto.IssuedBy, null, tenantId, userId));
        await _db.SaveChangesAsync();
        return await GetQuarantineReceiptAsync(id, tenantId);
    }

    public async Task EnsureGrnMayPostAsync(GoodsReceiptNote grn)
    {
        var raw = await _settings.GetValueAsync(SettingsCatalog.IncomingQcGateKey);
        if (!bool.TryParse(raw, out var on) || !on) return;
        if (grn.QuarantineReceiptId is Guid receiptId)
        {
            // Client flow: QA release -> warehouse transfer (putaway confirmed) -> GRN.
            var putaway = await _db.WarehousePutaways.AsNoTracking()
                .Where(p => p.QuarantineReceiptId == receiptId).OrderByDescending(p => p.CreatedAt).FirstOrDefaultAsync();
            if (putaway == null || putaway.PutawayStatus != "Put Away")
                throw new ConflictException(
                    $"The warehouse hasn't confirmed the putaway{(putaway == null ? "" : $" ({putaway.TransferNumber})")} for this lot yet; " +
                    "the GRN posts after the material is received into the warehouse.");
            return;
        }
        throw new ConflictException(
            "Incoming QC is required for this company: material must pass gate pass, quarantine and QA/QC inspection, " +
            "and the GRN is raised from the QA release. This GRN was not.");
    }

    // ================= QA release & warehouse putaway (form 28) =================

    private async Task<WarehousePutaway> NewPutawayAsync(QuarantineReceipt receipt, string? issuedBy, string? notes, Guid tenantId, Guid userId) => new()
    {
        TenantId = tenantId,
        TransferNumber = await DocumentNumberService.NextForTenantAsync(_db, tenantId, "procurement.warehouseTransfer", DateTime.UtcNow),
        QuarantineReceiptId = receipt.Id,
        PurchaseOrderId = receipt.PurchaseOrderId,
        ItemId = receipt.ItemId,
        MaterialCategory = receipt.MaterialCategory,
        InspectionId = receipt.InspectionId,
        ApprovedQty = receipt.ApprovedQty,
        RejectedQty = receipt.RejectedQty,
        DestinationWarehouseId = receipt.DestinationWarehouseId ?? Guid.Empty,
        DestinationLocationId = receipt.DestinationLocationId,
        IssuedBy = string.IsNullOrWhiteSpace(issuedBy) ? await UserNameAsync(userId) : issuedBy.Trim(),
        IssuedByUserId = userId,
        GoodsReceiptNoteId = receipt.GoodsReceiptNoteId,
        Remarks = notes?.Trim(),
        CreatedBy = userId.ToString(),
    };

    private async Task<string?> UserNameAsync(Guid userId)
    {
        var u = await _db.Users.AsNoTracking().Where(x => x.Id == userId)
            .Select(x => new { x.FullName, x.FirstName, x.LastName, x.Email }).FirstOrDefaultAsync();
        if (u == null) return null;
        if (!string.IsNullOrWhiteSpace(u.FullName)) return u.FullName;
        var name = $"{u.FirstName} {u.LastName}".Trim();
        return name.Length > 0 ? name : u.Email;
    }

    public async Task<IReadOnlyList<WarehousePutawayDto>> GetPutawaysAsync(Guid tenantId, string? status)
    {
        var q = _db.WarehousePutaways.AsNoTracking().Where(p => p.TenantId == tenantId);
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.PutawayStatus == status);
        return await ToDtosAsync(await q.OrderByDescending(p => p.CreatedAt).ToListAsync(), tenantId);
    }

    public async Task<WarehousePutawayDto> GetPutawayAsync(Guid id, Guid tenantId)
    {
        var p = await _db.WarehousePutaways.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId)
            ?? throw new NotFoundException("Warehouse transfer not found.");
        return (await ToDtosAsync([p], tenantId))[0];
    }

    public async Task<WarehousePutawayDto> CreatePutawayAsync(CreateWarehousePutawayDto dto, Guid tenantId, Guid userId)
    {
        var receipt = await _db.QuarantineReceipts.AsNoTracking().FirstOrDefaultAsync(q => q.Id == dto.QuarantineReceiptId && q.TenantId == tenantId)
            ?? throw ValidationException.ForField("quarantineReceiptId", "Choose the released quarantine lot.");
        if (receipt.Status != "Released" || receipt.DestinationWarehouseId == null)
            throw new ConflictException($"{receipt.QuarantineNumber} is {receipt.Status}; only a lot QA has released to a warehouse can be transferred.");
        if (await _db.WarehousePutaways.AnyAsync(p => p.QuarantineReceiptId == receipt.Id))
            throw new ConflictException($"{receipt.QuarantineNumber} already has a warehouse transfer.");
        var putaway = await NewPutawayAsync(receipt, dto.IssuedBy, dto.Notes, tenantId, userId);
        _db.WarehousePutaways.Add(putaway);
        await _db.SaveChangesAsync();
        return await GetPutawayAsync(putaway.Id, tenantId);
    }

    public async Task<WarehousePutawayDto> ConfirmPutawayAsync(Guid id, ConfirmPutawayDto dto, Guid tenantId, Guid userId)
    {
        var p = await _db.WarehousePutaways.FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId)
            ?? throw new NotFoundException("Warehouse transfer not found.");
        if (p.PutawayStatus != "Pending")
            throw new ConflictException($"{p.TransferNumber} is already {p.PutawayStatus}.");
        if (p.IssuedByUserId == userId)
            throw new ForbiddenException("You issued this material from quarantine, so someone in the warehouse must receive it.");
        if (dto.WarehouseLocationId is Guid loc)
        {
            if (!await _db.WarehouseLocations.AnyAsync(l => l.Id == loc && l.WarehouseId == p.DestinationWarehouseId))
                throw ValidationException.ForField("warehouseLocationId", "Choose a bin in the destination warehouse.");
            p.DestinationLocationId = loc;
        }
        p.ReceivedBy = string.IsNullOrWhiteSpace(dto.ReceivedBy) ? await UserNameAsync(userId) : dto.ReceivedBy.Trim();
        p.ReceivedByUserId = userId;
        p.TransferDate = dto.TransferDate ?? DateTime.UtcNow;
        p.PutawayStatus = "Put Away";
        if (!string.IsNullOrWhiteSpace(dto.Notes)) p.Remarks = string.IsNullOrWhiteSpace(p.Remarks) ? dto.Notes.Trim() : $"{p.Remarks}\n{dto.Notes.Trim()}";
        p.UpdatedBy = userId.ToString();
        p.UpdatedAt = DateTime.UtcNow;

        var receipt = await _db.QuarantineReceipts.FirstOrDefaultAsync(q => q.Id == p.QuarantineReceiptId);
        if (receipt != null && p.DestinationLocationId != null) receipt.DestinationLocationId = p.DestinationLocationId;
        await _db.SaveChangesAsync();
        return await GetPutawayAsync(id, tenantId);
    }

    private async Task<List<WarehousePutawayDto>> ToDtosAsync(List<WarehousePutaway> rows, Guid tenantId)
    {
        var names = await LookupsAsync(tenantId, rows.Select(r => r.PurchaseOrderId), [], rows.Select(r => r.ItemId));
        var receiptIds = rows.Select(r => r.QuarantineReceiptId).Distinct().ToList();
        var receipts = await _db.QuarantineReceipts.AsNoTracking().Where(q => receiptIds.Contains(q.Id))
            .ToDictionaryAsync(q => q.Id, q => new { q.QuarantineNumber, q.BatchLotNumber, q.Uom });
        var inspIds = rows.Select(r => r.InspectionId).OfType<Guid>().Distinct().ToList();
        var insps = await _db.IncomingInspections.AsNoTracking().Where(i => inspIds.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, i => $"{i.InspectionNumber} ({i.Decision})");
        var whIds = rows.Select(r => r.DestinationWarehouseId).Distinct().ToList();
        var whs = await _db.Warehouses.AsNoTracking().Where(w => whIds.Contains(w.Id))
            .ToDictionaryAsync(w => w.Id, w => w.WarehouseName != "" ? w.WarehouseName : w.Name);
        var locIds = rows.Select(r => r.DestinationLocationId).OfType<Guid>().Distinct().ToList();
        var locs = await _db.WarehouseLocations.AsNoTracking().Where(l => locIds.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, l => l.Code != "" ? l.Code : l.Name);
        var grnIds = rows.Select(r => r.GoodsReceiptNoteId).OfType<Guid>().Distinct().ToList();
        var grns = await _db.GoodsReceiptNotes.AsNoTracking().Where(g => grnIds.Contains(g.Id))
            .ToDictionaryAsync(g => g.Id, g => new { g.GRNNumber, g.Status });
        return rows.Select(r =>
        {
            var rc = receipts.GetValueOrDefault(r.QuarantineReceiptId);
            var grn = r.GoodsReceiptNoteId is Guid g ? grns.GetValueOrDefault(g) : null;
            var item = names.Items.GetValueOrDefault(r.ItemId);
            return new WarehousePutawayDto
            {
                Id = r.Id, TransferNumber = r.TransferNumber, QuarantineReceiptId = r.QuarantineReceiptId, QuarantineNumber = rc?.QuarantineNumber,
                PurchaseOrderId = r.PurchaseOrderId, PurchaseOrderNumber = r.PurchaseOrderId is Guid po ? names.Pos.GetValueOrDefault(po) : null,
                ItemId = r.ItemId, ItemCode = item.Code, MaterialDescription = item.Name, MaterialCategory = r.MaterialCategory,
                InspectionId = r.InspectionId, QcDecisionRef = r.InspectionId is Guid i ? insps.GetValueOrDefault(i) : null,
                BatchLotNumber = rc?.BatchLotNumber, ApprovedQty = r.ApprovedQty, RejectedQty = r.RejectedQty, Uom = rc?.Uom,
                DestinationWarehouseId = r.DestinationWarehouseId, DestinationWarehouseName = whs.GetValueOrDefault(r.DestinationWarehouseId),
                DestinationLocationId = r.DestinationLocationId, BinLocation = r.DestinationLocationId is Guid l ? locs.GetValueOrDefault(l) : null,
                TransferDate = r.TransferDate, IssuedBy = r.IssuedBy, ReceivedBy = r.ReceivedBy, PutawayStatus = r.PutawayStatus,
                GoodsReceiptNoteId = r.GoodsReceiptNoteId, GrnNumber = grn?.GRNNumber, GrnStatus = grn?.Status,
                StockLedgerRef = grn != null && grn.Status == "Posted" ? $"GRN {grn.GRNNumber}" : null,
                Notes = r.Remarks, CreatedAt = r.CreatedAt,
            };
        }).ToList();
    }

    // ================= QC parameters =================

    public async Task<IReadOnlyList<QcParameterDto>> GetQcParametersAsync(Guid tenantId, string? materialType)
    {
        await EnsureSeededAsync(tenantId);
        var query = _db.QcParameters.AsNoTracking().Where(p => p.TenantId == tenantId);
        if (!string.IsNullOrWhiteSpace(materialType)) query = query.Where(p => p.MaterialType == materialType);
        return (await query.OrderBy(p => p.MaterialType).ThenBy(p => p.SortOrder).ThenBy(p => p.MaterialCategory).ToListAsync())
            .Select(ToDto).ToList();
    }

    public async Task<QcParameterDto> CreateQcParameterAsync(SaveQcParameterDto dto, Guid tenantId, Guid userId)
    {
        var p = new QcParameter { TenantId = tenantId, CreatedBy = userId.ToString() };
        Apply(p, dto);
        _db.QcParameters.Add(p);
        await _db.SaveChangesAsync();
        return ToDto(p);
    }

    public async Task<QcParameterDto> UpdateQcParameterAsync(Guid id, SaveQcParameterDto dto, Guid tenantId, Guid userId)
    {
        var p = await _db.QcParameters.FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId)
            ?? throw new NotFoundException("QC parameter not found.");
        Apply(p, dto);
        p.UpdatedAt = DateTime.UtcNow;
        p.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return ToDto(p);
    }

    public async Task DeleteQcParameterAsync(Guid id, Guid tenantId)
    {
        var p = await _db.QcParameters.FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId)
            ?? throw new NotFoundException("QC parameter not found.");
        _db.QcParameters.Remove(p);
        await _db.SaveChangesAsync();
    }

    public async Task<int> SeedQcParametersAsync(Guid tenantId, Guid userId)
    {
        var existing = await _db.QcParameters.AsNoTracking().Where(p => p.TenantId == tenantId)
            .Select(p => p.MaterialType + "|" + p.MaterialCategory + "|" + p.InspectionArea).ToListAsync();
        var have = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = 0;
        foreach (var d in QcParameterDefaults.All)
        {
            if (!have.Add($"{d.MaterialType}|{d.MaterialCategory}|{d.InspectionArea}")) continue;
            _db.QcParameters.Add(new QcParameter
            {
                TenantId = tenantId,
                MaterialType = d.MaterialType,
                MaterialCategory = d.MaterialCategory,
                InspectionArea = d.InspectionArea,
                WhatToCheck = d.WhatToCheck,
                SuggestedTest = d.SuggestedTest,
                AcceptanceCriteria = d.AcceptanceCriteria,
                SamplingFrequency = d.SamplingFrequency,
                Criticality = d.Criticality,
                SortOrder = d.SortOrder,
                CreatedBy = userId.ToString(),
            });
            added++;
        }
        await _db.SaveChangesAsync();
        return added;
    }

    /// <summary>A company's first use of the library starts it from the standard set.</summary>
    private async Task EnsureSeededAsync(Guid tenantId)
    {
        if (!await _db.QcParameters.AnyAsync(p => p.TenantId == tenantId))
            await SeedQcParametersAsync(tenantId, Guid.Empty);
    }

    // ================= inspections =================

    public async Task<IReadOnlyList<IncomingInspectionDto>> GetInspectionsAsync(Guid tenantId)
    {
        var rows = await _db.IncomingInspections.AsNoTracking().Include(i => i.Lines)
            .Where(i => i.TenantId == tenantId).OrderByDescending(i => i.CreatedAt).ToListAsync();
        return await ToDtosAsync(rows, tenantId);
    }

    public async Task<IncomingInspectionDto> GetInspectionAsync(Guid id, Guid tenantId)
    {
        var row = await _db.IncomingInspections.AsNoTracking().Include(i => i.Lines)
            .FirstOrDefaultAsync(i => i.Id == id && i.TenantId == tenantId)
            ?? throw new NotFoundException("Inspection not found.");
        return (await ToDtosAsync([row], tenantId))[0];
    }

    public async Task<IncomingInspectionDto> CreateInspectionAsync(CreateIncomingInspectionDto dto, Guid tenantId, Guid userId)
    {
        var receipt = await _db.QuarantineReceipts.FirstOrDefaultAsync(q => q.Id == dto.QuarantineReceiptId && q.TenantId == tenantId)
            ?? throw ValidationException.ForField("quarantineReceiptId", "Choose the quarantined lot to inspect.");
        if (receipt.Status != "Quarantined")
            throw new ConflictException($"{receipt.QuarantineNumber} is {receipt.Status}; an inspection can only be opened for a lot in quarantine.");

        var materialType = receipt.MaterialCategory == "Packaging" ? "Packaging" : "Chemical";
        var now = DateTime.UtcNow;
        var inspection = new IncomingInspection
        {
            TenantId = tenantId,
            InspectionNumber = await DocumentNumberService.NextForTenantAsync(_db, tenantId, "procurement.incomingInspection", now),
            QuarantineReceiptId = receipt.Id,
            MaterialType = materialType,
            SampleId = dto.SampleId,
            SampleDate = dto.SampleDate ?? now,
            SupplierBatchNumber = receipt.BatchLotNumber,
            QcOfficer = dto.QcOfficer,
            CreatedBy = userId.ToString(),
        };
        // Start from the tenant's parameter library for this material type.
        await EnsureSeededAsync(tenantId);
        var parameters = await _db.QcParameters.AsNoTracking()
            .Where(p => p.TenantId == tenantId && p.IsActive && p.MaterialType == materialType)
            .OrderBy(p => p.SortOrder).ToListAsync();
        foreach (var p in parameters)
        {
            inspection.Lines.Add(new IncomingInspectionLine
            {
                TenantId = tenantId,
                InspectionId = inspection.Id,
                QcParameterId = p.Id,
                Parameter = string.IsNullOrWhiteSpace(p.MaterialCategory) ? p.InspectionArea : $"{p.MaterialCategory}: {p.InspectionArea}",
                SpecLimit = p.AcceptanceCriteria,
                Criticality = p.Criticality,
                CreatedBy = userId.ToString(),
            });
        }
        _db.IncomingInspections.Add(inspection);
        receipt.Status = "UnderInspection";
        receipt.InspectionId = inspection.Id;
        receipt.UpdatedAt = now;
        await _db.SaveChangesAsync();
        return await GetInspectionAsync(inspection.Id, tenantId);
    }

    public async Task<IncomingInspectionDto> UpdateInspectionAsync(Guid id, UpdateIncomingInspectionDto dto, Guid tenantId, Guid userId)
    {
        var inspection = await LoadInspectionAsync(id, tenantId);
        if (inspection.Decision != "Pending" && inspection.Decision != "Conditional")
            throw new ConflictException($"Inspection {inspection.InspectionNumber} is {inspection.Decision} and can no longer be changed.");

        if (dto.SampleId != null) inspection.SampleId = dto.SampleId;
        if (dto.SampleDate.HasValue) inspection.SampleDate = dto.SampleDate;
        if (dto.SupplierBatchNumber != null) inspection.SupplierBatchNumber = dto.SupplierBatchNumber;
        if (dto.DocumentsVerified.HasValue) inspection.DocumentsVerified = dto.DocumentsVerified.Value;
        if (dto.ArtworkSpecRef != null) inspection.ArtworkSpecRef = dto.ArtworkSpecRef;
        if (dto.QcOfficer != null) inspection.QcOfficer = dto.QcOfficer;
        if (dto.InspectionDate.HasValue) inspection.InspectionDate = dto.InspectionDate;
        if (dto.QcReportRef != null) inspection.QcReportRef = dto.QcReportRef;
        if (dto.Remarks != null) inspection.Remarks = dto.Remarks;
        if (dto.Lines != null)
        {
            // Lines edited in a grid come back without their parameter link: keep it by parameter name.
            var links = inspection.Lines.Where(l => l.QcParameterId != null)
                .GroupBy(l => l.Parameter, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().QcParameterId, StringComparer.OrdinalIgnoreCase);
            _db.IncomingInspectionLines.RemoveRange(inspection.Lines);
            inspection.Lines.Clear();
            foreach (var l in dto.Lines.Where(l => !string.IsNullOrWhiteSpace(l.Parameter)))
            {
                inspection.Lines.Add(new IncomingInspectionLine
                {
                    TenantId = tenantId,
                    InspectionId = inspection.Id,
                    QcParameterId = l.QcParameterId ?? links.GetValueOrDefault(l.Parameter.Trim()),
                    Parameter = l.Parameter.Trim(),
                    SpecLimit = l.SpecLimit,
                    Result = l.Result,
                    Uom = l.Uom,
                    Criticality = NormalizeCriticality(l.Criticality),
                    Passed = l.Outcome?.Trim().ToLowerInvariant() switch
                    {
                        "pass" => true,
                        "fail" => false,
                        "" => null,
                        null => l.Passed,
                        _ => throw ValidationException.ForField("lines", "Outcome must be Pass, Fail or blank."),
                    },
                    Remarks = l.Remarks,
                    CreatedBy = userId.ToString(),
                });
            }
            _db.IncomingInspectionLines.AddRange(inspection.Lines); // parent is tracked: new rows must be marked Added
        }
        inspection.UpdatedAt = DateTime.UtcNow;
        inspection.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return await GetInspectionAsync(id, tenantId);
    }

    public async Task<IncomingInspectionDto> DecideInspectionAsync(Guid id, InspectionDecisionDto dto, Guid tenantId, Guid userId)
    {
        var inspection = await LoadInspectionAsync(id, tenantId);
        if (inspection.Decision is "Approved" or "Rejected")
            throw new ConflictException($"Inspection {inspection.InspectionNumber} is already {inspection.Decision}.");
        var receipt = await _db.QuarantineReceipts.FirstAsync(q => q.Id == inspection.QuarantineReceiptId);

        var decision = (dto.Decision ?? "").Trim();
        switch (decision.ToLowerInvariant())
        {
            case "approved":
            {
                var problems = new List<string>();
                if (inspection.Lines.Count == 0) problems.Add("Record at least one test result.");
                var untested = inspection.Lines.Where(l => l.Passed == null).Select(l => l.Parameter).ToList();
                if (untested.Count > 0) problems.Add($"Not yet tested: {string.Join(", ", untested)}.");
                var criticalFails = inspection.Lines.Where(l => l.Passed == false && l.Criticality == "Critical").Select(l => l.Parameter).ToList();
                if (criticalFails.Count > 0) problems.Add($"Critical parameters failed: {string.Join(", ", criticalFails)}.");
                if (inspection.MaterialType == "Chemical" && !inspection.DocumentsVerified)
                    problems.Add("COA / SDS / TDS must be verified before a chemical lot is approved.");
                var released = dto.ReleasedQty ?? receipt.ReceivedQty;
                if (released <= 0 || released > receipt.ReceivedQty)
                    problems.Add($"Released quantity must be more than 0 and at most the received {receipt.ReceivedQty:0.####}.");
                if (problems.Count > 0)
                    throw new ValidationException("The lot cannot be approved: " + string.Join(" ", problems), problems);

                inspection.Decision = "Approved";
                inspection.ReleasedQty = released;
                inspection.RejectedQty = receipt.ReceivedQty - released;
                receipt.Status = "Approved";
                receipt.ApprovedQty = released;
                receipt.RejectedQty = receipt.ReceivedQty - released;
                break;
            }
            case "rejected":
                inspection.Decision = "Rejected";
                inspection.ReleasedQty = 0;
                inspection.RejectedQty = receipt.ReceivedQty;
                receipt.Status = "Rejected";
                receipt.ApprovedQty = 0;
                receipt.RejectedQty = receipt.ReceivedQty;
                break;
            case "conditional":
                // Held in quarantine pending corrective action / re-test; stays editable.
                inspection.Decision = "Conditional";
                break;
            default:
                throw ValidationException.ForField("decision", "Decision must be Approved, Rejected or Conditional.");
        }
        if (dto.Remarks != null) inspection.Remarks = dto.Remarks;
        inspection.InspectionDate ??= DateTime.UtcNow;
        inspection.UpdatedAt = DateTime.UtcNow;
        inspection.UpdatedBy = userId.ToString();
        receipt.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return await GetInspectionAsync(id, tenantId);
    }

    // ================= helpers =================

    private async Task<InwardGatePass> LoadGatePassAsync(Guid id, Guid tenantId, bool tracking)
    {
        IQueryable<InwardGatePass> q = _db.InwardGatePasses.Include(g => g.Lines);
        if (!tracking) q = q.AsNoTracking();
        return await q.FirstOrDefaultAsync(g => g.Id == id && g.TenantId == tenantId)
            ?? throw new NotFoundException("Gate pass not found.");
    }

    private static InwardGatePassLine? FindLine(InwardGatePass pass, Guid? lineId, Guid? itemId) =>
        lineId is Guid id && id != Guid.Empty
            ? pass.Lines.FirstOrDefault(l => l.Id == id)
            : pass.Lines.FirstOrDefault(l => l.ItemId == itemId);

    private async Task<IncomingInspection> LoadInspectionAsync(Guid id, Guid tenantId) =>
        await _db.IncomingInspections.Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == id && i.TenantId == tenantId)
        ?? throw new NotFoundException("Inspection not found.");

    private async Task<PurchaseOrder> LoadPurchaseOrderAsync(Guid id, Guid tenantId)
    {
        if (id == Guid.Empty) throw ValidationException.ForField("purchaseOrderId", "Choose the purchase order this delivery is against.");
        var po = await _db.PurchaseOrders.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id && p.TenantId == tenantId)
            ?? throw ValidationException.ForField("purchaseOrderId", "Purchase order not found.");
        if (po.Status is "Draft" or "Cancelled" or "Completed")
            throw ValidationException.ForField("purchaseOrderId", $"Purchase order {po.PurchaseOrderNumber} is {po.Status}; material can only arrive against an issued PO.");
        return po;
    }

    private async Task SetLinesAsync(InwardGatePass pass, List<SaveInwardGatePassLineDto>? input, PurchaseOrder po, Guid tenantId)
    {
        var poLines = await _db.PurchaseOrderDetails.AsNoTracking().Where(d => d.POId == po.Id).ToListAsync();
        var itemIds = poLines.Select(d => d.ItemId).ToList();
        var items = await _db.Items.AsNoTracking().Where(i => itemIds.Contains(i.Id) && i.TenantId == tenantId)
            .Select(i => new { i.Id, i.ItemName, i.UnitOfMeasureId }).ToListAsync();
        var uomIds = items.Select(i => i.UnitOfMeasureId).Distinct().ToList();
        var uoms = await _db.UnitsOfMeasure.AsNoTracking().Where(u => uomIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.UnitCode);

        var rows = input is { Count: > 0 }
            ? input
            : poLines.Where(d => d.QuantityOrdered - d.ReceivedQuantity > 0)
                .Select(d => new SaveInwardGatePassLineDto { ItemId = d.ItemId, DeclaredQty = d.QuantityOrdered - d.ReceivedQuantity })
                .ToList();
        if (rows.Count == 0)
            throw ValidationException.ForField("lines", $"Purchase order {po.PurchaseOrderNumber} has no open quantity to receive.");

        foreach (var row in rows)
        {
            var poLine = poLines.FirstOrDefault(d => d.ItemId == row.ItemId)
                ?? throw ValidationException.ForField("lines", "Every item on the gate pass must be on the purchase order.");
            var item = items.FirstOrDefault(i => i.Id == row.ItemId);
            var category = Categories.FirstOrDefault(c => c.Equals(row.MaterialCategory, StringComparison.OrdinalIgnoreCase)) ?? "Chemical";
            pass.Lines.Add(new InwardGatePassLine
            {
                TenantId = tenantId,
                GatePassId = pass.Id,
                ItemId = row.ItemId,
                MaterialDescription = row.MaterialDescription ?? item?.ItemName,
                MaterialCategory = category,
                Packages = row.Packages,
                DeclaredQty = row.DeclaredQty,
                Uom = row.Uom ?? (item != null && uoms.TryGetValue(item.UnitOfMeasureId, out var u) ? u : null),
                PoQty = Math.Max(0, poLine.QuantityOrdered - poLine.ReceivedQuantity),
                CreatedBy = pass.CreatedBy,
            });
        }
    }

    private static void Apply(InwardGatePass pass, SaveInwardGatePassDto dto)
    {
        pass.VehicleNumber = dto.VehicleNumber.Trim();
        pass.DriverName = dto.DriverName.Trim();
        pass.DriverContact = dto.DriverContact;
        pass.DeliveryChallanNumber = dto.DeliveryChallanNumber;
        pass.PackingListRef = dto.PackingListRef;
        pass.SealContainerNumber = dto.SealContainerNumber;
        pass.SecurityOfficer = dto.SecurityOfficer;
        pass.DocumentsChecked = dto.DocumentsChecked;
        pass.Remarks = dto.Remarks;
        var refused = string.Equals(dto.GateEntryDecision, "Refused", StringComparison.OrdinalIgnoreCase);
        pass.GateEntryDecision = refused ? "Refused" : "Allowed";
        if (refused) pass.Status = "Refused";
    }

    private static void Apply(QcParameter p, SaveQcParameterDto dto)
    {
        var type = dto.MaterialType?.Trim();
        if (!string.Equals(type, "Chemical", StringComparison.OrdinalIgnoreCase) && !string.Equals(type, "Packaging", StringComparison.OrdinalIgnoreCase))
            throw ValidationException.ForField("materialType", "Material type must be Chemical or Packaging.");
        RequireText(dto.InspectionArea, "inspectionArea", "Inspection area is required.");
        p.MaterialType = char.ToUpperInvariant(type![0]) + type[1..].ToLowerInvariant();
        p.MaterialCategory = dto.MaterialCategory?.Trim() ?? string.Empty;
        p.InspectionArea = dto.InspectionArea.Trim();
        p.WhatToCheck = dto.WhatToCheck?.Trim() ?? string.Empty;
        p.SuggestedTest = dto.SuggestedTest;
        p.AcceptanceCriteria = dto.AcceptanceCriteria;
        p.SamplingFrequency = dto.SamplingFrequency;
        p.Criticality = NormalizeCriticality(dto.Criticality);
        if (dto.SortOrder.HasValue) p.SortOrder = dto.SortOrder.Value;
        if (dto.IsActive.HasValue) p.IsActive = dto.IsActive.Value;
    }

    private static string NormalizeCriticality(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "critical" => "Critical",
        "minor" => "Minor",
        _ => "Major",
    };

    private static void RequireText(string? value, string field, string message)
    {
        if (string.IsNullOrWhiteSpace(value)) throw ValidationException.ForField(field, message);
    }

    private sealed record Names(
        Dictionary<Guid, string> Pos,
        Dictionary<Guid, string> Vendors,
        Dictionary<Guid, (string Code, string Name)> Items);

    private async Task<Names> LookupsAsync(Guid tenantId, IEnumerable<Guid?> poIds, IEnumerable<Guid?> vendorIds, IEnumerable<Guid> itemIds)
    {
        var pos = poIds.OfType<Guid>().Distinct().ToList();
        var vendors = vendorIds.OfType<Guid>().Distinct().ToList();
        var items = itemIds.Distinct().ToList();
        return new Names(
            await _db.PurchaseOrders.AsNoTracking().Where(p => pos.Contains(p.Id) && p.TenantId == tenantId)
                .ToDictionaryAsync(p => p.Id, p => p.PurchaseOrderNumber),
            await _db.Vendors.AsNoTracking().Where(v => vendors.Contains(v.Id) && v.TenantId == tenantId)
                .ToDictionaryAsync(v => v.Id, v => v.VendorName),
            (await _db.Items.AsNoTracking().Where(i => items.Contains(i.Id) && i.TenantId == tenantId)
                .Select(i => new { i.Id, i.ItemCode, i.ItemName }).ToListAsync())
                .ToDictionary(i => i.Id, i => (i.ItemCode, i.ItemName)));
    }

    private async Task<List<QuarantineReceiptDto>> ToDtosAsync(List<QuarantineReceipt> rows, Guid tenantId)
    {
        var names = await LookupsAsync(tenantId, rows.Select(r => r.PurchaseOrderId), rows.Select(r => r.VendorId), rows.Select(r => r.ItemId));
        var passIds = rows.Select(r => r.GatePassId).Distinct().ToList();
        var passes = await _db.InwardGatePasses.AsNoTracking().Where(g => passIds.Contains(g.Id))
            .ToDictionaryAsync(g => g.Id, g => g.GatePassNumber);
        var grnIds = rows.Select(r => r.GoodsReceiptNoteId).OfType<Guid>().ToList();
        var grns = await _db.GoodsReceiptNotes.AsNoTracking().Where(g => grnIds.Contains(g.Id))
            .ToDictionaryAsync(g => g.Id, g => g.GRNNumber);
        return rows.Select(r => ToDto(r, names, passes.GetValueOrDefault(r.GatePassId),
            r.GoodsReceiptNoteId is Guid g ? grns.GetValueOrDefault(g) : null)).ToList();
    }

    private async Task<List<IncomingInspectionDto>> ToDtosAsync(List<IncomingInspection> rows, Guid tenantId)
    {
        var receiptIds = rows.Select(r => r.QuarantineReceiptId).Distinct().ToList();
        var receipts = await _db.QuarantineReceipts.AsNoTracking().Where(q => receiptIds.Contains(q.Id)).ToDictionaryAsync(q => q.Id);
        var names = await LookupsAsync(tenantId, receipts.Values.Select(r => r.PurchaseOrderId), receipts.Values.Select(r => r.VendorId),
            receipts.Values.Select(r => r.ItemId));
        return rows.Select(i =>
        {
            receipts.TryGetValue(i.QuarantineReceiptId, out var q);
            var item = q != null && names.Items.TryGetValue(q.ItemId, out var it) ? it : default;
            return new IncomingInspectionDto
            {
                Id = i.Id,
                InspectionNumber = i.InspectionNumber,
                QuarantineReceiptId = i.QuarantineReceiptId,
                QuarantineNumber = q?.QuarantineNumber,
                ItemCode = item.Code,
                ItemName = item.Name,
                VendorName = q?.VendorId is Guid v ? names.Vendors.GetValueOrDefault(v) : null,
                PurchaseOrderNumber = q?.PurchaseOrderId is Guid p ? names.Pos.GetValueOrDefault(p) : null,
                ReceivedQty = q?.ReceivedQty ?? 0,
                MaterialType = i.MaterialType,
                SampleId = i.SampleId,
                SampleDate = i.SampleDate,
                SupplierBatchNumber = i.SupplierBatchNumber,
                DocumentsVerified = i.DocumentsVerified,
                ArtworkSpecRef = i.ArtworkSpecRef,
                Decision = i.Decision,
                QcOfficer = i.QcOfficer,
                InspectionDate = i.InspectionDate,
                QcReportRef = i.QcReportRef,
                ReleasedQty = i.ReleasedQty,
                RejectedQty = i.RejectedQty,
                Remarks = i.Remarks,
                Lines = i.Lines.OrderBy(l => l.CreatedAt).Select(l => new IncomingInspectionLineDto
                {
                    Id = l.Id,
                    QcParameterId = l.QcParameterId,
                    Parameter = l.Parameter,
                    SpecLimit = l.SpecLimit,
                    Result = l.Result,
                    Uom = l.Uom,
                    Criticality = l.Criticality,
                    Passed = l.Passed,
                    Outcome = l.Passed switch { true => "Pass", false => "Fail", null => "" },
                    Remarks = l.Remarks,
                }).ToList(),
            };
        }).ToList();
    }

    private static InwardGatePassDto ToDto(InwardGatePass p, Names names) => new()
    {
        Id = p.Id,
        GatePassNumber = p.GatePassNumber,
        PurchaseOrderId = p.PurchaseOrderId,
        PurchaseOrderNumber = p.PurchaseOrderId is Guid po ? names.Pos.GetValueOrDefault(po) : null,
        VendorId = p.VendorId,
        VendorName = p.VendorId is Guid v ? names.Vendors.GetValueOrDefault(v) : null,
        VehicleNumber = p.VehicleNumber,
        DriverName = p.DriverName,
        DriverContact = p.DriverContact,
        DeliveryChallanNumber = p.DeliveryChallanNumber,
        PackingListRef = p.PackingListRef,
        SealContainerNumber = p.SealContainerNumber,
        GateInAt = p.GateInAt,
        SecurityOfficer = p.SecurityOfficer,
        DocumentsChecked = p.DocumentsChecked,
        GateEntryDecision = p.GateEntryDecision,
        ArrivedAt = p.ArrivedAt,
        ReceivingOfficer = p.ReceivingOfficer,
        Status = p.Status,
        Remarks = p.Remarks,
        Lines = p.Lines.OrderBy(l => l.CreatedAt).Select(l =>
        {
            var item = names.Items.TryGetValue(l.ItemId, out var it) ? it : default;
            return new InwardGatePassLineDto
            {
                Id = l.Id,
                ItemId = l.ItemId,
                ItemCode = item.Code,
                ItemName = item.Name,
                MaterialDescription = l.MaterialDescription,
                MaterialCategory = l.MaterialCategory,
                Packages = l.Packages,
                DeclaredQty = l.DeclaredQty,
                Uom = l.Uom,
                PoQty = l.PoQty,
                DeliveredQty = l.DeliveredQty,
                ShortQty = l.ShortQty,
                ExcessQty = l.ExcessQty,
                InitialCondition = l.InitialCondition,
            };
        }).ToList(),
    };

    private static QuarantineReceiptDto ToDto(QuarantineReceipt r, Names names, string? gatePassNumber, string? grnNumber)
    {
        var item = names.Items.TryGetValue(r.ItemId, out var it) ? it : default;
        return new QuarantineReceiptDto
        {
            Id = r.Id,
            QuarantineNumber = r.QuarantineNumber,
            GatePassId = r.GatePassId,
            GatePassNumber = gatePassNumber,
            PurchaseOrderId = r.PurchaseOrderId,
            PurchaseOrderNumber = r.PurchaseOrderId is Guid p ? names.Pos.GetValueOrDefault(p) : null,
            VendorId = r.VendorId,
            VendorName = r.VendorId is Guid v ? names.Vendors.GetValueOrDefault(v) : null,
            ItemId = r.ItemId,
            ItemCode = item.Code,
            ItemName = item.Name,
            MaterialCategory = r.MaterialCategory,
            ReceivedQty = r.ReceivedQty,
            Uom = r.Uom,
            QuarantineLocation = r.QuarantineLocation,
            QuarantineDate = r.QuarantineDate,
            LabelTagNumber = r.LabelTagNumber,
            BatchLotNumber = r.BatchLotNumber,
            ExpiryRetestDate = r.ExpiryRetestDate,
            Storekeeper = r.Storekeeper,
            Status = r.Status,
            ApprovedQty = r.ApprovedQty,
            RejectedQty = r.RejectedQty,
            InspectionId = r.InspectionId,
            DestinationWarehouseId = r.DestinationWarehouseId,
            DestinationLocationId = r.DestinationLocationId,
            ReleasedAt = r.ReleasedAt,
            ReleasedBy = r.ReleasedBy,
            GoodsReceiptNoteId = r.GoodsReceiptNoteId,
            GrnNumber = grnNumber,
            Remarks = r.Remarks,
        };
    }

    private static QcParameterDto ToDto(QcParameter p) => new()
    {
        Id = p.Id,
        MaterialType = p.MaterialType,
        MaterialCategory = p.MaterialCategory,
        InspectionArea = p.InspectionArea,
        WhatToCheck = p.WhatToCheck,
        SuggestedTest = p.SuggestedTest,
        AcceptanceCriteria = p.AcceptanceCriteria,
        SamplingFrequency = p.SamplingFrequency,
        Criticality = p.Criticality,
        SortOrder = p.SortOrder,
        IsActive = p.IsActive,
    };
}

/// <summary>
/// Standard parameters. Packaging rows are the client's "Packaging Quality Parameters" sheet verbatim;
/// the client's chemical sheet was blank, so chemical rows are a starting set taken from the evidence list
/// on their vendor scorecard (COA/TDS/SDS, assay/active matter, pH, viscosity, moisture, micro) — to be confirmed by their QA.
/// </summary>
public static class QcParameterDefaults
{
    public sealed record Row(string MaterialType, string MaterialCategory, string InspectionArea, string WhatToCheck,
        string SuggestedTest, string AcceptanceCriteria, string SamplingFrequency, string Criticality, int SortOrder);

    public static readonly IReadOnlyList<Row> All =
    [
        new("Packaging", "Plastic bottles / jars (PET, HDPE, PP, PETG)", "Visual & workmanship",
            "Colour, clarity/opacity, contamination, black specks, scratches, sink marks, flash, deformation",
            "Visual inspection / approved sample", "No visible defects; match approved master sample", "Each incoming lot", "Critical", 10),
        new("Packaging", "Plastic bottles / jars", "Dimensions & weight",
            "Height, diameter, neck finish, brimful/overflow capacity, net weight, wall thickness",
            "Vernier, balance, thickness gauge", "Within approved drawing/specification", "Each incoming lot", "Major", 20),
        new("Packaging", "Plastic bottles / jars", "Functional integrity",
            "Leakage, drop resistance, top load/compression, paneling/vacuum where applicable",
            "Leak tester, drop test, compression tester", "No leakage/breakage; meet approved test limits", "Each incoming lot / qualification", "Critical", 30),
        new("Packaging", "Plastic bottles / jars", "Compatibility",
            "Stress cracking, swelling, colour transfer, odour pickup, product interaction",
            "Product-pack compatibility / stability study", "No unacceptable change to pack or product", "New material / change / periodic", "Critical", 40),
        new("Packaging", "Glass bottles / jars", "Visual defects",
            "Cracks, checks, bubbles, stones, cords, chips, sharp edges, finish defects",
            "Visual inspection under controlled light", "No critical defects; within agreed cosmetic defect limits", "Each incoming lot", "Critical", 50),
        new("Packaging", "Glass bottles / jars", "Dimensions & capacity",
            "Height, diameter, neck finish, brimful capacity, weight, wall/base thickness",
            "Vernier, balance, capacity test", "Within approved drawing/specification", "Each incoming lot", "Major", 60),
        new("Packaging", "Glass bottles / jars", "Strength & integrity",
            "Thermal shock where relevant, impact/drop, vertical load, leakage",
            "Applicable glass-pack test methods", "No breakage/leakage; approved limits", "Qualification / risk-based lot test", "Critical", 70),
        new("Packaging", "Aluminium / metal containers", "Material & surface",
            "Alloy/temper or material grade, coating continuity, dents, corrosion, burrs, sharp edges",
            "Certificate review, visual, coating test", "Approved grade and defect limits", "Each incoming lot", "Critical", 80),
        new("Packaging", "Aluminium / metal containers", "Dimensions & performance",
            "Wall thickness, diameter, height, seam/neck, leakage, deformation",
            "Micrometer, gauges, leak test", "Within drawing; no leakage/deformation", "Each incoming lot", "Critical", 90),
        new("Packaging", "Collapsible tubes (laminate / plastic / aluminium)", "Body & dimensions",
            "Length, diameter, shoulder, orifice, wall/laminate thickness, print position",
            "Vernier, thickness gauge", "Within approved drawing/specification", "Each incoming lot", "Major", 100),
        new("Packaging", "Collapsible tubes", "Seam & function",
            "Tail seal quality, shoulder-to-body bond, cap fit, leakage, burst/compression, squeeze/recovery",
            "Visual, leak/burst test, fit test", "No leakage, delamination or seal failure", "Each incoming lot", "Critical", 110),
        new("Packaging", "Caps / closures / flip-top / screw caps", "Dimensions & fit",
            "Thread/finish compatibility, inner plug, liner, tamper-evident band, hinge, fit",
            "Gauges, fitment test", "Fit approved container; no cross-threading", "Each incoming lot", "Critical", 120),
        new("Packaging", "Caps / closures", "Opening & closing performance", "", "", "", "Each incoming lot", "Major", 130),
        new("Packaging", "Pumps / sprayers / dispensers", "Functionality", "", "", "", "Each incoming lot", "Critical", 140),
        new("Packaging", "Pumps / sprayers / dispensers", "Compatibility & durability", "", "", "", "New material / change / periodic", "Major", 150),
        new("Packaging", "Labels (paper / film / self-adhesive)", "Print & artwork", "", "", "", "Each incoming lot", "Critical", 160),
        new("Packaging", "Labels", "Physical properties", "", "", "", "Each incoming lot", "Major", 170),
        new("Packaging", "Labels", "Application performance", "", "", "", "Each incoming lot", "Major", 180),

        new("Chemical", "All chemicals", "Documents", "Batch-wise COA, SDS and TDS received; batch no., manufacture and expiry/retest dates",
            "Document review", "Documents complete and match the PO and supplier batch", "Each incoming lot", "Critical", 10),
        new("Chemical", "All chemicals", "Appearance, colour & odour", "Physical form, colour, odour, foreign matter",
            "Visual / organoleptic vs approved sample", "Matches approved lab sample", "Each incoming lot", "Major", 20),
        new("Chemical", "All chemicals", "Assay / active matter", "Active content or purity",
            "Titration / instrumental assay", "Within approved specification", "Each incoming lot", "Critical", 30),
        new("Chemical", "All chemicals", "pH", "pH (as is or of a stated dilution)", "pH meter", "Within approved specification", "Each incoming lot", "Major", 40),
        new("Chemical", "Liquids & pastes", "Viscosity", "Viscosity at stated temperature", "Viscometer", "Within approved specification", "Each incoming lot", "Major", 50),
        new("Chemical", "Powders & solids", "Moisture", "Moisture / loss on drying", "Moisture analyser / LOD", "Within approved specification", "Each incoming lot", "Major", 60),
        new("Chemical", "Water-based & natural materials", "Microbiological", "Total plate count, yeast & mould, pathogens where applicable",
            "Micro lab testing", "Within approved microbiological limits", "Each incoming lot / risk-based", "Critical", 70),
    ];
}
