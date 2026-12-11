using ERP.Shared.DTOs.Finance;

namespace ERP.Application.Interfaces.Finance;

public interface IAccountDefaultService
{
    Task<IEnumerable<AccountDefaultDto>> GetAllAsync(Guid tenantId);
    Task<AccountDefaultDto?> GetByPurposeAsync(string purpose, Guid tenantId);
    Task<IReadOnlyList<AccountMappingChecklistItemDto>> GetChecklistAsync(Guid tenantId, DateTime? asOf = null);
    Task<bool> DeactivateAsync(Guid id, Guid tenantId, Guid userId);
    Task<IEnumerable<AccountDefaultDto>> UpsertAsync(UpsertAccountDefaultsDto dto, Guid tenantId, Guid userId);
}
