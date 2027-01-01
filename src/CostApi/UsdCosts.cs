using System.Diagnostics.CodeAnalysis;
using AzureCostCli.OutputFormatters;

namespace AzureCostCli.CostApi;

/// <summary>
/// The costs in US dollars, for --useUSD. Azure returns a row per currency, so the amounts in dollars can be spread
/// over several rows for the same day or name.
/// </summary>
public static class UsdCosts
{
    private const string Usd = "USD";

    /// <summary>Returns the amounts in dollars, with one row per date.</summary>
    public static List<CostItem> InUsd(this IEnumerable<CostItem> costs) =>
        Merge(costs, c => c.Currency, c => c.Date,
            (c, rows) => c with { Cost = rows.Sum(r => r.CostUsd), CostUsd = rows.Sum(r => r.CostUsd), Currency = Usd });

    /// <summary>Returns the amounts in dollars, with one row per name.</summary>
    public static List<CostNamedItem> InUsd(this IEnumerable<CostNamedItem> costs) =>
        Merge(costs, c => c.Currency, c => c.ItemName,
            (c, rows) => c with { Cost = rows.Sum(r => r.CostUsd), CostUsd = rows.Sum(r => r.CostUsd), Currency = Usd });

    /// <summary>Returns the amounts in dollars, with one row per date, name and combination of tags.</summary>
    public static List<CostDailyItem> InUsd(this IEnumerable<CostDailyItem> costs) =>
        Merge(costs, c => c.Currency, Key,
            (c, rows) => c with { Cost = rows.Sum(r => r.CostUsd), CostUsd = rows.Sum(r => r.CostUsd), Currency = Usd });

    /// <summary>Returns the amounts in dollars, with one row for rows that only differ in currency and amount.</summary>
    public static List<CostResourceItem> InUsd(this IEnumerable<CostResourceItem> costs) =>
        Merge(costs, c => c.Currency, Key,
            (c, rows) => c with { Cost = rows.Sum(r => r.CostUSD), CostUSD = rows.Sum(r => r.CostUSD), Currency = Usd });

    /// <summary>Returns all amounts in dollars. Without dollars for the forecast, there is no forecast.</summary>
    public static AccumulatedCostDetails InUsd(this AccumulatedCostDetails details) => details with
    {
        Costs = details.Costs.InUsd(),
        ForecastedCosts = details.ForecastLacksUsd ? [] : details.ForecastedCosts.InUsd(),
        ByServiceNameCosts = details.ByServiceNameCosts.InUsd(),
        ByLocationCosts = details.ByLocationCosts.InUsd(),
        ByResourceGroupCosts = details.ByResourceGroupCosts.InUsd(),
        BySubscriptionCosts = details.BySubscriptionCosts?.InUsd()
    };

    public static bool HasSeveralCurrencies(IEnumerable<string?> currencies) =>
        currencies.Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any();

    public static bool IsUsd(string? currency) => string.Equals(currency, Usd, StringComparison.OrdinalIgnoreCase);

    public static void ThrowIfMissing(IEnumerable<CostItem> costs) => ThrowIfMissing(costs.Select(c => (c.Currency, c.Cost, c.CostUsd)));
    public static void ThrowIfMissing(IEnumerable<CostNamedItem> costs) => ThrowIfMissing(costs.Select(c => (c.Currency, c.Cost, c.CostUsd)));
    public static void ThrowIfMissing(IEnumerable<CostDailyItem> costs) => ThrowIfMissing(costs.Select(c => (c.Currency, c.Cost, c.CostUsd)));
    public static void ThrowIfMissing(IEnumerable<CostResourceItem> costs) => ThrowIfMissing(costs.Select(c => (c.Currency, c.Cost, c.CostUSD)));

    /// <summary>Checks the costs and the breakdowns. The forecast has <see cref="AccumulatedCostDetails.ForecastLacksUsd"/>.</summary>
    public static void ThrowIfMissing(AccumulatedCostDetails details)
    {
        ThrowIfMissing(details.Costs);
        ThrowIfMissing(details.BreakdownRows);
        ThrowIfMissing(details.ByServiceNameCosts);
        ThrowIfMissing(details.ByLocationCosts);
        ThrowIfMissing(details.ByResourceGroupCosts);
        ThrowIfMissing(details.BySubscriptionCosts ?? []);
    }

    /// <summary>
    /// Fails when a currency has costs, but no amounts in dollars. Counting those as zero would hide the costs, and let
    /// every check on them pass.
    /// </summary>
    private static void ThrowIfMissing(IEnumerable<(string Currency, double Cost, double CostUsd)> costs)
    {
        if (TryFindMissing(costs, out var currency))
            throw new InvalidOperationException(
                $"There are costs in {currency}, but without the amounts in US dollars. Run the command without --useUSD.");
    }

    /// <summary>
    /// Finds a currency with costs that lack dollars. When other rows have dollars, this estimates the missing dollars of
    /// each row, and only reports it when they would be visible: a few tiny rows must not stop a command. Credits only count
    /// when no row has dollars: without them, the costs are too high and not too low.
    /// </summary>
    internal static bool TryFindMissing(IEnumerable<(string Currency, double Cost, double CostUsd)> costs,
        [NotNullWhen(true)] out string? currency)
    {
        currency = costs.Where(c => !string.IsNullOrWhiteSpace(c.Currency))
            .GroupBy(c => c.Currency, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(g => IsMissing(g.ToList()))?.Key;
        return currency != null;

        static bool IsMissing(List<(string Currency, double Cost, double CostUsd)> rows)
        {
            const double visible = 0.01;
            var known = rows.Where(r => r.CostUsd != 0).ToList();
            if (known.Count == 0)
                return rows.Sum(r => Math.Abs(r.Cost)) >= visible;

            var billed = known.Sum(r => Math.Abs(r.Cost));
            // Without a rate, assume that one unit is one dollar
            var dollarsPerUnit = billed == 0 ? 1 : known.Sum(r => Math.Abs(r.CostUsd)) / billed;
            return rows.Any(r => r.CostUsd == 0 && r.Cost * dollarsPerUnit >= visible);
        }
    }

    /// <summary>Only merges rows when there is more than one currency. Otherwise, every row stays as it is.</summary>
    internal static List<T> Merge<T, TKey>(IEnumerable<T> costs, Func<T, string> getCurrency, Func<T, TKey> getKey,
        Func<T, IReadOnlyCollection<T>, T> combine)
    {
        var rows = costs.ToList();
        return HasSeveralCurrencies(rows.Select(getCurrency))
            ? rows.GroupBy(getKey).Select(g => combine(g.First(), g.ToList())).ToList()
            : rows.Select(row => combine(row, [row])).ToList();
    }

    internal static object Key(CostDailyItem cost) => (cost.Date, cost.Name, TagKey(cost.Tags));

    /// <summary>Everything except the amounts. Azure returns the same resource ID in different cases.</summary>
    internal static object Key(CostResourceItem cost) => (cost with
    {
        Cost = 0, CostUSD = 0, Currency = Usd, Tags = null!,
        ResourceId = cost.ResourceId?.ToUpperInvariant()!,
        ResourceType = cost.ResourceType?.ToUpperInvariant()!,
        ResourceGroupName = cost.ResourceGroupName?.ToUpperInvariant()!
    }, TagKey(cost.Tags));

    /// <summary>The lengths make sure that different tags never give the same text.</summary>
    private static string TagKey(Dictionary<string, string>? tags) =>
        tags == null ? "" : string.Concat(tags.OrderBy(t => t.Key, StringComparer.Ordinal)
            .Select(t => $"{t.Key.Length}:{t.Key}{t.Value?.Length}:{t.Value}"));
}
