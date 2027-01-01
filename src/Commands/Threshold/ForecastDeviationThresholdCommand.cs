using AzureCostCli.CostApi;
using AzureCostCli.Infrastructure;
using AzureCostCli.OutputFormatters;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands.Threshold;

/// <summary>
/// Compares actual spend to forecasted spend. Triggers if actual deviates from forecast
/// by more than the configured threshold.
/// </summary>
public class ForecastDeviationThresholdCommand : BaseThresholdCommand<ThresholdSettings>
{
    public ForecastDeviationThresholdCommand(ICostRetriever costRetriever) : base(costRetriever) { }

    public override async Task<int> ExecuteAsync(CommandContext context, ThresholdSettings settings,
        CancellationToken cancellationToken)
    {
        CommandHelpers.PrintVersionIfDebug(settings.Debug);
        CostRetriever.CostApiAddress = settings.CostApiAddress;
        CostRetriever.HttpTimeout = TimeSpan.FromSeconds(settings.HttpTimeout);

        var from = settings.GetFromDate();
        var to = settings.GetToDate();

        var actualCosts = (await CostRetriever.RetrieveCosts(
            settings.Debug, settings.GetScope, settings.Filter, settings.Metric,
            settings.Timeframe, from, to)).ToList();

        var forecastedCosts = (await CostRetriever.RetrieveForecastedCosts(
            settings.Debug, settings.GetScope, settings.Filter, settings.Metric,
            settings.Timeframe, from, to)).ToList();

        if (settings.UseUSD)
            UsdCosts.ThrowIfMissing(actualCosts);

        var currency = CommandHelpers.GetCurrencyOfTotal(actualCosts.Concat(forecastedCosts), settings.UseUSD);

        var actual = actualCosts.Sum(c => settings.UseUSD ? c.CostUsd : c.Cost);
        var forecast = forecastedCosts.Sum(c => settings.UseUSD ? c.CostUsd : c.Cost);

        // Without a forecast there is nothing to compare with. Counting it as zero would raise a false alert.
        // Without costs or credits there is nothing to check, so that is no error.
        var hasCosts = actualCosts.Any(c => c.Cost != 0 || c.CostUsd != 0);
        if (hasCosts && CostRetriever.ForecastError is { } error)
        {
            var status = error is HttpRequestException { StatusCode: { } code } ? $" (status {(int)code})" : "";
            throw new InvalidOperationException(
                $"Cannot check the forecast deviation, as the request for the forecast failed{status}. {ErrorMessages.Describe(error)}");
        }

        if (forecastedCosts.Count == 0 && hasCosts)
            throw new InvalidOperationException(
                "Cannot check the forecast deviation, as Azure returned no forecast. " +
                "Azure gives no forecast for a period in the past, or when there is too little usage to base it on.");

        // No costs are still more than a credit in the forecast.
        if (settings.UseUSD && CostRetriever.ForecastLacksUsd && (hasCosts || forecastedCosts.Any(c => c.Cost < 0)))
            throw new InvalidOperationException(
                "Cannot check the forecast deviation in US dollars, as Azure returned the forecast without amounts in US dollars. " +
                "Run the command without --useUSD.");

        double deviationPct = GetChangePercentage(forecast, actual);
        double deviationAbs = actual - forecast;

        bool exceeded = IsExceeded(deviationPct, deviationAbs, settings);

        var message = exceeded
            ? $"Forecast deviation exceeds threshold: actual={actual:N2} {currency}, forecast={forecast:N2} {currency}, deviation={deviationAbs:+0.00;-0.00} ({deviationPct:+0.0;-0.0}%)"
            : $"Forecast deviation within threshold: actual={actual:N2} {currency}, forecast={forecast:N2} {currency}, deviation={deviationAbs:+0.00;-0.00} ({deviationPct:+0.0;-0.0}%)";

        var (actualValue, thresholdValue, unit) = GetReportedValues(deviationPct, deviationAbs, currency, settings);

        var result = new ThresholdResult("forecast-deviation", exceeded, actualValue, thresholdValue, message, unit);

        await OutputFormatters[settings.Output].WriteThreshold(settings, result);

        return settings.FailOnThreshold && exceeded ? 1 : 0;
    }
}
