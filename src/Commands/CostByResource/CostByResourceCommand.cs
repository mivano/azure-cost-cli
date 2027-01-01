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
                // Without meter details, get the rows before they are merged per resource, as the checks below need them.
                resources = settings.ExcludeMeterDetails
                    ? await _costRetriever.RetrieveCostRowsForTags(settings.Debug, settings.GetScope, settings.Filter,
                        settings.Metric, settings.Timeframe, settings.GetFromDate(), settings.GetToDate())
                    : await _costRetriever.RetrieveCostForResources(settings.Debug, settings.GetScope, settings.Filter,
                        settings.Metric, excludeMeterDetails: false, settings.Timeframe, settings.GetFromDate(), settings.GetToDate());
            });

        if (settings.UseUSD)
            UsdCosts.ThrowIfMissing(resources);

        if (CommandHelpers.ShowsTotals(settings))
        {
            resources = settings.UseUSD
                ? resources.InUsd()
                : resources.InCurrency(CommandHelpers.GetCurrencyOfTotal(resources, useUsd: false));
        }
        else if (settings.Top > 0)
        {
            // Fails when there is no single ranking.
            CommandHelpers.GetCurrencyOfTotal(resources, settings.UseUSD);
        }

        if (settings.ExcludeMeterDetails)
            resources = CostResourceAggregator.AggregateByResource(resources);

        // Sort resources (use USD cost when UseUSD is set so ordering matches displayed amounts).
        // Amounts in different currencies cannot be compared, so the JSON and CSV output have the currencies one after the other.
        var perCurrency = !settings.UseUSD && CommandHelpers.HasSeveralCurrencies(resources);
        var byCurrency = resources.OrderBy(r => perCurrency ? r.Currency : null, StringComparer.OrdinalIgnoreCase);
        resources = settings.Sort.ToLowerInvariant() switch
        {
            "cost-asc" => byCurrency.ThenBy(r => settings.UseUSD ? r.CostUSD : r.Cost),
            "name" => resources.OrderBy(r => r.ResourceId),
            "resource-group" => resources.OrderBy(r => r.ResourceGroupName),
            "resource-type" => resources.OrderBy(r => r.ResourceType),
            "location" => resources.OrderBy(r => r.ResourceLocation),
            _ => byCurrency.ThenByDescending(r => settings.UseUSD ? r.CostUSD : r.Cost) // "cost" and default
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
        var currency = settings.UseUSD ? "USD" : allResources.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.Currency))?.Currency ?? "USD";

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