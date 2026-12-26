using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using Spectre.Console;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands.AllocationCoverage;

public class AllocationCoverageCommand : AsyncCommand<AllocationCoverageSettings>
{
    private readonly ICostRetriever _costRetriever;
    private readonly Dictionary<OutputFormat, BaseOutputFormatter> _outputFormatters = OutputFormatterFactory.Create();

    public AllocationCoverageCommand(ICostRetriever costRetriever)
    {
        _costRetriever = costRetriever;
    }

    public override ValidationResult Validate(CommandContext context, AllocationCoverageSettings settings)
    {
        var subResult = CommandHelpers.ValidateAndResolveSubscription(
            settings.Subscription, settings.GetScope.IsSubscriptionBased,
            id => settings.Subscription = id);
        if (!subResult.Successful) return subResult;

        var timeframeResult = CommandHelpers.ValidateTimeframe(settings);
        if (!timeframeResult.Successful) return timeframeResult;

        return settings.ValidateAllocationCoverageSettings();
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

        var result = AllocationCoverageAnalyzer.Analyze(resources, settings);

        await _outputFormatters[settings.Output].WriteAllocationCoverage(settings, result);

        if (result.Status == AllocationCoverageStatus.NoData)
            Console.Error.WriteLine($"Allocation coverage warning: {result.Message}");

        var costThresholdExitCode = CommandHelpers.CheckCostThreshold(
            result.TotalBilledCost,
            settings.FailIfOver,
            result.Currency);

        var coverageFailed = settings.FailBelow
                             && result.Status is AllocationCoverageStatus.BelowThreshold or AllocationCoverageStatus.NoData;

        return costThresholdExitCode != 0 || coverageFailed ? 1 : 0;
    }
}
