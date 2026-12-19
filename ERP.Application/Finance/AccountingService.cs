using ERP.Application.Core.Settings;
using ERP.Application.Interfaces.Finance;
using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Finance;

public class AccountingService : IAccountingService
{
    private const int DefaultMaxDepth = 10;

    private readonly IJournalRepository _journals;
    private readonly IChartOfAccountRepository _accounts;
    private readonly ERPDbContext? _db;
    private readonly ICoreSettingsService? _settings;

    public AccountingService(
        IJournalRepository journals,
        IChartOfAccountRepository accounts,
        ERPDbContext? db = null,
        ICoreSettingsService? settings = null)
    {
        _journals = journals;
        _accounts = accounts;
        _db = db;
        _settings = settings;
    }

    public async Task<Guid> AddChartOfAccountAsync(CreateChartOfAccountDto dto, Guid tenantId, Guid userId)
    {
        if (string.IsNullOrWhiteSpace(dto.AccountName))
            throw ValidationException.ForField("accountName", "Name is required.");

        var all = (await _accounts.GetAllAsync(tenantId)).ToList();
        ChartOfAccount? parent = null;
        if (dto.ParentAccountId.HasValue && dto.ParentAccountId != Guid.Empty)
            parent = all.FirstOrDefault(a => a.AccountId == dto.ParentAccountId.Value)
                ?? throw ValidationException.ForField("parentAccountId", "Parent group not found.");
        var accountType = string.IsNullOrWhiteSpace(dto.AccountType) ? parent?.AccountType ?? "Asset" : dto.AccountType.Trim();
        if (!IsValidControlType(dto.ControlType)) throw ValidationException.ForField("controlType", "Unknown control type.");
        if (!IsValidNormalBalance(dto.NormalBalance)) throw ValidationException.ForField("normalBalance", "Normal balance must be Debit or Credit.");
        await CheckParentAsync(parent, null, accountType, all, tenantId);
        CheckSingleControl(dto.ControlType, accountType, null, all);

        // Codes are permanent: a blank code is generated from the parent (parent code + next sequence).
        var code = string.IsNullOrWhiteSpace(dto.AccountCode) ? NextAccountCode(parent, all) : dto.AccountCode.Trim();
        CheckCodeDigits(code);
        if (all.Any(a => string.Equals(a.AccountCode, code, StringComparison.OrdinalIgnoreCase)))
            throw ValidationException.ForField("accountCode", $"Code {code} is already used.");

        var id = Guid.NewGuid();
        var entity = new ChartOfAccount
        {
            Id = id,
            AccountId = id,
            TenantId = tenantId,
            AccountCode = code,
            AccountName = dto.AccountName.Trim(),
            AccountType = accountType,
            NormalBalance = NormalizeBalance(dto.NormalBalance) ?? DefaultNormalBalance(accountType),
            ControlType = string.IsNullOrWhiteSpace(dto.ControlType) ? null : dto.ControlType.Trim(),
            SortOrder = all.Where(a => a.ParentAccountId == parent?.AccountId).Select(a => a.SortOrder).DefaultIfEmpty(0).Max() + 1,
            ParentAccountId = dto.ParentAccountId == Guid.Empty ? null : dto.ParentAccountId,
            CurrencyCode = dto.CurrencyCode ?? "USD",
            Remarks = dto.Remarks,
            IsActive = dto.IsActive,
            IsPostingAllowed = dto.IsPostingAllowed,
            CreatedBy = userId.ToString(),
            CreatedAt = DateTime.UtcNow
        };
        var created = await _accounts.AddAsync(entity);
        return created.AccountId;
    }

    public async Task<Guid> UpdateChartOfAccountAsync(UpdateChartOfAccountDto dto, Guid tenantId, Guid userId)
    {
        var id = dto.AccountId ?? dto.Id;
        var entity = await _accounts.GetByIdAsync(id, tenantId);
        if (entity == null) return Guid.Empty;
        var all = (await _accounts.GetAllAsync(tenantId)).ToList();
        var hasPostings = await HasPostingsAsync(entity.AccountId, tenantId);

        if (!IsValidControlType(dto.ControlType)) throw ValidationException.ForField("controlType", "Unknown control type.");
        if (!IsValidNormalBalance(dto.NormalBalance)) throw ValidationException.ForField("normalBalance", "Normal balance must be Debit or Credit.");
        if (!string.IsNullOrWhiteSpace(dto.AccountCode)
            && !string.Equals(dto.AccountCode.Trim(), entity.AccountCode, StringComparison.OrdinalIgnoreCase))
        {
            if (hasPostings) throw ValidationException.ForField("accountCode", "The code can't change once the account has postings.");
            CheckCodeDigits(dto.AccountCode.Trim());
            if (all.Any(a => a.AccountId != entity.AccountId && string.Equals(a.AccountCode, dto.AccountCode.Trim(), StringComparison.OrdinalIgnoreCase)))
                throw ValidationException.ForField("accountCode", $"Code {dto.AccountCode.Trim()} is already used.");
            entity.AccountCode = dto.AccountCode.Trim();
        }

        var newType = string.IsNullOrWhiteSpace(dto.AccountType) ? entity.AccountType : dto.AccountType.Trim();
        if (!string.Equals(newType, entity.AccountType, StringComparison.OrdinalIgnoreCase))
        {
            if (hasPostings) throw ValidationException.ForField("accountType", "The type can't change once the account has postings.");
            if (all.Any(a => a.ParentAccountId == entity.AccountId))
                throw ValidationException.ForField("accountType", "Change the type of the sub-accounts first, or move them out.");
        }
        var newParentId = dto.ParentAccountId.HasValue
            ? (dto.ParentAccountId == Guid.Empty ? null : dto.ParentAccountId)
            : entity.ParentAccountId;
        if (newParentId != entity.ParentAccountId || !string.Equals(newType, entity.AccountType, StringComparison.OrdinalIgnoreCase))
        {
            var parent = newParentId == null ? null : all.FirstOrDefault(a => a.AccountId == newParentId)
                ?? throw ValidationException.ForField("parentAccountId", "Parent group not found.");
            await CheckParentAsync(parent, entity, newType, all, tenantId);
        }
        var newControl = dto.ControlType == null ? entity.ControlType : (string.IsNullOrWhiteSpace(dto.ControlType) ? null : dto.ControlType.Trim());
        if (!string.Equals(newControl, entity.ControlType, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(newType, entity.AccountType, StringComparison.OrdinalIgnoreCase)
            || (dto.IsActive == true && !entity.IsActive))
            CheckSingleControl(newControl, newType, entity.AccountId, all);
        if (dto.IsActive == false && entity.IsActive) await CheckCanDeactivateAsync(entity, all, tenantId);
        if (dto.IsActive == true && !entity.IsActive) CheckCanActivate(entity, all);

        if (!string.IsNullOrWhiteSpace(dto.AccountName)) entity.AccountName = dto.AccountName.Trim();
        entity.AccountType = newType;
        if (dto.Remarks != null) entity.Remarks = dto.Remarks;
        if (newParentId != entity.ParentAccountId)
        {
            entity.ParentAccountId = newParentId;
            entity.SortOrder = all.Where(a => a.ParentAccountId == newParentId && a.AccountId != entity.AccountId)
                .Select(a => a.SortOrder).DefaultIfEmpty(0).Max() + 1;
        }
        if (dto.CurrencyCode != null) entity.CurrencyCode = dto.CurrencyCode;
        if (dto.IsActive.HasValue) entity.IsActive = dto.IsActive.Value;
        if (dto.IsPostingAllowed.HasValue) entity.IsPostingAllowed = dto.IsPostingAllowed.Value;
        if (dto.NormalBalance != null) entity.NormalBalance = NormalizeBalance(dto.NormalBalance) ?? DefaultNormalBalance(entity.AccountType);
        if (dto.ControlType != null) entity.ControlType = string.IsNullOrWhiteSpace(dto.ControlType) ? null : dto.ControlType.Trim();
        entity.UpdatedBy = userId.ToString();
        entity.UpdatedAt = DateTime.UtcNow;

        await _accounts.UpdateAsync(entity);
        return entity.AccountId;
    }

    public async Task<bool> DeleteChartOfAccountAsync(Guid accountId, Guid tenantId)
    {
        var check = await CheckChartOfAccountDeleteAsync(accountId, tenantId);
        if (!check.CanDelete) return false;
        return await _accounts.DeleteAsync(accountId, tenantId);
    }

    /// <summary>Delete is allowed only with no postings, no children and no subledger links. The UI asks first.</summary>
    public async Task<ChartOfAccountDeleteCheckDto> CheckChartOfAccountDeleteAsync(Guid accountId, Guid tenantId)
    {
        var result = new ChartOfAccountDeleteCheckDto();
        var entity = await _accounts.GetByIdAsync(accountId, tenantId);
        if (entity == null) { result.Reasons.Add("Account not found."); return result; }

        var all = (await _accounts.GetAllAsync(tenantId)).ToList();
        var children = all.Count(a => a.ParentAccountId == accountId);
        if (children > 0) result.Reasons.Add($"Has {children} child account(s).");

        if (_db != null)
        {
            var links = await _db.ChartOfAccounts.AsNoTracking()
                .Where(a => a.AccountId == accountId && a.TenantId == tenantId)
                .Select(a => new
                {
                    Postings = a.JournalEntries.Count(),
                    Banks = a.BankAccounts.Count(),
                    Assets = a.FixedAssets.Count(),
                    Budgets = a.Budgets.Count(),
                    Taxes = a.TaxCodes.Count(),
                    Lines = a.InvoiceLines.Count() + a.BillLines.Count(),
                })
                .FirstOrDefaultAsync();
            if (links != null)
            {
                if (links.Postings > 0) result.Reasons.Add($"Has {links.Postings} journal posting(s). Deactivate it instead.");
                if (links.Banks > 0) result.Reasons.Add("Linked to a bank account.");
                if (links.Assets > 0) result.Reasons.Add("Linked to fixed assets.");
                if (links.Budgets > 0) result.Reasons.Add("Used in budgets.");
                if (links.Taxes > 0) result.Reasons.Add("Used by tax codes.");
                if (links.Lines > 0) result.Reasons.Add("Used on invoice or bill lines.");
            }
            if (await _db.Set<AccountDefault>().AsNoTracking().AnyAsync(d => d.TenantId == tenantId && d.AccountId == accountId))
                result.Reasons.Add("Set as an account default.");
        }

        result.CanDelete = result.Reasons.Count == 0;
        return result;
    }

    public async Task<bool> SetChartOfAccountStatusAsync(Guid accountId, bool isActive, Guid tenantId, Guid userId)
    {
        var entity = await _accounts.GetByIdAsync(accountId, tenantId);
        if (entity == null) return false;
        if (entity.IsActive == isActive) return true;
        var all = (await _accounts.GetAllAsync(tenantId)).ToList();
        if (isActive) { CheckCanActivate(entity, all); CheckSingleControl(entity.ControlType, entity.AccountType, entity.AccountId, all); }
        else await CheckCanDeactivateAsync(entity, all, tenantId);
        entity.IsActive = isActive;
        entity.UpdatedBy = userId.ToString();
        entity.UpdatedAt = DateTime.UtcNow;
        await _accounts.UpdateAsync(entity);
        return true;
    }

    /// <summary>Sets SortOrder for siblings in the given order. All ids must share one parent.</summary>
    public async Task<bool> ReorderChartOfAccountsAsync(ReorderChartOfAccountsDto dto, Guid tenantId, Guid userId)
    {
        if (dto.AccountIds.Count == 0) return false;
        var all = (await _accounts.GetAllAsync(tenantId)).ToDictionary(a => a.AccountId);
        if (dto.AccountIds.Any(id => !all.ContainsKey(id))) return false;
        if (dto.AccountIds.Select(id => all[id].ParentAccountId).Distinct().Count() != 1) return false;
        for (var i = 0; i < dto.AccountIds.Count; i++)
        {
            var a = all[dto.AccountIds[i]];
            if (a.SortOrder == i + 1) continue;
            a.SortOrder = i + 1;
            a.UpdatedBy = userId.ToString();
            a.UpdatedAt = DateTime.UtcNow;
            await _accounts.UpdateAsync(a);
        }
        return true;
    }

    /// <summary>Chart tree with posted balances for the period, rolled up into parent groups.</summary>
    public async Task<IEnumerable<GlSummaryNodeDto>> GetGlSummaryAsync(Guid tenantId, DateTime? fromDate, DateTime? toDate)
    {
        var accounts = (await _accounts.GetAllAsync(tenantId)).ToList();
        var sums = new Dictionary<Guid, (decimal Dr, decimal Cr)>();
        if (_db != null)
        {
            var q = _db.JournalEntries.AsNoTracking()
                .Where(e => e.TenantId == tenantId && JournalStatuses.InLedger.Contains(e.Journal.Status));
            if (fromDate.HasValue) { var f = fromDate.Value.Date; q = q.Where(e => e.Journal.JournalDate >= f); }
            if (toDate.HasValue) { var t = toDate.Value.Date.AddDays(1); q = q.Where(e => e.Journal.JournalDate < t); }
            sums = (await q.GroupBy(e => e.AccountId)
                    .Select(g => new { g.Key, Dr = g.Sum(x => x.Debit), Cr = g.Sum(x => x.Credit) })
                    .ToListAsync())
                .ToDictionary(x => x.Key, x => (x.Dr, x.Cr));
        }

        var byParent = accounts.ToLookup(a => a.ParentAccountId);
        GlSummaryNodeDto Build(ChartOfAccount a, int level)
        {
            var normal = a.NormalBalance ?? DefaultNormalBalance(a.AccountType);
            var node = new GlSummaryNodeDto
            {
                AccountId = a.AccountId, ParentAccountId = a.ParentAccountId, AccountCode = a.AccountCode, AccountName = a.AccountName,
                AccountType = a.AccountType, NormalBalance = normal, ControlType = a.ControlType,
                IsPostable = a.IsPostingAllowed && !byParent[a.AccountId].Any(), IsActive = a.IsActive, Level = level,
            };
            sums.TryGetValue(a.AccountId, out var own);
            node.Debit = own.Dr;
            node.Credit = own.Cr;
            foreach (var c in byParent[a.AccountId].OrderBy(x => x.SortOrder).ThenBy(x => x.AccountCode))
            {
                var child = Build(c, level + 1);
                node.Children.Add(child);
                node.Debit += child.Debit;
                node.Credit += child.Credit;
            }
            node.Balance = normal == "Credit" ? node.Credit - node.Debit : node.Debit - node.Credit;
            return node;
        }

        return byParent[null].OrderBy(x => x.SortOrder).ThenBy(x => x.AccountCode).Select(a => Build(a, 1)).ToList();
    }

    /// <summary>Posted lines for an account (and its sub-accounts, for a group) with opening and running balance.</summary>
    public async Task<AccountTransactionsReportDto?> GetAccountTransactionsAsync(Guid accountId, Guid tenantId, DateTime? fromDate, DateTime? toDate,
        bool includeSubAccounts = true, string? subledger = null)
    {
        var all = (await _accounts.GetAllAsync(tenantId)).ToList();
        var account = all.FirstOrDefault(a => a.AccountId == accountId);
        if (account == null || _db == null) return null;

        var ids = new HashSet<Guid> { accountId };
        var hasChildren = all.Any(a => a.ParentAccountId == accountId);
        for (var grew = includeSubAccounts; grew;)
        {
            grew = false;
            foreach (var a in all.Where(a => a.ParentAccountId.HasValue && ids.Contains(a.ParentAccountId.Value) && !ids.Contains(a.AccountId)).ToList())
                grew |= ids.Add(a.AccountId);
        }
        var byId = all.ToDictionary(a => a.AccountId);
        var normal = account.NormalBalance ?? DefaultNormalBalance(account.AccountType);
        decimal Signed(decimal dr, decimal cr) => normal == "Credit" ? cr - dr : dr - cr;

        var posted = _db.JournalEntries.AsNoTracking()
            .Where(e => e.TenantId == tenantId && ids.Contains(e.AccountId) && JournalStatuses.InLedger.Contains(e.Journal.Status));
        // Sub-ledger view of a control account: lines tied to a document of one kind, or tied to none.
        var kinds = await posted.Select(e => e.EntityReferenceTable ?? e.Journal.EntityReferenceTable).Distinct().ToListAsync();
        var sub = subledger?.Trim();
        if (!string.IsNullOrEmpty(sub) && !sub.Equals("all", StringComparison.OrdinalIgnoreCase))
            posted = sub.Equals("unassigned", StringComparison.OrdinalIgnoreCase)
                ? posted.Where(e => e.EntityReferenceTable == null && e.Journal.EntityReferenceTable == null)
                : posted.Where(e => (e.EntityReferenceTable ?? e.Journal.EntityReferenceTable) == sub);
        var from = fromDate?.Date;
        var toExcl = toDate?.Date.AddDays(1);

        var report = new AccountTransactionsReportDto
        {
            AccountId = account.AccountId, AccountCode = account.AccountCode, AccountName = account.AccountName,
            NormalBalance = normal, FromDate = from, ToDate = toDate?.Date,
            AccountType = account.AccountType, ControlType = account.ControlType, IsGroup = hasChildren || !account.IsPostingAllowed,
            IncludesSubAccounts = includeSubAccounts && hasChildren, Subledger = string.IsNullOrEmpty(sub) ? "all" : sub,
            SubledgerKinds = kinds.Where(k => k != null).Select(k => k!).OrderBy(k => k).ToList(),
            Path = Ancestors(account, byId).Select(a => new AccountPathItemDto { AccountId = a.AccountId, AccountCode = a.AccountCode, AccountName = a.AccountName }).ToList(),
        };
        if (from.HasValue)
        {
            var open = await posted.Where(e => e.Journal.JournalDate < from.Value)
                .GroupBy(_ => 1).Select(g => new { Dr = g.Sum(x => x.Debit), Cr = g.Sum(x => x.Credit) }).FirstOrDefaultAsync();
            report.OpeningBalance = open == null ? 0 : Signed(open.Dr, open.Cr);
        }

        var period = posted;
        if (from.HasValue) period = period.Where(e => e.Journal.JournalDate >= from.Value);
        if (toExcl.HasValue) period = period.Where(e => e.Journal.JournalDate < toExcl.Value);
        var lines = await period
            .OrderBy(e => e.Journal.JournalDate).ThenBy(e => e.Journal.JournalNumber).ThenBy(e => e.CreatedAt)
            .Select(e => new
            {
                e.Journal.JournalDate, e.Journal.JournalNumber, e.Journal.JournalType, e.Journal.Description,
                e.Narration, e.AccountId, e.Debit, e.Credit, e.JournalId,
                e.Journal.EntityReferenceTable, e.Journal.EntityReferenceId,
            })
            .ToListAsync();

        var running = report.OpeningBalance;
        foreach (var l in lines)
        {
            running += Signed(l.Debit, l.Credit);
            report.Items.Add(new AccountTransactionLineDto
            {
                Date = l.JournalDate, JournalNumber = l.JournalNumber, JournalType = l.JournalType,
                Description = string.IsNullOrWhiteSpace(l.Narration) ? l.Description : l.Narration,
                AccountCode = byId.GetValueOrDefault(l.AccountId)?.AccountCode,
                AccountName = byId.GetValueOrDefault(l.AccountId)?.AccountName,
                Debit = l.Debit, Credit = l.Credit, Balance = running, JournalId = l.JournalId,
                SourceTable = l.EntityReferenceTable, SourceId = l.EntityReferenceId,
            });
            report.TotalDebit += l.Debit;
            report.TotalCredit += l.Credit;
        }
        report.ClosingBalance = running;
        return report;
    }

    private static IEnumerable<ChartOfAccount> Ancestors(ChartOfAccount account, Dictionary<Guid, ChartOfAccount> byId)
    {
        var chain = new List<ChartOfAccount>();
        for (var p = account.ParentAccountId; p != null && byId.TryGetValue(p.Value, out var parent) && chain.Count < 32; p = parent.ParentAccountId)
            chain.Insert(0, parent);
        return chain;
    }

    private sealed record SeedAccount(string Code, string Name, string Type, string? Parent, bool Postable = true, string? Control = null, string? Normal = null);

    /// <summary>Generic starter chart: reporting groups at levels 1–2, posting accounts below. Edit freely after seeding.</summary>
    private static readonly SeedAccount[] DefaultChart =
    {
        new("1000", "Assets", "Asset", null, false),
        new("1100", "Current assets", "Asset", "1000", false),
        new("1110", "Cash on hand", "Asset", "1100", true, "Cash"),
        new("1120", "Bank accounts", "Asset", "1100", true, "Bank"),
        new("1130", "Accounts receivable", "Asset", "1100", true, "Receivables"),
        new("1140", "Inventory", "Asset", "1100", true, "Inventory"),
        new("1150", "Input tax receivable", "Asset", "1100", true, "Tax"),
        new("1160", "Advances to suppliers", "Asset", "1100"),
        new("1170", "Prepaid expenses", "Asset", "1100"),
        new("1180", "Employee advances", "Asset", "1100", true, "Employees"),
        new("1200", "Non-current assets", "Asset", "1000", false),
        new("1210", "Fixed assets at cost", "Asset", "1200", true, "FixedAssets"),
        new("1220", "Accumulated depreciation", "Asset", "1200", true, null, "Credit"),
        new("1230", "Long-term deposits", "Asset", "1200"),

        new("2000", "Liabilities", "Liability", null, false),
        new("2100", "Current liabilities", "Liability", "2000", false),
        new("2110", "Accounts payable", "Liability", "2100", true, "Payables"),
        new("2120", "Output tax payable", "Liability", "2100", true, "Tax"),
        new("2130", "Withholding tax payable", "Liability", "2100", true, "Tax"),
        new("2140", "Salaries payable", "Liability", "2100", true, "Employees"),
        new("2150", "Customer advances", "Liability", "2100"),
        new("2160", "Accrued expenses", "Liability", "2100"),
        new("2200", "Non-current liabilities", "Liability", "2000", false),
        new("2210", "Long-term loans", "Liability", "2200"),

        new("3000", "Equity", "Equity", null, false),
        new("3100", "Owner's capital", "Equity", "3000"),
        new("3200", "Retained earnings", "Equity", "3000"),
        new("3300", "Owner's drawings", "Equity", "3000", true, null, "Debit"),

        new("4000", "Income", "Revenue", null, false),
        new("4100", "Sales revenue", "Revenue", "4000"),
        new("4200", "Service revenue", "Revenue", "4000"),
        new("4300", "Sales returns and discounts", "Revenue", "4000", true, null, "Debit"),
        new("4400", "Other income", "Revenue", "4000", false),
        new("4410", "Exchange gain", "Revenue", "4400"),
        new("4420", "Interest income", "Revenue", "4400"),

        new("5000", "Cost of sales", "Expense", null, false),
        new("5100", "Cost of goods sold", "Expense", "5000"),
        new("5200", "Purchase returns", "Expense", "5000", true, null, "Credit"),
        new("5300", "Freight in", "Expense", "5000"),
        new("5400", "Stock adjustments", "Expense", "5000"),

        new("6000", "Operating expenses", "Expense", null, false),
        new("6100", "Salaries and wages", "Expense", "6000"),
        new("6200", "Rent", "Expense", "6000"),
        new("6300", "Utilities", "Expense", "6000"),
        new("6400", "Office supplies", "Expense", "6000"),
        new("6500", "Repairs and maintenance", "Expense", "6000"),
        new("6600", "Travel", "Expense", "6000"),
        new("6700", "Depreciation", "Expense", "6000"),
        new("6800", "Bank charges", "Expense", "6000"),
        new("6900", "Exchange loss", "Expense", "6000"),
        new("6950", "Miscellaneous expenses", "Expense", "6000"),
    };

    private static readonly (string Purpose, string Code)[] DefaultPurposes =
    {
        (AccountPurposes.Cash, "1110"),
        (AccountPurposes.BankClearing, "1120"),
        (AccountPurposes.AccountsReceivable, "1130"),
        (AccountPurposes.Inventory, "1140"),
        (AccountPurposes.InputTax, "1150"),
        (AccountPurposes.AccumulatedDepreciation, "1220"),
        (AccountPurposes.AccountsPayable, "2110"),
        (AccountPurposes.OutputTax, "2120"),
        (AccountPurposes.WithholdingTaxPayable, "2130"),
        (AccountPurposes.RetainedEarnings, "3200"),
        (AccountPurposes.SalesRevenue, "4100"),
        (AccountPurposes.SalesReturns, "4300"),
        (AccountPurposes.ExchangeGain, "4410"),
        (AccountPurposes.CostOfGoodsSold, "5100"),
        (AccountPurposes.PurchaseReturns, "5200"),
        (AccountPurposes.StockAdjustment, "5400"),
        (AccountPurposes.DepreciationExpense, "6700"),
        (AccountPurposes.ExchangeLoss, "6900"),
    };

    private async Task<bool> HasPostingsAsync(Guid accountId, Guid tenantId)
        => _db != null && await _db.JournalEntries.AsNoTracking().AnyAsync(e => e.TenantId == tenantId && e.AccountId == accountId);

    /// <summary>Rejects lines on control accounts in manual journals; their detail belongs to a subledger.</summary>
    public async Task<string?> CheckManualJournalAccountsAsync(IEnumerable<Guid> accountIds, Guid tenantId, Guid? allowedCashOrBank = null)
    {
        var ids = accountIds.Where(id => id != Guid.Empty && id != allowedCashOrBank).Distinct().ToList();
        if (ids.Count == 0 || _db == null) return null;
        var hit = await _db.ChartOfAccounts.AsNoTracking()
            .Where(a => a.TenantId == tenantId && ids.Contains(a.AccountId) && a.ControlType != null)
            .Select(a => new { a.AccountCode, a.AccountName, a.ControlType })
            .FirstOrDefaultAsync();
        return hit == null ? null : $"{hit.AccountCode} {hit.AccountName} is a {hit.ControlType} control account; post through its module instead.";
    }

    /// <summary>Control types that may have more than one active control account (several banks, tills, input and output tax).</summary>
    private static readonly string[] MultiControlTypes = ["Bank", "Cash", "Tax"];

    /// <summary>
    /// A parent must be an active group of the same type with no postings of its own (bank and cash
    /// controls may hold detail ledgers), must not create a cycle, and the subtree must stay within depth.
    /// </summary>
    private async Task CheckParentAsync(ChartOfAccount? parent, ChartOfAccount? moving, string accountType, List<ChartOfAccount> all, Guid tenantId)
    {
        if (parent == null) return;
        var name = $"{parent.AccountCode} {parent.AccountName}";
        if (!parent.IsActive) throw ValidationException.ForField("parentAccountId", $"{name} is inactive.");
        if (!string.Equals(parent.AccountType, accountType, StringComparison.OrdinalIgnoreCase))
            throw ValidationException.ForField("parentAccountId", $"{name} is a {parent.AccountType} group; the account must be {parent.AccountType} too.");
        var detailLedger = parent.ControlType != null && MultiControlTypes.Contains(parent.ControlType, StringComparer.OrdinalIgnoreCase);
        if (!detailLedger && await HasPostingsAsync(parent.AccountId, tenantId))
            throw ValidationException.ForField("parentAccountId", $"{name} already has postings, so it can't become a group.");

        var depth = 1;
        for (var p = parent; p != null; p = p.ParentAccountId == null ? null : all.FirstOrDefault(a => a.AccountId == p.ParentAccountId))
        {
            if (moving != null && p.AccountId == moving.AccountId)
                throw ValidationException.ForField("parentAccountId", "An account can't be moved under itself or one of its sub-accounts.");
            if (++depth > DefaultMaxDepth + 1) break;
        }
        var subtree = moving == null ? 1 : SubtreeDepth(moving.AccountId, all);
        if (depth - 1 + subtree > DefaultMaxDepth)
            throw ValidationException.ForField("parentAccountId", $"The chart can be at most {DefaultMaxDepth} levels deep.");
    }

    private static int SubtreeDepth(Guid id, List<ChartOfAccount> all) =>
        1 + all.Where(a => a.ParentAccountId == id).Select(a => SubtreeDepth(a.AccountId, all)).DefaultIfEmpty(0).Max();

    /// <summary>
    /// One active control account per control type on each side (e.g. one Employees asset and one Employees
    /// liability), except bank, cash and tax which can have several.
    /// </summary>
    private static void CheckSingleControl(string? controlType, string accountType, Guid? self, List<ChartOfAccount> all)
    {
        if (string.IsNullOrWhiteSpace(controlType) || MultiControlTypes.Contains(controlType.Trim(), StringComparer.OrdinalIgnoreCase)) return;
        var other = all.FirstOrDefault(a => a.AccountId != self && a.IsActive && string.Equals(a.ControlType, controlType.Trim(), StringComparison.OrdinalIgnoreCase)
            && string.Equals(a.AccountType, accountType, StringComparison.OrdinalIgnoreCase));
        if (other != null)
            throw ValidationException.ForField("controlType", $"{other.AccountCode} {other.AccountName} is already the {controlType.Trim()} control account for {accountType}.");
    }

    private async Task CheckCanDeactivateAsync(ChartOfAccount entity, List<ChartOfAccount> all, Guid tenantId)
    {
        var kids = all.Count(a => a.ParentAccountId == entity.AccountId && a.IsActive);
        if (kids > 0) throw ValidationException.ForField("isActive", $"Deactivate its {kids} active sub-account(s) first.");
        if (_db != null && await _db.AccountDefaults.AsNoTracking().AnyAsync(d => d.TenantId == tenantId && d.AccountId == entity.AccountId && d.IsActive))
            throw ValidationException.ForField("isActive", "It's used by an account mapping. Point the mapping at another account first.");
    }

    private static void CheckCanActivate(ChartOfAccount entity, List<ChartOfAccount> all)
    {
        var parent = entity.ParentAccountId == null ? null : all.FirstOrDefault(a => a.AccountId == entity.ParentAccountId);
        if (parent is { IsActive: false })
            throw ValidationException.ForField("isActive", $"Activate the parent group {parent.AccountCode} {parent.AccountName} first.");
    }

    /// <summary>Parent code + 2-digit sequence for children (1000 → 100001); next 1000-block for roots. Never reuses a code.</summary>
    /// <summary>Account codes are digits only (e.g. 1120, 112001), as in the standard chart.</summary>
    internal static void CheckCodeDigits(string code)
    {
        if (code.Length == 0 || !code.All(char.IsAsciiDigit))
            throw ValidationException.ForField("accountCode", $"Account code {code} must contain digits only, e.g. 1120.");
    }

    internal static string NextAccountCode(ChartOfAccount? parent, IReadOnlyList<ChartOfAccount> all)
    {
        if (parent == null)
        {
            var top = all.Where(a => a.ParentAccountId == null).Select(a => long.TryParse(a.AccountCode, out var n) ? n : 0).DefaultIfEmpty(0).Max();
            return ((top / 1000 + 1) * 1000).ToString();
        }
        var prefix = parent.AccountCode;
        var used = all
            .Where(a => a.AccountCode.Length > prefix.Length && a.AccountCode.StartsWith(prefix, StringComparison.Ordinal))
            .Select(a => int.TryParse(a.AccountCode[prefix.Length..], out var n) ? n : 0)
            .DefaultIfEmpty(0).Max();
        var next = used + 1;
        return prefix + next.ToString(next < 100 ? "D2" : "D3");
    }

    internal static string DefaultNormalBalance(string? accountType)
        => accountType?.Trim().ToLowerInvariant() is "asset" or "expense" ? "Debit" : "Credit";

    private static string? NormalizeBalance(string? v)
        => string.IsNullOrWhiteSpace(v) ? null : v.Trim().StartsWith("c", StringComparison.OrdinalIgnoreCase) ? "Credit" : "Debit";

    private static bool IsValidNormalBalance(string? v)
        => string.IsNullOrWhiteSpace(v) || v.Trim().Equals("Debit", StringComparison.OrdinalIgnoreCase) || v.Trim().Equals("Credit", StringComparison.OrdinalIgnoreCase);

    private static bool IsValidControlType(string? v)
        => string.IsNullOrWhiteSpace(v) || GlControlTypes.All.Contains(v.Trim(), StringComparer.OrdinalIgnoreCase);

    public async Task<ChartOfAccountDto?> GetChartOfAccountByIdAsync(Guid accountId, Guid tenantId)
    {
        var entity = await _accounts.GetByIdAsync(accountId, tenantId);
        if (entity == null) return null;
        var all = (await _accounts.GetAllAsync(tenantId)).ToList();
        return MapAccount(entity, all);
    }

    public async Task<IEnumerable<ChartOfAccountDto>> GetAllChartOfAccountsAsync(
        Guid tenantId, string? accountType = null, bool? isActive = null,
        int? level = null, Guid? parentAccountId = null, bool? postingOnly = null)
    {
        var entities = (await _accounts.GetAllAsync(tenantId, accountType, isActive)).ToList();
        var mapped = entities.Select(e => MapAccount(e, entities)).ToList();

        if (parentAccountId.HasValue)
            mapped = mapped.Where(a => a.ParentAccountId == parentAccountId).ToList();
        if (level.HasValue)
            mapped = mapped.Where(a => a.Level == level.Value).ToList();
        if (postingOnly == true)
            mapped = mapped.Where(a => a.IsPostingAllowed == true && a.HasChildren != true).ToList();

        return mapped.OrderBy(a => a.AccountCode);
    }

    public async Task<int> SeedDefaultChartOfAccountsAsync(Guid tenantId, Guid userId)
    {
        var existing = (await _accounts.GetAllAsync(tenantId)).ToList();
        if (existing.Count > 0) return 0;

        var ids = new Dictionary<string, Guid>();
        var count = 0;
        foreach (var s in DefaultChart)
        {
            var id = await AddChartOfAccountAsync(new CreateChartOfAccountDto
            {
                AccountCode = s.Code,
                AccountName = s.Name,
                AccountType = s.Type,
                ParentAccountId = s.Parent == null ? null : ids.GetValueOrDefault(s.Parent),
                IsPostingAllowed = s.Postable,
                ControlType = s.Control,
                NormalBalance = s.Normal,
                IsActive = true
            }, tenantId, userId);
            if (id == Guid.Empty) continue;
            ids[s.Code] = id;
            count++;
        }

        // Map posting purposes so documents post to the new chart immediately.
        if (_db != null)
        {
            foreach (var (purpose, code) in DefaultPurposes)
            {
                if (!ids.TryGetValue(code, out var accountId)) continue;
                if (await _db.AccountDefaults.AnyAsync(d => d.TenantId == tenantId && d.Purpose == purpose)) continue;
                var did = Guid.NewGuid();
                _db.AccountDefaults.Add(new AccountDefault
                {
                    Id = did, AccountDefaultId = did, TenantId = tenantId, Purpose = purpose, AccountId = accountId,
                    IsActive = true, CreatedBy = userId.ToString(), CreatedAt = DateTime.UtcNow,
                });
            }
            await _db.SaveChangesAsync();
        }
        return count;
    }

    public async Task<VoucherDefaultsDto> GetVoucherDefaultsAsync(Guid tenantId)
    {
        var result = new VoucherDefaultsDto();
        if (_settings == null) return result;

        var cashRaw = await _settings.GetValueAsync(SettingsCatalog.LastCashOrBankAccountIdKey);
        if (Guid.TryParse(cashRaw, out var cashId) && cashId != Guid.Empty)
        {
            var account = await _accounts.GetByIdAsync(cashId, tenantId);
            if (account is { IsActive: true, IsPostingAllowed: true })
            {
                result.CashOrBankAccountId = cashId;
                result.CashOrBankAccountCode = account.AccountCode;
                result.CashOrBankAccountName = account.AccountName;
            }
        }

        var ccRaw = await _settings.GetValueAsync(SettingsCatalog.LastCostCenterIdKey);
        if (Guid.TryParse(ccRaw, out var ccId) && ccId != Guid.Empty)
        {
            if (tenantId != Guid.Empty && (_db == null || await _db.CostCenters.AsNoTracking()
                    .AnyAsync(c => c.CostCenterId == ccId && c.IsActive && c.TenantId == tenantId)))
                result.CostCenterId = ccId;
        }

        return result;
    }

    public async Task<Guid> AddJournalAsync(JournalCreateDto dto, Guid tenantId, Guid userId)
    {
        var idemKey = string.IsNullOrWhiteSpace(dto.IdempotencyKey) ? null : dto.IdempotencyKey.Trim();
        if (idemKey != null && _db != null)
        {
            var prior = await _db.Journals.AsNoTracking()
                .Where(j => j.TenantId == tenantId && j.IdempotencyKey == idemKey)
                .Select(j => (Guid?)j.JournalId)
                .FirstOrDefaultAsync();
            if (prior.HasValue) return prior.Value;
        }
        var journalType = string.IsNullOrWhiteSpace(dto.JournalType) ? "Adjustment" : dto.JournalType.Trim();
        var isPayment = IsPaymentVoucher(journalType);
        var isReceipt = IsReceiptVoucher(journalType);
        var isTypedCashBank = isPayment || isReceipt;

        var offsetLines = ResolveOffsetLines(dto);
        if (isTypedCashBank && offsetLines.Count > 0)
        {
            VoucherDefaultsDto? defaults = null;
            if (dto.CashOrBankAccountId == null || dto.CashOrBankAccountId == Guid.Empty)
            {
                defaults = await GetVoucherDefaultsAsync(tenantId);
                if (defaults.CashOrBankAccountId.HasValue)
                    dto.CashOrBankAccountId = defaults.CashOrBankAccountId;
            }

            if (dto.CashOrBankAccountId == null || dto.CashOrBankAccountId == Guid.Empty)
                return Guid.Empty;
            if (offsetLines.All(l => l.AccountId == Guid.Empty || l.Amount <= 0))
                return Guid.Empty;

            // Apply last cost center to offset lines that omit one.
            defaults ??= await GetVoucherDefaultsAsync(tenantId);
            if (defaults.CostCenterId.HasValue)
            {
                foreach (var line in offsetLines.Where(l => l.CostCenterId == null || l.CostCenterId == Guid.Empty))
                    line.CostCenterId = defaults.CostCenterId;
            }
        }

        if (_db != null && isTypedCashBank)
        {
            foreach (var line in offsetLines)
            {
                var error = await AnalyticService.ValidateAsync(_db, tenantId, line.AnalyticDistribution);
                if (error != null) throw new ERP.Shared.Exceptions.ValidationException(error);
            }
        }

        var id = Guid.NewGuid();
        var entity = new Journal
        {
            Id = id,
            JournalId = id,
            TenantId = tenantId,
            JournalType = journalType,
            ReferenceNo = dto.ReferenceNo,
            JournalDate = dto.JournalDate == default ? DateTime.UtcNow.Date : dto.JournalDate,
            ReferenceDate = dto.ReferenceDate,
            Description = dto.Description,
            CurrencyCode = dto.CurrencyCode ?? "USD",
            ExchangeRate = dto.ExchangeRate ?? 1m,
            ChequeNumber = dto.ChequeNumber,
            ChequeStatus = string.IsNullOrWhiteSpace(dto.ChequeNumber) ? null : "Outstanding",
            ChequeStatusAt = string.IsNullOrWhiteSpace(dto.ChequeNumber) ? null : DateTime.UtcNow,
            PaidBy = dto.PaidBy,
            ReceivedBy = dto.ReceivedBy,
            CashOrBankAccountId = dto.CashOrBankAccountId,
            InvoiceNumber = string.IsNullOrWhiteSpace(dto.InvoiceNumber) ? null : dto.InvoiceNumber.Trim(),
            EntityReferenceTable = string.IsNullOrWhiteSpace(dto.EntityReferenceTable) ? null : dto.EntityReferenceTable.Trim(),
            EntityReferenceId = dto.EntityReferenceId,
            Status = "Draft",
            JournalNumber = BuildJournalNumber(journalType, id),
            IdempotencyKey = idemKey,
            IsLocked = false,
            CreatedBy = userId.ToString(),
            CreatedAt = DateTime.UtcNow
        };
        var created = await _journals.AddAsync(entity);

        if (isTypedCashBank && offsetLines.Count > 0)
        {
            decimal total = 0;
            foreach (var line in offsetLines.Where(l => l.AccountId != Guid.Empty && l.Amount > 0))
            {
                // Payment: Dr expense/personal; Receipt: Cr income/AR
                var debit = isPayment ? line.Amount : 0m;
                var credit = isReceipt ? line.Amount : 0m;
                var lineId = Guid.NewGuid();
                await _journals.AddEntryAsync(new JournalEntry
                {
                    Id = lineId,
                    EntryId = lineId,
                    JournalId = created.JournalId,
                    TenantId = tenantId,
                    AccountId = line.AccountId,
                    CostCenterId = line.CostCenterId,
                    Debit = debit,
                    Credit = credit,
                    Narration = line.Narration,
                    EntryDate = created.JournalDate,
                    CreatedBy = userId,
                    CreatedAt = DateTime.UtcNow
                });
                total += line.Amount;
                if (_db != null && line.AnalyticDistribution is { Count: > 0 })
                {
                    await AnalyticService.ReplaceAsync(_db, tenantId, created.JournalId, lineId, line.AnalyticDistribution);
                    await _db.SaveChangesAsync();
                }
            }

            // Payment: Cr cash/bank; Receipt: Dr cash/bank
            await _journals.AddEntryAsync(new JournalEntry
            {
                Id = Guid.NewGuid(),
                EntryId = Guid.NewGuid(),
                JournalId = created.JournalId,
                TenantId = tenantId,
                AccountId = dto.CashOrBankAccountId!.Value,
                Debit = isReceipt ? total : 0m,
                Credit = isPayment ? total : 0m,
                Narration = dto.Description ?? journalType,
                EntryDate = created.JournalDate,
                CreatedBy = userId,
                CreatedAt = DateTime.UtcNow
            });

            await RememberVoucherDefaultsAsync(dto.CashOrBankAccountId, offsetLines);
        }

        return created.JournalId;
    }

    public async Task<Guid> UnpostJournalAsync(Guid journalId, Guid tenantId, Guid unpostedBy)
    {
        var ok = await _journals.UnpostJournalAsync(journalId, tenantId, unpostedBy);
        return ok ? journalId : Guid.Empty;
    }

    public async Task<Guid> UpdateJournalAsync(JournalUpdateDto dto, Guid tenantId, Guid userId)
    {
        var id = dto.JournalId ?? dto.Id;
        var entity = await _journals.GetByIdAsync(id, tenantId);
        if (entity == null) return Guid.Empty;
        if (entity.IsLocked
            || string.Equals(entity.Status, "Posted", StringComparison.OrdinalIgnoreCase)
            || string.Equals(entity.Status, "Approved", StringComparison.OrdinalIgnoreCase)
            || string.Equals(entity.Status, "Reversed", StringComparison.OrdinalIgnoreCase))
            return Guid.Empty;

        if (!string.IsNullOrWhiteSpace(dto.JournalType)) entity.JournalType = dto.JournalType;
        if (dto.ReferenceNo != null) entity.ReferenceNo = dto.ReferenceNo;
        if (dto.JournalDate.HasValue) entity.JournalDate = dto.JournalDate.Value;
        if (dto.ReferenceDate.HasValue) entity.ReferenceDate = dto.ReferenceDate;
        if (dto.Description != null) entity.Description = dto.Description;
        if (!string.IsNullOrWhiteSpace(dto.CurrencyCode)) entity.CurrencyCode = dto.CurrencyCode;
        if (dto.ExchangeRate.HasValue) entity.ExchangeRate = dto.ExchangeRate;
        if (dto.ChequeNumber != null)
        {
            entity.ChequeNumber = dto.ChequeNumber;
            if (!string.IsNullOrWhiteSpace(dto.ChequeNumber) && string.IsNullOrWhiteSpace(entity.ChequeStatus))
            {
                entity.ChequeStatus = "Outstanding";
                entity.ChequeStatusAt = DateTime.UtcNow;
            }
            if (string.IsNullOrWhiteSpace(dto.ChequeNumber))
            {
                entity.ChequeStatus = null;
                entity.ChequeStatusAt = null;
                entity.ChequeStatusNotes = null;
            }
        }
        if (dto.PaidBy != null) entity.PaidBy = dto.PaidBy;
        if (dto.ReceivedBy != null) entity.ReceivedBy = dto.ReceivedBy;
        if (dto.CashOrBankAccountId.HasValue) entity.CashOrBankAccountId = dto.CashOrBankAccountId;
        if (dto.InvoiceNumber != null)
            entity.InvoiceNumber = string.IsNullOrWhiteSpace(dto.InvoiceNumber) ? null : dto.InvoiceNumber.Trim();
        if (dto.EntityReferenceTable != null)
            entity.EntityReferenceTable = string.IsNullOrWhiteSpace(dto.EntityReferenceTable) ? null : dto.EntityReferenceTable.Trim();
        if (dto.EntityReferenceId.HasValue) entity.EntityReferenceId = dto.EntityReferenceId;
        // Status intentionally ignored — use Approve/Post/Reject
        entity.UpdatedBy = userId.ToString();
        entity.UpdatedAt = DateTime.UtcNow;

        await _journals.UpdateAsync(entity);
        return entity.JournalId;
    }

    public async Task<Guid> ApproveJournalAsync(Guid journalId, Guid tenantId, Guid approvedBy)
    {
        var journal = await _journals.GetByIdAsync(journalId, tenantId);
        if (journal == null) return Guid.Empty;
        if (!string.Equals(journal.Status, "Draft", StringComparison.OrdinalIgnoreCase))
            return Guid.Empty;
        if (!await _journals.IsJournalBalancedAsync(journal.JournalId, tenantId))
            return Guid.Empty;

        if (!string.IsNullOrEmpty(journal.CreatedBy)
            && Guid.TryParse(journal.CreatedBy, out var creator)
            && creator == approvedBy
            && creator != Guid.Empty)
            return Guid.Empty; // approver ≠ creator

        journal.Status = "Approved";
        journal.ApprovedAt = DateTime.UtcNow;
        journal.ApprovedBy = approvedBy;
        journal.UpdatedBy = approvedBy.ToString();
        journal.UpdatedAt = DateTime.UtcNow;
        await _journals.UpdateAsync(journal);
        return journal.JournalId;
    }

    public async Task<Guid> RejectJournalAsync(Guid journalId, Guid tenantId, Guid rejectedBy, string? reason = null)
    {
        var journal = await _journals.GetByIdAsync(journalId, tenantId);
        if (journal == null) return Guid.Empty;
        if (!string.Equals(journal.Status, "Approved", StringComparison.OrdinalIgnoreCase))
            return Guid.Empty;

        journal.Status = "Draft";
        journal.ApprovedAt = null;
        journal.ApprovedBy = null;
        if (!string.IsNullOrWhiteSpace(reason))
            journal.Description = string.IsNullOrWhiteSpace(journal.Description)
                ? $"Rejected: {reason}"
                : $"{journal.Description} | Rejected: {reason}";
        journal.UpdatedBy = rejectedBy.ToString();
        journal.UpdatedAt = DateTime.UtcNow;
        await _journals.UpdateAsync(journal);
        return journal.JournalId;
    }

    public async Task<Guid> PostJournalAsync(Guid journalId, Guid tenantId, Guid postedBy, bool allowPostWithoutApprove = true)
    {
        var ok = await _journals.PostJournalAsync(journalId, tenantId, postedBy, allowPostWithoutApprove);
        return ok ? journalId : Guid.Empty;
    }

    public async Task<Guid> ReverseJournalAsync(Guid journalId, Guid tenantId, Guid reversedBy, string? reversalReason = null, DateTime? reversalDate = null)
    {
        var ok = await _journals.ReverseJournalAsync(journalId, tenantId, reversedBy, reversalReason, reversalDate);
        return ok ? journalId : Guid.Empty;
    }

    public async Task<IReadOnlyList<JournalSourceLinkDto>> GetJournalsForSourceAsync(string sourceTable, Guid sourceId, Guid tenantId)
    {
        if (_db == null || tenantId == Guid.Empty || sourceId == Guid.Empty || string.IsNullOrWhiteSpace(sourceTable))
            return Array.Empty<JournalSourceLinkDto>();
        var direct = _db.Journals.AsNoTracking()
            .Where(j => j.TenantId == tenantId && j.EntityReferenceTable == sourceTable && j.EntityReferenceId == sourceId)
            .Select(j => j.JournalId);
        var viaLines = _db.JournalEntries.AsNoTracking()
            .Where(e => e.TenantId == tenantId && e.EntityReferenceTable == sourceTable && e.EntityReferenceId == sourceId)
            .Select(e => e.JournalId);
        var ids = await direct.Union(viaLines).Distinct().ToListAsync();
        // Include reversals of those journals so the document shows its full history.
        return await _db.Journals.AsNoTracking()
            .Where(j => j.TenantId == tenantId && (ids.Contains(j.JournalId)
                || (j.ReversedFromJournalId != null && ids.Contains(j.ReversedFromJournalId.Value))))
            .OrderByDescending(j => j.JournalDate).ThenByDescending(j => j.CreatedAt)
            .Select(j => new JournalSourceLinkDto
            {
                JournalId = j.JournalId,
                JournalNumber = j.JournalNumber,
                JournalDate = j.JournalDate,
                Description = j.Description,
                Status = j.Status,
                TotalDebit = j.TotalDebit,
                ReversedFromJournalId = j.ReversedFromJournalId,
            })
            .ToListAsync();
    }

    public async Task<JournalDto?> GetJournalByIdAsync(Guid journalId, Guid tenantId)
    {
        var entity = await _journals.GetByIdAsync(journalId, tenantId);
        if (entity == null) return null;
        var entries = await _journals.GetEntriesByJournalIdAsync(entity.JournalId, tenantId);
        var dto = MapJournal(entity, entries);
        if (_db != null && dto.JournalEntries is { Count: > 0 })
        {
            var splits = await new AnalyticService(_db).GetDistributionsAsync(tenantId, entity.JournalId);
            foreach (var line in dto.JournalEntries)
                if (splits.TryGetValue(line.EntryId, out var list)) line.AnalyticDistribution = list;
        }
        return dto;
    }

    public async Task<(IEnumerable<JournalDto> Journals, int TotalCount)> SearchJournalsAsync(JournalQuery query)
    {
        var items = await _journals.GetAllAsync(
            query.TenantId, query.JournalType, query.Status, query.FromDate, query.ToDate,
            query.PageNumber, query.PageSize);
        var count = await _journals.GetCountAsync(
            query.TenantId, query.JournalType, query.Status, query.FromDate, query.ToDate);
        return (items.Select(j => MapJournal(j, j.JournalEntries)), count);
    }

    public async Task<Guid> AddJournalEntryAsync(CreateJournalEntryDto dto, Guid journalId, Guid tenantId, Guid userId)
    {
        var journal = await _journals.GetByIdAsync(journalId, tenantId);
        if (journal == null) return Guid.Empty;
        if (journal.IsLocked || !string.Equals(journal.Status, "Draft", StringComparison.OrdinalIgnoreCase))
            return Guid.Empty;
        if (dto.AccountId == Guid.Empty) return Guid.Empty;
        if (dto.Debit < 0 || dto.Credit < 0) return Guid.Empty;
        if (dto.Debit == 0 && dto.Credit == 0) return Guid.Empty;
        if (dto.Debit > 0 && dto.Credit > 0) return Guid.Empty;
        if (_db != null && await AnalyticService.ValidateAsync(_db, tenantId, dto.AnalyticDistribution) != null)
            return Guid.Empty;

        var entryId = Guid.NewGuid();
        var entry = new JournalEntry
        {
            Id = entryId,
            EntryId = entryId,
            JournalId = journal.JournalId,
            TenantId = tenantId,
            AccountId = dto.AccountId,
            CostCenterId = dto.CostCenterId,
            ProjectId = dto.ProjectId,
            Debit = dto.Debit,
            Credit = dto.Credit,
            Narration = dto.Narration,
            EntityReferenceTable = dto.EntityReferenceTable,
            EntityReferenceId = dto.EntityReferenceId,
            EntryDate = journal.JournalDate,
            CreatedBy = userId,
            CreatedAt = DateTime.UtcNow
        };
        var created = await _journals.AddEntryAsync(entry);
        if (_db != null && dto.AnalyticDistribution is { Count: > 0 })
        {
            await AnalyticService.ReplaceAsync(_db, tenantId, journal.JournalId, created.EntryId, dto.AnalyticDistribution);
            await _db.SaveChangesAsync();
        }
        return created.EntryId;
    }

    public async Task<Guid> UpdateJournalEntryAsync(UpdateJournalEntryDto dto, Guid tenantId, Guid userId)
    {
        var entryId = dto.EntryId ?? dto.Id;
        var entry = await _journals.GetEntryByIdAsync(entryId, tenantId);
        if (entry == null) return Guid.Empty;

        var journal = await _journals.GetByIdAsync(entry.JournalId, tenantId);
        if (journal == null || journal.IsLocked
            || !string.Equals(journal.Status, "Draft", StringComparison.OrdinalIgnoreCase))
            return Guid.Empty;

        if (dto.AccountId.HasValue) entry.AccountId = dto.AccountId.Value;
        if (dto.CostCenterId.HasValue) entry.CostCenterId = dto.CostCenterId;
        if (dto.ProjectId.HasValue) entry.ProjectId = dto.ProjectId;
        if (dto.Debit.HasValue) entry.Debit = dto.Debit.Value;
        if (dto.Credit.HasValue) entry.Credit = dto.Credit.Value;
        if (dto.Narration != null) entry.Narration = dto.Narration;
        if (dto.EntityReferenceTable != null) entry.EntityReferenceTable = dto.EntityReferenceTable;
        if (dto.EntityReferenceId.HasValue) entry.EntityReferenceId = dto.EntityReferenceId;

        if (entry.Debit > 0 && entry.Credit > 0) return Guid.Empty;
        if (entry.Debit == 0 && entry.Credit == 0) return Guid.Empty;
        if (_db != null && dto.AnalyticDistribution != null
            && await AnalyticService.ValidateAsync(_db, tenantId, dto.AnalyticDistribution) != null)
            return Guid.Empty;

        await _journals.UpdateEntryAsync(entry);
        if (_db != null && dto.AnalyticDistribution != null)
        {
            await AnalyticService.ReplaceAsync(_db, tenantId, entry.JournalId, entry.EntryId, dto.AnalyticDistribution);
            await _db.SaveChangesAsync();
        }
        return entry.EntryId;
    }

    public async Task<bool> DeleteJournalEntryAsync(Guid entryId, Guid tenantId)
    {
        var entry = await _journals.GetEntryByIdAsync(entryId, tenantId);
        if (entry == null) return false;
        var journal = await _journals.GetByIdAsync(entry.JournalId, tenantId);
        if (journal == null || journal.IsLocked
            || !string.Equals(journal.Status, "Draft", StringComparison.OrdinalIgnoreCase))
            return false;
        return await _journals.DeleteEntryAsync(entryId, tenantId);
    }

    public async Task<IEnumerable<JournalEntryDto>> GetJournalEntriesByJournalIdAsync(Guid journalId, Guid tenantId)
    {
        var entries = await _journals.GetEntriesByJournalIdAsync(journalId, tenantId);
        return entries.Select(MapEntry);
    }

    public async Task<TrialBalanceReportDto> GetTrialBalanceAsync(Guid tenantId, DateTime fromDate, DateTime toDate, string? currencyCode = null)
    {
        var posted = await LoadPostedEntriesAsync(tenantId, fromDate, toDate);
        var accounts = (await _accounts.GetAllAsync(tenantId)).ToList();
        var lines = BuildTbLines(posted.Select(p => p.Entry), accounts)
            .OrderBy(l => l.AccountCode)
            .ToList();

        return new TrialBalanceReportDto
        {
            FromDate = fromDate,
            ToDate = toDate,
            CurrencyCode = currencyCode ?? "USD",
            Lines = lines,
            TotalDebit = Math.Round(lines.Sum(l => l.Debit), 2),
            TotalCredit = Math.Round(lines.Sum(l => l.Credit), 2)
        };
    }

    public async Task<RunningTrialBalanceReportDto> GetRunningTrialBalanceAsync(
        Guid tenantId, DateTime fromDate, DateTime toDate, string? currencyCode = null)
    {
        var allThrough = await LoadPostedEntriesAsync(tenantId, null, toDate);
        var accounts = (await _accounts.GetAllAsync(tenantId)).ToList();
        var accountIds = allThrough.Select(p => p.Entry.AccountId).Distinct().ToList();

        var lines = new List<RunningTrialBalanceLineDto>();
        foreach (var accountId in accountIds)
        {
            var account = accounts.FirstOrDefault(a => a.AccountId == accountId);
            if (account == null) continue;

            var opening = allThrough.Where(p => p.Entry.AccountId == accountId && p.Journal.JournalDate < fromDate).Select(p => p.Entry).ToList();
            var period = allThrough.Where(p => p.Entry.AccountId == accountId && p.Journal.JournalDate >= fromDate && p.Journal.JournalDate <= toDate).Select(p => p.Entry).ToList();

            var od = Math.Round(opening.Sum(e => e.Debit), 2);
            var oc = Math.Round(opening.Sum(e => e.Credit), 2);
            var pd = Math.Round(period.Sum(e => e.Debit), 2);
            var pc = Math.Round(period.Sum(e => e.Credit), 2);

            lines.Add(new RunningTrialBalanceLineDto
            {
                AccountId = accountId,
                AccountCode = account.AccountCode,
                AccountName = account.AccountName,
                AccountType = account.AccountType,
                Level = ComputeLevelFromList(account, accounts),
                OpeningDebit = od,
                OpeningCredit = oc,
                PeriodDebit = pd,
                PeriodCredit = pc,
                ClosingDebit = Math.Round(od + pd, 2),
                ClosingCredit = Math.Round(oc + pc, 2),
                OpeningBalance = Math.Round(od - oc, 2),
                ClosingBalance = Math.Round(od + pd - (oc + pc), 2)
            });
        }

        return new RunningTrialBalanceReportDto
        {
            FromDate = fromDate,
            ToDate = toDate,
            CurrencyCode = currencyCode ?? "USD",
            Lines = lines.OrderBy(l => l.AccountCode).ToList()
        };
    }

    public async Task<LedgerReportDto> GetGeneralLedgerBalanceAsync(
        Guid accountId, Guid tenantId, DateTime fromDate, DateTime toDate, bool postingOnly = false)
    {
        var account = await _accounts.GetByIdAsync(accountId, tenantId);
        if (postingOnly && account != null && !account.IsPostingAllowed)
        {
            return new LedgerReportDto
            {
                AccountId = accountId,
                AccountCode = account.AccountCode,
                AccountName = account.AccountName,
                FromDate = fromDate,
                ToDate = toDate
            };
        }

        var allThrough = await LoadPostedEntriesAsync(tenantId, null, toDate);
        var openingEntries = allThrough.Where(p => p.Entry.AccountId == accountId && p.Journal.JournalDate < fromDate).ToList();
        var period = allThrough
            .Where(p => p.Entry.AccountId == accountId && p.Journal.JournalDate >= fromDate && p.Journal.JournalDate <= toDate)
            .OrderBy(p => p.Journal.JournalDate)
            .ThenBy(p => p.Entry.CreatedAt)
            .ToList();

        var opening = Math.Round(openingEntries.Sum(p => p.Entry.Debit - p.Entry.Credit), 2);
        var running = opening;
        var lines = new List<LedgerLineDto>();
        foreach (var (journal, entry) in period)
        {
            running = Math.Round(running + entry.Debit - entry.Credit, 2);
            lines.Add(new LedgerLineDto
            {
                EntryId = entry.EntryId,
                JournalId = entry.JournalId,
                JournalNumber = journal.JournalNumber,
                JournalType = journal.JournalType,
                EntryDate = journal.JournalDate,
                Debit = entry.Debit,
                Credit = entry.Credit,
                Narration = entry.Narration,
                RunningBalance = running
            });
        }

        return new LedgerReportDto
        {
            AccountId = accountId,
            AccountCode = account?.AccountCode,
            AccountName = account?.AccountName,
            FromDate = fromDate,
            ToDate = toDate,
            OpeningBalance = opening,
            Entries = lines,
            ClosingBalance = running
        };
    }

    public async Task<ProfitAndLossReportDto> GetProfitAndLossAsync(
        Guid tenantId, DateTime fromDate, DateTime toDate, string? currencyCode = null)
    {
        var posted = await LoadPostedEntriesAsync(tenantId, fromDate, toDate);
        var accounts = (await _accounts.GetAllAsync(tenantId)).ToList();
        var byAccount = posted.GroupBy(p => p.Entry.AccountId);

        var revenue = new List<ProfitAndLossLineDto>();
        var expenses = new List<ProfitAndLossLineDto>();

        foreach (var g in byAccount)
        {
            var account = accounts.FirstOrDefault(a => a.AccountId == g.Key);
            if (account == null) continue;
            var type = account.AccountType?.Trim() ?? string.Empty;
            var debit = g.Sum(x => x.Entry.Debit);
            var credit = g.Sum(x => x.Entry.Credit);

            if (IsRevenueType(type))
            {
                var amount = Math.Round(credit - debit, 2);
                if (amount == 0) continue;
                revenue.Add(new ProfitAndLossLineDto
                {
                    AccountId = account.AccountId,
                    AccountCode = account.AccountCode,
                    AccountName = account.AccountName,
                    AccountType = account.AccountType,
                    Amount = amount
                });
            }
            else if (IsExpenseType(type))
            {
                var amount = Math.Round(debit - credit, 2);
                if (amount == 0) continue;
                expenses.Add(new ProfitAndLossLineDto
                {
                    AccountId = account.AccountId,
                    AccountCode = account.AccountCode,
                    AccountName = account.AccountName,
                    AccountType = account.AccountType,
                    Amount = amount
                });
            }
        }

        var totalRevenue = Math.Round(revenue.Sum(r => r.Amount), 2);
        var totalExpenses = Math.Round(expenses.Sum(e => e.Amount), 2);
        return new ProfitAndLossReportDto
        {
            FromDate = fromDate,
            ToDate = toDate,
            CurrencyCode = currencyCode ?? "USD",
            Revenue = revenue.OrderBy(r => r.AccountCode).ToList(),
            Expenses = expenses.OrderBy(e => e.AccountCode).ToList(),
            TotalRevenue = totalRevenue,
            TotalExpenses = totalExpenses,
            NetIncome = Math.Round(totalRevenue - totalExpenses, 2)
        };
    }

    public async Task<BalanceSheetReportDto> GetBalanceSheetAsync(Guid tenantId, DateTime asOfDate, string? currencyCode = null)
    {
        var posted = await LoadPostedEntriesAsync(tenantId, null, asOfDate);
        var accounts = (await _accounts.GetAllAsync(tenantId)).ToList();
        var tbLines = BuildTbLines(posted.Select(p => p.Entry), accounts);

        var assets = new BalanceSheetSectionDto { Section = "Assets" };
        var liabilities = new BalanceSheetSectionDto { Section = "Liabilities" };
        var equity = new BalanceSheetSectionDto { Section = "Equity" };

        foreach (var line in tbLines.OrderBy(l => l.AccountCode))
        {
            if (IsAssetType(line.AccountType))
            {
                var signed = new TrialBalanceLineDto
                {
                    AccountId = line.AccountId,
                    AccountCode = line.AccountCode,
                    AccountName = line.AccountName,
                    AccountType = line.AccountType,
                    Level = line.Level,
                    Debit = line.Debit,
                    Credit = line.Credit,
                    Balance = Math.Round(line.Debit - line.Credit, 2)
                };
                if (signed.Balance == 0) continue;
                assets.Lines.Add(signed);
            }
            else if (IsLiabilityType(line.AccountType))
            {
                var signed = CloneWithBalance(line, Math.Round(line.Credit - line.Debit, 2));
                if (signed.Balance == 0) continue;
                liabilities.Lines.Add(signed);
            }
            else if (IsEquityType(line.AccountType))
            {
                var signed = CloneWithBalance(line, Math.Round(line.Credit - line.Debit, 2));
                if (signed.Balance == 0) continue;
                equity.Lines.Add(signed);
            }
        }

        // Net income through as-of (all P&L activity) plugs into equity
        var pnl = await GetProfitAndLossAsync(tenantId, DateTime.MinValue, asOfDate, currencyCode);
        if (pnl.NetIncome != 0)
        {
            equity.Lines.Add(new TrialBalanceLineDto
            {
                AccountId = Guid.Empty,
                AccountCode = "NI",
                AccountName = "Net Income (current)",
                AccountType = "Equity",
                Level = 1,
                Balance = pnl.NetIncome,
                Credit = pnl.NetIncome > 0 ? pnl.NetIncome : 0,
                Debit = pnl.NetIncome < 0 ? Math.Abs(pnl.NetIncome) : 0
            });
        }

        assets.Total = Math.Round(assets.Lines.Sum(l => l.Balance), 2);
        liabilities.Total = Math.Round(liabilities.Lines.Sum(l => l.Balance), 2);
        equity.Total = Math.Round(equity.Lines.Sum(l => l.Balance), 2);

        return new BalanceSheetReportDto
        {
            AsOfDate = asOfDate,
            CurrencyCode = currencyCode ?? "USD",
            Assets = assets,
            Liabilities = liabilities,
            Equity = equity,
            NetIncomePlug = pnl.NetIncome,
            TotalAssets = assets.Total,
            TotalLiabilitiesAndEquity = Math.Round(liabilities.Total + equity.Total, 2)
        };
    }

    public async Task<VoucherReportDto> GetVoucherReportAsync(
        Guid tenantId, DateTime? fromDate, DateTime? toDate, string? journalType = null, string? status = null)
    {
        var journals = (await _journals.GetAllAsync(
            tenantId, journalType, status, fromDate, toDate, pageNumber: 1, pageSize: 10_000)).ToList();

        var lines = journals.Select(j => new VoucherReportLineDto
        {
            JournalId = j.JournalId,
            JournalNumber = j.JournalNumber,
            JournalType = j.JournalType,
            JournalDate = j.JournalDate,
            Status = j.Status,
            Description = j.Description,
            TotalDebit = j.TotalDebit,
            TotalCredit = j.TotalCredit
        }).OrderByDescending(l => l.JournalDate).ToList();

        return new VoucherReportDto
        {
            FromDate = fromDate,
            ToDate = toDate,
            JournalType = journalType,
            Status = status,
            Lines = lines,
            TotalDebit = Math.Round(lines.Sum(l => l.TotalDebit), 2),
            TotalCredit = Math.Round(lines.Sum(l => l.TotalCredit), 2),
            Count = lines.Count
        };
    }

    public async Task<ChartOfAccountReportDto> GetChartOfAccountReportAsync(Guid tenantId, bool includeDetailAccounts = true)
    {
        var all = (await _accounts.GetAllAsync(tenantId)).Where(a => a.IsActive).ToList();
        if (!includeDetailAccounts)
            all = all.Where(a => !a.IsPostingAllowed).ToList();

        var dtos = all.Select(a => MapAccount(a, all)).OrderBy(a => a.AccountCode).ToList();
        var lookup = dtos.ToDictionary(a => a.AccountId!.Value, a => new ChartOfAccountReportNodeDto
        {
            AccountId = a.AccountId!.Value,
            AccountCode = a.AccountCode ?? string.Empty,
            AccountName = a.AccountName ?? string.Empty,
            AccountType = a.AccountType ?? string.Empty,
            Level = a.Level ?? 1,
            IsPostingAllowed = a.IsPostingAllowed ?? false,
            Remarks = a.Remarks
        });

        var roots = new List<ChartOfAccountReportNodeDto>();
        foreach (var a in dtos)
        {
            var node = lookup[a.AccountId!.Value];
            if (a.ParentAccountId.HasValue && lookup.TryGetValue(a.ParentAccountId.Value, out var parent))
                parent.Children.Add(node);
            else
                roots.Add(node);
        }

        return new ChartOfAccountReportDto
        {
            IncludeDetailAccounts = includeDetailAccounts,
            Roots = roots
        };
    }

    public async Task<DailyFinancialReportDto> GetDailyFinancialAsync(
        Guid tenantId, DateTime date, string? currencyCode = null)
    {
        var day = date.Date;
        var journals = (await _journals.GetAllAsync(
            tenantId, status: JournalStatuses.Ledger, fromDate: day, toDate: day, pageNumber: 1, pageSize: 10_000)).ToList();

        var byType = journals
            .GroupBy(j => j.JournalType)
            .Select(g => new DailyFinancialTypeTotalDto
            {
                JournalType = g.Key,
                Count = g.Count(),
                TotalDebit = Math.Round(g.Sum(x => x.TotalDebit), 2),
                TotalCredit = Math.Round(g.Sum(x => x.TotalCredit), 2)
            })
            .OrderBy(x => x.JournalType)
            .ToList();

        decimal SumType(string type) =>
            Math.Round(journals.Where(j => string.Equals(j.JournalType, type, StringComparison.OrdinalIgnoreCase))
                .Sum(j => j.TotalDebit), 2);

        return new DailyFinancialReportDto
        {
            Date = day,
            CurrencyCode = currencyCode ?? "USD",
            ByType = byType,
            CashPayments = SumType("CashPayment"),
            CashReceipts = SumType("CashReceipt"),
            BankPayments = SumType("BankPayment"),
            BankReceipts = SumType("BankReceipt"),
            VoucherCount = journals.Count,
            TotalDebit = Math.Round(journals.Sum(j => j.TotalDebit), 2),
            TotalCredit = Math.Round(journals.Sum(j => j.TotalCredit), 2)
        };
    }

    public async Task<CashBankVoucherSummaryReportDto> GetCashBankVoucherSummaryAsync(
        Guid tenantId, DateTime fromDate, DateTime toDate)
    {
        var types = new[] { "CashPayment", "CashReceipt", "BankPayment", "BankReceipt" };
        var journals = (await _journals.GetAllAsync(
            tenantId, status: JournalStatuses.Ledger, fromDate: fromDate, toDate: toDate, pageNumber: 1, pageSize: 50_000))
            .Where(j => types.Contains(j.JournalType, StringComparer.OrdinalIgnoreCase))
            .ToList();

        var lines = types.Select(t =>
        {
            var set = journals.Where(j => string.Equals(j.JournalType, t, StringComparison.OrdinalIgnoreCase)).ToList();
            return new CashBankVoucherSummaryLineDto
            {
                JournalType = t,
                Count = set.Count,
                TotalDebit = Math.Round(set.Sum(x => x.TotalDebit), 2),
                TotalCredit = Math.Round(set.Sum(x => x.TotalCredit), 2),
                TotalAmount = Math.Round(set.Sum(x => x.TotalDebit), 2)
            };
        }).ToList();

        return new CashBankVoucherSummaryReportDto
        {
            FromDate = fromDate,
            ToDate = toDate,
            Lines = lines
        };
    }

    public async Task<CashBankLedgerSummaryReportDto> GetCashBankLedgerSummaryAsync(
        Guid tenantId, DateTime fromDate, DateTime toDate)
    {
        var accounts = (await _accounts.GetAllAsync(tenantId, isActive: true))
            .Where(a => a.IsPostingAllowed && string.Equals(a.AccountType, "Asset", StringComparison.OrdinalIgnoreCase))
            .ToList();

        // Prefer Cash / BankClearing defaults when mapped
        var cashIds = new HashSet<Guid>();
        // Include accounts used as CashOrBankAccountId on posted cash/bank vouchers in range + opening
        var typed = (await _journals.GetAllAsync(
            tenantId, status: JournalStatuses.Ledger, fromDate: null, toDate: toDate, pageNumber: 1, pageSize: 50_000))
            .Where(j => IsPaymentVoucher(j.JournalType) || IsReceiptVoucher(j.JournalType))
            .ToList();
        foreach (var j in typed.Where(j => j.CashOrBankAccountId.HasValue))
            cashIds.Add(j.CashOrBankAccountId!.Value);

        if (cashIds.Count == 0)
        {
            // Fallback: asset posting accounts whose code/name suggests cash/bank
            foreach (var a in accounts.Where(a =>
                         a.AccountName.Contains("cash", StringComparison.OrdinalIgnoreCase)
                         || a.AccountName.Contains("bank", StringComparison.OrdinalIgnoreCase)
                         || a.AccountCode.Contains("cash", StringComparison.OrdinalIgnoreCase)
                         || a.AccountCode.Contains("bank", StringComparison.OrdinalIgnoreCase)))
                cashIds.Add(a.AccountId);
        }

        var lines = new List<CashBankLedgerSummaryLineDto>();
        foreach (var accountId in cashIds)
        {
            var account = accounts.FirstOrDefault(a => a.AccountId == accountId)
                          ?? (await _accounts.GetByIdAsync(accountId, tenantId));
            if (account == null) continue;
            var ledger = await GetGeneralLedgerBalanceAsync(accountId, tenantId, fromDate, toDate);
            lines.Add(new CashBankLedgerSummaryLineDto
            {
                AccountId = accountId,
                AccountCode = account.AccountCode,
                AccountName = account.AccountName,
                OpeningBalance = ledger.OpeningBalance,
                PeriodDebit = Math.Round(ledger.Entries.Sum(e => e.Debit), 2),
                PeriodCredit = Math.Round(ledger.Entries.Sum(e => e.Credit), 2),
                ClosingBalance = ledger.ClosingBalance
            });
        }

        return new CashBankLedgerSummaryReportDto
        {
            FromDate = fromDate,
            ToDate = toDate,
            Lines = lines.OrderBy(l => l.AccountCode).ToList()
        };
    }

    public async Task<VoucherTypeMonthlyReportDto> GetVoucherTypeMonthlySummaryAsync(
        Guid tenantId, DateTime fromDate, DateTime toDate)
    {
        var journals = (await _journals.GetAllAsync(
            tenantId, status: JournalStatuses.Ledger, fromDate: fromDate, toDate: toDate, pageNumber: 1, pageSize: 50_000)).ToList();

        var lines = journals
            .GroupBy(j => new { j.JournalDate.Year, j.JournalDate.Month, j.JournalType })
            .Select(g => new VoucherTypeMonthlyLineDto
            {
                Year = g.Key.Year,
                Month = g.Key.Month,
                Period = $"{g.Key.Year:D4}-{g.Key.Month:D2}",
                JournalType = g.Key.JournalType,
                Count = g.Count(),
                TotalDebit = Math.Round(g.Sum(x => x.TotalDebit), 2),
                TotalCredit = Math.Round(g.Sum(x => x.TotalCredit), 2)
            })
            .OrderBy(l => l.Period)
            .ThenBy(l => l.JournalType)
            .ToList();

        return new VoucherTypeMonthlyReportDto
        {
            FromDate = fromDate,
            ToDate = toDate,
            Lines = lines
        };
    }

    public async Task<CashFlowReportDto> GetCashFlowAsync(
        Guid tenantId, DateTime fromDate, DateTime toDate, string? currencyCode = null)
    {
        var types = new[] { "CashPayment", "CashReceipt", "BankPayment", "BankReceipt" };
        var inflows = new List<CashFlowLineDto>();
        var outflows = new List<CashFlowLineDto>();

        foreach (var type in types)
        {
            var journals = (await _journals.GetAllAsync(
                tenantId, journalType: type, status: JournalStatuses.Ledger,
                fromDate: fromDate, toDate: toDate, pageNumber: 1, pageSize: 50_000)).ToList();
            if (journals.Count == 0) continue;

            var amount = Math.Round(journals.Sum(j => Math.Max(j.TotalDebit, j.TotalCredit)), 2);
            var line = new CashFlowLineDto
            {
                JournalType = type,
                Direction = IsReceiptVoucher(type) ? "Inflow" : "Outflow",
                Count = journals.Count,
                Amount = amount
            };
            if (IsReceiptVoucher(type)) inflows.Add(line);
            else outflows.Add(line);
        }

        var totalIn = Math.Round(inflows.Sum(l => l.Amount), 2);
        var totalOut = Math.Round(outflows.Sum(l => l.Amount), 2);
        var cashLedger = await GetCashBankLedgerSummaryAsync(tenantId, fromDate, toDate);
        var opening = Math.Round(cashLedger.Lines.Sum(l => l.OpeningBalance), 2);
        var closing = Math.Round(cashLedger.Lines.Sum(l => l.ClosingBalance), 2);
        return new CashFlowReportDto
        {
            FromDate = fromDate,
            ToDate = toDate,
            CurrencyCode = currencyCode ?? "USD",
            OpeningCash = opening,
            Inflows = inflows,
            Outflows = outflows,
            TotalInflows = totalIn,
            TotalOutflows = totalOut,
            NetChange = Math.Round(totalIn - totalOut, 2),
            ClosingCash = closing
        };
    }

    public async Task<ChequeRegisterReportDto> GetChequeRegisterAsync(
        Guid tenantId, DateTime? fromDate = null, DateTime? toDate = null,
        string? chequeStatus = null, string? journalType = null, string? search = null)
    {
        if (tenantId == Guid.Empty)
            return new ChequeRegisterReportDto { FromDate = fromDate, ToDate = toDate, ChequeStatus = chequeStatus, JournalType = journalType, Lines = [], TotalCount = 0 };

        List<Journal> journals;
        if (_db != null)
        {
            var q = _db.Journals.AsNoTracking()
                .Where(j => j.TenantId == tenantId
                            && j.ChequeNumber != null && j.ChequeNumber != "");
            if (fromDate.HasValue) q = q.Where(j => j.JournalDate >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(j => j.JournalDate <= toDate.Value.Date);
            if (!string.IsNullOrWhiteSpace(journalType)) q = q.Where(j => j.JournalType == journalType);
            if (!string.IsNullOrWhiteSpace(chequeStatus))
                q = q.Where(j => j.ChequeStatus == chequeStatus);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                q = q.Where(j =>
                    (j.ChequeNumber != null && j.ChequeNumber.Contains(term))
                    || (j.JournalNumber != null && j.JournalNumber.Contains(term))
                    || (j.ReferenceNo != null && j.ReferenceNo.Contains(term)));
            }
            journals = await q.OrderByDescending(j => j.JournalDate).ThenBy(j => j.ChequeNumber).ToListAsync();
        }
        else
        {
            journals = (await _journals.GetAllAsync(
                tenantId, journalType: journalType, fromDate: fromDate, toDate: toDate,
                pageNumber: 1, pageSize: 50_000))
                .Where(j => !string.IsNullOrWhiteSpace(j.ChequeNumber))
                .Where(j => string.IsNullOrWhiteSpace(chequeStatus)
                            || string.Equals(j.ChequeStatus, chequeStatus, StringComparison.OrdinalIgnoreCase))
                .Where(j => string.IsNullOrWhiteSpace(search)
                            || (j.ChequeNumber?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
                            || (j.JournalNumber?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false))
                .OrderByDescending(j => j.JournalDate)
                .ToList();
        }

        var accounts = (await _accounts.GetAllAsync(tenantId)).ToList();
        var lines = journals.Select(j =>
        {
            var bank = j.CashOrBankAccountId.HasValue
                ? accounts.FirstOrDefault(a => a.AccountId == j.CashOrBankAccountId)
                : null;
            var status = string.IsNullOrWhiteSpace(j.ChequeStatus) ? "Outstanding" : j.ChequeStatus!;
            var isReceipt = IsReceiptVoucher(j.JournalType);
            return new ChequeRegisterLineDto
            {
                JournalId = j.JournalId,
                JournalNumber = j.JournalNumber,
                JournalType = j.JournalType,
                JournalDate = j.JournalDate,
                ChequeDate = j.ReferenceDate ?? j.JournalDate,
                ChequeNumber = j.ChequeNumber!,
                ChequeStatus = status,
                ChequeStatusAt = j.ChequeStatusAt,
                ChequeStatusNotes = j.ChequeStatusNotes,
                VoucherStatus = j.Status,
                Amount = Math.Round(Math.Max(j.TotalDebit, j.TotalCredit), 2),
                Direction = isReceipt ? "Inflow" : "Outflow",
                BankAccountId = j.CashOrBankAccountId,
                BankAccountName = bank?.AccountName,
                PaidBy = j.PaidBy,
                ReceivedBy = j.ReceivedBy,
                ReferenceNo = j.ReferenceNo,
                Description = j.Description
            };
        }).ToList();

        return new ChequeRegisterReportDto
        {
            FromDate = fromDate,
            ToDate = toDate,
            ChequeStatus = chequeStatus,
            JournalType = journalType,
            Lines = lines,
            TotalCount = lines.Count,
            TotalAmount = Math.Round(lines.Sum(l => l.Amount), 2),
            OutstandingAmount = Math.Round(lines.Where(l => l.ChequeStatus == "Outstanding").Sum(l => l.Amount), 2),
            ClearedAmount = Math.Round(lines.Where(l => l.ChequeStatus == "Cleared").Sum(l => l.Amount), 2),
            BouncedAmount = Math.Round(lines.Where(l => l.ChequeStatus == "Bounced").Sum(l => l.Amount), 2)
        };
    }

    public async Task<bool> SetChequeStatusAsync(Guid journalId, SetChequeStatusDto dto, Guid tenantId, Guid userId)
    {
        var allowed = new[] { "Outstanding", "Cleared", "Bounced", "Cancelled" };
        var status = (dto.Status ?? string.Empty).Trim();
        if (!allowed.Contains(status, StringComparer.OrdinalIgnoreCase)) return false;

        var journal = await _journals.GetByIdAsync(journalId, tenantId);
        if (journal == null || string.IsNullOrWhiteSpace(journal.ChequeNumber)) return false;

        journal.ChequeStatus = allowed.First(a => a.Equals(status, StringComparison.OrdinalIgnoreCase));
        journal.ChequeStatusAt = DateTime.UtcNow;
        if (dto.Notes != null) journal.ChequeStatusNotes = string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim();
        journal.UpdatedAt = DateTime.UtcNow;
        journal.UpdatedBy = userId == Guid.Empty ? null : userId.ToString();
        await _journals.UpdateAsync(journal);
        return true;
    }

    public async Task<BudgetVsActualReportDto> GetBudgetVsActualAsync(
        Guid tenantId, DateTime fromDate, DateTime toDate, Guid? budgetId = null)
    {
        if (tenantId == Guid.Empty || _db == null)
            return new BudgetVsActualReportDto { FromDate = fromDate, ToDate = toDate, BudgetId = budgetId };

        var q = _db.Budgets.AsNoTracking()
            .Where(b => b.TenantId == tenantId);
        if (budgetId.HasValue && budgetId != Guid.Empty)
            q = q.Where(b => b.BudgetId == budgetId || b.Id == budgetId);

        q = q.Where(b =>
            (b.BudgetPeriodStart != default ? b.BudgetPeriodStart : b.StartDate) <= toDate
            && (b.BudgetPeriodEnd != default ? b.BudgetPeriodEnd : b.EndDate) >= fromDate);

        var budgets = await q.OrderBy(b => b.BudgetName).ToListAsync();
        var tb = await GetTrialBalanceAsync(tenantId, fromDate, toDate);
        var accounts = (await _accounts.GetAllAsync(tenantId)).ToList();
        var tbByAccount = tb.Lines.ToDictionary(l => l.AccountId, l => l);

        var lines = new List<BudgetVsActualLineDto>();
        foreach (var b in budgets)
        {
            var account = accounts.FirstOrDefault(a => a.AccountId == b.AccountId);
            tbByAccount.TryGetValue(b.AccountId, out var tbLine);
            var actual = ComputeBudgetActual(account?.AccountType ?? tbLine?.AccountType, tbLine);
            var budgetAmt = Math.Round(b.BudgetAmount, 2);
            var variance = Math.Round(actual - budgetAmt, 2);
            var pct = budgetAmt == 0 ? (actual == 0 ? 0 : 100m) : Math.Round(variance / budgetAmt * 100m, 2);
            lines.Add(new BudgetVsActualLineDto
            {
                BudgetId = b.BudgetId != Guid.Empty ? b.BudgetId : b.Id,
                BudgetName = b.BudgetName,
                AccountId = b.AccountId,
                AccountCode = account?.AccountCode ?? tbLine?.AccountCode,
                AccountName = account?.AccountName ?? tbLine?.AccountName,
                AccountType = account?.AccountType ?? tbLine?.AccountType,
                PeriodStart = b.BudgetPeriodStart != default ? b.BudgetPeriodStart : b.StartDate,
                PeriodEnd = b.BudgetPeriodEnd != default ? b.BudgetPeriodEnd : b.EndDate,
                BudgetAmount = budgetAmt,
                ActualAmount = actual,
                Variance = variance,
                VariancePercent = pct,
                Status = b.Status
            });
        }

        return new BudgetVsActualReportDto
        {
            FromDate = fromDate,
            ToDate = toDate,
            BudgetId = budgetId,
            Lines = lines,
            TotalBudget = Math.Round(lines.Sum(l => l.BudgetAmount), 2),
            TotalActual = Math.Round(lines.Sum(l => l.ActualAmount), 2),
            TotalVariance = Math.Round(lines.Sum(l => l.Variance), 2)
        };
    }

    private static decimal ComputeBudgetActual(string? accountType, TrialBalanceLineDto? tbLine)
    {
        if (tbLine == null) return 0m;
        var type = accountType?.Trim() ?? string.Empty;
        if (type.Equals("Revenue", StringComparison.OrdinalIgnoreCase)
            || type.Equals("Income", StringComparison.OrdinalIgnoreCase))
            return Math.Round(tbLine.Credit - tbLine.Debit, 2);
        if (type.Equals("Expense", StringComparison.OrdinalIgnoreCase)
            || type.Equals("CostOfGoodsSold", StringComparison.OrdinalIgnoreCase)
            || type.Equals("COGS", StringComparison.OrdinalIgnoreCase))
            return Math.Round(tbLine.Debit - tbLine.Credit, 2);
        return Math.Round(tbLine.Balance, 2);
    }

    private async Task<List<(Journal Journal, JournalEntry Entry)>> LoadPostedEntriesAsync(
        Guid tenantId, DateTime? fromDate, DateTime? toDate)
    {
        var journals = (await _journals.GetAllAsync(
            tenantId, status: JournalStatuses.Ledger, fromDate: fromDate, toDate: toDate, pageNumber: 1, pageSize: 50_000)).ToList();

        var result = new List<(Journal, JournalEntry)>();
        foreach (var j in journals)
        {
            IEnumerable<JournalEntry> entries = j.JournalEntries is { Count: > 0 }
                ? j.JournalEntries
                : await _journals.GetEntriesByJournalIdAsync(j.JournalId, tenantId);
            foreach (var e in entries)
                result.Add((j, e));
        }
        return result;
    }

    private List<TrialBalanceLineDto> BuildTbLines(IEnumerable<JournalEntry> entries, List<ChartOfAccount> accounts)
    {
        return entries
            .GroupBy(e => e.AccountId)
            .Select(g =>
            {
                var account = accounts.FirstOrDefault(a => a.AccountId == g.Key);
                var debit = Math.Round(g.Sum(x => x.Debit), 2);
                var credit = Math.Round(g.Sum(x => x.Credit), 2);
                return new TrialBalanceLineDto
                {
                    AccountId = g.Key,
                    AccountCode = account?.AccountCode ?? g.Key.ToString("N")[..8],
                    AccountName = account?.AccountName ?? "(unknown)",
                    AccountType = account?.AccountType ?? string.Empty,
                    Level = account == null ? 0 : ComputeLevelFromList(account, accounts),
                    Debit = debit,
                    Credit = credit,
                    Balance = Math.Round(debit - credit, 2)
                };
            })
            .Where(l => l.Debit != 0 || l.Credit != 0)
            .ToList();
    }

    private static TrialBalanceLineDto CloneWithBalance(TrialBalanceLineDto line, decimal balance) => new()
    {
        AccountId = line.AccountId,
        AccountCode = line.AccountCode,
        AccountName = line.AccountName,
        AccountType = line.AccountType,
        Level = line.Level,
        Debit = line.Debit,
        Credit = line.Credit,
        Balance = balance
    };

    private static bool IsRevenueType(string type) =>
        type.Equals("Revenue", StringComparison.OrdinalIgnoreCase)
        || type.Equals("Income", StringComparison.OrdinalIgnoreCase);

    private static bool IsExpenseType(string type) =>
        type.Equals("Expense", StringComparison.OrdinalIgnoreCase)
        || type.Equals("CostOfGoodsSold", StringComparison.OrdinalIgnoreCase);

    private static bool IsAssetType(string type) =>
        type.Equals("Asset", StringComparison.OrdinalIgnoreCase);

    private static bool IsLiabilityType(string type) =>
        type.Equals("Liability", StringComparison.OrdinalIgnoreCase);

    private static bool IsEquityType(string type) =>
        type.Equals("Equity", StringComparison.OrdinalIgnoreCase);

    private async Task<int> ComputeLevelAsync(ChartOfAccount account, Guid tenantId)
    {
        var level = 1;
        var current = account;
        var guard = 0;
        while (current.ParentAccountId.HasValue && guard++ < 20)
        {
            var parent = await _accounts.GetByIdAsync(current.ParentAccountId.Value, tenantId);
            if (parent == null) break;
            level++;
            current = parent;
        }
        return level;
    }

    private static int ComputeLevelFromList(ChartOfAccount account, IReadOnlyList<ChartOfAccount> all)
    {
        var level = 1;
        var current = account;
        var guard = 0;
        while (current.ParentAccountId.HasValue && guard++ < 20)
        {
            var parent = all.FirstOrDefault(a => a.AccountId == current.ParentAccountId);
            if (parent == null) break;
            level++;
            current = parent;
        }
        return level;
    }

    private async Task RememberVoucherDefaultsAsync(Guid? cashOrBankAccountId, List<CreateVoucherLineDto> offsetLines)
    {
        if (_settings == null) return;

        if (cashOrBankAccountId is Guid cashId && cashId != Guid.Empty)
            await _settings.SetValueAsync(SettingsCatalog.LastCashOrBankAccountIdKey, cashId.ToString("D"));

        var costCenterId = offsetLines
            .Select(l => l.CostCenterId)
            .FirstOrDefault(id => id is Guid cc && cc != Guid.Empty);
        if (costCenterId is Guid ccId && ccId != Guid.Empty)
            await _settings.SetValueAsync(SettingsCatalog.LastCostCenterIdKey, ccId.ToString("D"));
    }

    private static bool IsPaymentVoucher(string journalType) =>
        string.Equals(journalType, "CashPayment", StringComparison.OrdinalIgnoreCase)
        || string.Equals(journalType, "BankPayment", StringComparison.OrdinalIgnoreCase);

    private static bool IsReceiptVoucher(string journalType) =>
        string.Equals(journalType, "CashReceipt", StringComparison.OrdinalIgnoreCase)
        || string.Equals(journalType, "BankReceipt", StringComparison.OrdinalIgnoreCase);

    private static List<CreateVoucherLineDto> ResolveOffsetLines(JournalCreateDto dto)
    {
        if (dto.OffsetLines is { Count: > 0 }) return dto.OffsetLines;
        if (dto.DebitLines is { Count: > 0 }) return dto.DebitLines;
        if (dto.CreditLines is { Count: > 0 }) return dto.CreditLines;
        return [];
    }

    private static string BuildJournalNumber(string journalType, Guid id)
    {
        var prefix = journalType switch
        {
            "CashPayment" => "CPV",
            "CashReceipt" => "CRV",
            "BankPayment" => "BPV",
            "BankReceipt" => "BRV",
            "Journal" => "JV",
            _ => "JV"
        };
        return $"{prefix}-{DateTime.UtcNow:yyMM}-{id.ToString("N")[..6]}".ToUpperInvariant();
    }

    private static JournalDto MapJournal(Journal entity, IEnumerable<JournalEntry>? entries)
    {
        var entryList = entries?.ToList();
        var debit = entryList is { Count: > 0 }
            ? Math.Round(entryList.Sum(e => e.Debit), 2)
            : entity.TotalDebit;
        var credit = entryList is { Count: > 0 }
            ? Math.Round(entryList.Sum(e => e.Credit), 2)
            : entity.TotalCredit;
        return new()
    {
        Id = entity.Id,
        JournalId = entity.JournalId,
        TenantId = entity.TenantId,
        JournalType = entity.JournalType,
        JournalNumber = entity.JournalNumber,
        ReferenceNo = entity.ReferenceNo,
        JournalDate = entity.JournalDate,
        ReferenceDate = entity.ReferenceDate,
        Description = entity.Description,
        CurrencyCode = entity.CurrencyCode,
        ExchangeRate = entity.ExchangeRate,
        TotalDebit = debit,
        TotalCredit = credit,
        Status = entity.Status,
        ChequeNumber = entity.ChequeNumber,
        ChequeStatus = entity.ChequeStatus,
        ChequeStatusAt = entity.ChequeStatusAt,
        ChequeStatusNotes = entity.ChequeStatusNotes,
        PaidBy = entity.PaidBy,
        ReceivedBy = entity.ReceivedBy,
        CashOrBankAccountId = entity.CashOrBankAccountId,
        InvoiceNumber = entity.InvoiceNumber,
        EntityReferenceTable = entity.EntityReferenceTable,
        EntityReferenceId = entity.EntityReferenceId,
        CreatedAt = entity.CreatedAt,
        CreatedBy = Guid.TryParse(entity.CreatedBy, out var cb) ? cb : null,
        PostedAt = entity.PostedAt,
        PostedBy = entity.PostedBy,
        ApprovedAt = entity.ApprovedAt,
        ApprovedBy = entity.ApprovedBy,
        IsLocked = entity.IsLocked,
        FinancialYearId = entity.FinancialYearId,
        JournalEntries = entryList?.Select(MapEntry).ToList()
    };
    }

    private static JournalEntryDto MapEntry(JournalEntry e) => new()
    {
        Id = e.Id,
        EntryId = e.EntryId,
        TenantId = e.TenantId,
        JournalId = e.JournalId,
        AccountId = e.AccountId,
        AccountCode = e.Account?.AccountCode ?? string.Empty,
        AccountName = e.Account?.AccountName ?? string.Empty,
        CostCenterId = e.CostCenterId,
        CostCenterName = e.CostCenter?.CostCenterName,
        ProjectId = e.ProjectId,
        Debit = e.Debit,
        Credit = e.Credit,
        Narration = e.Narration,
        EntityReferenceTable = e.EntityReferenceTable,
        EntityReferenceId = e.EntityReferenceId,
        CreatedAt = e.CreatedAt
    };

    private static ChartOfAccountDto MapAccount(ChartOfAccount entity, IReadOnlyList<ChartOfAccount> all)
    {
        var hasChildren = all.Any(a => a.ParentAccountId == entity.AccountId);
        return new ChartOfAccountDto
        {
            Id = entity.Id,
            AccountId = entity.AccountId,
            TenantId = entity.TenantId,
            AccountCode = entity.AccountCode,
            AccountName = entity.AccountName,
            AccountType = entity.AccountType,
            ParentAccountId = entity.ParentAccountId,
            ParentAccountName = entity.ParentAccountId.HasValue
                ? all.FirstOrDefault(a => a.AccountId == entity.ParentAccountId)?.AccountName
                : null,
            CurrencyCode = entity.CurrencyCode,
            Remarks = entity.Remarks,
            Level = ComputeLevelFromList(entity, all),
            HasChildren = hasChildren,
            IsActive = entity.IsActive,
            IsPostingAllowed = entity.IsPostingAllowed,
            NormalBalance = entity.NormalBalance ?? DefaultNormalBalance(entity.AccountType),
            ControlType = entity.ControlType,
            SortOrder = entity.SortOrder,
            CreatedAt = entity.CreatedAt,
            UpdatedAt = entity.UpdatedAt,
            CreatedBy = Guid.TryParse(entity.CreatedBy, out var cb) ? cb : null,
            UpdatedBy = Guid.TryParse(entity.UpdatedBy, out var ub) ? ub : null
        };
    }
}
