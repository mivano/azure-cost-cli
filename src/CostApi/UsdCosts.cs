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
        Merge(costs, c => c.Currency, c => (c.Date, c.Name, TagKey(c.Tags)),
            (c, rows) => c with { Cost = rows.Sum(r => r.CostUsd), CostUsd = rows.Sum(r => r.CostUsd), Currency = Usd });

    /// <summary>Returns the amounts in dollars, with one row for rows that only differ in currency and amount.</summary>
    public static List<CostResourceItem> InUsd(this IEnumerable<CostResourceItem> costs) =>
        Merge(costs, c => c.Currency, c => (c with { Cost = 0, CostUSD = 0, Currency = Usd, Tags = null! }, TagKey(c.Tags)),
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

    /// <summary>Finds a currency with costs of which all amounts in dollars are zero.</summary>
    internal static bool TryFindMissing(IEnumerable<(string Currency, double Cost, double CostUsd)> costs,
        [NotNullWhen(true)] out string? currency)
    {
        currency = costs.Where(c => !string.IsNullOrWhiteSpace(c.Currency) && !IsUsd(c.Currency))
            .GroupBy(c => c.Currency, StringComparer.OrdinalIgnoreCase)
            // Ignore amounts that are too small to show
            .FirstOrDefault(g => g.Any(c => Math.Abs(c.Cost) >= 0.01) && g.All(c => c.CostUsd == 0))?.Key;
        return currency != null;
    }

    /// <summary>Only merges rows when there is more than one currency. Otherwise, every row stays as it is.</summary>
    private static List<T> Merge<T, TKey>(IEnumerable<T> costs, Func<T, string> getCurrency, Func<T, TKey> getKey,
        Func<T, IReadOnlyCollection<T>, T> toUsd)
    {
        var rows = costs.ToList();
        return HasSeveralCurrencies(rows.Select(getCurrency))
            ? rows.GroupBy(getKey).Select(g => toUsd(g.First(), g.ToList())).ToList()
            : rows.Select(row => toUsd(row, [row])).ToList();
    }

    private static string TagKey(Dictionary<string, string>? tags) =>
        tags == null ? "" : string.Join('\n', tags.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => $"{t.Key}={t.Value}"));
}
