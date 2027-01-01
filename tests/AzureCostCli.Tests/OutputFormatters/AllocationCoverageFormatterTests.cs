using System.Globalization;
using System.Text.Json;
using AzureCostCli.Commands;
using AzureCostCli.Commands.AllocationCoverage;
using AzureCostCli.OutputFormatters;
using CsvHelper;
using Shouldly;
using Spectre.Console;
using Xunit;

namespace AzureCostCli.Tests.OutputFormatters;

[Collection("ConsoleOutputTests")]
public class AllocationCoverageFormatterTests
{
    private static AllocationCoverageResult SampleResult(
        AllocationCoverageStatus status = AllocationCoverageStatus.BelowThreshold,
        double? totalCoverage = 60.0,
        double? attributableCoverage = 75.0,
        string tagKey = "cost|center",
        string resourceName = "vm[prod]|01") =>
        new(
            Status: status,
            Message: "Coverage check summary | line1\nline2 [note]",
            Currency: "USD",
            MinCoveragePercent: 85.0,
            TotalBilledCost: 100.0,
            AttributableCost: 80.0,
            TaggedCost: 60.0,
            UntaggedCost: 20.0,
            UnattributedCost: 20.0,
            CreditOrAdjustmentCost: -10.0,
            NetCost: 90.0,
            TotalCoveragePercent: totalCoverage,
            AttributableCoveragePercent: attributableCoverage,
            TotalRowCount: 4,
            ZeroCostRowCount: 0,
            CreditRowCount: 1,
            UntaggedResourceCount: 1,
            UnattributedRowCount: 1,
            PerTagCoverage:
            [
                new TagCoverageSummary(tagKey, 60.0, 20.0, 20.0, totalCoverage, attributableCoverage, 1)
            ],
            TopUntaggedResources:
            [
                new UntaggedResourceSummary(
                    "/subscriptions/sub1/resourceGroups/rg-prod/providers/Microsoft.Compute/virtualMachines/" + resourceName,
                    resourceName,
                    "rg-prod",
                    "Microsoft.Compute/virtualMachines",
                    20.0,
                    "USD",
                    [tagKey])
            ],
            UnattributedBreakdown:
            [
                new UnattributedChargeSummary("Purchase", "Marketplace", 20.0, 1)
            ]);

    private static string CaptureOutput(Func<Task> action)
    {
        var originalOut = Console.Out;
        using var writer = new StringWriter();
        Console.SetOut(writer);
        try
        {
            action().GetAwaiter().GetResult();
            return writer.ToString();
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }

    [Fact]
    public void JsonFormatter_SerializesEnumAsStringAndPreservesNullCoverage()
    {
        var formatter = new JsonOutputFormatter();
        var settings = new AllocationCoverageSettings { Output = OutputFormat.Json };
        var result = SampleResult(AllocationCoverageStatus.NoData, null, null);

        var output = CaptureOutput(() => formatter.WriteAllocationCoverage(settings, result));

        using var doc = JsonDocument.Parse(output);
        doc.RootElement.GetProperty("Status").GetString().ShouldBe("NoData");
        doc.RootElement.GetProperty("TotalCoveragePercent").ValueKind.ShouldBe(JsonValueKind.Null);
        doc.RootElement.GetProperty("AttributableCoveragePercent").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public void TextFormatter_WritesAllSectionsAndHandlesNoData()
    {
        var formatter = new TextOutputFormatter();
        var settings = new AllocationCoverageSettings { Output = OutputFormat.Text };

        var populated = CaptureOutput(() => formatter.WriteAllocationCoverage(settings, SampleResult()));
        populated.ShouldContain("Allocation Coverage: BelowThreshold");
        populated.ShouldContain("Credits / adjustments:");
        populated.ShouldContain("Per-Tag Coverage:");
        populated.ShouldContain("Top Untagged Resources:");
        populated.ShouldContain("Unattributed Spend Breakdown:");
        populated.ShouldContain("Marketplace");

        var noData = CaptureOutput(() => formatter.WriteAllocationCoverage(
            settings,
            SampleResult(AllocationCoverageStatus.NoData, null, null)));
        noData.ShouldContain("Total coverage: N/A");
        noData.ShouldContain("Attributable coverage: N/A");
    }

    [Fact]
    public void MarkdownFormatter_EscapesPipesAndNewlinesAndOmitsMessageWhenDataExists()
    {
        var formatter = new MarkdownOutputFormatter();
        var settings = new AllocationCoverageSettings { Output = OutputFormat.Markdown };

        var output = CaptureOutput(() => formatter.WriteAllocationCoverage(settings, SampleResult()));

        output.ShouldContain("## Allocation Coverage");
        output.ShouldContain(@"cost\|center");
        output.ShouldContain(@"vm[prod]\|01");
        output.ShouldNotContain("| Message |");
        output.ShouldContain("### Unattributed Spend Breakdown");

        var noDataOutput = CaptureOutput(() => formatter.WriteAllocationCoverage(
            settings,
            SampleResult(AllocationCoverageStatus.NoData, null, null)));
        noDataOutput.ShouldContain(@"| Message | Coverage check summary \| line1 line2 [note] |");
    }

    [Fact]
    public void CsvFormatter_WritesSummaryAndPerTagRowsUsingRequestedCulture()
    {
        var formatter = new CsvOutputFormatter();
        var settings = new AllocationCoverageSettings
        {
            Output = OutputFormat.Csv,
            CsvCulture = CultureInfo.InvariantCulture
        };

        var output = CaptureOutput(() => formatter.WriteAllocationCoverage(settings, SampleResult()));
        using var reader = CsvReader.Create(
            new StringReader(output),
            new CsvReaderOptions { Separator = ',' });

        var records = new List<Dictionary<string, string>>();
        while (reader.Read())
            records.Add(reader.Current.ToDictionary().ToDictionary(k => k.Key, v => v.Value ?? ""));

        records.Count.ShouldBe(2);
        records[0]["Status"].ShouldBe("BelowThreshold");
        records[0]["TagKey"].ShouldBe("(all required tags)");
        records[0]["TotalCoveragePercent"].ShouldBe("60.00");
        records[0]["AttributableCoveragePercent"].ShouldBe("75.00");
        records[0]["MinCoveragePercent"].ShouldBe("85.00");
        records[0]["Message"].ShouldContain("line1\nline2");
        records[1]["Status"].ShouldBeEmpty();
        records[1]["TagKey"].ShouldBe("cost|center");
        records[1]["Message"].ShouldBeEmpty();
    }

    [Fact]
    public void CsvFormatter_PerTagRowUsesTagSpecificAttributableCost()
    {
        var formatter = new CsvOutputFormatter();
        var settings = new AllocationCoverageSettings
        {
            Output = OutputFormat.Csv,
            CsvCulture = CultureInfo.InvariantCulture
        };

        // Overall attributable cost is 65 (40 tagged + 25 untagged, 35 unattributed),
        // while cost-center alone has 75 tagged + 25 untagged = 100 attributable.
        var result = SampleResult() with
        {
            TotalBilledCost = 100.0,
            AttributableCost = 65.0,
            TaggedCost = 40.0,
            UntaggedCost = 25.0,
            UnattributedCost = 35.0,
            TotalCoveragePercent = 40.0,
            AttributableCoveragePercent = 40.0 / 65.0 * 100.0,
            PerTagCoverage =
            [
                new TagCoverageSummary("cost-center", 75.0, 25.0, 0.0, 75.0, 75.0, 1),
                new TagCoverageSummary("env", 40.0, 25.0, 35.0, 40.0, 40.0 / 65.0 * 100.0, 1)
            ]
        };

        var output = CaptureOutput(() => formatter.WriteAllocationCoverage(settings, result));
        using var reader = CsvReader.Create(
            new StringReader(output),
            new CsvReaderOptions { Separator = ',' });

        var records = new List<Dictionary<string, string>>();
        while (reader.Read())
            records.Add(reader.Current.ToDictionary().ToDictionary(k => k.Key, v => v.Value ?? ""));

        records.Count.ShouldBe(3);
        records[0]["AttributableCost"].ShouldBe("65.00");
        records[1]["TagKey"].ShouldBe("cost-center");
        records[1]["AttributableCost"].ShouldBe("100.00");
        records[2]["TagKey"].ShouldBe("env");
        records[2]["AttributableCost"].ShouldBe("65.00");
    }

    [Fact]
    public void CsvFormatter_NoDataLeavesCoverageBlankAndRespectsSkipHeader()
    {
        var formatter = new CsvOutputFormatter();
        var settings = new AllocationCoverageSettings
        {
            Output = OutputFormat.Csv,
            CsvCulture = CultureInfo.InvariantCulture,
            SkipHeader = true
        };

        var output = CaptureOutput(() => formatter.WriteAllocationCoverage(
            settings,
            SampleResult(AllocationCoverageStatus.NoData, null, null)));
        using var reader = CsvReader.Create(
            new StringReader(output),
            new CsvReaderOptions { Separator = ',', HasHeader = false });

        var rows = new List<string[]>();
        while (reader.Read())
            rows.Add(reader.Current.ToArray());

        rows.Count.ShouldBe(2);
        rows[0][0].ShouldBe("NoData");
        rows[0][1].ShouldBe("(all required tags)");
        rows[0][10].ShouldBeEmpty();
        rows[0][11].ShouldBeEmpty();
        rows[0][12].ShouldBe("85.00");
        rows[1][0].ShouldBeEmpty();
        rows[1][1].ShouldBe("cost|center");
    }

    [Fact]
    public void AllFormatters_NearMissPrecision_ShowsUpToFourDecimalsAndKeepsTwoForExact()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var result = SampleResult(
                status: AllocationCoverageStatus.BelowThreshold,
                totalCoverage: 94.6966,
                attributableCoverage: 85.0) with
            {
                MinCoveragePercent = 94.70
            };

            var json = CaptureOutput(() => new JsonOutputFormatter()
                .WriteAllocationCoverage(new AllocationCoverageSettings { Output = OutputFormat.Json }, result));
            using var doc = JsonDocument.Parse(json);
            doc.RootElement.GetProperty("TotalCoveragePercent").GetDouble().ShouldBe(94.6966);
            doc.RootElement.GetProperty("AttributableCoveragePercent").GetDouble().ShouldBe(85.0);

            var text = CaptureOutput(() => new TextOutputFormatter()
                .WriteAllocationCoverage(new AllocationCoverageSettings { Output = OutputFormat.Text }, result));
            text.ShouldContain("94.6966%");
            text.ShouldContain("85.00%");
            text.ShouldContain("94.70%");

            var markdown = CaptureOutput(() => new MarkdownOutputFormatter()
                .WriteAllocationCoverage(new AllocationCoverageSettings { Output = OutputFormat.Markdown }, result));
            markdown.ShouldContain("94.6966%");
            markdown.ShouldContain("85.00%");
            markdown.ShouldContain("94.70%");

            var csv = CaptureOutput(() => new CsvOutputFormatter()
                .WriteAllocationCoverage(new AllocationCoverageSettings { Output = OutputFormat.Csv, CsvCulture = CultureInfo.InvariantCulture }, result));
            csv.ShouldContain("94.6966");
            csv.ShouldContain("85.00");
            csv.ShouldContain("94.70");

            var console = CaptureAnsiConsoleOutput(() => new ConsoleOutputFormatter()
                .WriteAllocationCoverage(new AllocationCoverageSettings { Output = OutputFormat.Console }, result));
            console.ShouldContain("94.6966%");
            console.ShouldContain("85.00%");
            console.ShouldContain("94.70%");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void ConsoleFormatter_EscapesSpectreMarkupCharactersAndDoesNotThrow()
    {
        var formatter = new ConsoleOutputFormatter();
        var settings = new AllocationCoverageSettings { Output = OutputFormat.Console };

        var output = CaptureAnsiConsoleOutput(async () =>
        {
            await formatter.WriteAllocationCoverage(settings, SampleResult());
            await formatter.WriteAllocationCoverage(settings, SampleResult(AllocationCoverageStatus.Pass, 100.0, 100.0));
            await formatter.WriteAllocationCoverage(settings, SampleResult(AllocationCoverageStatus.Measured, 50.0, 50.0));
        });

        output.ShouldContain("Allocation Coverage Summary");
        output.ShouldContain("BELOW THRESHOLD");
        output.ShouldContain("PASS");
        output.ShouldContain("MEASURED");
        output.ShouldNotContain("Coverage check summary");
        output.ShouldContain("vm[prod]|01");

        var noDataOutput = CaptureAnsiConsoleOutput(async () =>
            await formatter.WriteAllocationCoverage(settings, SampleResult(AllocationCoverageStatus.NoData, null, null)));
        noDataOutput.ShouldContain("NO DATA");
        noDataOutput.ShouldContain("Coverage check summary");
    }

    [Fact]
    public async Task ConsoleFormatter_LinksTopUntaggedResourcesToAzurePortalWhenAnsiEnabled()
    {
        var formatter = new ConsoleOutputFormatter();
        var settings = new AllocationCoverageSettings { Output = OutputFormat.Console };

        var output = await ConsoleCapture.Run(160, color: true,
            () => formatter.WriteAllocationCoverage(settings, SampleResult(resourceName: "vm-01")),
            ansi: true);

        output.ShouldContain("https://portal.azure.com/#resource/subscriptions/sub1/resourceGroups/rg-prod/providers/Microsoft.Compute/virtualMachines/vm-01");
        output.ShouldContain("vm-01");
    }

    [Fact]
    public void JsonFormatter_SupportsJmesPathQueryAndJsonc()
    {
        var formatter = new JsonOutputFormatter();

        var queried = CaptureOutput(() => formatter.WriteAllocationCoverage(
            new AllocationCoverageSettings { Output = OutputFormat.Json, Query = "Status" },
            SampleResult()));
        queried.Trim().ShouldBe("\"BelowThreshold\"");

        var jsonc = CaptureAnsiConsoleOutput(() => formatter.WriteAllocationCoverage(
            new AllocationCoverageSettings { Output = OutputFormat.Jsonc },
            SampleResult()));
        jsonc.ShouldContain("BelowThreshold");
        jsonc.ShouldContain("TotalCoveragePercent");
    }

    [Fact]
    public void AllFormatters_UnderPersianCulture_DoNotThrowAndProduceOutput()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            var persian = CultureInfo.GetCultureInfo("fa-IR");
            CultureInfo.CurrentCulture = persian;

            var result = SampleResult();

            var json = CaptureOutput(() => new JsonOutputFormatter()
                .WriteAllocationCoverage(new AllocationCoverageSettings { Output = OutputFormat.Json }, result));
            JsonDocument.Parse(json).RootElement.GetProperty("Status").GetString().ShouldBe("BelowThreshold");

            var text = CaptureOutput(() => new TextOutputFormatter()
                .WriteAllocationCoverage(new AllocationCoverageSettings { Output = OutputFormat.Text }, result));
            text.ShouldContain("Allocation Coverage: BelowThreshold");

            var markdown = CaptureOutput(() => new MarkdownOutputFormatter()
                .WriteAllocationCoverage(new AllocationCoverageSettings { Output = OutputFormat.Markdown }, result));
            markdown.ShouldContain("## Allocation Coverage");

            var csv = CaptureOutput(() => new CsvOutputFormatter()
                .WriteAllocationCoverage(new AllocationCoverageSettings { Output = OutputFormat.Csv }, result));
            csv.ShouldContain(persian.TextInfo.ListSeparator);
            csv.ShouldContain("(all required tags)");

            var console = CaptureAnsiConsoleOutput(() => new ConsoleOutputFormatter()
                .WriteAllocationCoverage(new AllocationCoverageSettings { Output = OutputFormat.Console }, result));
            console.ShouldContain("Allocation Coverage Summary");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    private static string CaptureAnsiConsoleOutput(Func<Task> action)
    {
        var originalConsole = AnsiConsole.Console;
        using var writer = new StringWriter();
        AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(writer)
        });
        try
        {
            action().GetAwaiter().GetResult();
            return writer.ToString();
        }
        finally
        {
            AnsiConsole.Console = originalConsole;
        }
    }
}
