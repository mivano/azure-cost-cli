using AzureCostCli.Commands;

namespace AzureCostCli.CostApi;

public static class CostRetrieverExtensions
{
    /// <summary>
    /// Retrieves the costs per service, location and resource group: with one query when possible, and otherwise
    /// with a query for each of them.
    /// </summary>
    /// <param name="setStatus">Receives a description of the current step.</param>
    public static async Task<CostBreakdown> RetrieveBreakdown(this ICostRetriever costRetriever,
        CostSettings settings, TimeframeType timeframe, DateOnly from, DateOnly to, Action<string> setStatus)
    {
        var scope = settings.GetScope;

        setStatus("Fetching cost data by service name, location and resource group...");
        var breakdown = await costRetriever.TryRetrieveCostBreakdown(settings.Debug, scope, settings.Filter,
            settings.Metric, timeframe, from, to);
        if (breakdown != null) return breakdown;

        setStatus("Fetching cost data by service name...");
        var byServiceName = await costRetriever.RetrieveCostByServiceName(settings.Debug, scope, settings.Filter,
            settings.Metric, timeframe, from, to);

        setStatus("Fetching cost data by location...");
        var byLocation = await costRetriever.RetrieveCostByLocation(settings.Debug, scope, settings.Filter,
            settings.Metric, timeframe, from, to);

        setStatus("Fetching cost data by resource group...");
        var byResourceGroup = await costRetriever.RetrieveCostByResourceGroup(settings.Debug, scope, settings.Filter,
            settings.Metric, timeframe, from, to);

        return new CostBreakdown(byServiceName.ToList(), byLocation.ToList(), byResourceGroup.ToList());
    }
}
