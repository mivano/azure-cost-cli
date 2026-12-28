using AzureCostCli.CostApi;

namespace AzureCostCli.OutputFormatters;

/// <summary>Prepares cost data for charts.</summary>
internal static class ChartData
{
    /// <summary>Returns a value for every day in the range. Days without costs are not in the data, so they become zero.</summary>
    public static List<double> FillDays(IEnumerable<(DateOnly Date, double Cost)> costs, DateOnly from, DateOnly to)
    {
        var byDate = costs.GroupBy(c => c.Date).ToDictionary(g => g.Key, g => g.Sum(c => c.Cost));
        return Enumerable.Range(0, to.DayNumber - from.DayNumber + 1)
            .Select(i => byDate.GetValueOrDefault(from.AddDays(i)))
            .ToList();
    }

    /// <summary>
    /// Returns the first and last day of the period of the budget that contains the date.
    /// Returns null when that is not known: billing months can start on any day, and it is not clear
    /// from which month quarters and years count when the budget does not start in January, April, July or October.
    /// </summary>
    public static (DateOnly From, DateOnly To)? GetBudgetPeriod(BudgetItem budget, DateOnly date)
    {
        var start = DateOnly.FromDateTime(budget.StartDate);
        if (date < start || date > DateOnly.FromDateTime(budget.EndDate))
            return null;

        int? months = budget.TimeGrain?.ToLowerInvariant() switch
        {
            "monthly" => 1,
            "quarterly" when start.Month % 3 == 1 => 3,
            "annually" when start.Month == 1 => 12,
            _ => null
        };
        if (months == null)
            return null;

        var from = new DateOnly(date.Year, (date.Month - 1) / months.Value * months.Value + 1, 1);
        return (from, from.AddMonths(months.Value).AddDays(-1));
    }
}
