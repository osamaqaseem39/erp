using System.Text.RegularExpressions;
using ERP.Domain.Core;
using ERP.Shared.Abstractions;
using ERP.Shared.DTOs.Core;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Infrastructure.Numbering;

public sealed record SequenceDefault(string Key, string Label, string Prefix, int Padding = 5, string ResetPolicy = "Yearly");

/// <summary>Document types that get sequential numbers, with their out-of-the-box format.</summary>
public static class SequenceCatalog
{
    public static readonly IReadOnlyList<SequenceDefault> All =
    [
        new("crm.lead", "Leads", "LD"),
        new("crm.opportunity", "Opportunities", "OP"),
        // Sales documents restart each fiscal year (July–June by default): QT-2627-00001 (NUM-001).
        new("crm.quote", "Quotes", "QT", 5, ResetPolicies.FiscalYear),
        new("crm.salesOrder", "Sales orders", "SO", 5, ResetPolicies.FiscalYear),
        new("crm.saleEnquiry", "Sale enquiries", "SE"),
        new("crm.salePreCost", "Sale pre-costs", "PC"),
        new("sales.dispatchAdvice", "Dispatch advices", "DA", 5, ResetPolicies.FiscalYear),
        new("sales.invoice", "Sales invoices", "INV", 5, ResetPolicies.FiscalYear),
        new("finance.payment", "Payments and receipts", "PAY", 5, ResetPolicies.FiscalYear),
        new("procurement.supplierSample", "Supplier samples / quotations", "SMP", 5, ResetPolicies.FiscalYear),
        new("procurement.vendorEvaluation", "Vendor evaluations", "VE", 5, ResetPolicies.FiscalYear),
        new("procurement.poConversion", "PR / quotation to PO conversions", "CNV", 5, ResetPolicies.FiscalYear),
        new("procurement.poDispatch", "PO dispatches to vendors", "DSP", 5, ResetPolicies.FiscalYear),
        new("procurement.threeWayMatch", "3-way matches", "3WM", 5, ResetPolicies.FiscalYear),
        new("finance.paymentVoucher", "Supplier payment vouchers", "PV", 5, ResetPolicies.FiscalYear),
        new("planning.salesForecast", "Sales forecasts", "SF", 5, ResetPolicies.FiscalYear),
        new("planning.demandForecast", "Demand forecasts", "DF", 5, ResetPolicies.FiscalYear),
        new("planning.productionPlan", "Production plans", "PP", 5, ResetPolicies.FiscalYear),
        new("procurement.gatePass", "Inward gate passes", "GP", 5, ResetPolicies.FiscalYear),
        new("procurement.quarantine", "Quarantine receipts", "QR", 5, ResetPolicies.FiscalYear),
        new("procurement.incomingInspection", "Incoming QC inspections", "QCI", 5, ResetPolicies.FiscalYear),
        new("procurement.warehouseTransfer", "QA release & warehouse putaway", "WT", 5, ResetPolicies.FiscalYear),
        new("crm.customer", "Customers (created from leads)", "CU", 5, "Never"),
        // Given when a journal is posted (drafts carry a temporary DRAFT- number), so posted journals have no gaps.
        new("finance.journal", "Journals (on posting)", "JV", 5, ResetPolicies.FiscalYear),
    ];

    public static SequenceDefault? Find(string key) => All.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));
}

public static class ResetPolicies
{
    public const string Never = "Never";
    /// <summary>Restarts each January; the number carries the calendar year (QT-2026-00042).</summary>
    public const string Yearly = "Yearly";
    /// <summary>Restarts when a new fiscal year begins; the number carries the year, e.g. JV-2627-00001 for FY 2026-27.</summary>
    public const string FiscalYear = "FiscalYear";

    public static bool Resets(string policy) => policy is Yearly or FiscalYear;
}

public interface IDocumentNumberService
{
    /// <summary>Issues the next number for the current tenant, e.g. QT-2026-00042. Never returns the same number twice.</summary>
    Task<string> NextAsync(string key, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DocumentSequenceDto>> ListAsync(CancellationToken cancellationToken = default);
    Task<DocumentSequenceDto> UpdateAsync(string key, UpdateDocumentSequenceDto dto, CancellationToken cancellationToken = default);
}

/// <summary>
/// Per-tenant sequences. Each number is issued by a single UPDATE statement that increments and returns
/// the counter under a row lock, so concurrent requests get distinct, consecutive numbers.
/// A number taken by a request that later fails is not reused (sequences are near-gapless; statutory
/// gapless numbering for invoices is a Finance concern).
/// </summary>
public sealed class DocumentNumberService : IDocumentNumberService
{
    private static readonly Regex PrefixPattern = new("^[A-Za-z0-9]{1,20}$", RegexOptions.Compiled);

    private readonly DbContext _db;
    private readonly ITenantProvider _tenants;
    private readonly TimeProvider _clock;

    public DocumentNumberService(DbContext db, ITenantProvider tenants, TimeProvider clock)
    {
        _db = db;
        _tenants = tenants;
        _clock = clock;
    }

    private Guid TenantId => _tenants.GetTenantId() is Guid id && id != Guid.Empty
        ? id
        : throw new UnauthorizedException("Your session has no tenant. Please sign in again.");

    private int Year => _clock.GetUtcNow().Year;

    public async Task<string> NextAsync(string key, CancellationToken cancellationToken = default)
    {
        return await NextForTenantAsync(_db, TenantId, key, _clock.GetUtcNow().UtcDateTime, cancellationToken);
    }

    /// <summary>
    /// Issues the next number of a tenant's sequence for a document dated <paramref name="date"/>
    /// (the date decides the calendar or fiscal year the number belongs to).
    /// </summary>
    public static async Task<string> NextForTenantAsync(DbContext db, Guid tenantId, string key, DateTime date, CancellationToken cancellationToken = default)
    {
        var definition = SequenceCatalog.Find(key) ?? throw new KeyNotFoundException($"Unknown document sequence '{key}'.");
        await EnsureExistsAsync(db, tenantId, definition.Key, definition.Prefix, definition.Padding, definition.ResetPolicy,
            definition.ResetPolicy == ResetPolicies.Yearly ? date.Year : null, cancellationToken);
        var settings = await db.Set<DocumentSequence>().AsNoTracking()
            .Where(s => s.TenantId == tenantId && s.SequenceKey == definition.Key)
            .Select(s => new { s.Prefix, s.Padding, s.ResetPolicy }).SingleAsync(cancellationToken);
        var (period, label) = await PeriodAsync(db, tenantId, settings.ResetPolicy, date, cancellationToken);

        // Fiscal-year numbering keeps one counter per fiscal year, so a late posting into last year
        // continues last year's numbers instead of restarting the current count.
        var counterKey = definition.Key;
        if (settings.ResetPolicy == ResetPolicies.FiscalYear)
        {
            counterKey = PeriodKey(definition.Key, period);
            await EnsureExistsAsync(db, tenantId, counterKey, settings.Prefix, settings.Padding, ResetPolicies.Never, null, cancellationToken);
        }

        long value;
        if (db.Database.IsRelational())
        {
            value = (await db.Database
                .SqlQueryRaw<IssuedNumber>(IncrementSql(db), tenantId, counterKey, period)
                .ToListAsync(cancellationToken)).Single().Value;
        }
        else
        {
            // Non-relational test stores: same rules, without the row lock.
            var row = await db.Set<DocumentSequence>().SingleAsync(s => s.TenantId == tenantId && s.SequenceKey == counterKey, cancellationToken);
            var reset = ResetPolicies.Resets(row.ResetPolicy) && (row.LastResetYear ?? 0) != period;
            value = reset ? 1 : row.NextNumber;
            row.NextNumber = value + 1;
            if (ResetPolicies.Resets(row.ResetPolicy)) row.LastResetYear = period;
            await db.SaveChangesAsync(cancellationToken);
        }
        return Format(settings.Prefix, settings.ResetPolicy, label, value, settings.Padding);
    }

    /// <summary>The counter row for one fiscal year of a sequence, e.g. finance.journal@2026.</summary>
    public static string PeriodKey(string key, int period) => $"{key}@{period}";

    /// <summary>
    /// The counting period for a policy: the calendar year, or the start year of the fiscal year covering the date
    /// (falls back to the calendar year when no fiscal year covers it). The label is what goes into the number.
    /// </summary>
    public static async Task<(int Period, string Label)> PeriodAsync(DbContext db, Guid tenantId, string policy, DateTime date, CancellationToken cancellationToken = default)
    {
        // Contexts without fiscal years (some test models) number by calendar year.
        if (policy != ResetPolicies.FiscalYear || db.Model.FindEntityType(typeof(FiscalYear)) == null)
            return (date.Year, date.Year.ToString());
        var d = date.Date;
        var fy = await db.Set<FiscalYear>().AsNoTracking()
            .Where(f => f.TenantId == tenantId && f.StartDate <= d && f.EndDate >= d)
            .OrderByDescending(f => f.StartDate)
            .Select(f => new { f.StartDate, f.EndDate })
            .FirstOrDefaultAsync(cancellationToken);
        if (fy == null) return (date.Year, date.Year.ToString());
        var label = fy.StartDate.Year == fy.EndDate.Year
            ? fy.StartDate.Year.ToString()
            : $"{fy.StartDate.Year % 100:00}{fy.EndDate.Year % 100:00}";
        return (fy.StartDate.Year, label);
    }

    public async Task<IReadOnlyList<DocumentSequenceDto>> ListAsync(CancellationToken cancellationToken = default)
    {
        var tenantId = TenantId;
        var stored = await _db.Set<DocumentSequence>().AsNoTracking()
            .Where(s => s.TenantId == tenantId)
            .ToDictionaryAsync(s => s.SequenceKey, StringComparer.OrdinalIgnoreCase, cancellationToken);

        var now = _clock.GetUtcNow().UtcDateTime;
        var fiscal = await PeriodAsync(_db, tenantId, ResetPolicies.FiscalYear, now, cancellationToken);
        (int Period, string Label) PeriodOf(string policy) => policy == ResetPolicies.FiscalYear ? fiscal : (Year, Year.ToString());

        return SequenceCatalog.All.Select(d =>
        {
            if (!stored.TryGetValue(d.Key, out var s)) return ToDto(d, d.Prefix, d.Padding, d.ResetPolicy, 1, PeriodOf(d.ResetPolicy).Label);
            var p = PeriodOf(s.ResetPolicy);
            var next = s.ResetPolicy == ResetPolicies.FiscalYear
                ? (stored.TryGetValue(PeriodKey(d.Key, p.Period), out var c) ? c.NextNumber : 1)
                : NextFor(s, p.Period);
            return ToDto(d, s.Prefix, s.Padding, s.ResetPolicy, next, p.Label);
        }).ToList();
    }

    public async Task<DocumentSequenceDto> UpdateAsync(string key, UpdateDocumentSequenceDto dto, CancellationToken cancellationToken = default)
    {
        var definition = SequenceCatalog.Find(key) ?? throw new KeyNotFoundException($"Unknown document sequence '{key}'.");
        var tenantId = TenantId;
        await EnsureExistsAsync(_db, tenantId, definition.Key, definition.Prefix, definition.Padding, definition.ResetPolicy,
            definition.ResetPolicy == ResetPolicies.Yearly ? Year : null, cancellationToken);
        var sequence = await _db.Set<DocumentSequence>().SingleAsync(s => s.TenantId == tenantId && s.SequenceKey == definition.Key, cancellationToken);
        // NextAsync advances the counter with raw SQL, so a tracked copy can be stale. Validate against the database.
        await _db.Entry(sequence).ReloadAsync(cancellationToken);

        var errors = new List<string>();
        var prefix = dto.Prefix?.Trim() ?? "";
        if (!PrefixPattern.IsMatch(prefix)) errors.Add("Prefix must be 1–20 letters or digits.");
        if (dto.Padding is < 1 or > 10) errors.Add("Digits must be between 1 and 10.");
        if (dto.ResetPolicy is not (ResetPolicies.Never or ResetPolicies.Yearly or ResetPolicies.FiscalYear))
            errors.Add("Reset must be Never, Yearly or FiscalYear.");
        var (period, label) = await PeriodAsync(_db, tenantId, dto.ResetPolicy, _clock.GetUtcNow().UtcDateTime, cancellationToken);
        // Lowering the counter would hand out numbers that were already used.
        // Fiscal-year sequences count in a per-year row; "next number" means this fiscal year's.
        DocumentSequence? counter = null;
        if (dto.ResetPolicy == ResetPolicies.FiscalYear)
        {
            var counterKey = PeriodKey(definition.Key, period);
            await EnsureExistsAsync(_db, tenantId, counterKey, prefix.Length > 0 ? prefix.ToUpperInvariant() : definition.Prefix, dto.Padding, ResetPolicies.Never, null, cancellationToken);
            counter = await _db.Set<DocumentSequence>().SingleAsync(s => s.TenantId == tenantId && s.SequenceKey == counterKey, cancellationToken);
            await _db.Entry(counter).ReloadAsync(cancellationToken);
        }
        var floor = counter?.NextNumber ?? NextFor(sequence, period);
        if (dto.NextNumber < floor) errors.Add($"Next number can't be lower than {floor}; that would reuse numbers already issued.");
        if (errors.Count > 0) throw new ValidationException("The numbering settings are not valid.", errors);

        sequence.Prefix = prefix.ToUpperInvariant();
        sequence.Padding = dto.Padding;
        sequence.ResetPolicy = dto.ResetPolicy;
        if (counter != null) counter.NextNumber = dto.NextNumber;
        else sequence.NextNumber = dto.NextNumber;
        // A resetting sequence starts counting in the current period rather than resetting on the next issue.
        if (ResetPolicies.Resets(dto.ResetPolicy)) sequence.LastResetYear = period;
        sequence.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);

        return ToDto(definition, sequence.Prefix, sequence.Padding, sequence.ResetPolicy, counter?.NextNumber ?? sequence.NextNumber, label);
    }

    public static string Format(string prefix, string resetPolicy, int year, long number, int padding) =>
        Format(prefix, resetPolicy, year.ToString(), number, padding);

    public static string Format(string prefix, string resetPolicy, string periodLabel, long number, int padding) =>
        ResetPolicies.Resets(resetPolicy)
            ? $"{prefix}-{periodLabel}-{number.ToString().PadLeft(padding, '0')}"
            : $"{prefix}-{number.ToString().PadLeft(padding, '0')}";

    /// <summary>The number the next document will get, accounting for a pending reset.</summary>
    private static long NextFor(DocumentSequence s, int period) => ResetPolicies.Resets(s.ResetPolicy) && s.LastResetYear != period ? 1 : s.NextNumber;

    private static DocumentSequenceDto ToDto(SequenceDefault d, string prefix, int padding, string policy, long next, string label) => new()
    {
        Key = d.Key,
        Label = d.Label,
        Prefix = prefix,
        Padding = padding,
        ResetPolicy = policy,
        NextNumber = next,
        Preview = Format(prefix, policy, label, next, padding),
    };

    private static async Task EnsureExistsAsync(DbContext db, Guid tenantId, string key, string prefix, int padding, string policy, int? lastResetYear, CancellationToken cancellationToken)
    {
        var set = db.Set<DocumentSequence>();
        if (await set.AnyAsync(s => s.TenantId == tenantId && s.SequenceKey == key, cancellationToken)) return;

        var row = new DocumentSequence
        {
            TenantId = tenantId,
            SequenceKey = key,
            Prefix = prefix,
            Padding = padding,
            ResetPolicy = policy,
            NextNumber = 1,
            LastResetYear = lastResetYear,
        };
        set.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Another request created it first (unique index on TenantId + SequenceKey). Use theirs.
            db.Entry(row).State = EntityState.Detached;
        }
    }

    private static string IncrementSql(DbContext db)
    {
        var entity = db.Model.FindEntityType(typeof(DocumentSequence))!;
        var provider = db.Database.ProviderName ?? "";
        var isSqlServer = provider.Contains("SqlServer", StringComparison.OrdinalIgnoreCase);
        var table = isSqlServer && entity.GetSchema() is string schema
            ? $"[{schema}].[{entity.GetTableName()}]"
            : $"\"{entity.GetTableName()}\"";

        // {0} tenant, {1} key, {2} period (calendar year, or fiscal year start year). A reset issues 1 and leaves 2 as the next number.
        const string set = """
            SET NextNumber = CASE WHEN ResetPolicy = 'Yearly' AND COALESCE(LastResetYear, 0) <> {2} THEN 2 ELSE NextNumber + 1 END,
                LastResetYear = CASE WHEN ResetPolicy = 'Yearly' THEN {2} ELSE LastResetYear END
            """;
        return isSqlServer
            ? $"UPDATE {table} WITH (ROWLOCK, UPDLOCK) {set} OUTPUT inserted.NextNumber - 1 AS Value, inserted.Prefix, inserted.Padding, inserted.ResetPolicy WHERE TenantId = {{0}} AND SequenceKey = {{1}}"
            : $"UPDATE {table} {set} WHERE TenantId = {{0}} AND SequenceKey = {{1}} RETURNING NextNumber - 1 AS Value, Prefix, Padding, ResetPolicy";
    }

    internal sealed class IssuedNumber
    {
        public long Value { get; set; }
        public string Prefix { get; set; } = string.Empty;
        public int Padding { get; set; }
        public string ResetPolicy { get; set; } = string.Empty;
    }
}
