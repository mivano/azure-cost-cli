using AzureCostCli.Infrastructure;
using Spectre.Console;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands;

/// <summary>
/// Shared validation and utility methods for commands.
/// </summary>
public static class CommandHelpers
{
    /// <summary>The options that choose the period of the costs.</summary>
    internal static readonly string[] PeriodOptions = ["-t", "--timeframe", "--from", "--to"];

    /// <summary>The options that choose which costs to get, apart from the scope.</summary>
    internal static readonly string[] CostOptions = [.. PeriodOptions, "--filter", "-m", "--metric"];

    /// <summary>
    /// Gives an error when one of the options is on the command line, for commands that do not use them. Otherwise, the
    /// result seems to be for, say, another period. Values from the config file are fine, as these are for all commands.
    /// </summary>
    /// <param name="reason">The end of the message, after "--option cannot be used with".</param>
    internal static ValidationResult RefuseOptions(CommandContext context, string[] options, string reason) =>
        OfflineData.FindOption(context, options) is { } option
            ? ValidationResult.Error($"{option} cannot be used with {reason}")
            : ValidationResult.Success();

    /// <summary>
    /// Resolves the subscription ID from settings or Azure CLI fallback.
    /// Returns a ValidationResult error if subscription is required but cannot be resolved.
    /// Sets the subscription on the settings if resolved from Azure CLI.
    /// </summary>
    /// <param name="resolveSubscriptionId">
    /// Supplies the default subscription ID. Defaults to querying the Azure CLI; overridden by
    /// tests so both the success and failure paths can be exercised without an Azure CLI install.
    /// </param>
    public static ValidationResult ValidateAndResolveSubscription(Guid? subscription, bool isSubscriptionBased,
        Action<Guid> setSubscription, Func<string>? resolveSubscriptionId = null)
    {
        if (!isSubscriptionBased || subscription.HasValue)
            return ValidationResult.Success();

        resolveSubscriptionId ??= AzCommand.GetDefaultAzureSubscriptionId;

        string reason;

        try
        {
            var subscriptionId = resolveSubscriptionId();

            if (Guid.TryParse(subscriptionId, out var resolved))
            {
                setSubscription(resolved);
                return ValidationResult.Success();
            }

            reason = $"the Azure CLI returned an unexpected subscription ID: '{subscriptionId}'";
        }
        catch (Exception ex)
        {
            reason = ex.Message;
        }

        return ValidationResult.Error(
            "No subscription ID provided and unable to retrieve from Azure CLI. " +
            "Please specify a subscription ID using -s or --subscription, " +
            "or login to Azure CLI using 'az login'. Use --help for more information. " +
            $"({reason})");
    }

    /// <summary>
    /// Validates timeframe settings (auto-apply custom timeframe, check date ordering).
    /// </summary>
    public static ValidationResult ValidateTimeframe(CostSettings settings)
    {
        settings.ApplyAutoTimeframe();

        if (settings.Timeframe == TimeframeType.Custom)
        {
            if (settings.GetFromDate() > settings.GetToDate())
            {
                return ValidationResult.Error("The from date must be before the to date." +
                    (settings.From == null ? $" Without --from, it is {settings.GetFromDate():yyyy-MM-dd}." : "") +
                    (settings.To == null ? " Without --to, it is today." : ""));
            }
        }

        return ValidationResult.Success();
    }

    /// <summary>
    /// Prints version information when debug mode is enabled.
    /// </summary>
    public static void PrintVersionIfDebug(bool debug)
    {
        if (debug)
            AnsiConsole.WriteLine($"Version: {typeof(CommandHelpers).Assembly.GetName().Version}");
    }

    /// <summary>
    /// Whether the output only shows dollars. The JSON and CSV output keep the original rows, which have both amounts.
    /// </summary>
    public static bool ShowsOnlyUsd(CostSettings settings) =>
        settings is { UseUSD: true, Output: OutputFormat.Console or OutputFormat.Text or OutputFormat.Markdown };

    /// <summary>Tells on stderr that there is a forecast, but not in dollars.</summary>
    public static void WarnForecastLacksUsd(bool isFile) =>
        WaitNotifier.Write("Warning: the forecast is left out, as it has no amounts in US dollars." +
                           (isFile ? " Files of earlier versions do not have these. Create the file again to include the forecast." : ""));

    /// <summary>
    /// Checks whether total cost exceeds the configured threshold.
    /// Returns exit code 1 if exceeded, 0 otherwise. Writes a warning to stderr when exceeded.
    /// </summary>
    public static int CheckCostThreshold(double totalCost, double? threshold, string currency)
    {
        if (threshold.HasValue && totalCost > threshold.Value)
        {
            Console.Error.WriteLine(
                $"Cost threshold exceeded: {totalCost:N2} {currency} > {threshold.Value:N2} {currency}");
            return 1;
        }

        return 0;
    }
}
