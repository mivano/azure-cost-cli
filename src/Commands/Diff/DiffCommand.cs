using AzureCostCli.CostApi;
using AzureCostCli.Infrastructure;
using AzureCostCli.OutputFormatters;
using Spectre.Console;
using Spectre.Console.Cli;

using StatusContext = AzureCostCli.OutputFormatters.SpectreConsole.StatusContext;

namespace AzureCostCli.Commands.Diff;

public class DiffCommand : AsyncCommand<DiffSettings>
{
    private ICostRetriever _costRetriever;
    private readonly Dictionary<OutputFormat, BaseOutputFormatter> _outputFormatters = OutputFormatterFactory.Create();

    public DiffCommand(ICostRetriever costRetriever)
    {
        _costRetriever = costRetriever;
    }

    public override ValidationResult Validate(CommandContext context, DiffSettings settings)
    {
        if (settings.Input != null || settings.Demo)
        {
            var sourceResult = OfflineData.ValidateSource(context, settings, ref _costRetriever);
            if (!sourceResult.Successful) return sourceResult;

            if (settings.HasFileParams)
                return ValidationResult.Error("Use either --demo or --compare-from and --compare-to, not both.");

            // Without dates, compare the last 30 days with the days before.
            if (settings.SourceFrom == null && settings.SourceTo == null)
            {
                settings.To ??= settings.GetToDate();
                settings.From ??= settings.To.Value.AddDays(-29);
                settings.SourceTo = settings.From.Value.AddDays(-1);
                settings.SourceFrom = settings.SourceTo.Value.AddDays(settings.From.Value.DayNumber - settings.To.Value.DayNumber);
            }
        }

        if (settings.HasFileParams && !settings.HasSourceDates)
        {
            var optionsResult = CommandHelpers.RefuseOptions(context, CommandHelpers.CostOptions,
                "--compare-from and --compare-to, as the files already contain the result of the query. Use it when you create the files.");
            if (!optionsResult.Successful) return optionsResult;
        }

        // Automatically set timeframe to Custom if both from and to dates are provided
        settings.ApplyAutoTimeframe();
        
        // Validate if the timeframe is set to Custom, then the from date must be before the to date
        if (settings.Timeframe == TimeframeType.Custom)
        {
            if (settings.GetFromDate() > settings.GetToDate())
            {
                return ValidationResult.Error("The from date must be before the to date.");
            }
        }

        // Check for conflicting modes: both file params and source dates
        if (settings.HasFileParams && settings.HasSourceDates)
        {
            return ValidationResult.Error(
                "Cannot use both file-based comparison (--compare-to/--compare-from) and live comparison (--source-from/--source-to) at the same time. Please use one mode or the other.");
        }

        // Live comparison mode
        if (settings.HasSourceDates)
        {
            if (settings.SourceFrom!.Value > settings.SourceTo!.Value)
            {
                return ValidationResult.Error("The --source-from date must be before the --source-to date.");
            }

            var subResult = CommandHelpers.ValidateAndResolveSubscription(
                settings.Subscription, settings.GetScope.IsSubscriptionBased,
                id => settings.Subscription = id);
            if (!subResult.Successful) return subResult;

            return ValidationResult.Success();
        }

        // Partial source dates
        if (settings.SourceFrom.HasValue != settings.SourceTo.HasValue)
        {
            return ValidationResult.Error(
                "Both --source-from and --source-to must be provided for live comparison.");
        }

        // File-based comparison mode
        const string CompareToMessage =
            "The compare to file does not exist or is not specified. Please create the json file by running `azure-cost accumulatedCost -o json > filename.json`";
        const string CompareFromMessage =
            "The compare from file does not exist or is not specified. Please create the json file by running `azure-cost accumulatedCost -o json > filename.json`";

        if (string.IsNullOrEmpty(settings.CompareTo))
        {
            return ValidationResult.Error(CompareToMessage);
        }

        if (settings.CompareTo.EndsWith(".json") == false)
        {
            return ValidationResult.Error(CompareToMessage);
        }

        if (Path.Exists(settings.CompareTo) == false)
        {
            return ValidationResult.Error(CompareToMessage);
        }

        if (string.IsNullOrEmpty(settings.CompareFrom))
        {
            return ValidationResult.Error(CompareFromMessage);
        }

        if (settings.CompareFrom.EndsWith(".json") == false)
        {
            return ValidationResult.Error(CompareFromMessage);
        }

        if (Path.Exists(settings.CompareFrom) == false)
        {
            return ValidationResult.Error(CompareFromMessage);
        }


        return ValidationResult.Success();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, DiffSettings settings, CancellationToken cancellationToken)
    {
        CommandHelpers.PrintVersionIfDebug(settings.Debug);

        AccumulatedCostDetails accumulatedCostSource = null;
        AccumulatedCostDetails accumulatedCostTarget = null;

        if (settings.HasSourceDates)
        {
            // Live comparison mode: fetch both periods from Azure Cost API
            _costRetriever.CostApiAddress = settings.CostApiAddress;
            _costRetriever.HttpTimeout = TimeSpan.FromSeconds(settings.HttpTimeout);

            await AnsiConsoleExt.StatusAsync(settings.Quiet, "Fetching cost data...", async ctx =>
                {
                    Subscription subscription = null;

                    if (settings.GetScope.IsSubscriptionBased)
                    {
                        ctx.Status = "Fetching subscription details...";
                        subscription = await _costRetriever.RetrieveSubscription(settings.Debug, settings.Subscription!.Value);
                    }
                    else
                    {
                        var enrollmentIdDisplayName = settings.EnrollmentAccountId != null ? $" {settings.EnrollmentAccountId}" : "";
                        var billingIdDisplayName = settings.BillingAccountId != null ? $" {settings.BillingAccountId}" : "";
                        subscription = new Subscription(string.Empty, string.Empty, Array.Empty<object>(), settings.GetScope.Name, settings.GetScope.Name, $"{settings.GetScope.Name} {enrollmentIdDisplayName} {billingIdDisplayName}", "Active", new SubscriptionPolicies(string.Empty, string.Empty, string.Empty));
                    }

                    ctx.Status = "Fetching source period costs...";
                    accumulatedCostSource = await FetchAccumulatedCostDetails(settings, subscription,
                        settings.SourceFrom!.Value, settings.SourceTo!.Value, ctx);

                    ctx.Status = "Fetching target period costs...";
                    accumulatedCostTarget = await FetchAccumulatedCostDetails(settings, subscription,
                        settings.GetFromDate(), settings.GetToDate(), ctx);
                });
        }
        else
        {
            // File-based comparison mode
            await AnsiConsoleExt.StatusAsync(settings.Quiet, "Reading data", async ctx =>
                {
                    accumulatedCostSource = await ReadAccumulatedCost(settings.CompareFrom);
                    accumulatedCostTarget = await ReadAccumulatedCost(settings.CompareTo);
                });
        }

        // Costs that are not in the output must not give an error. Only the table, text, Markdown and JSON output have the
        // total of the costs per day, and only the JSON output compares the forecasts. No output has the subscriptions.
        var isJson = settings.Output is OutputFormat.Json or OutputFormat.Jsonc;
        var hasTotal = settings.Output != OutputFormat.Csv && (settings.Output != OutputFormat.Console || settings.Chart == DiffChart.Table);
        AccumulatedCostDetails GetUsedCosts(AccumulatedCostDetails details) => details with
        {
            Costs = hasTotal ? details.Costs : [], ForecastedCosts = isJson ? details.ForecastedCosts : [], BySubscriptionCosts = null
        };

        var (usedSource, usedTarget) = (GetUsedCosts(accumulatedCostSource), GetUsedCosts(accumulatedCostTarget));
        if (settings.UseUSD)
        {
            UsdCosts.ThrowIfMissing(usedSource);
            UsdCosts.ThrowIfMissing(usedTarget);
        }

        // The JSON output has the differences in both currencies. That is not possible with several billing currencies.
        var rows = usedSource.AllRows().Concat(usedTarget.AllRows()).ToList();
        var isMixedJson = isJson && settings.UseUSD && CommandHelpers.HasSeveralCurrencies(rows);
        if (isMixedJson || CommandHelpers.ShowsOnlyUsd(settings))
        {
            if (isMixedJson && (accumulatedCostSource.ForecastLacksUsd || accumulatedCostTarget.ForecastLacksUsd))
                CommandHelpers.WarnForecastLacksUsd(!settings.HasSourceDates);
            accumulatedCostSource = accumulatedCostSource.InUsd();
            accumulatedCostTarget = accumulatedCostTarget.InUsd();
        }
        else if (!settings.UseUSD || isJson)
        {
            var currency = CommandHelpers.GetCurrencyOfTotal(rows, useUsd: false);
            accumulatedCostSource = accumulatedCostSource.InCurrency(currency);
            accumulatedCostTarget = accumulatedCostTarget.InCurrency(currency);
        }

        // Write the output
        await _outputFormatters[settings.Output]
            .WriteAccumulatedDiffCost(settings, accumulatedCostSource, accumulatedCostTarget);

        return 0;
    }

    private async Task<AccumulatedCostDetails> FetchAccumulatedCostDetails(DiffSettings settings,
        Subscription subscription, DateOnly fromDate, DateOnly toDate, StatusContext ctx)
    {
        var costs = await _costRetriever.RetrieveCosts(settings.Debug, settings.GetScope,
            settings.Filter, settings.Metric, TimeframeType.Custom, fromDate, toDate);

        List<CostItem> forecastedCosts = new List<CostItem>();

        DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (toDate >= today)
        {
            DateOnly forecastEndDate = new DateOnly(toDate.Year, toDate.Month,
                DateTime.DaysInMonth(toDate.Year, toDate.Month));

            ctx.Status = "Fetching forecasted cost data...";
            forecastedCosts = (await _costRetriever.RetrieveForecastedCosts(settings.Debug, settings.GetScope,
                settings.Filter, settings.Metric, TimeframeType.Custom, today, forecastEndDate)).ToList();
        }

        IEnumerable<CostNamedItem> bySubscriptionCosts = null;
        if (settings.GetScope.IsSubscriptionBased == false)
        {
            ctx.Status = "Fetching cost data by subscription...";
            bySubscriptionCosts = await _costRetriever.RetrieveCostBySubscription(settings.Debug,
                settings.GetScope, settings.Filter, settings.Metric, TimeframeType.Custom, fromDate, toDate);
        }

        var breakdown = await _costRetriever.RetrieveBreakdown(settings, TimeframeType.Custom, fromDate, toDate,
            status => ctx.Status = status);

        return new AccumulatedCostDetails(subscription, null, costs, forecastedCosts, breakdown.ByServiceName,
            breakdown.ByLocation, breakdown.ByResourceGroup, bySubscriptionCosts)
        {
            BreakdownRows = breakdown.Rows,
            ForecastLacksUsd = forecastedCosts.Count > 0 && _costRetriever.ForecastLacksUsd
        };
    }

    private async Task<AccumulatedCostDetails> ReadAccumulatedCost(string file)
    {
        try
        {
            return JsonCostRetriever.Parse(await File.ReadAllTextAsync(file), JsonCostRetriever.AccumulatedCost).Accumulated;
        }
        catch (Exception e)
        {
            throw new Exception($"Error reading the accumulated cost file: {file}", e);
        }
    }
}
