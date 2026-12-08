using System.Dynamic;
using System.Globalization;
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
using CsvHelper;
using CsvHelper.Configuration;
using CsvHelper.TypeConversion;

namespace AzureCostCli.OutputFormatters;

public class CsvOutputFormatter : BaseOutputFormatter
{
    public override Task WriteAccumulatedCost(AccumulatedCostSettings settings,
        AccumulatedCostDetails accumulatedCostDetails)
    {
        return ExportToCsv(settings, accumulatedCostDetails.Costs);
    }

    public override Task WriteCostByResource(CostByResourceSettings settings, IEnumerable<CostResourceItem> resources,
        int totalCount = 0, double totalCost = 0, string currency = "USD")
    {
        return ExportToCsv(settings, resources);
    }

    public override Task WriteBudgets(BudgetsSettings settings, IEnumerable<BudgetItem> budgets)
    {
        // Flatten budgets to include computed spend tracking columns
        var flatBudgets = budgets.Select(b =>
        {
            dynamic expando = new ExpandoObject();
            expando.Name = b.Name;
            expando.Id = b.Id;
            expando.Amount = b.Amount;
            expando.TimeGrain = b.TimeGrain;
            expando.StartDate = b.StartDate;
            expando.EndDate = b.EndDate;
            expando.CurrentSpendAmount = b.CurrentSpendAmount;
            expando.CurrentSpendCurrency = b.CurrentSpendCurrency;
            expando.CurrentSpendPercentage = b.CurrentSpendAmount.HasValue && b.Amount > 0
                ? Math.Round(b.CurrentSpendAmount.Value / b.Amount * 100, 1)
                : (double?)null;
            expando.ForecastAmount = b.ForecastAmount;
            expando.ForecastCurrency = b.ForecastCurrency;
            expando.ForecastPercentage = b.ForecastAmount.HasValue && b.Amount > 0
                ? Math.Round(b.ForecastAmount.Value / b.Amount * 100, 1)
                : (double?)null;
            expando.Remaining = b.CurrentSpendAmount.HasValue ? b.Amount - b.CurrentSpendAmount.Value : b.Amount;
            expando.Status = BudgetStatusHelper.GetStatus(b);
            expando.NotificationCount = b.Notifications?.Count ?? 0;
            return (object)expando;
        }).ToList();

        return ExportToCsv(settings, flatBudgets);
    }

    public override Task WriteDailyCost(DailyCostSettings settings, IEnumerable<CostDailyItem> dailyCosts)
    {
        if (settings.IncludeTags)
        {
            var dailyCostWithTags = new List<dynamic>();

            // Get all the unique tag values first
            var tags = dailyCosts.SelectMany(a => a.Tags ?? Enumerable.Empty<KeyValuePair<string, string>>()).Select(a => a.Key).Distinct().OrderBy(a => a).ToList();

            // Map the dailyCosts to a dynamic object with the tags as columns
            foreach (var dailyCost in dailyCosts)
            {
                dynamic expando = new ExpandoObject();
                expando.Name = dailyCost.Name;
                expando.Date = dailyCost.Date;
                expando.Cost = dailyCost.Cost;
                expando.Currency = dailyCost.Currency;
                expando.CostUsd = dailyCost.CostUsd;
                foreach (var tag in tags)
                {
                    var tagValue = dailyCost.Tags?.FirstOrDefault(a => a.Key == tag);
                    ((IDictionary<string, object?>)expando)[tag] = tagValue?.Value;
                }

                dailyCostWithTags.Add(expando);
            }

            return ExportToCsv(settings, dailyCostWithTags);
        }
        else
            return ExportToCsv(settings, dailyCosts);
    }

    public override Task WriteAnomalyDetectionResults(DetectAnomalySettings settings,
        List<AnomalyDetectionResult> anomalies)
    {
        return ExportToCsv(settings, anomalies);
    }

    public override Task WriteRegions(RegionsSettings settings, IReadOnlyCollection<AzureRegion> regions)
    {
        return ExportToCsv(settings, regions);
    }

    public override Task WriteCostByTag(CostByTagSettings settings,
        Dictionary<string, Dictionary<string, List<CostResourceItem>>> byTags)
    {
        // Flatten the hierarchy to a single list, including the tag and value
        var resourcesWithTagAndValue = new List<dynamic>();
        foreach (var (tag, value) in byTags)
        {
            foreach (var (tagValue, resources) in value)
            {
                foreach (var resource in resources)
                {
                    dynamic expando = new ExpandoObject();
                    expando.Tag = tag;
                    expando.Value = tagValue;
                    expando.ResourceId = resource.ResourceId;
                    expando.ResourceType = resource.ResourceType;
                    expando.ResourceGroup = resource.ResourceGroupName;
                    expando.ResourceLocation = resource.ResourceLocation;
                    expando.Cost = resource.Cost;
                    expando.Currency = resource.Currency;
                    expando.CostUsd = resource.CostUSD;

                    resourcesWithTagAndValue.Add(expando);
                }
            }
        }


        return ExportToCsv(settings, resourcesWithTagAndValue);
    }

    public override Task WritePricesPerRegion(WhatIfSettings settings,
        Dictionary<UsageDetails, List<PriceRecord>> pricesByRegion)
    {
        // Flatten the dictionary to a single list
        // We need to end up with the properties of the CostResourceItem and then each column for each region in the pricesByRegion

        // Get the list of regions
        var regions = pricesByRegion.Select(a => a.Value.Select(b => b.Location)).SelectMany(a => a).Distinct()
            .OrderBy(a => a).ToList();

        // Create the list of properties for the CSV
        var properties = typeof(UsageDetails).GetProperties().Select(a => a.Name).ToList();
        properties.AddRange(regions);

        // Create the list of objects to be written to the CSV
        var resources = new List<dynamic>();
        foreach (var (resource, prices) in pricesByRegion)
        {
            dynamic expando = new ExpandoObject();
            foreach (var property in typeof(UsageDetails).GetProperties())
            {
                ((IDictionary<string, object>)expando)[property.Name] = property.GetValue(resource);
            }

            foreach (var region in regions)
            {
                var price = prices.FirstOrDefault(a => a.Location == region);
                ((IDictionary<string, object>)expando)[region] = price?.RetailPrice;
            }

            resources.Add(expando);
        }

        // Write the CSV
        return ExportToCsv(settings, resources);
    }

    public override Task WriteAccumulatedDiffCost(DiffSettings settings, AccumulatedCostDetails accumulatedCostSource,
        AccumulatedCostDetails accumulatedCostTarget)
    {
        var diffRows = new List<object>();

        AddDiffRows(diffRows, "ServiceName", accumulatedCostSource.ByServiceNameCosts.ToList(),
            accumulatedCostTarget.ByServiceNameCosts.ToList(), settings.UseUSD);
        AddDiffRows(diffRows, "Location", accumulatedCostSource.ByLocationCosts.ToList(),
            accumulatedCostTarget.ByLocationCosts.ToList(), settings.UseUSD);
        AddDiffRows(diffRows, "ResourceGroup", accumulatedCostSource.ByResourceGroupCosts.ToList(),
            accumulatedCostTarget.ByResourceGroupCosts.ToList(), settings.UseUSD);

        return ExportToCsv(settings, diffRows);
    }

    private static void AddDiffRows(List<object> rows, string category,
        List<CostNamedItem> sourceItems, List<CostNamedItem> targetItems, bool useUSD)
    {
        var sourceCosts = sourceItems
            .GroupBy(a => a.ItemName)
            .ToDictionary(
                group => group.Key,
                group => group.Sum(a => useUSD ? a.CostUsd : a.Cost));

        var targetCosts = targetItems
            .GroupBy(a => a.ItemName)
            .ToDictionary(
                group => group.Key,
                group => group.Sum(a => useUSD ? a.CostUsd : a.Cost));

        var sourceCurrencies = sourceItems
            .GroupBy(a => a.ItemName)
            .ToDictionary(group => group.Key, group => group.First().Currency);

        var targetCurrencies = targetItems
            .GroupBy(a => a.ItemName)
            .ToDictionary(group => group.Key, group => group.First().Currency);

        var allNames = sourceCosts.Keys
            .Union(targetCosts.Keys)
            .ToList();

        foreach (var name in allNames)
        {
            sourceCosts.TryGetValue(name, out var sourceCost);
            targetCosts.TryGetValue(name, out var targetCost);

            var diff = targetCost - sourceCost;
            var currency =
                (sourceCurrencies.TryGetValue(name, out var sourceCurrency) ? sourceCurrency : null)
                ?? (targetCurrencies.TryGetValue(name, out var targetCurrency) ? targetCurrency : null)
                ?? "USD";

            rows.Add(new CostDiffRecord(category, name, sourceCost, targetCost, diff,
                useUSD ? "USD" : currency));
        }
    }

    private record CostDiffRecord(string Category, string Name, double SourceCost, double TargetCost, double Change, string Currency);

    public override Task WriteDevTestComparison(WhatIfSettings settings, IEnumerable<DevTestComparisonItem> items)
    {
        return ExportToCsv(settings, items);
    }


    private static Task ExportToCsv(ICostSettings settings, IEnumerable<object> resources)
    {
        var config = new CsvConfiguration(settings.CsvCulture ?? CultureInfo.CurrentCulture)
        {
            HasHeaderRecord = settings.SkipHeader == false
        };

        using (var writer = new StringWriter())
        using (var csv = new CsvWriter(writer, config))
        {
            csv.Context.TypeConverterCache.AddConverter<double>(new CustomDoubleConverter());
            csv.Context.TypeConverterCache.AddConverter<Dictionary<string, string>>(new TagsConverter());
            csv.WriteRecords(resources);

            Console.Write(writer.ToString());
        }

        return Task.CompletedTask;
    }

    public override Task WriteThreshold(ThresholdSettings settings, ThresholdResult result)
    {
        using var writer = new StringWriter();
        using var csv = new CsvWriter(writer, new CsvConfiguration(settings.CsvCulture ?? CultureInfo.CurrentCulture));
        csv.WriteField("SubCommand");
        csv.WriteField("IsThresholdExceeded");
        csv.WriteField("ActualValue");
        csv.WriteField("ThresholdValue");
        csv.WriteField("Message");
        csv.NextRecord();
        csv.WriteField(result.SubCommand);
        csv.WriteField(result.IsThresholdExceeded);
        csv.WriteField(result.ActualValue?.ToString("F4", csv.Configuration.CultureInfo) ?? "");
        csv.WriteField(result.ThresholdValue?.ToString("F4", csv.Configuration.CultureInfo) ?? "");
        csv.WriteField(result.Message);
        csv.NextRecord();
        Console.Write(writer.ToString());
        return Task.CompletedTask;
    }
}

public class TagsConverter : DefaultTypeConverter
{
    public override string ConvertToString(object value, IWriterRow row, MemberMapData memberMapData)
    {
        if (value == null)
            return string.Empty;
        var tags = (Dictionary<string, string>)value;
        return string.Join(";", tags.Select(a => $"{a.Key}:{a.Value}"));
    }
}

public class CustomDoubleConverter : DoubleConverter
{
    public override string ConvertToString(object value, IWriterRow row, MemberMapData memberMapData)
    {
        return value switch
        {
            null => string.Empty,
            double number => number.ToString("F8", row.Configuration.CultureInfo),
            _ => throw new InvalidOperationException("The value is not a double.")
        };
    }
}