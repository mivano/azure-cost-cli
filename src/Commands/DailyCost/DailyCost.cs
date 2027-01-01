using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using Spectre.Console;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands.DailyCost;

public class DailyCostCommand : AsyncCommand<DailyCostSettings>
{
    private ICostRetriever _costRetriever;
    private readonly Dictionary<OutputFormat, BaseOutputFormatter> _outputFormatters = OutputFormatterFactory.Create();

    public DailyCostCommand(ICostRetriever costRetriever)
    {
        _costRetriever = costRetriever;
    }

    public override ValidationResult Validate(CommandContext context, DailyCostSettings settings)
    {
        var subResult = OfflineData.ValidateSource(context, settings, ref _costRetriever);
        if (!subResult.Successful) return subResult;

        return CommandHelpers.ValidateTimeframe(settings);
    }

    public override async Task<int> ExecuteAsync(CommandContext context, DailyCostSettings settings, CancellationToken cancellationToken)
    {
        CommandHelpers.PrintVersionIfDebug(settings.Debug);

        _costRetriever.CostApiAddress = settings.CostApiAddress;
        _costRetriever.HttpTimeout = TimeSpan.FromSeconds(settings.HttpTimeout);

        IEnumerable<CostDailyItem> dailyCost = Enumerable.Empty<CostDailyItem>();

        // if output format is not csv, json, or jsonc, then don't include tags
        if (settings.Output != OutputFormat.Json &&
            settings.Output != OutputFormat.Jsonc &&
            settings.Output != OutputFormat.Csv)
        {
            settings.IncludeTags = false;
        }

        await AnsiConsoleExt.StatusAsync(settings.Quiet, "Fetching daily cost data...", async ctx =>
            {
                // Fetch the costs from the Azure Cost Management API

                dailyCost = await _costRetriever.RetrieveDailyCost(settings.Debug, settings.GetScope,
                    settings.Filter,
                    settings.Metric,
                    settings.Dimension,
                    settings.Timeframe,
                    settings.GetFromDate(), settings.GetToDate(),
                    settings.IncludeTags);
            });

        if (settings.UseUSD)
            UsdCosts.ThrowIfMissing(dailyCost);

        if (CommandHelpers.ShowsTotals(settings))
            dailyCost = settings.UseUSD ? dailyCost.InUsd() : dailyCost.InCurrency(CommandHelpers.GetCurrencyOfTotal(dailyCost, useUsd: false));

        // Write the output
        await _outputFormatters[settings.Output]
            .WriteDailyCost(settings, dailyCost);

        // Check cost threshold after output
        if (settings.FailIfOver == null)
            return 0;

        var totalCost = dailyCost.Sum(d => settings.UseUSD ? d.CostUsd : d.Cost);
        var currency = CommandHelpers.GetCurrencyOfTotal(dailyCost, settings.UseUSD);
        return CommandHelpers.CheckCostThreshold(totalCost, settings.FailIfOver, currency);
    }
}