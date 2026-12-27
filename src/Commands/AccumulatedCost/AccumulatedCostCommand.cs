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

                // Check if the 'settings.To' date is equal to or greater than today's date
                DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
                DateOnly forecastStartDate;
                DateOnly toDate = settings.GetToDate();

                switch (settings.Timeframe)
                {
                    case TimeframeType.BillingMonthToDate:
                    case TimeframeType.MonthToDate:
                        forecastStartDate =
                            DateOnly.FromDateTime(new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1));
                        break;
                    case TimeframeType.TheLastBillingMonth:
                    case TimeframeType.TheLastMonth:
                        // These timeframes are entirely in the past; no forecast needed
                        forecastStartDate = default;
                        break;
                    case TimeframeType.WeekToDate:
                        forecastStartDate =
                            DateOnly.FromDateTime(DateTime.Today.AddDays(-(int)DateTime.Today.DayOfWeek));
                        break;
                    default:
                        // Custom Timeframe
                        forecastStartDate = toDate >= today ? today : default;
                        break;
                }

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

                ctx.Status = "Fetching cost data by service name...";
                var byServiceNameCosts = await _costRetriever.RetrieveCostByServiceName(settings.Debug,
                    settings.GetScope, settings.Filter, settings.Metric, settings.Timeframe, settings.GetFromDate(), settings.GetToDate());

                ctx.Status = "Fetching cost data by location...";
                var byLocationCosts = await _costRetriever.RetrieveCostByLocation(settings.Debug, settings.GetScope,
                    settings.Filter,
                    settings.Metric,
                    settings.Timeframe, settings.GetFromDate(), settings.GetToDate());

                ctx.Status = "Fetching cost data by resource group...";
                var byResourceGroupCosts = await _costRetriever.RetrieveCostByResourceGroup(settings.Debug,
                    settings.GetScope,
                    settings.Filter,
                    settings.Metric,
                    settings.Timeframe, settings.GetFromDate(), settings.GetToDate());

                IReadOnlyList<BudgetItem>? budgets = null;
                // The JSON output has them too, so it can be used for every chart later, see --input.
                if (settings.Output is OutputFormat.Json or OutputFormat.Jsonc ||
                    settings is { Output: OutputFormat.Console, Chart: CostChart.Cumulative })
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

                accumulatedCost = new AccumulatedCostDetails(subscription, null, costs, forecastedCosts, byServiceNameCosts,
                    byLocationCosts, byResourceGroupCosts, bySubscriptionCosts) { Budgets = budgets };

            });

        // Write the output
        await _outputFormatters[settings.Output]
            .WriteAccumulatedCost(settings, accumulatedCost);

        // Check cost threshold after output
        var totalCost = accumulatedCost.Costs.Sum(a => settings.UseUSD ? a.CostUsd : a.Cost);
        var currency = settings.UseUSD ? "USD" : accumulatedCost.Costs.FirstOrDefault()?.Currency ?? "USD";
        return CommandHelpers.CheckCostThreshold(totalCost, settings.FailIfOver, currency);
    }
}