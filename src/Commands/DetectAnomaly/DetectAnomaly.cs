using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using Spectre.Console;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands.DetectAnomaly;

public class DetectAnomalyCommand : AsyncCommand<DetectAnomalySettings>
{
    private ICostRetriever _costRetriever;
    private readonly Dictionary<OutputFormat, BaseOutputFormatter> _outputFormatters = OutputFormatterFactory.Create();

    public DetectAnomalyCommand(ICostRetriever costRetriever)
    {
        _costRetriever = costRetriever;
    }

    public override ValidationResult Validate(CommandContext context, DetectAnomalySettings settings)
    {
        var subResult = OfflineData.ValidateSource(context, settings, ref _costRetriever);
        if (!subResult.Successful) return subResult;

        // Early in the month, the default timeframe is too short to have anomalies in the demo data.
        if (settings is { Demo: true, Timeframe: TimeframeType.BillingMonthToDate, From: null, To: null })
        {
            settings.To = settings.GetToDate();
            settings.From = settings.To.Value.AddDays(-29);
        }

        return CommandHelpers.ValidateTimeframe(settings);
    }

    public override async Task<int> ExecuteAsync(CommandContext context, DetectAnomalySettings settings, CancellationToken cancellationToken)
    {
        CommandHelpers.PrintVersionIfDebug(settings.Debug);
        _costRetriever.CostApiAddress = settings.CostApiAddress;
        _costRetriever.HttpTimeout = TimeSpan.FromSeconds(settings.HttpTimeout);

        // Fetch the costs from the Azure Cost Management API
        var dailyCost = await _costRetriever.RetrieveDailyCost(settings.Debug, settings.GetScope,
            settings.Filter,
            settings.Metric,
            settings.Dimension,
            settings.Timeframe,
            settings.GetFromDate(), settings.GetToDate(),
            false);

        if (settings.UseUSD)
        {
            // The rows of a file are checked when it is read, before they are added up.
            if (settings.Input == null)
                UsdCosts.ThrowIfMissing(dailyCost);
            dailyCost = dailyCost.InUsd();
        }

        var costAnalyzer = new CostAnalyzer(settings);

        var anomalies = costAnalyzer.AnalyzeCost(dailyCost.ToList());

        // Write the output
        await _outputFormatters[settings.Output]
            .WriteAnomalyDetectionResults(settings, anomalies);

        return 0;
    }
}

public record AnomalyDetectionResult
{
    public string Name { get; init; }
    public DateOnly DetectionDate { get; init; }
    public string Message { get; init; }
    public double CostDifference { get; init; }
    public AnomalyType AnomalyType { get; init; }

    /// <summary>The currency of the amounts.</summary>
    public string? Currency { get; init; }

    /// <summary>Whether the costs have several currencies, so that the output has to name them.</summary>
    internal bool HasSeveralCurrencies { get; init; }

    public List<CostDailyItem> Data { get; set; }
}

public enum AnomalyType
{
    NewCost,
    RemovedCost,
    SignificantChange,
    SteadyGrowth
}