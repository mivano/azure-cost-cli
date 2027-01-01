using System.Globalization;
using AzureCostCli.Commands;
using AzureCostCli.CostApi;

namespace AzureCostCli.OutputFormatters;

/// <summary>
/// The totals of accumulatedCost: Today, Yesterday, Last 7 days and Last 30 days, counted back from an anchor date.
/// The anchor is today (UTC) unless the period ended more than 29 days ago, see <see cref="PeriodAnchor"/>.
/// </summary>
internal sealed record CostTotals(DateOnly Anchor, bool IsPast, double Today, double Yesterday, double LastSevenDays,
    double LastThirtyDays, double Total)
{
    /// <summary>The row labels for Today and Yesterday: the words, or the dates when the anchor is in the past.</summary>
    public string TodayLabel => IsPast ? Anchor.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "Today";

    public string YesterdayLabel => IsPast ? Anchor.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "Yesterday";

    /// <summary>
    /// The anchor for json, text and markdown. Today (UTC), so that a live run keeps measuring from today, also when
    /// Azure has no costs for today yet. Only when the period ended more than 29 days ago (its end is before today - 29),
    /// the anchor is its last day: then Today, Yesterday, Last 7 days and Last 30 days were necessarily all 0 before, and
    /// nothing that was reported earlier changes. A period that ended 2 to 29 days ago keeps counting from today.
    /// The end of the period is:
    /// <list type="bullet">
    /// <item>a file written by this version (--input): the anchorDate in the file, exactly, so the totals stay the same;</item>
    /// <item>a custom timeframe with a To date: that date; TheLastMonth and TheLastBillingMonth: the last date with costs;</item>
    /// <item>--input of another file: the earlier of the To date of its query and the last date with costs.</item>
    /// </list>
    /// </summary>
    public static DateOnly PeriodAnchor(CostSettings settings, AccumulatedCostDetails details, DateOnly today)
    {
        if (details.AnchorDate is { } fromFile)
            return fromFile;

        DateOnly? lastCostDate = details.Costs.Any() ? details.Costs.Max(c => c.Date) : null;
        DateOnly? end = settings.Input != null
            ? settings.To is { } to && lastCostDate is { } last ? (to < last ? to : last) : settings.To ?? lastCostDate
            : settings.Timeframe switch
            {
                TimeframeType.Custom => settings.To,
                TimeframeType.TheLastMonth or TimeframeType.TheLastBillingMonth => lastCostDate,
                _ => null
            };

        return end is { } e && e < today.AddDays(-29) ? e : today;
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
            Sum(c => c.Date >= anchor.AddDays(-6) && c.Date <= anchor),
            Sum(c => c.Date >= anchor.AddDays(-29) && c.Date <= anchor),
            Sum(_ => true));
    }
}
