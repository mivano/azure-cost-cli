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
using AzureCostCli.OutputFormatters;
using Shouldly;

namespace AzureCostCli.Tests.OutputFormatters;

/// <summary>
/// Pins the exact bytes of every CSV formatter path (headers, column order, quoting, separator,
/// culture-specific number and date formatting, null handling, line endings). CSV output is a
/// contract for users who feed it into scripts and spreadsheets, so these must never change when
/// the CSV library is upgraded.
/// </summary>
[Collection("ConsoleOutputTests")]
public partial class CsvOutputCharacterizationTests
{
    // Values that exercise quoting rules: separators of both list-separator styles, quotes,
    // line breaks, leading/trailing whitespace, a formula-looking value and non-ASCII text.
    private const string Comma = "a,b";
    private const string Semicolon = "a;b";
    private const string Quote = "say \"hi\"";
    private const string NewLine = "line1\nline2";
    private const string Crlf = "line1\r\nline2";
    private const string Leading = " lead";
    private const string Trailing = "trail ";
    private const string Tab = "\ttab";
    private const string Formula = "=SUM(A1)";
    private const string Unicode = "café €";

    private static readonly DateTime Start = new(2024, 1, 1);
    private static readonly DateTime End = new(2024, 12, 31, 13, 45, 30);

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (var scenario in Scenarios.Keys)
            foreach (var culture in CultureModes.Keys)
                data.Add(scenario, culture);
        return data;
    }

    // Current culture of the process, and the --csv-culture value (null when not given).
    private static readonly Dictionary<string, (Func<CultureInfo> Current, Func<CultureInfo>? Csv)> CultureModes = new()
    {
        ["en-US"] = (() => CultureInfo.GetCultureInfo("en-US"), null),
        ["nl-NL-current"] = (() => CultureInfo.GetCultureInfo("nl-NL"), null),
        ["nl-NL-override"] = (() => CultureInfo.GetCultureInfo("en-US"), () => CultureInfo.GetCultureInfo("nl-NL")),
        ["invariant-override"] = (() => CultureInfo.GetCultureInfo("nl-NL"), () => CultureInfo.InvariantCulture),
        // Cultures whose list separator is not a single ASCII character: fa-IR uses U+061B on ICU, and on
        // Windows users can set any list separator of up to three characters in their region settings.
        ["non-ascii-separator"] = (() => WithListSeparator("\u061B"), null),
        ["multi-char-separator"] = (() => CultureInfo.GetCultureInfo("en-US"), () => WithListSeparator("||")),
    };

    private static CultureInfo WithListSeparator(string separator)
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.TextInfo.ListSeparator = separator;
        return culture;
    }

    private static readonly Dictionary<string, Func<CsvOutputFormatter, CultureInfo?, Task>> Scenarios = new()
    {
        ["AccumulatedCost"] = (f, c) => f.WriteAccumulatedCost(
            new AccumulatedCostSettings { CsvCulture = c }, Accumulated(Unicode)),
        ["AccumulatedCost-SkipHeader"] = (f, c) => f.WriteAccumulatedCost(
            new AccumulatedCostSettings { CsvCulture = c, SkipHeader = true }, Accumulated("USD")),
        ["AccumulatedCost-Empty"] = (f, c) => f.WriteAccumulatedCost(
            new AccumulatedCostSettings { CsvCulture = c }, AccumulatedEmpty()),
        ["CostByResource"] = (f, c) => f.WriteCostByResource(
            new CostByResourceSettings { CsvCulture = c }, Resources()),
        ["CostByResource-SkipHeader"] = (f, c) => f.WriteCostByResource(
            new CostByResourceSettings { CsvCulture = c, SkipHeader = true }, Resources().Take(1)),
        ["Budgets"] = (f, c) => f.WriteBudgets(new BudgetsSettings { CsvCulture = c }, Budgets()),
        ["Budgets-Empty"] = (f, c) => f.WriteBudgets(new BudgetsSettings { CsvCulture = c }, new List<BudgetItem>()),
        ["DailyCost"] = (f, c) => f.WriteDailyCost(new DailyCostSettings { CsvCulture = c }, Daily()),
        ["DailyCost-Tags"] = (f, c) => f.WriteDailyCost(
            new DailyCostSettings { CsvCulture = c, IncludeTags = true }, Daily(nullTags: false)),
        ["DailyCost-Tags-SkipHeader"] = (f, c) => f.WriteDailyCost(
            new DailyCostSettings { CsvCulture = c, IncludeTags = true, SkipHeader = true }, Daily(nullTags: false)),
        ["DailyCost-Tags-Empty"] = (f, c) => f.WriteDailyCost(
            new DailyCostSettings { CsvCulture = c, IncludeTags = true }, new List<CostDailyItem>()),
        ["Anomalies"] = (f, c) => f.WriteAnomalyDetectionResults(
            new DetectAnomalySettings { CsvCulture = c }, Anomalies()),
        ["Anomalies-SkipHeader"] = (f, c) => f.WriteAnomalyDetectionResults(
            new DetectAnomalySettings { CsvCulture = c, SkipHeader = true }, Anomalies()),
        ["Regions"] = (f, c) => f.WriteRegions(new RegionsSettings { CsvCulture = c }, Regions()),
        // Without a header, CsvHelper 33 wrote the elements of collection properties as extra fields.
        ["Regions-SkipHeader"] = (f, c) => f.WriteRegions(new RegionsSettings { CsvCulture = c, SkipHeader = true }, Regions()),
        ["CostByTag"] = (f, c) => f.WriteCostByTag(new CostByTagSettings { CsvCulture = c }, ByTag()),
        ["PricesPerRegion"] = (f, c) => f.WritePricesPerRegion(new WhatIfSettings { CsvCulture = c }, Prices()),
        ["Diff"] = (f, c) => f.WriteAccumulatedDiffCost(new DiffSettings { CsvCulture = c },
            Accumulated(Comma), Accumulated(Quote, 1.5)),
        ["DevTest"] = (f, c) => f.WriteDevTestComparison(new WhatIfSettings { CsvCulture = c }, DevTest()),
        ["Threshold-Exceeded"] = (f, c) => f.WriteThreshold(new ThresholdSettings { CsvCulture = c },
            new ThresholdResult("daily-change", true, 1234.56789, -0.5, Quote + " " + Semicolon + Comma)),
        ["Threshold-NoValues"] = (f, c) => f.WriteThreshold(new ThresholdSettings { CsvCulture = c, SkipHeader = true },
            new ThresholdResult("forecast-deviation", false, null, null, NewLine)),
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task CsvOutput_IsByteIdentical(string scenario, string cultureMode)
    {
        var actual = await Render(scenario, cultureMode);
        var expected = Expected(scenario, cultureMode, EffectiveCulture(cultureMode), CultureModes[cultureMode].Current());
        actual.ShouldBe(expected);
    }

    private static async Task<string> Render(string scenario, string cultureMode)
    {
        var (current, csv) = CultureModes[cultureMode];
        var originalCulture = CultureInfo.CurrentCulture;
        var originalOut = Console.Out;
        using var output = new StringWriter();
        try
        {
            CultureInfo.CurrentCulture = current();
            Console.SetOut(output);
            await Scenarios[scenario](new CsvOutputFormatter(), csv?.Invoke());
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            Console.SetOut(originalOut);
        }

        return output.ToString();
    }

    private static CultureInfo EffectiveCulture(string cultureMode)
    {
        var (current, csv) = CultureModes[cultureMode];
        return csv?.Invoke() ?? current();
    }

    private static AccumulatedCostDetails Accumulated(string currency, double factor = 1.0)
    {
        var costs = new List<CostItem>
        {
            new(new DateOnly(2024, 1, 1), 1234.5678912345 * factor, 0.1 * factor, currency),
            new(new DateOnly(2024, 1, 31), -0.5 * factor, 1234567.891 * factor, "USD"),
            new(new DateOnly(2024, 2, 29), 0, 0.000000005, "EUR"),
        };
        var byService = new List<CostNamedItem>
        {
            new("Virtual Machines", 10 * factor, 11 * factor, currency),
            new(Semicolon, 1.25 * factor, 1.5 * factor, "EUR"),
        };
        var byLocation = new List<CostNamedItem> { new(Leading, 3.333333333 * factor, 3.5, "USD") };
        var byResourceGroup = new List<CostNamedItem>
        {
            new("rg-prod", 7 * factor, 7, "USD"),
            new("rg-prod", 1 * factor, 1, "USD"),
            new(NewLine, 2, 2, "USD"),
        };
        return new AccumulatedCostDetails(null, null, costs, Enumerable.Empty<CostItem>(),
            byService, byLocation, byResourceGroup, null);
    }

    private static AccumulatedCostDetails AccumulatedEmpty() => new(null, null,
        Enumerable.Empty<CostItem>(), Enumerable.Empty<CostItem>(), Enumerable.Empty<CostNamedItem>(),
        Enumerable.Empty<CostNamedItem>(), Enumerable.Empty<CostNamedItem>(), null);

    private static List<CostResourceItem> Resources() => new()
    {
        new(1234.5678912345, 0.1, "/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1",
            "Microsoft.Compute/virtualMachines", "West Europe", "Usage", Semicolon, "Azure", Quote, null, Leading,
            new Dictionary<string, string> { ["env"] = "prod", ["team"] = "a,b", ["owner"] = "x;y" }, "EUR"),
        new(0, -2.5, Trailing, Tab, Formula, Crlf, "rg", "Marketplace", null, "Premium", Unicode,
            new Dictionary<string, string>(), "USD"),
    };

    private static List<BudgetItem> Budgets() => new()
    {
        new(Comma, "/subscriptions/1/budgets/b1", 1000, "Monthly", Start, End, 250.5, "EUR", 1100.25, "EUR",
            new List<Notification>
            {
                new("n1", true, "GreaterThan", 80, new List<string>(), new List<string>(), new List<string>()),
            }),
        new(Quote, "/b2", 500, "Annually", Start, End, null, null!, null, null!, null!),
        new("zero", "/b3", 0, "Quarterly", Start, End, 10, "USD", 20, "USD", new List<Notification>()),
    };

    // WriteDailyCost with tags assumes Tags is never null (the retriever always fills it).
    private static List<CostDailyItem> Daily(bool nullTags = true) => new()
    {
        new(new DateOnly(2024, 3, 1), Comma, 12.5, 13.75, "EUR",
            new Dictionary<string, string> { ["Team"] = "One, Two", ["Env"] = Quote }),
        new(new DateOnly(2024, 3, 2), Leading, 1234567.891, 0, "USD", nullTags ? null : new Dictionary<string, string>()),
        new(new DateOnly(2024, 12, 31), NewLine, -1, -1.1, "USD",
            new Dictionary<string, string> { ["Team"] = Semicolon, ["Cost Center"] = "42" }),
    };

    private static List<AnomalyDetectionResult> Anomalies() => new()
    {
        new()
        {
            Name = Comma,
            DetectionDate = new DateOnly(2024, 5, 6),
            Message = Quote,
            CostDifference = 42.4242,
            AnomalyType = AnomalyType.SignificantChange,
            Data = Daily(),
        },
        new()
        {
            Name = "Storage",
            DetectionDate = new DateOnly(2024, 5, 7),
            Message = "New cost",
            CostDifference = -3,
            AnomalyType = AnomalyType.NewCost,
            Data = new List<CostDailyItem>(),
        },
    };

    private static List<AzureRegion> Regions() => new()
    {
        new()
        {
            id = "westeurope", continent = "Europe", geographyId = "europe", displayName = "West Europe",
            location = "Netherlands", latitude = 52.3667, longitude = 4.9, typeId = "region", isOpen = true,
            yearOpen = 2014, complianceIds = new[] { "iso", "soc" }, hasGroundStation = false,
            dataResidency = Comma, availableTo = "public", availabilityZonesId = "az",
            availabilityZonesNearestRegionIds = new[] { "northeurope" }, productsByRegionLink = "https://x/?a=1,2",
            productsByRegionLinkNonRegional = null!, sustainabilityIds = Array.Empty<string>(),
            disasterRecoveryCrossregionIds = new[] { "northeurope" }, disasterRecoveryInregionIds = null!,
        },
        new()
        {
            id = "x", continent = Quote, geographyId = "g", displayName = Leading, location = Semicolon,
            latitude = -33.86, longitude = 151.2, typeId = "t", isOpen = false, yearOpen = null,
            complianceIds = Array.Empty<string>(), hasGroundStation = true, dataResidency = "d",
            availableTo = "a", availabilityZonesId = "z", availabilityZonesNearestRegionIds = Array.Empty<string>(),
            productsByRegionLink = "p", productsByRegionLinkNonRegional = "q",
            sustainabilityIds = new[] { "s1", "s2", "s3" }, disasterRecoveryCrossregionIds = Array.Empty<string>(),
            disasterRecoveryInregionIds = new[] { "i" },
        },
    };

    private static Dictionary<string, Dictionary<string, List<CostResourceItem>>> ByTag() => new()
    {
        ["env"] = new Dictionary<string, List<CostResourceItem>>
        {
            ["prod"] = Resources(),
            [Comma] = Resources().Take(1).ToList(),
        },
        [Quote] = new Dictionary<string, List<CostResourceItem>>
        {
            [Semicolon] = Resources().Skip(1).ToList(),
        },
    };

    private static Dictionary<UsageDetails, List<PriceRecord>> Prices() => new()
    {
        [new UsageDetails
        {
            kind = "legacy",
            id = "/usage/1",
            name = Comma,
            type = "Microsoft.Consumption/usageDetails",
            tags = new Dictionary<string, string> { ["env"] = "prod", ["cc"] = "1;2" },
            properties = new UsageProperties { product = "VM", quantity = 1.5 },
        }] = new List<PriceRecord>
        {
            new() { Location = "West Europe", RetailPrice = 0.123456789 },
            new() { Location = "East US", RetailPrice = 1234.5 },
        },
        [new UsageDetails { kind = "modern", id = "/usage/2", name = Quote, type = "t", tags = null!, properties = null! }]
            = new List<PriceRecord> { new() { Location = "East US", RetailPrice = 0 } },
    };

    private static List<DevTestComparisonItem> DevTest() => new()
    {
        new(Comma, "rg", "Product", Quote, "westeurope", "EUR", "1 Hour", 744, 0.123456789, 91.851851,
            0.1, 74.4, 17.451851, 19.0000001),
        new("vm2", Semicolon, "Product", "meter", "eastus", "USD", "1 Hour", 1.5, 2, 3, null, null, null, null),
    };
}

// The CSV quoting rule of CsvHelper 33 (checked against 33.1.0): a field is quoted when it contains the
// separator, a quote, CR or LF, or starts or ends with a space. CsvTable must apply it for every list
// separator, whether it writes with CsvHelper 34 (single ASCII characters) or with its own fallback.
public class CsvTableSeparatorTests
{
    private static readonly string[] Fields =
    [
        "plain", "", " lead", "trail ", "\ttab", "a,b", "a;b", "a|b", "say \"hi\"", "line1\nline2", "line1\r\nline2",
        "cr\r", "=SUM(A1)", "café €", "x", "1", "#", "\\", "'",
    ];

    public static TheoryData<int> Separators()
    {
        var data = new TheoryData<int>();
        // CsvHelper 33 rejected CR, LF, quote and space as separators.
        for (var c = 1; c < 128; c++)
            if (c is not ('\r' or '\n' or '"' or ' '))
                data.Add(c);
        return data;
    }

    [Theory]
    [MemberData(nameof(Separators))]
    public void Write_UsesCsvHelper33Quoting_ForEveryAsciiSeparator(int separatorCode)
    {
        var separator = ((char)separatorCode).ToString();
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.TextInfo.ListSeparator = separator;
        var header = new[] { "Name", "Value" };
        var rows = Fields.Select(f => new string?[] { f, null }).Concat(Fields.Select(f => new string?[] { "x", f }));

        var actual = CsvTable.Write(culture, header, rows);

        actual.ShouldBe(Reference(separator, header, rows));
    }

    [Theory]
    [InlineData("\u061B")]
    [InlineData("||")]
    [InlineData(";;;")]
    [InlineData("")]
    [InlineData("\0")]
    public void Write_UsesCsvHelper33Quoting_ForOtherSeparators(string separator)
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.TextInfo.ListSeparator = separator;
        var rows = Fields.Select(f => new string?[] { f, "y" });

        CsvTable.Write(culture, null, rows).ShouldBe(Reference(separator, null, rows));
    }

    private static string Reference(string separator, string[]? header, IEnumerable<string?[]> rows)
    {
        var records = header == null ? rows : rows.Prepend(header);
        return string.Concat(records.Select(record => string.Join(separator, record.Select(field =>
        {
            field ??= "";
            var quote = field.Contains('"')
                        || (separator.Length > 0 && field.Contains(separator))
                        || field.Contains('\r') || field.Contains('\n')
                        || field.StartsWith(' ') || field.EndsWith(' ');
            return quote ? "\"" + field.Replace("\"", "\"\"") + "\"" : field;
        })) + "\r\n"));
    }
}
