using ERP.Application.Interfaces.Finance;
using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Finance;

/// <summary>
/// Customer follow-ups on overdue receivables (Finance invoices, the AR ledger).
/// A customer's due level is the highest active level whose DaysOverdue their oldest overdue invoice has reached.
/// They need action when that level is higher than the last one recorded, or when a recorded
/// "next action" date has arrived. Tenants without levels get three built-in defaults.
/// </summary>
public class FollowupService : IFollowupService
{
    private static readonly string[] ClosedStatuses = ["Draft", "Cancelled", "Canceled", "Void", "Voided", "Paid"];

    public static readonly IReadOnlyList<FollowupLevelDto> DefaultLevels =
    [
        new() { Name = "First reminder", DaysOverdue = 7, Action = "Send reminder",
            MessageTemplate = "Dear {customer}, our records show {amount} overdue on {invoices}. Please arrange payment.", IsDefault = true },
        new() { Name = "Second reminder", DaysOverdue = 30, Action = "Call the customer",
            MessageTemplate = "Dear {customer}, {amount} is now {days} days overdue ({invoices}). Please pay or contact us today.", IsDefault = true },
        new() { Name = "Final notice", DaysOverdue = 60, Action = "Final notice; hold new credit", BlockCredit = true,
            MessageTemplate = "Dear {customer}, {amount} is {days} days overdue ({invoices}). Further credit is on hold until it is settled.", IsDefault = true },
    ];

    private readonly ERPDbContext _db;

    public FollowupService(ERPDbContext db) => _db = db;

    public async Task<IReadOnlyList<FollowupLevelDto>> GetLevelsAsync(Guid tenantId)
    {
        if (tenantId == Guid.Empty) return [];
        var levels = await _db.FollowupLevels.AsNoTracking()
            .Where(l => l.TenantId == tenantId)
            .OrderBy(l => l.DaysOverdue)
            .Select(l => new FollowupLevelDto
            {
                Id = l.Id, Name = l.Name, DaysOverdue = l.DaysOverdue, Action = l.Action,
                MessageTemplate = l.MessageTemplate, BlockCredit = l.BlockCredit, IsActive = l.IsActive
            })
            .ToListAsync();
        return levels.Count > 0 ? levels : DefaultLevels;
    }

    public async Task<Guid> CreateLevelAsync(CreateFollowupLevelDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty || !Valid(dto)) return Guid.Empty;
        if (await _db.FollowupLevels.AnyAsync(l => l.TenantId == tenantId && l.IsActive && l.DaysOverdue == dto.DaysOverdue))
            return Guid.Empty;
        var level = new FollowupLevel
        {
            TenantId = tenantId,
            Name = dto.Name.Trim(),
            DaysOverdue = dto.DaysOverdue,
            Action = dto.Action?.Trim(),
            MessageTemplate = dto.MessageTemplate,
            BlockCredit = dto.BlockCredit,
            CreatedBy = userId == Guid.Empty ? null : userId.ToString()
        };
        _db.FollowupLevels.Add(level);
        await _db.SaveChangesAsync();
        return level.Id;
    }

    public async Task<bool> UpdateLevelAsync(UpdateFollowupLevelDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty || !Valid(dto)) return false;
        var level = await _db.FollowupLevels.FirstOrDefaultAsync(l => l.Id == dto.Id && l.TenantId == tenantId);
        if (level == null) return false;
        var active = dto.IsActive ?? level.IsActive;
        if (active && await _db.FollowupLevels.AnyAsync(l =>
                l.TenantId == tenantId && l.IsActive && l.Id != dto.Id && l.DaysOverdue == dto.DaysOverdue))
            return false;
        level.Name = dto.Name.Trim();
        level.DaysOverdue = dto.DaysOverdue;
        level.Action = dto.Action?.Trim();
        level.MessageTemplate = dto.MessageTemplate;
        level.BlockCredit = dto.BlockCredit;
        level.IsActive = active;
        level.UpdatedAt = DateTime.UtcNow;
        level.UpdatedBy = userId == Guid.Empty ? null : userId.ToString();
        await _db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> DeleteLevelAsync(Guid id, Guid tenantId)
    {
        var level = await _db.FollowupLevels.FirstOrDefaultAsync(l => l.Id == id && l.TenantId == tenantId);
        if (level == null) return false;
        // Past follow-ups keep the level's name and days, so the level itself can go.
        _db.FollowupLevels.Remove(level);
        await _db.SaveChangesAsync();
        return true;
    }

    public async Task<IReadOnlyList<CustomerFollowupSummaryDto>> GetFollowupListAsync(
        Guid tenantId, DateTime asOf, bool actionNeededOnly)
    {
        if (tenantId == Guid.Empty) return [];
        var day = asOf.Date;
        var invoices = await OpenInvoicesAsync(tenantId, null);
        var levels = await ActiveLevelsAsync(tenantId);
        var customerIds = invoices.Select(i => i.CustomerId).Distinct().ToList();
        var customers = await _db.Customers.AsNoTracking()
            .Where(c => c.TenantId == tenantId && customerIds.Contains(c.Id))
            .Select(c => new { c.Id, c.CustomerName, c.Email, c.Phone })
            .ToDictionaryAsync(c => c.Id);
        var lastLogs = await LastFollowupsAsync(tenantId, customerIds);

        var list = invoices.GroupBy(i => i.CustomerId).Select(g =>
        {
            customers.TryGetValue(g.Key, out var c);
            lastLogs.TryGetValue(g.Key, out var last);
            return Summarize(g.Key, c?.CustomerName, c?.Email, c?.Phone, g.ToList(), levels, last, day);
        });

        if (actionNeededOnly) list = list.Where(s => s.Status == "ActionNeeded");
        return list
            .OrderBy(s => s.Status == "ActionNeeded" ? 0 : s.Status == "Waiting" ? 1 : 2)
            .ThenByDescending(s => s.MaxDaysOverdue)
            .ThenByDescending(s => s.TotalOverdue)
            .ToList();
    }

    public async Task<CustomerFollowupDetailDto?> GetCustomerAsync(Guid customerId, Guid tenantId, DateTime asOf)
    {
        if (tenantId == Guid.Empty) return null;
        var customer = await _db.Customers.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == customerId && c.TenantId == tenantId);
        if (customer == null) return null;

        var day = asOf.Date;
        var invoices = await OpenInvoicesAsync(tenantId, customerId);
        var levels = await ActiveLevelsAsync(tenantId);
        var history = await _db.CustomerFollowups.AsNoTracking()
            .Where(f => f.TenantId == tenantId && f.CustomerId == customerId)
            .OrderByDescending(f => f.FollowupDate).ThenByDescending(f => f.CreatedAt)
            .ToListAsync();
        var summary = Summarize(customerId, customer.CustomerName, customer.Email, customer.Phone,
            invoices, levels, history.FirstOrDefault(), day);

        var overdue = invoices.Where(i => i.DueDate.Date < day).OrderBy(i => i.DueDate).ToList();
        var level = levels.LastOrDefault(l => l.DaysOverdue <= summary.MaxDaysOverdue);
        var detail = new CustomerFollowupDetailDto
        {
            OpenInvoices = invoices.OrderBy(i => i.DueDate).Select(i => new OverdueInvoiceDto
            {
                InvoiceId = i.InvoiceId,
                InvoiceNumber = i.InvoiceNumber,
                InvoiceDate = i.InvoiceDate,
                DueDate = i.DueDate,
                TotalAmount = i.TotalAmount,
                Balance = i.Balance,
                DaysOverdue = Math.Max(0, (day - i.DueDate.Date).Days)
            }).ToList(),
            History = history.Select(Map).ToList(),
            SuggestedMessage = level?.MessageTemplate == null || overdue.Count == 0
                ? null
                : level.MessageTemplate
                    .Replace("{customer}", customer.CustomerName)
                    .Replace("{amount}", summary.TotalOverdue.ToString("N2"))
                    .Replace("{days}", summary.MaxDaysOverdue.ToString())
                    .Replace("{invoices}", string.Join(", ", overdue.Select(i => i.InvoiceNumber)))
        };
        foreach (var prop in typeof(CustomerFollowupSummaryDto).GetProperties())
            prop.SetValue(detail, prop.GetValue(summary));
        return detail;
    }

    public async Task<Guid> RecordAsync(Guid customerId, RecordFollowupDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) return Guid.Empty;
        if (!await _db.Customers.AnyAsync(c => c.Id == customerId && c.TenantId == tenantId)) return Guid.Empty;
        var day = (dto.FollowupDate ?? DateTime.UtcNow).Date;
        if (dto.NextActionDate.HasValue && dto.NextActionDate.Value.Date <= day) return Guid.Empty;

        var invoices = await OpenInvoicesAsync(tenantId, customerId);
        var overdue = invoices.Where(i => i.DueDate.Date < day).ToList();
        if (overdue.Count == 0) return Guid.Empty;

        var maxDays = overdue.Max(i => (day - i.DueDate.Date).Days);
        var levels = await ActiveLevelsAsync(tenantId);
        // Below the first level a follow-up is still allowed; it is logged against the first level.
        var level = levels.LastOrDefault(l => l.DaysOverdue <= maxDays) ?? levels.FirstOrDefault();

        var log = new CustomerFollowup
        {
            TenantId = tenantId,
            CustomerId = customerId,
            FollowupLevelId = level is { IsDefault: false } ? level.Id : null,
            LevelName = level?.Name ?? "Follow-up",
            LevelDays = level?.DaysOverdue ?? 0,
            FollowupDate = day,
            OverdueAmount = Math.Round(overdue.Sum(i => i.Balance), 2),
            Note = string.IsNullOrWhiteSpace(dto.Note) ? null : dto.Note.Trim(),
            NextActionDate = dto.NextActionDate?.Date,
            CreatedBy = userId == Guid.Empty ? null : userId.ToString()
        };
        _db.CustomerFollowups.Add(log);
        await _db.SaveChangesAsync();
        return log.Id;
    }

    private static CustomerFollowupSummaryDto Summarize(
        Guid customerId, string? name, string? email, string? phone,
        List<Invoice> invoices, IReadOnlyList<FollowupLevelDto> levels, CustomerFollowup? last, DateTime day)
    {
        var overdue = invoices.Where(i => i.DueDate.Date < day).ToList();
        var maxDays = overdue.Count == 0 ? 0 : overdue.Max(i => (day - i.DueDate.Date).Days);
        var level = overdue.Count == 0 ? null : levels.LastOrDefault(l => l.DaysOverdue <= maxDays);

        string status;
        if (overdue.Count == 0) status = "UpToDate";
        else if (last?.NextActionDate != null && last.NextActionDate.Value.Date > day) status = "Waiting";
        else if (last?.NextActionDate != null) status = "ActionNeeded"; // promise date has passed
        else if (level == null) status = "Waiting";                    // not late enough for the first level
        else if (last == null || last.LevelDays < level.DaysOverdue) status = "ActionNeeded";
        else status = "Waiting";                                       // this level is done; wait for the next

        return new CustomerFollowupSummaryDto
        {
            CustomerId = customerId,
            CustomerName = name ?? "(unknown customer)",
            Email = email,
            Phone = phone,
            TotalDue = Math.Round(invoices.Sum(i => i.Balance), 2),
            TotalOverdue = Math.Round(overdue.Sum(i => i.Balance), 2),
            OverdueInvoiceCount = overdue.Count,
            MaxDaysOverdue = maxDays,
            OldestDueDate = overdue.Count == 0 ? null : overdue.Min(i => i.DueDate.Date),
            DueLevel = level?.Name,
            DueAction = level?.Action,
            BlockCredit = level?.BlockCredit ?? false,
            LastLevel = last?.LevelName,
            LastFollowupDate = last?.FollowupDate,
            NextActionDate = last?.NextActionDate,
            Status = status
        };
    }

    private Task<List<Invoice>> OpenInvoicesAsync(Guid tenantId, Guid? customerId) =>
        _db.Invoices.AsNoTracking()
            .Where(i => i.TenantId == tenantId && i.IsActive && i.Balance > 0
                        && !ClosedStatuses.Contains(i.Status)
                        && (customerId == null || i.CustomerId == customerId))
            .ToListAsync();

    private async Task<IReadOnlyList<FollowupLevelDto>> ActiveLevelsAsync(Guid tenantId) =>
        (await GetLevelsAsync(tenantId)).Where(l => l.IsActive).OrderBy(l => l.DaysOverdue).ToList();

    private async Task<Dictionary<Guid, CustomerFollowup>> LastFollowupsAsync(Guid tenantId, List<Guid> customerIds)
    {
        var logs = await _db.CustomerFollowups.AsNoTracking()
            .Where(f => f.TenantId == tenantId && customerIds.Contains(f.CustomerId))
            .ToListAsync();
        return logs.GroupBy(f => f.CustomerId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(f => f.FollowupDate).ThenByDescending(f => f.CreatedAt).First());
    }

    private static bool Valid(CreateFollowupLevelDto dto) =>
        !string.IsNullOrWhiteSpace(dto.Name) && dto.DaysOverdue >= 0 && dto.DaysOverdue <= 3650;

    private static CustomerFollowupDto Map(CustomerFollowup f) => new()
    {
        Id = f.Id,
        CustomerId = f.CustomerId,
        LevelName = f.LevelName,
        LevelDays = f.LevelDays,
        FollowupDate = f.FollowupDate,
        OverdueAmount = f.OverdueAmount,
        Note = f.Note,
        NextActionDate = f.NextActionDate,
        CreatedBy = f.CreatedBy
    };
}
