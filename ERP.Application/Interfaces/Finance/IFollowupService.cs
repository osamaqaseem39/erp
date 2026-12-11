using ERP.Shared.DTOs.Finance;

namespace ERP.Application.Interfaces.Finance;

/// <summary>Chasing overdue customer invoices: levels, the follow-up list, and a log per customer.</summary>
public interface IFollowupService
{
    Task<IReadOnlyList<FollowupLevelDto>> GetLevelsAsync(Guid tenantId);
    Task<Guid> CreateLevelAsync(CreateFollowupLevelDto dto, Guid tenantId, Guid userId);
    Task<bool> UpdateLevelAsync(UpdateFollowupLevelDto dto, Guid tenantId, Guid userId);
    Task<bool> DeleteLevelAsync(Guid id, Guid tenantId);

    /// <summary>Customers with an open balance, worst first.</summary>
    Task<IReadOnlyList<CustomerFollowupSummaryDto>> GetFollowupListAsync(Guid tenantId, DateTime asOf, bool actionNeededOnly);
    Task<CustomerFollowupDetailDto?> GetCustomerAsync(Guid customerId, Guid tenantId, DateTime asOf);
    /// <summary>Logs a follow-up at the customer's due level. Empty when nothing is overdue.</summary>
    Task<Guid> RecordAsync(Guid customerId, RecordFollowupDto dto, Guid tenantId, Guid userId);
}
