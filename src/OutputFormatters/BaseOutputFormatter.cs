using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.Commands.AllocationCoverage;
using AzureCostCli.Commands.Budgets;
using AzureCostCli.Commands.CostByResource;
using AzureCostCli.Commands.CostByTag;
using AzureCostCli.Commands.DailyCost;
using AzureCostCli.Commands.DetectAnomaly;
using AzureCostCli.Commands.Diff;
using AzureCostCli.Commands.Regions;
using AzureCostCli.Commands.Threshold;
using AzureCostCli.Commands.WhatIf;
using AzureCostCli.CostApi;

namespace AzureCostCli.OutputFormatters;

/// <summary>
/// The totals of all resources, also the ones that --top leaves out. Resources are the distinct resource IDs (ignoring case).
/// <c>totalCost</c> of the formatter is the net total, including credits; the chart needs the gross positive costs.
/// </summary>
/// <param name="PositiveCount">The number of resources with a positive cost.</param>
/// <param name="PositiveCost">The sum of the costs of those resources.</param>
/// <param name="Credits">The sum of the resources with a negative cost (zero or less).</param>
public sealed record ResourceTotals(int PositiveCount, double PositiveCost, double Credits);

public abstract class BaseOutputFormatter
{
    /// <summary>The clock for "today" in the totals. Tests replace it.</summary>
    internal TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>
    /// Returns each resource once, with the total of its meters. The rows are sorted per meter, so sort again by the totals.
    /// The location can change too, as a resource with meters in two locations gets both.
    /// </summary>
    protected static IEnumerable<CostResourceItem> MergeMeters(CostByResourceSettings settings, IEnumerable<CostResourceItem> rows)
    {
        var resources = CostResourceAggregator.AggregateByResource(rows);
        double Cost(CostResourceItem resource) => settings.UseUSD ? resource.CostUSD : resource.Cost;
        return settings.Sort.ToLowerInvariant() switch
        {
            "cost" => resources.OrderByDescending(Cost),
            "cost-asc" => resources.OrderBy(Cost),
            "location" => resources.OrderBy(r => r.ResourceLocation),
            _ => resources
        };
    }

    /// <summary>The currency of a diff. One of the periods can be without costs.</summary>
    internal static string GetCurrency(DiffSettings settings, AccumulatedCostDetails source, AccumulatedCostDetails target) =>
        settings.UseUSD ? "USD" : source.AllRows().Concat(target.AllRows())
            .Select(c => c.Currency).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c)) ?? "USD";

    /// <summary>Sorts by the highest savings. Amounts in different currencies cannot be compared, so these come one after the other.</summary>
    protected static IEnumerable<DevTestComparisonItem> SortBySavings(IEnumerable<DevTestComparisonItem> items) =>
        items.OrderBy(i => i.Currency, StringComparer.OrdinalIgnoreCase).ThenByDescending(i => i.Savings ?? 0);

    /// <summary>Returns the total costs for each currency. There are no amounts in dollars to add them all.</summary>
    protected static IEnumerable<(string Currency, double Current, double DevTest)> GetTotals(IEnumerable<DevTestComparisonItem> items) =>
        items.GroupBy(i => i.Currency, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, g.Sum(i => i.CurrentCost), g.Sum(i => i.DevTestCost ?? 0)));

    public abstract Task WriteAccumulatedCost(AccumulatedCostSettings settings,AccumulatedCostDetails accumulatedCostDetails);

    public abstract Task WriteCostByResource(CostByResourceSettings settings, IEnumerable<CostResourceItem> resources,
        int totalCount = 0, double totalCost = 0, string currency = "USD", ResourceTotals? totals = null);
    
    public abstract Task WriteBudgets(BudgetsSettings settings, IEnumerable<BudgetItem> budgets);

    public abstract Task WriteDailyCost(DailyCostSettings settings, IEnumerable<CostDailyItem> dailyCosts);
    public abstract Task WriteAnomalyDetectionResults(DetectAnomalySettings settings, List<AnomalyDetectionResult> anomalies);
    public abstract Task WriteRegions(RegionsSettings settings, IReadOnlyCollection<AzureRegion> regions);
    public abstract Task WriteCostByTag(CostByTagSettings settings, Dictionary<string, Dictionary<string, List<CostResourceItem>>> byTags);
    public abstract Task WritePricesPerRegion(WhatIfSettings settings, Dictionary<UsageDetails,List<PriceRecord>> pricesByRegion);
    public abstract Task WriteDevTestComparison(WhatIfSettings settings, IEnumerable<DevTestComparisonItem> items);
    public abstract Task WriteAccumulatedDiffCost(DiffSettings settings, AccumulatedCostDetails accumulatedCostSource,
        AccumulatedCostDetails accumulatedCostTarget);

    public abstract Task WriteThreshold(ThresholdSettings settings, ThresholdResult result);

    public abstract Task WriteAllocationCoverage(AllocationCoverageSettings settings, AllocationCoverageResult result);

}

public record DevTestComparisonItem(
    string ResourceName,
    string ResourceGroup,
    string Product,
    string MeterName,
    string Region,
    string Currency,
    string UnitOfMeasure,
    double Quantity,
    double CurrentUnitPrice,
    double CurrentCost,
    double? DevTestUnitPrice,
    double? DevTestCost,
    double? Savings,
    double? SavingsPercentage);

public record AccumulatedCostDetails( 
    Subscription? Subscription,
    EnrollmentAccount? EnrollmentAccount,
    IEnumerable<CostItem> Costs,
    IEnumerable<CostItem> ForecastedCosts,
    IEnumerable<CostNamedItem> ByServiceNameCosts,
    IEnumerable<CostNamedItem> ByLocationCosts,
    IEnumerable<CostNamedItem> ByResourceGroupCosts,
    IEnumerable<CostNamedItem>? BySubscriptionCosts)
{
    /// <summary>See <see cref="CostBreakdown.Rows"/>.</summary>
    internal IReadOnlyList<CostNamedItem> BreakdownRows { get; init; } = [];

    /// <summary>The budgets of the scope, or null when they could not be retrieved. Only used by the cumulative chart.</summary>
    public IReadOnlyList<BudgetItem>? Budgets { get; init; }

    /// <summary>The date from which the totals were counted in the file that is read with --input. Null otherwise.</summary>
    public DateOnly? AnchorDate { get; init; }

    /// <summary>Whether the amounts in US dollars of <see cref="ForecastedCosts"/> are missing.</summary>
    public bool ForecastLacksUsd { get; init; }
}