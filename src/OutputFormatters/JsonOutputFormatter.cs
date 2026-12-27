using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using AzureCostCli.Commands;
using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.Commands.Budgets;
using AzureCostCli.Commands.CostByResource;
using AzureCostCli.Commands.CostByTag;
using AzureCostCli.Commands.DailyCost;
using AzureCostCli.Commands.DetectAnomaly;
using AzureCostCli.Commands.Diff;
using AzureCostCli.Commands.Regions;
using AzureCostCli.Commands.Threshold;
using AzureCostCli.Commands.WhatIf;
using AzureCostCli.CostApi;
using DevLab.JmesPath;
using Spectre.Console;
using Spectre.Console.Json;
using Spectre.Console.Rendering;

namespace AzureCostCli.OutputFormatters;

public class JsonOutputFormatter : BaseOutputFormatter
{
    public override Task WriteAccumulatedCost(AccumulatedCostSettings settings,AccumulatedCostDetails accumulatedCostDetails)
    {
        var output = new
        {
            totals = new
            {
                todaysCost = accumulatedCostDetails.Costs.Where(a => a.Date == DateOnly.FromDateTime(DateTime.UtcNow)).Sum(a => settings.UseUSD ? a.CostUsd :  a.Cost),
                yesterdayCost = accumulatedCostDetails.Costs.Where(a => a.Date == DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)))
                    .Sum(a => settings.UseUSD ? a.CostUsd :  a.Cost),
                lastSevenDaysCost = accumulatedCostDetails.Costs.Where(a => a.Date >= DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-7)))
                    .Sum(a => settings.UseUSD ? a.CostUsd :  a.Cost),
                lastThirtyDaysCost = accumulatedCostDetails.Costs.Where(a => a.Date >= DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)))
                    .Sum(a => settings.UseUSD ? a.CostUsd :  a.Cost),
                totalCostInTimeframe = accumulatedCostDetails.Costs.Sum(a => settings.UseUSD ? a.CostUsd : a.Cost)
            },
            cost = accumulatedCostDetails.Costs.OrderBy(a => a.Date).Select(a => new { a.Date, a.Cost, a.Currency, a.CostUsd }),
            forecastedCosts = accumulatedCostDetails.ForecastedCosts.OrderByDescending(a => a.Date)
                .Select(a => new { a.Date, a.Cost,  a.Currency, a.CostUsd }),
            byServiceNames = accumulatedCostDetails.ByServiceNameCosts.OrderByDescending(a => a.Cost)
                .Select(a => new { ServiceName = a.ItemName, a.Cost, a.Currency, a.CostUsd }),
            ByLocation = accumulatedCostDetails.ByLocationCosts.OrderByDescending(a => a.Cost)
                .Select(a => new { Location = a.ItemName, a.Cost, a.Currency, a.CostUsd }),
            ByResourceGroup = accumulatedCostDetails.ByResourceGroupCosts.OrderByDescending(a => a.Cost)
                .Select(a => new { ResourceGroup = a.ItemName, a.Cost, a.Currency, a.CostUsd }),
            // The rest is needed to show the same costs again with --input. There is no subscription for a diff.
            BySubscription = accumulatedCostDetails.BySubscriptionCosts?.OrderByDescending(a => a.Cost)
                .Select(a => new { Subscription = a.ItemName, a.Cost, a.Currency, a.CostUsd }),
            subscription = accumulatedCostDetails.Subscription is { } subscription
                ? new { subscription.subscriptionId, subscription.displayName }
                : null,
            query = accumulatedCostDetails.Subscription != null ? GetQuery(settings) : null,
            // Leave out the notifications, as these contain contact details.
            budgets = accumulatedCostDetails.Budgets?.Select(b => b with { Notifications = null! })
        };

        WriteJson(settings, output);
        
        return Task.CompletedTask;
    }

    private static object GetQuery(AccumulatedCostSettings settings)
    {
        // The dates are only used for a custom timeframe.
        var isCustom = settings.Timeframe == TimeframeType.Custom;
        return new
        {
            subscription = settings.Subscription == Guid.Empty ? null : settings.Subscription,
            resourceGroup = settings.ResourceGroup,
            billingAccount = settings.BillingAccountId,
            enrollmentAccount = settings.EnrollmentAccountId,
            timeframe = settings.Timeframe.ToString(),
            from = isCustom ? settings.GetFromDate() : (DateOnly?)null,
            to = isCustom ? settings.GetToDate() : (DateOnly?)null,
            filter = settings.Filter,
            metric = settings.Metric.ToString()
        };
    }

    public override Task WriteCostByResource(CostByResourceSettings settings, IEnumerable<CostResourceItem> resources,
        int totalCount = 0, double totalCost = 0, string currency = "USD")
    {
        WriteJson(settings, resources);
        
        return Task.CompletedTask;
    }

    public override Task WriteBudgets(BudgetsSettings settings, IEnumerable<BudgetItem> budgets)
    {
        WriteJson(settings, budgets);

        return Task.CompletedTask;
    }

    public override Task WriteDailyCost(DailyCostSettings settings, IEnumerable<CostDailyItem> dailyCosts)
    {
        // Create a new variable to hold the dailyCost items per day
        // Code to avoid creating the column Tags when is not needed
        if (settings.IncludeTags == false)
        {
            var output = dailyCosts
                        .GroupBy(a => a.Date)
                        .Select(a => new
                        {
                            Date = a.Key,
                            settings.Dimension,
                            Items = a.Select(b => new { b.Name, b.Cost, b.Currency, b.CostUsd})
                        });
            WriteJson(settings, output);
        }
        else
        {
            var output = dailyCosts
            .GroupBy(a => a.Date)
            .Select(a => new
            {
                Date = a.Key,
                settings.Dimension,
                Items = a.Select(b => new { b.Name, b.Cost, b.Currency, b.CostUsd, b.Tags})
            });
            WriteJson(settings, output);
        }
        return Task.CompletedTask;
    }

    public override Task WriteAnomalyDetectionResults(DetectAnomalySettings settings, List<AnomalyDetectionResult> anomalies)
    {
        WriteJson(settings, anomalies);

        return Task.CompletedTask;
    }

    public override Task WriteRegions(RegionsSettings settings, IReadOnlyCollection<AzureRegion> regions)
    {
        WriteJson(settings, regions);

        return Task.CompletedTask;
    }

    public override Task WriteCostByTag(CostByTagSettings settings, Dictionary<string, Dictionary<string, List<CostResourceItem>>> byTags)
    {
        WriteJson(settings, byTags);

        return Task.CompletedTask;
    }

    public override Task WritePricesPerRegion(WhatIfSettings settings, Dictionary<UsageDetails, List<PriceRecord>> pricesByRegion)
    {
        // We need to convert the dictionary to a list of objects with the properties of the CostResourceItem and then having a list of regions with their name and price
        var output = pricesByRegion.Select(a => new
        {
            UsageDetails = a.Key,
            Regions = a.Value
        });
        WriteJson(settings, output);
        
        return Task.CompletedTask;
    }

    public override Task WriteDevTestComparison(WhatIfSettings settings, IEnumerable<DevTestComparisonItem> items)
    {
        WriteJson(settings, items);
        return Task.CompletedTask;
    }

    public override Task WriteThreshold(ThresholdSettings settings, ThresholdResult result)
    {
        WriteJson(settings, result);
        return Task.CompletedTask;
    }
    
public override Task WriteAccumulatedDiffCost(DiffSettings settings, AccumulatedCostDetails accumulatedCostSource,
    AccumulatedCostDetails accumulatedCostTarget)
{
    var costDiff = accumulatedCostSource.Costs
        .Join(accumulatedCostTarget.Costs,
            source => source.Date,
            target => target.Date,
            (source, target) => new
            {
                Date = source.Date,
                Cost = target.Cost - source.Cost,
                Currency = source.Currency,
                CostUsd = target.CostUsd - source.CostUsd
            })
        .ToList();

    var forecastedCostsDiff = accumulatedCostSource.ForecastedCosts
        .Join(accumulatedCostTarget.ForecastedCosts,
            source => source.Date,
            target => target.Date,
            (source, target) => new
            {
                Date = source.Date,
                Cost = target.Cost - source.Cost,
                Currency = source.Currency,
                CostUsd = target.CostUsd - source.CostUsd
            })
        .ToList();

    var byServiceNameCostsDiff = accumulatedCostSource.ByServiceNameCosts
        .Join(accumulatedCostTarget.ByServiceNameCosts,
            source => source.ItemName,
            target => target.ItemName,
            (source, target) => (source with { Cost = target.Cost - source.Cost, CostUsd = target.CostUsd - source.CostUsd }))
      ;

    var byLocationCostsDiff = accumulatedCostSource.ByLocationCosts
        .Join(accumulatedCostTarget.ByLocationCosts,
            source => source.ItemName,
            target => target.ItemName,
            (source, target) => (source with { Cost = target.Cost - source.Cost, CostUsd = target.CostUsd - source.CostUsd }))
        ;

    var byResourceGroupCostsDiff = accumulatedCostSource.ByResourceGroupCosts
        .Join(accumulatedCostTarget.ByResourceGroupCosts,
            source => source.ItemName,
            target => target.ItemName,
            (source, target) => (source with { Cost = target.Cost - source.Cost, CostUsd = target.CostUsd - source.CostUsd }))
        ;

    var diffResult = new AccumulatedCostDetails(null, null,
        costDiff.Where(a=>a.Cost!=0).Select(x => new CostItem (x.Date, x.Cost, x.CostUsd, x.Currency)).ToList(),
        forecastedCostsDiff.Where(a=>a.Cost!=0).Select(x => new CostItem (x.Date, x.Cost, x.CostUsd, x.Currency)).ToList(),
        byServiceNameCostsDiff.Where(a=>a.Cost!=0).ToList(),
        byLocationCostsDiff.Where(a=>a.Cost!=0).ToList(),
        byResourceGroupCostsDiff.Where(a=>a.Cost!=0).ToList(),
        null
    );

    return WriteAccumulatedCost(new AccumulatedCostSettings{ UseUSD = settings.UseUSD, Output = settings.Output}, diffResult);
}

    private static void WriteJson(ICostSettings settings, object items)
    {

        var options = new JsonSerializerOptions { WriteIndented = true };
        
        var json = JsonSerializer.Serialize(items, options );

        if (!string.IsNullOrWhiteSpace(settings.Query))
        {
            var jmes = new JmesPath();

            json = jmes.Transform(json, settings.Query);
        }

        switch (settings.Output)
        {
            case OutputFormat.Json:
                Console.Write(json);
                break;
            case OutputFormat.Jsonc:
                AnsiConsole.Write(new UnwrappedRenderable(
                    new JsonText(json) { Indentation = "  " } // Same indentation as the Json output
                        .BracesColor(Color.Red)
                        .BracketColor(Color.Green)
                        .ColonColor(Color.Blue)
                        .CommaColor(Color.Red)
                        .StringColor(Color.Green)
                        .NumberColor(Color.Blue)
                        .BooleanColor(Color.Red)
                        .NullColor(Color.Green)));
                break;
            default:
                throw new ArgumentException($"JsonOutputFormatter does not support output format: {settings.Output}");
        }
    }

    /// <summary>
    /// Renders its content without wrapping at the console width. Wrapping would insert line breaks
    /// inside JSON string values, which makes the output invalid JSON.
    /// </summary>
    private sealed class UnwrappedRenderable(IRenderable inner) : Renderable
    {
        protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
            => inner.Render(options, int.MaxValue);
    }

    
}

public sealed class DateOnlyJsonConverter : JsonConverter<DateOnly>
{
    public override DateOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        return DateOnly.Parse(reader.GetString()!, CultureInfo.InvariantCulture);
    }

    public override DateOnly ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        return DateOnly.Parse(reader.GetString()!, CultureInfo.InvariantCulture);
    }

    public override void Write(Utf8JsonWriter writer, DateOnly value, JsonSerializerOptions options)
    {
        var isoDate = value.ToString("O");
        writer.WriteStringValue(isoDate);
    }

    public override void WriteAsPropertyName(Utf8JsonWriter writer, DateOnly value, JsonSerializerOptions options)
    {
        var isoDate = value.ToString("O");
        writer.WritePropertyName(isoDate);
    }
}