using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using Spectre.Console;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands.AllocationCoverage;

public class AllocationCoverageCommand : AsyncCommand<AllocationCoverageSettings>
{
    private ICostRetriever _costRetriever;
    private readonly Dictionary<OutputFormat, BaseOutputFormatter> _outputFormatters = OutputFormatterFactory.Create();

    public AllocationCoverageCommand(ICostRetriever costRetriever)
    {
        _costRetriever = costRetriever;
    }

    public override ValidationResult Validate(CommandContext context, AllocationCoverageSettings settings)
    {
        var settingsResult = settings.ValidateAllocationCoverageSettings();
        if (!settingsResult.Successful) return settingsResult;

        var subResult = OfflineData.ValidateSource(context, settings, ref _costRetriever);
        if (!subResult.Successful) return subResult;

        return CommandHelpers.ValidateTimeframe(settings);
    }

    public override async Task<int> ExecuteAsync(CommandContext context, AllocationCoverageSettings settings, CancellationToken cancellationToken)
    {
        CommandHelpers.PrintVersionIfDebug(settings.Debug);

        _costRetriever.CostApiAddress = settings.CostApiAddress;
        _costRetriever.HttpTimeout = TimeSpan.FromSeconds(settings.HttpTimeout);

        IEnumerable<CostResourceItem> resources = Enumerable.Empty<CostResourceItem>();

        // Keep meter details enabled so rows with empty ResourceId or differing tag/charge/publisher
        // dimensions are not merged together with First().Tags in RetrieveCostForResources.
        await AnsiConsoleExt.StatusAsync(settings.Quiet, "Fetching cost data for allocation coverage...", async ctx =>
        {
            resources = await _costRetriever.RetrieveCostForResources(
                settings.Debug,
                settings.GetScope,
                settings.Filter,
                settings.Metric,
                excludeMeterDetails: false,
                settings.Timeframe,
                settings.GetFromDate(),
                settings.GetToDate());
        });

        if (settings.UseUSD)
            UsdCosts.ThrowIfMissing(resources);

        var result = AllocationCoverageAnalyzer.Analyze(resources, settings);

        await _outputFormatters[settings.Output].WriteAllocationCoverage(settings, result);

        if (result.Status == AllocationCoverageStatus.NoData && (!settings.Quiet || settings.FailOnThreshold))
            Console.Error.WriteLine($"Allocation coverage warning: {result.Message}");

        var costThresholdExitCode = CommandHelpers.CheckCostThreshold(
            result.NetCost,
            settings.FailIfOver,
            result.Currency);

        var coverageFailed = settings.FailOnThreshold
                             && result.Status is AllocationCoverageStatus.BelowThreshold or AllocationCoverageStatus.NoData;

        return costThresholdExitCode != 0 || coverageFailed ? 1 : 0;
    }
}
