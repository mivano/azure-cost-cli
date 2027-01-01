using System.Globalization;
using AzureCostCli.Commands;
using AzureCostCli.CostApi;

namespace AzureCostCli.OutputFormatters;

/// <summary>
/// The totals of accumulatedCost: Today, Yesterday, Last 7 days and Last 30 days, counted back from an anchor date.
/// See <see cref="PeriodAnchor"/> for which day that is.
/// </summary>
internal sealed record CostTotals(DateOnly Anchor, bool IsPast, double Today, double Yesterday, double LastSevenDays,
    double LastThirtyDays, double Total)
{
    /// <summary>The row labels for Today and Yesterday: the words, or the dates when the anchor is in the past.</summary>
    public string TodayLabel => IsPast ? Anchor.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "Today";

    public string YesterdayLabel => IsPast ? Anchor.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "Yesterday";

    /// <summary>
    /// The anchor for json, text and markdown: the last day with costs when the period has ended, and today (UTC) when it
    /// is still running, also when Azure has no costs for today yet. The timeframe and --to decide which of the two it is.
    /// With --input, "today" is the anchorDate in the file, so that the totals stay the same whenever the file is read.
    /// </summary>
    public static DateOnly PeriodAnchor(CostSettings settings, AccumulatedCostDetails details, DateOnly today)
    {
        if (!details.Costs.Any())
            return today;

        if (settings.Input != null)
        {
            // Files of older versions do not tell when they were made, and a date that leaves out all costs cannot be right.
            if (details.AnchorDate is not { } saved || saved > today || details.Costs.All(c => c.Date > saved))
                return DataAnchor(details, today);
            today = saved;
        }

        // The retrievers use the previous calendar month for both of these, so they have always ended.
        var hasEnded = settings.Timeframe is TimeframeType.TheLastMonth or TimeframeType.TheLastBillingMonth ||
                       (settings.Timeframe == TimeframeType.Custom && settings.To < today);
        return hasEnded ? DataAnchor(details, today) : today;
    }

    /// <summary>The last day with costs, when that is before today. The console always counts from this day.</summary>
    public static DateOnly DataAnchor(AccumulatedCostDetails details, DateOnly today)
    {
        var last = details.Costs.Max(c => c.Date);
        return today > last ? last : today;
    }

    public static CostTotals Calculate(IEnumerable<CostItem> costs, DateOnly anchor, DateOnly today, bool useUsd)
    {
        var list = costs.ToList();
        double Sum(Func<CostItem, bool> where) => list.Where(where).Sum(c => useUsd ? c.CostUsd : c.Cost);
        return new CostTotals(anchor, anchor < today,
            Sum(c => c.Date == anchor),
            Sum(c => c.Date == anchor.AddDays(-1)),
            Sum(c => c.Date >= anchor.AddDays(-6) && c.Date <= anchor),
            Sum(c => c.Date >= anchor.AddDays(-29) && c.Date <= anchor),
            Sum(_ => true));
    }
}
