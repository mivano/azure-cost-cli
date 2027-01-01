using AzureCostCli.OutputFormatters;

namespace AzureCostCli.CostApi;

/// <summary>
/// The costs in the billing currency, for output with totals or rankings. CommandHelpers.GetCurrencyOfTotal checks that
/// there is one. Rows without costs can still have another currency: these are merged with the other rows for the same
/// day or name, so that the output shows that only once, and in the right currency.
/// </summary>
public static class OneCurrency
{
    public static List<CostItem> InCurrency(this IEnumerable<CostItem> costs, string currency) =>
        UsdCosts.Merge(costs, c => c.Currency, c => c.Date, (c, rows) => c with
        {
            Cost = rows.Sum(r => r.Cost), CostUsd = rows.Sum(r => r.CostUsd), Currency = Replace(rows.Select(r => (r.Currency, r.Cost, r.CostUsd)), currency)
        });

    public static List<CostNamedItem> InCurrency(this IEnumerable<CostNamedItem> costs, string currency) =>
        UsdCosts.Merge(costs, c => c.Currency, c => c.ItemName, (c, rows) => c with
        {
            Cost = rows.Sum(r => r.Cost), CostUsd = rows.Sum(r => r.CostUsd), Currency = Replace(rows.Select(r => (r.Currency, r.Cost, r.CostUsd)), currency)
        });

    public static List<CostDailyItem> InCurrency(this IEnumerable<CostDailyItem> costs, string currency) =>
        UsdCosts.Merge(costs, c => c.Currency, UsdCosts.Key, (c, rows) => c with
        {
            Cost = rows.Sum(r => r.Cost), CostUsd = rows.Sum(r => r.CostUsd), Currency = Replace(rows.Select(r => (r.Currency, r.Cost, r.CostUsd)), currency)
        });

    public static List<CostResourceItem> InCurrency(this IEnumerable<CostResourceItem> costs, string currency) =>
        UsdCosts.Merge(costs, c => c.Currency, UsdCosts.Key, (c, rows) => c with
        {
            Cost = rows.Sum(r => r.Cost), CostUSD = rows.Sum(r => r.CostUSD), Currency = Replace(rows.Select(r => (r.Currency, r.Cost, r.CostUSD)), currency)
        });

    public static AccumulatedCostDetails InCurrency(this AccumulatedCostDetails details, string currency) => details with
    {
        Costs = details.Costs.InCurrency(currency),
        ForecastedCosts = details.ForecastedCosts.InCurrency(currency),
        ByServiceNameCosts = details.ByServiceNameCosts.InCurrency(currency),
        ByLocationCosts = details.ByLocationCosts.InCurrency(currency),
        ByResourceGroupCosts = details.ByResourceGroupCosts.InCurrency(currency),
        BySubscriptionCosts = details.BySubscriptionCosts?.InCurrency(currency)
    };

    /// <summary>Returns all rows together, to check their currencies.</summary>
    public static IEnumerable<CostItem> AllRows(this AccumulatedCostDetails details) =>
        details.Costs.Concat(details.ForecastedCosts)
            .Concat(details.ByServiceNameCosts.Concat(details.ByLocationCosts).Concat(details.ByResourceGroupCosts)
                .Concat(details.BySubscriptionCosts ?? [])
                .Select(c => new CostItem(default, c.Cost, c.CostUsd, c.Currency)));

    /// <summary>Keeps the unknown currency of costs. Without costs, any currency is right.</summary>
    private static string Replace(IEnumerable<(string? Currency, double Cost, double CostUsd)> rows, string currency) =>
        rows.All(r => string.IsNullOrWhiteSpace(r.Currency)) && rows.Any(r => r.Cost != 0 || r.CostUsd != 0) ? "" : currency;
}
