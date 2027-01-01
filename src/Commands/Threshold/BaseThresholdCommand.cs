using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using Spectre.Console;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands.Threshold;

/// <summary>
/// Abstract base class for all threshold sub-commands. Handles common validation and setup.
/// </summary>
public abstract class BaseThresholdCommand<TSettings> : AsyncCommand<TSettings>
    where TSettings : ThresholdSettings
{
    protected ICostRetriever CostRetriever;
    protected readonly Dictionary<OutputFormat, BaseOutputFormatter> OutputFormatters =
        OutputFormatterFactory.Create();

    protected BaseThresholdCommand(ICostRetriever costRetriever)
    {
        CostRetriever = costRetriever;
    }

    public override ValidationResult Validate(CommandContext context, TSettings settings)
    {
        var subResult = OfflineData.ValidateSource(context, settings, ref CostRetriever);
        if (!subResult.Successful) return subResult;

        if (settings.Percentage == null && settings.FixedAmount == null)
            return ValidationResult.Error(
                "At least one threshold must be specified: --percentage or --fixed-amount.");

        return CommandHelpers.ValidateTimeframe(settings);
    }

    /// <summary>
    /// Returns the change in percent. It has the sign of the change, also when the amount before is a credit: from -50 to 100
    /// is +300%, as the costs went up by three times the size of the credit. From zero, all costs are +100%.
    /// </summary>
    protected static double GetChangePercentage(double before, double after) =>
        before == 0 ? (after > 0 ? 100.0 : 0.0) : (after - before) / Math.Abs(before) * 100.0;

    /// <summary>
    /// Returns the change and the limit to show, with their unit. These are amounts when only --fixed-amount is
    /// given, or when only that one triggered. Otherwise, they are percentages.
    /// </summary>
    protected static (double Actual, double? Threshold, string Unit) GetReportedValues(
        double changePct, double changeAbs, string currency, ThresholdSettings settings)
    {
        var showsPercentage = settings.Percentage is { } percentage &&
                              (changePct > percentage || !IsExceeded(changePct, changeAbs, settings));
        return showsPercentage ? (changePct, settings.Percentage, "%") : (changeAbs, settings.FixedAmount, currency);
    }

    /// <summary>
    /// Returns true when a cost <em>increase</em> exceeds the configured threshold. Decreases (negative
    /// changes) never trigger: these checks guard against rising cost, and a drop in spend is not an alert.
    /// </summary>
    protected static bool IsExceeded(double change, double? absoluteChange, ThresholdSettings settings)
    {
        if (settings.Percentage.HasValue && change > settings.Percentage.Value)
            return true;
        if (settings.FixedAmount.HasValue && absoluteChange.HasValue &&
            absoluteChange.Value > settings.FixedAmount.Value)
            return true;
        return false;
    }
}
