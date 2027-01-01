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

        var currency = settings.UseUSD ? "USD" : (actualCosts.FirstOrDefault()?.Currency
                       ?? forecastedCosts.FirstOrDefault()?.Currency
                       ?? "USD");

        var actual = actualCosts.Sum(c => settings.UseUSD ? c.CostUsd : c.Cost);
        var forecast = forecastedCosts.Sum(c => settings.UseUSD ? c.CostUsd : c.Cost);

        // Without a forecast there is nothing to compare with. Counting it as zero would raise a false alert.
        // Without costs, the outcome does not depend on the forecast, as only higher costs exceed the threshold.
        if (actual > 0 && CostRetriever.ForecastError is { } error)
        {
            var status = error is HttpRequestException { StatusCode: { } code } ? $" (status {(int)code})" : "";
            throw new InvalidOperationException(
                $"Cannot check the forecast deviation, as the request for the forecast failed{status}. {ErrorMessages.Describe(error)}");
        }

        if (forecastedCosts.Count == 0 && actual > 0)
            throw new InvalidOperationException(
                "Cannot check the forecast deviation, as Azure returned no forecast. " +
                "Azure gives no forecast for a period in the past, or when there is too little usage to base it on.");

        if (settings.UseUSD && actual > 0 && CostRetriever.ForecastLacksUsd)
            throw new InvalidOperationException(
                "Cannot check the forecast deviation in US dollars, as Azure returned the forecast without amounts in US dollars. " +
                "Run the command without --useUSD.");

        double deviationPct = forecast == 0
            ? (actual > 0 ? 100.0 : 0.0)
            : (actual - forecast) / forecast * 100.0;
        double deviationAbs = actual - forecast;

        bool exceeded = IsExceeded(deviationPct, deviationAbs, settings);

        var message = exceeded
            ? $"Forecast deviation exceeds threshold: actual={actual:N2} {currency}, forecast={forecast:N2} {currency}, deviation={deviationAbs:+0.00;-0.00} ({deviationPct:+0.0;-0.0}%)"
            : $"Forecast deviation within threshold: actual={actual:N2} {currency}, forecast={forecast:N2} {currency}, deviation={deviationAbs:+0.00;-0.00} ({deviationPct:+0.0;-0.0}%)";

        double actualValue = settings.Percentage.HasValue ? deviationPct : deviationAbs;

        var result = new ThresholdResult("forecast-deviation", exceeded, actualValue, settings.Percentage ?? settings.FixedAmount, message);

        await OutputFormatters[settings.Output].WriteThreshold(settings, result);

        return settings.FailOnThreshold && exceeded ? 1 : 0;
    }
}
