using System.Globalization;
using AzureCostCli.Commands;
using AzureCostCli.CostApi;

namespace AzureCostCli.OutputFormatters;

/// <summary>
/// The totals of accumulatedCost: Today, Yesterday, Last 7 days and Last 30 days, counted back from an anchor date.
/// The anchor is today (UTC) unless the costs clearly end earlier, see <see cref="PeriodAnchor"/>.
/// </summary>
internal sealed record CostTotals(DateOnly Anchor, bool IsPast, double Today, double Yesterday, double LastSevenDays,
    double LastThirtyDays, double Total)
{
    /// <summary>The row labels for Today and Yesterday: the words, or the dates when the anchor is in the past.</summary>
    public string TodayLabel => IsPast ? Anchor.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "Today";

    public string YesterdayLabel => IsPast ? Anchor.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "Yesterday";

    /// <summary>
    /// The anchor for json, text and markdown. Today (UTC), so that a live run keeps measuring from today, also when
    /// Azure has no costs for today yet. Only when the period ends before yesterday, the anchor is its last day, as
    /// Today and Yesterday would be zero and the last 7 and 30 days would count days after the period.
    /// That is the case for:
    /// <list type="bullet">
    /// <item>a file written by this version (--input): the anchorDate in the file, so the totals stay the same;</item>
    /// <item>a custom timeframe with a To date, TheLastMonth and TheLastBillingMonth (the last date with costs);</item>
    /// <item>--input of another file: the To date of its query, otherwise the last date with costs.</item>
    /// </list>
    /// </summary>
    public static DateOnly PeriodAnchor(CostSettings settings, AccumulatedCostDetails details, DateOnly today)
    {
        if (details.AnchorDate is { } fromFile)
            return fromFile;

        DateOnly? lastCostDate = details.Costs.Any() ? details.Costs.Max(c => c.Date) : null;
        DateOnly? end = settings.Input != null
            ? settings.To ?? lastCostDate
            : settings.Timeframe switch
            {
                TimeframeType.Custom => settings.To,
                TimeframeType.TheLastMonth or TimeframeType.TheLastBillingMonth => lastCostDate,
                _ => null
            };

        return end is { } last && last < today.AddDays(-1) ? last : today;
    }

    /// <summary>The anchor of the console output: the last date with costs, when that is before today.</summary>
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
            Sum(c => c.Date >= anchor.AddDays(-6)),
            Sum(c => c.Date >= anchor.AddDays(-29)),
            Sum(_ => true));
    }
}
