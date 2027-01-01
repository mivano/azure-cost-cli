using AzureCostCli.CostApi;

namespace AzureCostCli.Commands.DetectAnomaly;

public class CostAnalyzer
{
    private const double ModifiedZScoreFactor = 0.6745;
    private const double ModifiedZScoreThreshold = 3.5;

    private readonly int _recentActivityDays;
    private readonly double _significantChange;
    private readonly int _steadyGrowthDays;
    private readonly double _thresholdCost;
    private readonly bool _excludeRemovedCosts;
    private readonly int _ingestionLagDays;
    private readonly TimeProvider _timeProvider;

    public CostAnalyzer(DetectAnomalySettings settings, TimeProvider? timeProvider = null)
    {
        _recentActivityDays = settings.RecentActivityDays;
        _significantChange = settings.SignificantChange;
        _steadyGrowthDays = settings.SteadyGrowthDays;
        _thresholdCost = settings.ThresholdCost;
        _excludeRemovedCosts = settings.ExcludeRemovedCosts;
        _ingestionLagDays = Math.Max(0, settings.IngestionLagDays);
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public List<AnomalyDetectionResult> AnalyzeCost(List<CostDailyItem> items)
    {
        if (items.Count == 0) return new List<AnomalyDetectionResult>();

        // Azure billing dates are UTC, so compare against the UTC date, not the host's local date.
        var currentDate = DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);
        var latestDatasetDate = items.Max(i => i.Date);
        // Anchor at yesterday (UTC) at the earliest: today's rows are usually not ingested yet, and for fixed
        // historical queries the lag window must expire relative to the clock instead of the last returned date.
        var lagReferenceDate = latestDatasetDate > currentDate.AddDays(-1) ? latestDatasetDate : currentDate.AddDays(-1);
        // Costs in different currencies cannot be added or compared. Rows without costs do not count.
        static bool IsMixed(IEnumerable<CostDailyItem> costs) => UsdCosts.HasSeveralCurrencies(
            costs.Where(i => i.Cost != 0 && !string.IsNullOrWhiteSpace(i.Currency)).Select(i => i.Currency));

        // The messages name the currency when there are several. Only a name that has several itself needs a series for each.
        // Days without costs belong to all of them, as they show where costs start and end.
        var hasSeveralCurrencies = IsMixed(items);
        var groupedItems = items
            .GroupBy(i => i.Name)
            .SelectMany(g => IsMixed(g)
                ? g.Where(i => i.Cost != 0).GroupBy(i => i.Currency?.ToUpperInvariant()).Select(c => c.Concat(g.Where(i => i.Cost == 0)))
                : [g])
            .Select(g => g.OrderBy(i => i.Date).ToList())
            .ToList();

        var results = new Dictionary<(string, string?, AnomalyType), AnomalyDetectionResult>();
        foreach (var group in groupedItems)
        {
            var (name, currency) = (group[0].Name, (group.Find(i => i.Cost != 0 && !string.IsNullOrWhiteSpace(i.Currency)) ?? group[0]).Currency);
            var inCurrency = hasSeveralCurrencies && !string.IsNullOrWhiteSpace(currency) ? $" in {currency}" : "";
            // Aggregate multiple charge-type rows sharing the same date before analysis.
            var dailySeries = group
                .GroupBy(i => i.Date)
                .OrderBy(g => g.Key)
                .Select(g => (Date: g.Key, Cost: g.Sum(i => i.Cost)))
                .ToList();

            // Check for new costs
            if (dailySeries[0].Cost == 0 && dailySeries.Skip(1).Any(i => i.Cost != 0 && i.Cost > _thresholdCost))
            {
                var startCostItem = dailySeries.First(i => i.Cost != 0);
                results[(name, currency, AnomalyType.NewCost)] = new AnomalyDetectionResult
                {
                    Name = name,
                    Currency = currency,
                    HasSeveralCurrencies = hasSeveralCurrencies,
                    DetectionDate = startCostItem.Date,
                    Message = $"New cost detected at {startCostItem.Date}{inCurrency}",
                    CostDifference = startCostItem.Cost,
                    AnomalyType = AnomalyType.NewCost,
                    Data = group
                };
            }

            // Check for removed costs, skipping drops still within the billing ingestion-lag window.
            if (!_excludeRemovedCosts && dailySeries[^1].Cost == 0)
            {
                for (int i = dailySeries.Count - 2; i >= 0; i--)
                {
                    if (dailySeries[i].Cost != 0)
                    {
                        var endCost = dailySeries[i];
                        var detectionDate = endCost.Date.AddDays(1);
                        if (lagReferenceDate.DayNumber - detectionDate.DayNumber >= _ingestionLagDays)
                        {
                            results[(name, currency, AnomalyType.RemovedCost)] = new AnomalyDetectionResult
                            {
                                Name = name,
                                Currency = currency,
                                HasSeveralCurrencies = hasSeveralCurrencies,
                                DetectionDate = detectionDate, // Assuming the cost was removed the next day
                                Message = $"Cost is removed at {detectionDate}{inCurrency}",
                                CostDifference = -endCost.Cost,
                                AnomalyType = AnomalyType.RemovedCost,
                                Data = group
                            };
                        }
                        break;
                    }
                }
            }

            // Filter out inactive resources
            if (!IsResourceActive(group)) continue;

            // Check for significant cost changes using same-weekday Median/MAD seasonality when available.
            var firstDate = dailySeries[0].Date;
            var spanDays = dailySeries[^1].Date.DayNumber - firstDate.DayNumber;
            var minSeasonalSamples = spanDays >= 14 ? 2 : (spanDays >= 7 ? 1 : 0);
            var warmUpDays = minSeasonalSamples * 7;
            var sameWeekdayHistory = new List<double>[7];
            for (int d = 0; d < 7; d++) sameWeekdayHistory[d] = new List<double>();
            sameWeekdayHistory[(int)firstDate.DayOfWeek].Add(dailySeries[0].Cost);

            for (int i = 1; i < dailySeries.Count; i++)
            {
                var today = dailySeries[i];
                var yesterday = dailySeries[i - 1];
                var history = sameWeekdayHistory[(int)today.Date.DayOfWeek];

                if (TryDetectSignificantIncrease(today, yesterday, history, firstDate, warmUpDays, out var diff, out var message))
                {
                    results[(name, currency, AnomalyType.SignificantChange)] = new AnomalyDetectionResult
                    {
                        Name = name,
                        Currency = currency,
                        HasSeveralCurrencies = hasSeveralCurrencies,
                        DetectionDate = today.Date,
                        Message = message + inCurrency,
                        CostDifference = diff,
                        AnomalyType = AnomalyType.SignificantChange,
                        Data = group
                    };
                }

                history.Add(today.Cost);
            }

            // Check for steady cost increase over consecutive days
            if (IsSteadyCostIncrease(dailySeries))
            {
                var today = dailySeries[^1];
                results[(name, currency, AnomalyType.SteadyGrowth)] = new AnomalyDetectionResult
                {
                    Name = name,
                    Currency = currency,
                    HasSeveralCurrencies = hasSeveralCurrencies,
                    DetectionDate = today.Date,
                    Message = $"Steady cost increase over a week detected{inCurrency}",
                    CostDifference = today.Cost - dailySeries[^_steadyGrowthDays].Cost,
                    AnomalyType = AnomalyType.SteadyGrowth,
                    Data = group
                };
            }
        }

        return results.Values.ToList();
    }

    private bool TryDetectSignificantIncrease(
        (DateOnly Date, double Cost) today,
        (DateOnly Date, double Cost) yesterday,
        List<double> sameWeekdayHistory,
        DateOnly firstDate,
        int warmUpDays,
        out double diff,
        out string message)
    {
        diff = 0;
        message = string.Empty;

        if (warmUpDays > 0)
        {
            // Skip initial seasonal warm-up days to avoid weekend/weekday false spikes.
            if (today.Date.DayNumber - firstDate.DayNumber < warmUpDays)
            {
                return false;
            }

            if (sameWeekdayHistory.Count > 0)
            {
                var median = ComputeMedian(sameWeekdayHistory);
                if (median > 0)
                {
                    diff = today.Cost - median;
                    if (diff > _thresholdCost && diff / median > _significantChange)
                    {
                        var mad = ComputeMedian(sameWeekdayHistory.Select(v => Math.Abs(v - median)));
                        if (mad == 0 || ModifiedZScoreFactor * diff / mad > ModifiedZScoreThreshold)
                        {
                            message = $"Significant cost change detected at {today.Date} when it went from seasonal median {median:N2} to {today.Cost:N2} (difference of {diff:N2})";
                            return true;
                        }
                    }

                    return false;
                }
            }
            else
            {
                // Past warm-up with no prior same-weekday rows (e.g., weekday-only resource running on a weekend):
                // fall back to the most recent earlier row.
                if (yesterday.Cost > 0)
                {
                    diff = today.Cost - yesterday.Cost;
                    if (diff > _thresholdCost && diff / yesterday.Cost > _significantChange)
                    {
                        message = $"Significant cost change detected at {today.Date} when it went from {yesterday.Cost:N2} to {today.Cost:N2} (difference of {diff:N2})";
                        return true;
                    }
                }

                return false;
            }
        }

        // Fallback when no positive same-weekday baseline exists: compare adjacent calendar days only.
        if (yesterday.Date == today.Date.AddDays(-1) && yesterday.Cost > 0)
        {
            diff = today.Cost - yesterday.Cost;
            if (diff > _thresholdCost && diff / yesterday.Cost > _significantChange)
            {
                message = $"Significant cost change detected at {today.Date} when it went from {yesterday.Cost:N2} to {today.Cost:N2} (difference of {diff:N2})";
                return true;
            }
        }

        return false;
    }

    private static double ComputeMedian(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1
            ? sorted[mid]
            : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }

    private bool IsResourceActive(IEnumerable<CostDailyItem> items)
    {
        var today = DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);
        return items.Any(i => i.Date >= today.AddDays(-_recentActivityDays));
    }

    private bool IsSteadyCostIncrease(IReadOnlyList<(DateOnly Date, double Cost)> items)
    {
        if (items.Count < _steadyGrowthDays || _steadyGrowthDays < 2) return false;

        var startIndex = items.Count - _steadyGrowthDays;
        for (int i = startIndex + 1; i < items.Count; i++)
        {
            if (items[i].Date != items[i - 1].Date.AddDays(1)) return false;
            if (items[i].Cost <= items[i - 1].Cost) return false;
        }

        return true;
    }
}