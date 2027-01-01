using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using Spectre.Console;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands.CostByResource;

public class CostByResourceCommand : AsyncCommand<CostByResourceSettings>
{
    private ICostRetriever _costRetriever;
    private readonly Dictionary<OutputFormat, BaseOutputFormatter> _outputFormatters = OutputFormatterFactory.Create();

    public CostByResourceCommand(ICostRetriever costRetriever)
    {
        _costRetriever = costRetriever;
    }

    public override ValidationResult Validate(CommandContext context, CostByResourceSettings settings)
    {
        var subResult = OfflineData.ValidateSource(context, settings, ref _costRetriever);
        if (!subResult.Successful) return subResult;

        var timeframeResult = CommandHelpers.ValidateTimeframe(settings);
        if (!timeframeResult.Successful) return timeframeResult;

        return settings.ValidateCostByResourceSettings();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, CostByResourceSettings settings, CancellationToken cancellationToken)
    {
        CommandHelpers.PrintVersionIfDebug(settings.Debug);

        _costRetriever.CostApiAddress = settings.CostApiAddress;
        _costRetriever.HttpTimeout = TimeSpan.FromSeconds(settings.HttpTimeout);

        IEnumerable<CostResourceItem> resources = Enumerable.Empty<CostResourceItem>();

        await AnsiConsoleExt.StatusAsync(settings.Quiet, "Fetching cost data for resources...", async ctx =>
            {
                resources = await _costRetriever.RetrieveCostForResources(
                    settings.Debug,
                    settings.GetScope, settings.Filter,
                    settings.Metric,
                    settings.ExcludeMeterDetails,
                    settings.Timeframe,
                    settings.GetFromDate(),
                    settings.GetToDate());
            });

        if (settings.UseUSD)
            UsdCosts.ThrowIfMissing(resources);

        if (CommandHelpers.ShowsOnlyUsd(settings))
            resources = resources.InUsd();

        // Sort resources (use USD cost when UseUSD is set so ordering matches displayed amounts)
        resources = settings.Sort.ToLowerInvariant() switch
        {
            "cost-asc" => resources.OrderBy(r => settings.UseUSD ? r.CostUSD : r.Cost),
            "name" => resources.OrderBy(r => r.ResourceId),
            "resource-group" => resources.OrderBy(r => r.ResourceGroupName),
            "resource-type" => resources.OrderBy(r => r.ResourceType),
            "location" => resources.OrderBy(r => r.ResourceLocation),
            _ => resources.OrderByDescending(r => settings.UseUSD ? r.CostUSD : r.Cost) // "cost" and default
        };

        // Materialize to get total count/cost before truncating
        var allResources = resources.ToList();
        // Resource IDs are case-insensitive in Azure, and the charts group them that way too.
        var totalCount = allResources.Select(r => r.ResourceId ?? string.Empty).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var totalCost = allResources.Sum(r => settings.UseUSD ? r.CostUSD : r.Cost);
        var perResource = allResources
            .GroupBy(r => r.ResourceId ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Sum(r => settings.UseUSD ? r.CostUSD : r.Cost))
            .ToList();
        var totals = new ResourceTotals(perResource.Count(c => c > 0), perResource.Where(c => c > 0).Sum(), perResource.Where(c => c < 0).Sum());
        var currency = settings.UseUSD ? "USD" : allResources.FirstOrDefault()?.Currency ?? "USD";

        // Apply top filter at the resource level so that all meter-detail rows
        // for a selected resource are kept in the output.
        IEnumerable<CostResourceItem> outputResources = allResources;
        if (settings.Top > 0)
        {
            var topResourceIds = new HashSet<string>(
                allResources
                    .GroupBy(r => r.ResourceId ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(g => g.Sum(r => settings.UseUSD ? r.CostUSD : r.Cost))
                    .Take(settings.Top)
                    .Select(g => g.Key),
                StringComparer.OrdinalIgnoreCase);

            outputResources = allResources.Where(r => topResourceIds.Contains(r.ResourceId ?? string.Empty));
        }

        // Write the output
        await _outputFormatters[settings.Output]
            .WriteCostByResource(settings, outputResources, totalCount, totalCost, currency, totals);

        // Check cost threshold after output
        if (settings.FailIfOver == null)
            return 0;

        return CommandHelpers.CheckCostThreshold(totalCost, settings.FailIfOver,
            CommandHelpers.GetCurrencyOfTotal(allResources, settings.UseUSD));
    }
}