namespace ERP.Application.Finance;

/// <summary>
/// Builds an asset's month-by-month depreciation plan. Pure: no database access.
/// Depreciation starts in the month of <c>start</c> (whole month, no daily prorata),
/// never takes book value below salvage, and the last month of the life absorbs rounding.
/// </summary>
public static class DepreciationCalculator
{
    public const string StraightLine = "StraightLine";
    public const string ReducingBalance = "ReducingBalance";
    /// <summary>Reducing balance, switching to straight line once that gives the larger charge.</summary>
    public const string ReducingThenStraight = "ReducingThenStraight";

    public static readonly string[] Methods = [StraightLine, ReducingBalance, ReducingThenStraight];

    public readonly record struct Month(int Number, DateTime PeriodEnd, decimal Amount, decimal Accumulated, decimal BookValue);

    public static string Normalize(string? method) => method?.Trim().Replace(" ", "").ToLowerInvariant() switch
    {
        "reducingbalance" or "decliningbalance" or "degressive" or "wdv" => ReducingBalance,
        "reducingthenstraight" or "degressivethenlinear" or "decliningthenlinear" => ReducingThenStraight,
        _ => StraightLine
    };

    /// <summary>Annual reducing-balance rate in percent; defaults to double-declining.</summary>
    public static decimal EffectiveRate(decimal? rate, int lifeMonths) =>
        rate is > 0 ? rate.Value : lifeMonths <= 0 ? 0 : Math.Round(200m * 12m / lifeMonths, 4);

    public static IReadOnlyList<Month> Schedule(
        decimal cost, decimal salvage, int lifeMonths, string? method, decimal? annualRate, DateTime start)
    {
        var lines = new List<Month>();
        salvage = Math.Clamp(salvage, 0, Math.Max(0, cost));
        var depreciable = cost - salvage;
        if (lifeMonths <= 0 || depreciable <= 0) return lines;

        var m = Normalize(method);
        var monthlyRate = EffectiveRate(annualRate, lifeMonths) / 100m / 12m;
        var first = new DateTime(start.Year, start.Month, 1);
        decimal accumulated = 0;

        for (var i = 0; i < lifeMonths; i++)
        {
            var remaining = depreciable - accumulated;
            if (remaining <= 0) break;
            var monthsLeft = lifeMonths - i;

            decimal amount;
            if (i == lifeMonths - 1)
                amount = remaining;
            else if (m == StraightLine)
                amount = depreciable / lifeMonths;
            else
            {
                var reducing = remaining * monthlyRate;
                amount = m == ReducingThenStraight ? Math.Max(reducing, remaining / monthsLeft) : reducing;
            }

            amount = Math.Min(Math.Round(amount, 2), remaining);
            if (amount <= 0) continue;
            accumulated += amount;
            var end = first.AddMonths(i + 1).AddDays(-1);
            lines.Add(new Month(i + 1, end, amount, accumulated, cost - accumulated));
        }
        return lines;
    }
}
