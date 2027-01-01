using AzureCostCli.CostApi;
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
    /// Whether the output is for people, with totals and rankings. These need costs in one currency. The JSON and CSV
    /// output keep the original rows, which have their own currency and the amount in dollars.
    /// </summary>
    public static bool ShowsTotals(CostSettings settings) =>
        settings.Output is OutputFormat.Console or OutputFormat.Text or OutputFormat.Markdown;

    /// <summary>Whether the output only shows dollars.</summary>
    public static bool ShowsOnlyUsd(CostSettings settings) => settings.UseUSD && ShowsTotals(settings);

    /// <summary>Tells on stderr that there is a forecast, but not in dollars.</summary>
    public static void WarnForecastLacksUsd(bool isFile) =>
        WaitNotifier.Write("Warning: the forecast is left out, as it has no amounts in US dollars." +
                           (isFile ? " Files of earlier versions do not have these. Create the file again to include the forecast." : ""));

    public static string GetCurrencyOfTotal(IEnumerable<CostItem> costs, bool useUsd) =>
        GetCurrencyOfTotal(costs.Select(c => (c.Currency, c.Cost, c.CostUsd)), useUsd);

    public static string GetCurrencyOfTotal(IEnumerable<CostNamedItem> costs, bool useUsd) =>
        GetCurrencyOfTotal(costs.Select(c => (c.Currency, c.Cost, c.CostUsd)), useUsd);

    public static string GetCurrencyOfTotal(IEnumerable<CostDailyItem> costs, bool useUsd) =>
        GetCurrencyOfTotal(costs.Select(c => (c.Currency, c.Cost, c.CostUsd)), useUsd);

    public static string GetCurrencyOfTotal(IEnumerable<CostResourceItem> costs, bool useUsd) =>
        GetCurrencyOfTotal(costs.Select(c => (c.Currency, c.Cost, c.CostUSD)), useUsd);

    /// <summary>
    /// Returns the currency of the sum of the costs. Fails when they are in different currencies, as the sum would be
    /// wrong, and so would every check on it. Rows without costs or without a currency do not count.
    /// </summary>
    private static string GetCurrencyOfTotal(IEnumerable<(string Currency, double Cost, double CostUsd)> costs, bool useUsd)
    {
        if (useUsd)
            return "USD";

        var rows = costs.ToList();
        var currencies = GetCurrencies(rows);

        if (currencies.Count > 1)
            throw new InvalidOperationException(
                $"The costs are in different currencies ({string.Join(", ", currencies)}) and cannot be added. " +
                "Use --useUSD to show them in US dollars.");

        return currencies.FirstOrDefault() ?? rows.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.Currency)).Currency ?? "USD";
    }

    /// <summary>Whether there are costs in more than one currency.</summary>
    public static bool HasSeveralCurrencies(IEnumerable<CostItem> costs) =>
        GetCurrencies(costs.Select(c => (c.Currency, c.Cost, c.CostUsd))).Count > 1;

    /// <inheritdoc cref="HasSeveralCurrencies(IEnumerable{CostItem})"/>
    public static bool HasSeveralCurrencies(IEnumerable<CostResourceItem> costs) =>
        GetCurrencies(costs.Select(c => (c.Currency, c.Cost, c.CostUSD))).Count > 1;

    private static List<string> GetCurrencies(IEnumerable<(string Currency, double Cost, double CostUsd)> costs) =>
        costs.Where(c => !string.IsNullOrWhiteSpace(c.Currency) && (c.Cost != 0 || c.CostUsd != 0)).Select(c => c.Currency)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();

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
