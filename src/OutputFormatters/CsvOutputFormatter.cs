using System.Collections;
using System.Dynamic;
using System.Globalization;
using System.Reflection;
using AzureCostCli.Commands;
using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.Commands.AllocationCoverage;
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

namespace AzureCostCli.OutputFormatters;

public class CsvOutputFormatter : BaseOutputFormatter
{
    public override Task WriteAccumulatedCost(AccumulatedCostSettings settings,
        AccumulatedCostDetails accumulatedCostDetails)
    {
        return ExportToCsv(settings, accumulatedCostDetails.Costs);
    }

    public override Task WriteCostByResource(CostByResourceSettings settings, IEnumerable<CostResourceItem> resources,
        int totalCount = 0, double totalCost = 0, string currency = "USD", ResourceTotals? totals = null)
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
            expando.ForecastPercentage = BudgetStatusHelper.GetForecastPercentage(b) is { } forecastPercentage && b.Amount > 0
                ? Math.Round(forecastPercentage, 1)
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
        // Another column can break the import of the file, so only add the currency when the amounts need it.
        // The data comes last, as it has a column per day without a header.
        if (anomalies.Any(a => a.HasSeveralCurrencies))
            return ExportToCsv(settings, anomalies.Select(a =>
                new { a.Name, a.DetectionDate, a.Message, a.CostDifference, a.AnomalyType, a.Currency, a.Data }));

        return ExportToCsv(settings, anomalies.Select(a =>
            new { a.Name, a.DetectionDate, a.Message, a.CostDifference, a.AnomalyType, a.Data }));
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
        // The prices have no currency or meter. Only add these when the rows cannot be understood without them.
        var needsDescription = UsdCosts.HasSeveralCurrencies(pricesByRegion.Keys.Select(r => r.properties?.billingCurrency)) ||
                               pricesByRegion.Keys.Where(r => r.properties?.resourceId != null)
                                   .GroupBy(r => r.properties.resourceId, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1);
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

            if (needsDescription)
            {
                expando.Meter = resource.properties?.meterDetails?.meterName;
                expando.Currency = resource.properties?.billingCurrency;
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
        var culture = settings.CsvCulture ?? CultureInfo.CurrentCulture;
        var records = resources.ToList();

        // Nothing is written for an empty sequence, not even a header: the columns come from the records.
        if (records.Count == 0)
            return Task.CompletedTask;

        var columns = CsvColumns.For(records[0], includeCollections: settings.SkipHeader);
        var rows = records.Select(record => columns.Values(record, culture));

        Console.Write(CsvTable.Write(culture, settings.SkipHeader ? null : columns.Names, rows));
        return Task.CompletedTask;
    }

    public override Task WriteThreshold(ThresholdSettings settings, ThresholdResult result)
    {
        var culture = settings.CsvCulture ?? CultureInfo.CurrentCulture;
        string[] header = ["SubCommand", "IsThresholdExceeded", "ActualValue", "ThresholdValue", "Message"];
        string?[] row =
        [
            result.SubCommand,
            result.IsThresholdExceeded.ToString(),
            result.ActualValue?.ToString("F4", culture) ?? "",
            result.ThresholdValue?.ToString("F4", culture) ?? "",
            result.Message
        ];

        // The threshold CSV always has a header.
        Console.Write(CsvTable.Write(culture, header, [row]));
        return Task.CompletedTask;
    }

    public override Task WriteAllocationCoverage(AllocationCoverageSettings settings, AllocationCoverageResult result)
    {
        var culture = settings.CsvCulture ?? CultureInfo.CurrentCulture;
        string[] header =
        [
            "Status",
            "TagKey",
            "Currency",
            "TotalBilledCost",
            "AttributableCost",
            "TaggedCost",
            "UntaggedCost",
            "UnattributedCost",
            "CreditOrAdjustmentCost",
            "NetCost",
            "TotalCoveragePercent",
            "AttributableCoveragePercent",
            "MinCoveragePercent",
            "UntaggedResourceCount",
            "UnattributedRowCount",
            "Message"
        ];

        var rows = new List<string?[]>
        {
            new[]
            {
                result.Status.ToString(),
                "(all required tags)",
                result.Currency,
                result.TotalBilledCost.ToString("F2", culture),
                result.AttributableCost.ToString("F2", culture),
                result.TaggedCost.ToString("F2", culture),
                result.UntaggedCost.ToString("F2", culture),
                result.UnattributedCost.ToString("F2", culture),
                result.CreditOrAdjustmentCost.ToString("F2", culture),
                result.NetCost.ToString("F2", culture),
                result.TotalCoveragePercent?.ToString("0.00##", culture) ?? "",
                result.AttributableCoveragePercent?.ToString("0.00##", culture) ?? "",
                result.MinCoveragePercent?.ToString("0.00##", culture) ?? "",
                result.UntaggedResourceCount.ToString(culture),
                result.UnattributedRowCount.ToString(culture),
                result.Message
            }
        };

        foreach (var tag in result.PerTagCoverage)
        {
            rows.Add(
            [
                "",
                tag.TagKey,
                result.Currency,
                result.TotalBilledCost.ToString("F2", culture),
                (tag.TaggedCost + tag.UntaggedCost).ToString("F2", culture),
                tag.TaggedCost.ToString("F2", culture),
                tag.UntaggedCost.ToString("F2", culture),
                tag.UnattributedCost.ToString("F2", culture),
                result.CreditOrAdjustmentCost.ToString("F2", culture),
                result.NetCost.ToString("F2", culture),
                tag.TotalCoveragePercent?.ToString("0.00##", culture) ?? "",
                tag.AttributableCoveragePercent?.ToString("0.00##", culture) ?? "",
                result.MinCoveragePercent?.ToString("0.00##", culture) ?? "",
                tag.UntaggedResourceCount.ToString(culture),
                result.UnattributedRowCount.ToString(culture),
                ""
            ]);
        }

        Console.Write(CsvTable.Write(culture, settings.SkipHeader ? null : header, rows));
        return Task.CompletedTask;
    }
}

/// <summary>
/// The columns of a CSV export and how each value is turned into text. Keeps the output of the
/// CsvHelper 33 auto-mapping that users rely on: dynamic records (<see cref="ExpandoObject"/>) have a
/// column per member of the first record; other records have a column per public readable property in
/// declaration order. Collection properties (arrays, lists) are left out when a header is written;
/// without a header they are written in place as a field per element (none when empty, one empty field
/// when null), which matches CsvHelper 33 for the string and record elements the commands write. Tags are
/// written as <c>key:value;key:value</c>.
/// </summary>
internal sealed class CsvColumns
{
    private readonly PropertyInfo[]? _properties;

    private CsvColumns(string[] names, PropertyInfo[]? properties)
    {
        Names = names;
        _properties = properties;
    }

    public string[] Names { get; }

    public static CsvColumns For(object firstRecord, bool includeCollections)
    {
        if (firstRecord is IDictionary<string, object?> dynamicRecord)
            return new CsvColumns(dynamicRecord.Keys.ToArray(), null);

        var properties = firstRecord.GetType()
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.GetMethod!.IsPublic && p.GetIndexParameters().Length == 0)
            .Where(p => includeCollections || !IsCollection(p.PropertyType))
            .ToArray();
        return new CsvColumns(properties.Select(p => p.Name).ToArray(), properties);
    }

    public string?[] Values(object record, CultureInfo culture)
    {
        if (_properties == null)
        {
            var dynamicRecord = (IDictionary<string, object?>)record;
            return Names.Select(name => Format(dynamicRecord.TryGetValue(name, out var value) ? value : null, culture))
                .ToArray();
        }

        var values = new List<string?>(_properties.Length);
        foreach (var property in _properties)
        {
            var value = property.GetValue(record);
            if (IsCollection(property.PropertyType) && value != null)
                values.AddRange(((IEnumerable)value).Cast<object?>().Select(element => Format(element, culture)));
            else
                values.Add(Format(value, culture));
        }

        return values.ToArray();
    }

    private static bool IsCollection(Type type) =>
        type != typeof(string) && type != typeof(Dictionary<string, string>) && typeof(IEnumerable).IsAssignableFrom(type);

    private static string? Format(object? value, CultureInfo culture) => value switch
    {
        null => null,
        string text => text,
        double number => number.ToString("F8", culture),
        bool flag => flag.ToString(),
        Dictionary<string, string> tags => string.Join(";", tags.Select(a => $"{a.Key}:{a.Value}")),
        IFormattable formattable => formattable.ToString(null, culture),
        _ => value.ToString()
    };
}

/// <summary>
/// Writes rows of text fields as CSV, separated by the list separator of the culture and ended with CRLF.
/// A field is quoted when it contains the separator, a quote, CR or LF, or starts or ends with a space;
/// quotes inside it are doubled.
/// </summary>
internal static class CsvTable
{
    public static string Write(CultureInfo culture, string[]? header, IEnumerable<string?[]> rows)
    {
        var separator = culture.TextInfo.ListSeparator;
        using var text = new StringWriter();

        if (IsCsvHelperSeparator(separator))
        {
            var options = new CsvWriterOptions
            {
                Separator = separator[0],
                ShouldQuote = (field, _, _, _) => StartsOrEndsWithSpace(field),
                // Without a header, collection properties make the field count differ per record.
                ValidateFieldCount = false,
            };
            using var csv = CsvWriter.Create(text, options, leaveOpen: true);
            if (header != null)
                csv.WriteHeader(header);
            foreach (var row in rows)
                csv.WriteRecord(row);
        }
        else
        {
            // CsvHelper 34 only writes single ASCII character separators. Some cultures use another list
            // separator (fa-IR: U+061B) and on Windows it can be customised to up to three characters.
            if (header != null)
                WriteRecord(text, separator, header);
            foreach (var row in rows)
                WriteRecord(text, separator, row);
        }

        return text.ToString();
    }

    private static bool IsCsvHelperSeparator(string separator) =>
        separator.Length == 1 && char.IsAscii(separator[0]) && separator[0] is not ('\0' or '\r' or '\n' or '"');

    private static bool StartsOrEndsWithSpace(ReadOnlySpan<char> field) =>
        field.Length > 0 && (field[0] == ' ' || field[^1] == ' ');

    private static void WriteRecord(TextWriter text, string separator, string?[] fields)
    {
        for (var i = 0; i < fields.Length; i++)
        {
            if (i > 0)
                text.Write(separator);

            var field = fields[i] ?? "";
            var quote = field.Contains('"')
                        || (separator.Length > 0 && field.Contains(separator))
                        || field.AsSpan().IndexOfAny('\r', '\n') >= 0
                        || StartsOrEndsWithSpace(field);
            text.Write(quote ? $"\"{field.Replace("\"", "\"\"")}\"" : field);
        }

        text.Write("\r\n");
    }
}
