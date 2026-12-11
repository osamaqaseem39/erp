using ERP.Application.Interfaces.Finance;
using ERP.Shared.DTOs.Finance;
using ERP.Infrastructure.Repositories;
using ERP.Infrastructure.Interfaces.Finance;
using ERP.Domain.Finance;

namespace ERP.Application.Finance;

public class JournalService : IJournalService
{
    private readonly IJournalEntryRepository _repository;

    public JournalService(IJournalEntryRepository repository)
    {
        _repository = repository;
    }

    public async Task<JournalEntryDto?> GetByIdAsync(Guid id)
    {
        var entity = await _repository.GetByIdAsync(id);
        return entity != null ? MapToDto(entity) : null;
    }

    public async Task<IEnumerable<JournalEntryDto>> GetAllAsync()
    {
        var entities = await _repository.GetAllAsync();
        return entities.Select(MapToDto);
    }

    public async Task<Guid> CreateAsync(CreateJournalEntryDto dto)
    {
        var entity = MapToEntity(dto);
        return await _repository.CreateAsync(entity);
    }

    public async Task<bool> UpdateAsync(UpdateJournalEntryDto dto)
    {
        var entity = await _repository.GetByIdAsync(dto.Id);
        if (entity == null) return false;

        MapToEntity(dto, entity);
        await _repository.UpdateAsync(entity);
        return true;
    }

    public async Task<bool> DeleteAsync(Guid id)
    {
        return await _repository.DeleteAsync(id);
    }

    public Task<bool> PostAsync(Guid id)
        // Dead path: live posting is AccountingService / ApplicationJournalRepositoryAdapter.
        // Never return empty success from this stub.
        => Task.FromResult(false);

    public Task<bool> ReverseAsync(Guid id)
        => Task.FromResult(false);

    public async Task<IEnumerable<JournalEntryDto>> GetByDateRangeAsync(DateTime startDate, DateTime endDate)
    {
        var entities = await _repository.GetAllAsync();
        return entities.Where(e => e.CreatedAt >= startDate && e.CreatedAt <= endDate).Select(MapToDto);
    }

    public async Task<IEnumerable<JournalEntryDto>> GetByReferenceAsync(string reference)
    {
        var entities = await _repository.GetAllAsync();
        return entities.Where(e => e.EntityReferenceTable == reference).Select(MapToDto);
    }

    private static JournalEntryDto MapToDto(JournalEntry entity)
    {
        return new JournalEntryDto
        {
            Id = entity.EntryId,
            EntryId = entity.EntryId,
            JournalId = entity.JournalId,
            AccountId = entity.AccountId,
            AccountCode = entity.Account?.AccountCode ?? string.Empty,
            AccountName = entity.Account?.AccountName ?? string.Empty,
            CostCenterId = entity.CostCenterId,
            CostCenterName = entity.CostCenter?.CostCenterName,
            ProjectId = entity.ProjectId,
            Debit = entity.Debit,
            Credit = entity.Credit,
            Narration = entity.Narration,
            EntityReferenceTable = entity.EntityReferenceTable,
            EntityReferenceId = entity.EntityReferenceId,
            CreatedAt = entity.CreatedAt,
            CreatedBy = entity.CreatedBy?.ToString()
        };
    }

    private static JournalEntry MapToEntity(CreateJournalEntryDto dto)
    {
        return new JournalEntry
        {
            EntryId = Guid.NewGuid(),
            JournalId = dto.JournalId,
            TenantId = dto.TenantId,
            AccountId = dto.AccountId,
            CostCenterId = dto.CostCenterId,
            ProjectId = dto.ProjectId,
            Debit = dto.Debit,
            Credit = dto.Credit,
            Narration = dto.Narration,
            EntityReferenceTable = dto.EntityReferenceTable,
            EntityReferenceId = dto.EntityReferenceId,
            CreatedBy = !string.IsNullOrEmpty(dto.CreatedBy) ? Guid.Parse(dto.CreatedBy) : null
        };
    }

    private static void MapToEntity(UpdateJournalEntryDto dto, JournalEntry entity)
    {
        entity.AccountId = dto.AccountId ?? entity.AccountId;
        entity.CostCenterId = dto.CostCenterId ?? entity.CostCenterId;
        entity.ProjectId = dto.ProjectId ?? entity.ProjectId;
        entity.Debit = dto.Debit ?? entity.Debit;
        entity.Credit = dto.Credit ?? entity.Credit;
        entity.Narration = dto.Narration ?? entity.Narration;
        entity.EntityReferenceTable = dto.EntityReferenceTable ?? entity.EntityReferenceTable;
        entity.EntityReferenceId = dto.EntityReferenceId ?? entity.EntityReferenceId;
    }
}