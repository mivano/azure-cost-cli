using AzureCostCli.CostApi;

namespace AzureCostCli.OutputFormatters;

/// <summary>
/// The totals of today, yesterday and the last 7 and 30 days, shared by all formatters.
/// They count back from the last day in the data when that is before today, so a saved file (--input) or an
/// old timeframe still has totals.
/// </summary>
internal static class CostTotals
{
    /// <summary>The day to count back from: today (UTC), or the last day in the data when that is earlier.</summary>
    public static DateOnly GetAnchor(IReadOnlyCollection<CostItem> costs, DateOnly utcToday) =>
        costs.Count == 0 ? utcToday : DateOnly.FromDayNumber(Math.Min(utcToday.DayNumber, costs.Max(c => c.Date).DayNumber));

    public static CostTotalsResult Calculate(IReadOnlyCollection<CostItem> costs, DateOnly anchor, bool useUsd)
    {
        double Sum(Func<CostItem, bool> filter) => costs.Where(filter).Sum(c => useUsd ? c.CostUsd : c.Cost);

        return new CostTotalsResult(
            Sum(c => c.Date == anchor),
            Sum(c => c.Date == anchor.AddDays(-1)),
            Sum(c => c.Date >= anchor.AddDays(-6)),
            Sum(c => c.Date >= anchor.AddDays(-29)));
    }

    /// <summary>Calculates the totals, anchored to the data as described at <see cref="GetAnchor"/>.</summary>
    public static CostTotalsResult Calculate(IReadOnlyCollection<CostItem> costs, DateTime utcNow, bool useUsd) =>
        Calculate(costs, GetAnchor(costs, DateOnly.FromDateTime(utcNow)), useUsd);
}

internal readonly record struct CostTotalsResult(double Today, double Yesterday, double LastSevenDays, double LastThirtyDays);
