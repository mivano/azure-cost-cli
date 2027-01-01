using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using Spectre.Console;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands.AccumulatedCost;

public class AccumulatedCostCommand : AsyncCommand<AccumulatedCostSettings>
{
    private ICostRetriever _costRetriever;
    private readonly Dictionary<OutputFormat, BaseOutputFormatter> _outputFormatters = OutputFormatterFactory.Create();

    public AccumulatedCostCommand(ICostRetriever costRetriever)
    {
        _costRetriever = costRetriever;
    }

    public override ValidationResult Validate(CommandContext context, AccumulatedCostSettings settings)
    {
        var subResult = OfflineData.ValidateSource(context, settings, ref _costRetriever);
        if (!subResult.Successful) return subResult;

        return CommandHelpers.ValidateTimeframe(settings);
    }

    public override async Task<int> ExecuteAsync(CommandContext context, AccumulatedCostSettings settings, CancellationToken cancellationToken)
    {
        CommandHelpers.PrintVersionIfDebug(settings.Debug);

        _costRetriever.CostApiAddress = settings.CostApiAddress;
        _costRetriever.HttpTimeout = TimeSpan.FromSeconds(settings.HttpTimeout);

        // Get the subscription ID from the settings (already validated and set in Validate method)
        var subscriptionId = settings.Subscription;

        AccumulatedCostDetails accumulatedCost = null;

        Subscription subscription = null;

        await AnsiConsoleExt.StatusAsync(settings.Quiet, "Fetching cost data...", async ctx =>
            {

                if (settings.GetScope.IsSubscriptionBased)
                {
                    ctx.Status = "Fetching subscription details...";
                    // Fetch the subscription details
                    subscription = await _costRetriever.RetrieveSubscription(settings.Debug, subscriptionId.Value);
                }
                else
                {
                    ctx.Status = $"Fetching {settings.GetScope.Name} details...";

                    // Fetch the enrollment details //TODO

                    var enrollmentIdDisplayName = settings.EnrollmentAccountId != null ? $" {settings.EnrollmentAccountId}" : "";
                    var billingIdDisplayName = settings.BillingAccountId != null ? $" {settings.BillingAccountId}" : "";
                    subscription = new Subscription(string.Empty, string.Empty, Array.Empty<object>(), settings.GetScope.Name, settings.GetScope.Name, $"{settings.GetScope.Name} {enrollmentIdDisplayName} {billingIdDisplayName}", "Active", new SubscriptionPolicies(string.Empty, string.Empty, string.Empty));
                }

                ctx.Status = "Fetching cost data...";
                // Fetch the costs from the Azure Cost Management API
                var costs = await _costRetriever.RetrieveCosts(settings.Debug, settings.GetScope,
                    settings.Filter,
                    settings.Metric,
                    settings.Timeframe,
                    settings.GetFromDate(), settings.GetToDate());

                List<CostItem> forecastedCosts = new List<CostItem>();

                DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
                DateOnly toDate = settings.GetToDate();
                DateOnly forecastStartDate = GetForecastStart(settings.Timeframe, today, toDate);

                // An input file has the forecast that belongs to its costs, also when that period is in the past by now.
                if (forecastStartDate != default || settings.Input != null)
                {
                    DateOnly forecastEndDate = new DateOnly(toDate.Year, toDate.Month,
                        DateTime.DaysInMonth(toDate.Year, toDate.Month));

                    ctx.Status = "Fetching forecasted cost data...";
                    forecastedCosts = (await _costRetriever.RetrieveForecastedCosts(settings.Debug, settings.GetScope,
                        settings.Filter,
                        settings.Metric,
                        TimeframeType.Custom,
                        forecastStartDate,
                        forecastEndDate)).ToList();
                }

                IEnumerable<CostNamedItem> bySubscriptionCosts = null;
                if (settings.GetScope.IsSubscriptionBased == false)
                {
                    ctx.Status = "Fetching cost data by subscription...";
                    bySubscriptionCosts = await _costRetriever.RetrieveCostBySubscription(settings.Debug,
                        settings.GetScope, settings.Filter, settings.Metric, settings.Timeframe, settings.GetFromDate(), settings.GetToDate());
                }

                var breakdown = await _costRetriever.RetrieveBreakdown(settings, settings.Timeframe,
                    settings.GetFromDate(), settings.GetToDate(), status => ctx.Status = status);

                IReadOnlyList<BudgetItem>? budgets = null;
                // Only this chart needs them. The JSON output includes them as well, to draw the chart later with --input.
                if (settings.Chart == CostChart.Cumulative &&
                    settings.Output is (OutputFormat.Console or OutputFormat.Json or OutputFormat.Jsonc))
                {
                    ctx.Status = "Fetching budgets...";
                    try
                    {
                        budgets = (await _costRetriever.RetrieveBudgets(settings.Debug, settings.GetScope)).ToList();
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        // The costs are still useful without the budgets, and the chart mentions that they are missing.
                        if (settings.Debug)
                            AnsiConsole.WriteLine($"Could not retrieve the budgets: {e.Message}");
                    }
                }

                accumulatedCost = new AccumulatedCostDetails(subscription, null, costs, forecastedCosts, breakdown.ByServiceName,
                    breakdown.ByLocation, breakdown.ByResourceGroup, bySubscriptionCosts)
                {
                    Budgets = budgets, AnchorDate = (_costRetriever as JsonCostRetriever)?.Accumulated.AnchorDate,
                    ForecastLacksUsd = forecastedCosts.Count > 0 && _costRetriever.ForecastLacksUsd
                };

            });

        // Costs that are not in the output must not give an error.
        var usedCosts = GetUsedCosts(accumulatedCost, settings);
        if (settings.UseUSD)
            UsdCosts.ThrowIfMissing(usedCosts);

        if (CommandHelpers.ShowsOnlyUsd(settings))
        {
            if (accumulatedCost.ForecastLacksUsd && usedCosts.ForecastedCosts.Any())
                CommandHelpers.WarnForecastLacksUsd(settings.Input != null);
            accumulatedCost = accumulatedCost.InUsd();
        }
        else if (!settings.UseUSD && settings.Output != OutputFormat.Csv) // The CSV output only has rows, without totals
        {
            var currencyOfTotal = CommandHelpers.GetCurrencyOfTotal(usedCosts.AllRows(), useUsd: false);
            if (CommandHelpers.ShowsTotals(settings))
                accumulatedCost = accumulatedCost.InCurrency(currencyOfTotal);
        }

        // Write the output
        await _outputFormatters[settings.Output]
            .WriteAccumulatedCost(settings, accumulatedCost);

        // Check cost threshold after output
        if (settings.FailIfOver == null)
            return 0;

        var totalCost = accumulatedCost.Costs.Sum(a => settings.UseUSD ? a.CostUsd : a.Cost);
        var currency = CommandHelpers.GetCurrencyOfTotal(accumulatedCost.Costs, settings.UseUSD);
        return CommandHelpers.CheckCostThreshold(totalCost, settings.FailIfOver, currency);
    }

    /// <summary>Leaves out the costs that the output does not add up or rank.</summary>
    internal static AccumulatedCostDetails GetUsedCosts(AccumulatedCostDetails details, AccumulatedCostSettings settings)
    {
        var isJson = settings.Output is OutputFormat.Json or OutputFormat.Jsonc;
        var isMarkdown = settings.Output == OutputFormat.Markdown;
        var chart = settings.Output == OutputFormat.Console ? settings.Chart : CostChart.Breakdown;
        // Without any costs, the console and text output only tell that there is no data.
        var hasBreakdowns = settings.Output != OutputFormat.Csv && chart != CostChart.Cumulative && (isJson || isMarkdown || details.Costs.Any());
        var scope = settings.GetScope;

        // The forecast continues after the last day with costs. The JSON output only lists it, and the text output does not have it.
        // Without any costs, only the Markdown output shows the forecast.
        var hasForecast = isMarkdown || (settings.Output == OutputFormat.Console && chart != CostChart.Treemap && details.Costs.Any());
        var lastDate = details.Costs.Select(c => c.Date).DefaultIfEmpty(DateOnly.MinValue).Max();

        return details with
        {
            ForecastedCosts = hasForecast ? details.ForecastedCosts.Where(c => c.Date > lastDate).ToList() : [],
            ByServiceNameCosts = hasBreakdowns ? details.ByServiceNameCosts : [],
            ByLocationCosts = hasBreakdowns ? details.ByLocationCosts : [],
            ByResourceGroupCosts = hasBreakdowns && (isJson || scope.IsSubscriptionBased) ? details.ByResourceGroupCosts : [],
            BySubscriptionCosts = hasBreakdowns && (!isMarkdown || scope.Name == "EnrollmentAccount") &&
                                  (settings.Output != OutputFormat.Console || !scope.IsSubscriptionBased) ? details.BySubscriptionCosts : []
        };
    }

    /// <summary>Returns the first day of the forecast, or <c>default</c> when the period needs none.</summary>
    /// <param name="timeframe">The period of the costs.</param>
    /// <param name="today">The current date in UTC, as Azure uses that too.</param>
    /// <param name="to">The last day of a custom period.</param>
    internal static DateOnly GetForecastStart(TimeframeType timeframe, DateOnly today, DateOnly to) => timeframe switch
    {
        TimeframeType.BillingMonthToDate or TimeframeType.MonthToDate => new DateOnly(today.Year, today.Month, 1),
        // Entirely in the past
        TimeframeType.TheLastBillingMonth or TimeframeType.TheLastMonth => default,
        TimeframeType.WeekToDate => today.AddDays(-(int)today.DayOfWeek),
        _ => to >= today ? today : default
    };
}
