using AzureCostCli.Commands;

namespace AzureCostCli.CostApi;

public interface ICostRetriever
{
    public string CostApiAddress { get; set; }
    public TimeSpan HttpTimeout { get; set; }

    Task<Subscription> RetrieveSubscription(bool includeDebugOutput, Guid subscriptionId);
    
    Task<IEnumerable<CostItem>> RetrieveCosts(bool includeDebugOutput, Scope scope,
        string[] filter,MetricType metric,
        TimeframeType timeFrame, DateOnly from, DateOnly to);

    Task<IEnumerable<CostNamedItem>> RetrieveCostByServiceName(bool includeDebugOutput,
        Scope scope, string[] filter, MetricType metric,TimeframeType timeFrame, DateOnly from, DateOnly to);

    Task<IEnumerable<CostNamedItem>> RetrieveCostByLocation(bool includeDebugOutput, Scope scope,
        string[] filter,MetricType metric,
        TimeframeType timeFrame, DateOnly from, DateOnly to);

    Task<IEnumerable<CostNamedItem>> RetrieveCostByResourceGroup(bool includeDebugOutput, Scope scope,
        string[] filter,MetricType metric,
        TimeframeType timeFrame, DateOnly from, DateOnly to);

    Task<IEnumerable<CostNamedItem>> RetrieveCostBySubscription(bool includeDebugOutput, Scope scope,
        string[] filter, MetricType metric,
        TimeframeType timeFrame, DateOnly from, DateOnly to);

    /// <summary>
    /// Retrieves the costs per service, location and resource group with a single query, as Azure limits the number of requests.
    /// Returns <c>null</c> when that is not possible; use <see cref="CostRetrieverExtensions.RetrieveBreakdown"/> to
    /// fall back to a query for each of them.
    /// </summary>
    Task<CostBreakdown?> TryRetrieveCostBreakdown(bool includeDebugOutput, Scope scope,
        string[] filter, MetricType metric,
        TimeframeType timeFrame, DateOnly from, DateOnly to) => Task.FromResult<CostBreakdown?>(null);

    /// <summary>
    /// Why the last call of <see cref="RetrieveForecastedCosts"/> failed, as that returns no error. Null when it
    /// succeeded, also when Azure has no forecast.
    /// </summary>
    Exception? ForecastError => null;

    /// <summary>
    /// Whether the last result of <see cref="RetrieveForecastedCosts"/> has costs without the amounts in US dollars.
    /// <see cref="CostItem.CostUsd"/> has no meaning then.
    /// </summary>
    bool ForecastLacksUsd => false;

    Task<IEnumerable<CostItem>> RetrieveForecastedCosts(bool includeDebugOutput, Scope scope, 
        string[] filter,MetricType metric,
        TimeframeType timeFrame, DateOnly from, DateOnly to);
    Task<IEnumerable<CostResourceItem>> RetrieveCostForResources(bool settingsDebug, Scope scope, string[] filter, MetricType metric,
        bool excludeMeterDetails,TimeframeType settingsTimeframe, DateOnly from, DateOnly to);

    /// <summary>
    /// Returns the rows without meter details, before the rows of the same resource are merged. So every row has its
    /// original tags, and can be checked on its own.
    /// </summary>
    Task<IEnumerable<CostResourceItem>> RetrieveCostRowsForTags(bool settingsDebug, Scope scope, string[] filter,
        MetricType metric, TimeframeType timeFrame, DateOnly from, DateOnly to) =>
        RetrieveCostForResources(settingsDebug, scope, filter, metric, excludeMeterDetails: false, timeFrame, from, to);

    Task<IEnumerable<BudgetItem>> RetrieveBudgets(bool settingsDebug, Scope scope);

    Task<IEnumerable<UsageDetails>> RetrieveUsageDetails(bool includeDebugOutput,
        Scope scope, string filter, DateOnly from, DateOnly to);
    
    Task<IEnumerable<CostDailyItem>> RetrieveDailyCost(bool settingsDebug, Scope scope, string[] filter,MetricType metric, string dimension, TimeframeType settingsTimeframe, DateOnly settingsFrom, DateOnly settingsTo, bool includeTags);
}