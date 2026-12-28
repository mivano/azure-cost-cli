namespace AzureCostCli.CostApi;

/// <summary>The costs of one period per service, location and resource group.</summary>
public record CostBreakdown(
    IReadOnlyList<CostNamedItem> ByServiceName,
    IReadOnlyList<CostNamedItem> ByLocation,
    IReadOnlyList<CostNamedItem> ByResourceGroup);
