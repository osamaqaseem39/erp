using ERP.Api.Security.Permissions;
using Xunit;

namespace ERP.Tests.Security;

/// <summary>The accounting screens' endpoints carry the permission codes the frontend checks.</summary>
public class LedgerPermissionTests
{
    [Theory]
    [InlineData("GET", "api/finance/ledger/statements", "finance.ledger.view")]
    [InlineData("GET", "api/finance/ledger/journals", "finance.ledger.view")]
    [InlineData("GET", "api/finance/ledger/control-accounts", "finance.ledger.view")]
    [InlineData("POST", "api/finance/ledger/post/{source}/{id:guid}", "finance.ledger.post")]
    [InlineData("POST", "api/finance/ledger/backfill", "finance.ledger.backfill")]
    [InlineData("POST", "api/finance/accounting-periods/lock", "finance.accountingPeriods.lock")]
    [InlineData("POST", "api/finance/accounting-periods/unlock", "finance.accountingPeriods.unlock")]
    [InlineData("POST", "api/finance/journal-vouchers", "finance.journalVouchers.create")]
    [InlineData("PUT", "api/finance/journal-vouchers/{id:guid}", "finance.journalVouchers.update")]
    [InlineData("GET", "api/finance/accounting/chart-of-accounts/summary", "finance.chartOfAccounts.view")]
    [InlineData("GET", "api/finance/accounting/chart-of-accounts/transactions", "finance.chartOfAccounts.view")]
    public void Ledger_endpoints_map_to_expected_codes(string method, string route, string code)
    {
        var rule = EndpointPermissionTests.Endpoints().AllRules
            .Single(r => r.HttpMethod == method && r.Route.Equals(route, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(EndpointAccess.Permission, rule.Access);
        Assert.Equal(code, rule.Code);
    }
}
