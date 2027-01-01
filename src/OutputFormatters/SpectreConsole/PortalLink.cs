using AzureCostCli.CostApi;
using Spectre.Console;

namespace AzureCostCli.OutputFormatters.SpectreConsole;

/// <summary>
/// Renders resource names as links to the resource in the Azure portal.
/// Terminals without link support show just the name.
/// </summary>
public static class PortalLink
{
    /// <summary>
    /// Returns escaped markup with the resource name, linked to the portal when the resource has an
    /// ARM resource ID and the portal for the used cloud is known.
    /// </summary>
    public static string ToMarkup(CostResourceItem resource, string costApiAddress) =>
        ToMarkup(resource.GetResourceName(), resource.ResourceId, costApiAddress);

    public static string ToMarkup(string resourceName, string resourceId, string costApiAddress)
    {
        var name = resourceName.EscapeMarkup();
        var url = GetUrl(resourceId, costApiAddress);

        return url == null || name.Length == 0 ? name : $"[link={url}]{name}[/]";
    }

    public static string? GetUrl(string resourceId, string costApiAddress)
    {
        if (!resourceId.StartsWith("/subscriptions/", StringComparison.OrdinalIgnoreCase))
            return null;

        // The subscription of the demo data does not exist.
        if (resourceId.StartsWith($"/subscriptions/{DemoCostRetriever.SubscriptionId}/", StringComparison.OrdinalIgnoreCase))
            return null;

        var portal = GetPortalAddress(costApiAddress);
        if (portal == null)
            return null;

        // Escape each part, so spaces and brackets cannot break the link markup.
        var path = string.Join('/', resourceId.Split('/').Select(Uri.EscapeDataString));
        return $"{portal}/#resource{path}";
    }

    private static string? GetPortalAddress(string costApiAddress)
    {
        if (!Uri.TryCreate(costApiAddress, UriKind.Absolute, out var uri))
            return null;

        return uri.Host.ToLowerInvariant() switch
        {
            "management.azure.com" => "https://portal.azure.com",
            "management.usgovcloudapi.net" => "https://portal.azure.us",
            "management.chinacloudapi.cn" => "https://portal.azure.cn",
            _ => null
        };
    }
}
