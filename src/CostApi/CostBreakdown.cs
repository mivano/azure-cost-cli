namespace AzureCostCli.CostApi;

/// <summary>The costs of one period per service, location and resource group.</summary>
public record CostBreakdown(
    IReadOnlyList<CostNamedItem> ByServiceName,
    IReadOnlyList<CostNamedItem> ByLocation,
    IReadOnlyList<CostNamedItem> ByResourceGroup)
{
    /// <summary>The rows before they were added up, if the tool did that. Only to check for missing dollars.</summary>
    public IReadOnlyList<CostNamedItem> Rows { get; init; } = [];
}
