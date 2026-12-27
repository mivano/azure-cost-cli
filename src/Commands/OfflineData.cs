using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.Commands.Budgets;
using AzureCostCli.Commands.CostByResource;
using AzureCostCli.Commands.CostByTag;
using AzureCostCli.Commands.DailyCost;
using AzureCostCli.Commands.DetectAnomaly;
using AzureCostCli.Commands.Diff;
using AzureCostCli.CostApi;
using Spectre.Console;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands;

/// <summary>Lets commands run without Azure, with the output of an earlier run (--input) or invented data (--demo).</summary>
public static class OfflineData
{
    private static readonly string[] ScopeOptions =
        ["-s", "--subscription", "-g", "--resource-group", "-b", "--billing-account", "-e", "--enrollment-account"];
    private static readonly string[] QueryOptions =
        [.. ScopeOptions, "-t", "--timeframe", "--from", "--to", "--filter", "-m", "--metric"];

    private const string UnknownDimension = "(unknown dimension)";

    /// <summary>
    /// Writes <c>--input -</c> as <c>--input=-</c>, as Spectre.Console.Cli does not accept a single dash as a value.
    /// </summary>
    public static IEnumerable<string> PrepareArguments(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--input" && i + 1 < args.Length && args[i + 1] == "-")
            {
                yield return "--input=-";
                i++;
            }
            else
            {
                yield return args[i];
            }
        }
    }

    /// <summary>
    /// Decides where the costs come from. With --input or --demo, replaces the retriever, so nothing needs Azure.
    /// Otherwise, makes sure that there is a subscription.
    /// </summary>
    public static ValidationResult ValidateSource(CommandContext context, CostSettings settings, ref ICostRetriever retriever)
    {
        if (settings.Input != null)
            return settings.Demo
                ? ValidationResult.Error("Use either --input or --demo, not both.")
                : ValidateInput(context, settings, ref retriever);

        if (settings.Demo)
            return ValidateDemo(context, settings, ref retriever);

        return CommandHelpers.ValidateAndResolveSubscription(
            settings.Subscription, settings.GetScope.IsSubscriptionBased,
            id => settings.Subscription = id);
    }

    /// <summary>
    /// Refuses --input and --demo for a command without these options. They would be ignored, and the command would call Azure.
    /// </summary>
    public static ValidationResult ValidateNotUsed(CommandContext context) =>
        FindOption(context, "--input", "--demo") is { } option
            ? ValidationResult.Error($"The what-if commands do not support {option}, as they need usage details and prices from Azure.")
            : ValidationResult.Success();

    private static ValidationResult ValidateDemo(CommandContext context, CostSettings settings, ref ICostRetriever retriever)
    {
        if (FindOption(context, ScopeOptions) is { } option)
            return ValidationResult.Error($"{option} cannot be used with --demo, as the demo data has its own subscription.");

        if (settings.Filter.FirstOrDefault(f => !f.Contains('=')) is { } filter)
            return ValidationResult.Error($"The filter '{filter}' is not valid. Use Name=Value, for example ResourceGroupName=rg-webshop-prod.");

        var dimension = settings switch
        {
            DailyCostSettings daily => daily.Dimension,
            DetectAnomalySettings anomalies => anomalies.Dimension,
            _ => null
        };
        if (dimension != null && !DemoCostRetriever.DimensionNames.Contains(dimension, StringComparer.OrdinalIgnoreCase))
            return ValidationResult.Error($"The demo data has no dimension {dimension}. Use one of: {string.Join(", ", DemoCostRetriever.DimensionNames)}.");

        // Do not show a real subscription from the config file next to the demo data.
        settings.Subscription = DemoCostRetriever.SubscriptionId;
        settings.ResourceGroup = settings.BillingAccountId = settings.EnrollmentAccountId = null;
        retriever = new DemoCostRetriever(DateOnly.FromDateTime(DateTime.UtcNow));

        // Not on the standard output, as that can be JSON or CSV.
        if (!settings.Quiet)
            Console.Error.WriteLine("Demo data: the resources and costs are invented, and Azure is not used.");
        return ValidationResult.Success();
    }

    private static ValidationResult ValidateInput(CommandContext context, CostSettings settings, ref ICostRetriever retriever)
    {
        string command;
        switch (settings)
        {
            case AccumulatedCostSettings:
                command = JsonCostRetriever.AccumulatedCost;
                break;
            case DailyCostSettings or DetectAnomalySettings:
                command = JsonCostRetriever.DailyCosts;
                break;
            case CostByResourceSettings or CostByTagSettings:
                command = JsonCostRetriever.CostByResource;
                break;
            case BudgetsSettings:
                command = JsonCostRetriever.Budgets;
                break;
            case DiffSettings:
                return ValidationResult.Error("The diff command does not support --input. Use --compare-from and --compare-to to compare two files.");
            default:
                return ValidationResult.Error("The threshold commands do not support --input, as they need costs of periods that may not be in the file. " +
                                              "To check a total, use `azure-cost accumulatedCost --input <FILE> --fail-if-over <AMOUNT>`.");
        }

        // The settings do not tell whether a value was given, is the default, or comes from the config file.
        if (FindOption(context, QueryOptions) is { } option)
            return ValidationResult.Error($"{option} cannot be used with --input, as the file already contains the result of the query. " +
                                          $"Use {option} when you create the file.");

        JsonCostRetriever input;
        var name = settings.Input == "-" ? "the standard input" : $"the input file '{settings.Input}'";
        try
        {
            input = JsonCostRetriever.Parse(settings.Input == "-" ? Console.In.ReadToEnd() : File.ReadAllText(settings.Input!), command);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return ValidationResult.Error($"Cannot find {name}.");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            return ValidationResult.Error($"Cannot read {name}. {e.Message}");
        }

        var result = ApplyInput(context, settings, input);
        if (result.Successful)
            retriever = input;
        return result;
    }

    /// <summary>Changes the settings to those with which the file was created, as the formatters use them too.</summary>
    private static ValidationResult ApplyInput(CommandContext context, CostSettings settings, JsonCostRetriever input)
    {
        // Values from the config file say nothing about the costs in the input.
        var query = input.Query;
        settings.Subscription = query?.Subscription ?? input.Subscription;
        settings.ResourceGroup = query?.ResourceGroup;
        settings.BillingAccountId = query?.BillingAccount;
        settings.EnrollmentAccountId = query?.EnrollmentAccount;
        settings.Timeframe = query?.Timeframe ?? default;
        settings.From = query?.From;
        settings.To = query?.To;
        settings.Filter = query?.Filter ?? [];
        settings.Metric = query?.Metric ?? default;

        switch (settings)
        {
            case AccumulatedCostSettings:
                // The command expects an ID when the scope is a subscription.
                if (settings.GetScope.IsSubscriptionBased)
                    settings.Subscription ??= Guid.Empty;
                break;

            case DailyCostSettings daily:
                if (daily.IncludeTags && !input.HasTags)
                    return ValidationResult.Error("The input has no tags. Use --includeTags when you create the file.");
                daily.IncludeTags = input.HasTags;
                return ApplyDimension(daily.Dimension, value => daily.Dimension = value);

            case DetectAnomalySettings anomalies:
                return ApplyDimension(anomalies.Dimension, value => anomalies.Dimension = value);

            case CostByResourceSettings resources:
                resources.ExcludeMeterDetails |= !input.HasMeterDetails;
                break;

            case CostByTagSettings when !input.HasMeterDetails:
                return ValidationResult.Error("The input was created with --exclude-meter-details, which keeps only one set of tags per resource. " +
                                              "Create the file without that option to get the costs by tag.");
        }

        return ValidationResult.Success();

        ValidationResult ApplyDimension(string dimension, Action<string> setDimension)
        {
            var isGiven = FindOption(context, "--dimension") != null;
            var known = input.Dimension is null or UnknownDimension ? null : input.Dimension;

            // For older files, the option tells which dimension it is.
            if (isGiven && known != null && !known.Equals(dimension, StringComparison.OrdinalIgnoreCase))
                return ValidationResult.Error($"The input contains the costs by {known}, not by {dimension}. " +
                                              $"Use `azure-cost dailyCosts --dimension {dimension} -o json` to create the file.");

            setDimension(known ?? (isGiven ? dimension : UnknownDimension));
            return ValidationResult.Success();
        }
    }

    /// <summary>Returns the first of the options that is on the command line, also when written as --option=value.</summary>
    private static string? FindOption(CommandContext context, params string[] options) =>
        context.Arguments.TakeWhile(a => a != "--")
            .Where(a => a.StartsWith('-'))
            .Select(a => a.Split('=', ':')[0])
            .FirstOrDefault(options.Contains);
}
