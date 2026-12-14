using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.Commands.Budgets;
using AzureCostCli.Commands.DailyCost;
using AzureCostCli.Commands.DetectAnomaly;
using AzureCostCli.Commands.Threshold;
using AzureCostCli.Commands.WhatIf;
using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using Shouldly;
using System.Text.Json;
using CsvHelper;
using System.Globalization;
using System.Text.RegularExpressions;
using Spectre.Console;
using Spectre.Console.Cli;
using Xunit;

namespace AzureCostCli.Tests.OutputFormatters;

[Collection("ConsoleOutputTests")]
public class CsvOutputFormatterTests
{
    private readonly CsvOutputFormatter _formatter;

    public CsvOutputFormatterTests()
    {
        _formatter = new CsvOutputFormatter();
    }

    [Fact]
    public async Task WriteBudgets_WithBudgets_ShouldNotThrow()
    {
        // Arrange
        var settings = new BudgetsSettings();
        var budgets = new List<BudgetItem>
        {
            new("Test Budget", "/subscriptions/123/budgets/test", 1000.0, "Monthly", 
                new DateTime(2023, 1, 1), new DateTime(2023, 12, 31), 
                250.0, "USD", 800.0, "USD", new List<Notification>())
        };

        // Act & Assert - Should not throw
        await _formatter.WriteBudgets(settings, budgets);
    }

    [Fact]
    public async Task WriteDailyCost_WithoutTags_ShouldNotThrow()
    {
        // Arrange
        var settings = new DailyCostSettings { IncludeTags = false };
        var dailyCosts = new List<CostDailyItem>
        {
            new(new DateOnly(2023, 1, 15), "Test Resource", 100.0, 105.0, "USD", null)
        };

        // Act & Assert - Should not throw
        await _formatter.WriteDailyCost(settings, dailyCosts);
    }

    [Fact]
    public async Task WriteDailyCost_WithTags_ShouldNotThrow()
    {
        // Arrange
        var settings = new DailyCostSettings { IncludeTags = true };
        var tags = new Dictionary<string, string> { ["Environment"] = "Production", ["Team"] = "Backend" };
        var dailyCosts = new List<CostDailyItem>
        {
            new(new DateOnly(2023, 1, 15), "Test Resource", 100.0, 105.0, "USD", tags)
        };

        // Act & Assert - Should not throw
        await _formatter.WriteDailyCost(settings, dailyCosts);
    }

    [Theory]
    [InlineData(true)]  // one item with tags, one without
    [InlineData(false)] // no item has tags
    public async Task WriteDailyCost_WithTagsAndNullTags_MatchesOutputForEmptyTags(bool includeTaggedItem)
    {
        var date = new DateOnly(2023, 1, 15);
        var tagged = new CostDailyItem(date, "Tagged", 100.0, 105.0, "USD",
            new Dictionary<string, string> { ["Environment"] = "Production" });

        List<CostDailyItem> Build(Dictionary<string, string>? tags)
        {
            var items = new List<CostDailyItem> { new(date, "Untagged", 50.0, 52.5, "USD", tags) };
            if (includeTaggedItem)
                items.Insert(0, tagged);
            return items;
        }

        var withNullTags = await CaptureDailyCostCsv(Build(null));
        var withEmptyTags = await CaptureDailyCostCsv(Build(new Dictionary<string, string>()));

        withNullTags.ShouldBe(withEmptyTags);
        var lines = withNullTags.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToList();
        if (includeTaggedItem)
        {
            lines[0].ShouldEndWith(",Environment");
            lines.ShouldContain(l => l.StartsWith("Tagged,") && l.EndsWith(",Production"));
            lines.ShouldContain(l => l.StartsWith("Untagged,") && l.EndsWith(","));
        }
        else
        {
            lines[0].ShouldBe("Name,Date,Cost,Currency,CostUsd");
        }
    }

    private async Task<string> CaptureDailyCostCsv(IEnumerable<CostDailyItem> dailyCosts)
    {
        var originalOut = Console.Out;
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);
            var settings = new DailyCostSettings { IncludeTags = true, CsvCulture = CultureInfo.InvariantCulture };
            await _formatter.WriteDailyCost(settings, dailyCosts);
            return output.ToString();
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }

    [Fact]
    public async Task WriteCostByResource_WithResources_ShouldNotThrow()
    {
        // Arrange
        var settings = new AzureCostCli.Commands.CostByResource.CostByResourceSettings();
        var resources = new List<CostResourceItem>
        {
            new(100.0, 105.0, "/subscriptions/123/resourceGroups/test/providers/Microsoft.Compute/virtualMachines/test-vm", 
                "Microsoft.Compute/virtualMachines", "East US", "Usage", "test-rg", "Microsoft", 
                "Virtual Machines", "Standard", "D2s v3", new Dictionary<string, string>(), "USD")
        };

        // Act & Assert - Should not throw
        await _formatter.WriteCostByResource(settings, resources);
    }

    [Fact]
    public async Task WriteDailyCost_ProducesValidCsvOutput()
    {
        // Arrange
        var originalOut = Console.Out;
        var output = new StringWriter();
        Console.SetOut(output);
        
        try
        {
            var settings = new DailyCostSettings { IncludeTags = false, CsvCulture = CultureInfo.GetCultureInfo("en-US") };
            var dailyCosts = new List<CostDailyItem>
            {
                new(new DateOnly(2023, 1, 15), "Test Resource", 100.0, 105.0, "USD", null),
                new(new DateOnly(2023, 1, 16), "Another Resource", 50.0, 52.5, "USD", null)
            };

            // Act
            await _formatter.WriteDailyCost(settings, dailyCosts);
            var csvOutput = output.ToString();

            // Assert - Validate CSV can be parsed with the explicit CSV culture (host-independent;
            // fallback separators are covered by the characterization tests)
            var records = ReadCsv(csvOutput, settings.CsvCulture!);
            records.Count.ShouldBe(2);
            
            // Validate header exists (culture-agnostic check)
            csvOutput.ShouldContain("Date");
            csvOutput.ShouldContain("Name");
            csvOutput.ShouldContain("Cost");
            csvOutput.ShouldContain("Currency");
            
            // Validate data exists (culture-tolerant checks)
            csvOutput.ShouldContain("Test Resource");
            csvOutput.ShouldContain("Another Resource");
            csvOutput.ShouldContain("100");
            csvOutput.ShouldContain("50");
            csvOutput.ShouldContain("USD");
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }

    [Fact]
    public async Task WriteCostByResource_ProducesValidCsvOutput()
    {
        // Arrange
        var originalOut = Console.Out;
        var output = new StringWriter();
        Console.SetOut(output);
        
        try
        {
            var settings = new AzureCostCli.Commands.CostByResource.CostByResourceSettings { CsvCulture = CultureInfo.GetCultureInfo("en-US") };
            var resources = new List<CostResourceItem>
            {
                new(100.0, 105.0, "/subscriptions/123/resourceGroups/test/providers/Microsoft.Compute/virtualMachines/test-vm", 
                    "Microsoft.Compute/virtualMachines", "East US", "Usage", "test-rg", "Microsoft", 
                    "Virtual Machines", "Standard", "D2s v3", new Dictionary<string, string>(), "USD")
            };

            // Act
            await _formatter.WriteCostByResource(settings, resources);
            var csvOutput = output.ToString();

            // Assert - Validate CSV structure and content (culture-tolerant)
            csvOutput.ShouldContain("Cost");
            csvOutput.ShouldContain("CostUSD");
            csvOutput.ShouldContain("ResourceId");
            csvOutput.ShouldContain("ResourceType");
            csvOutput.ShouldContain("ResourceLocation");
            
            // Check for numeric values (flexible format)
            csvOutput.ShouldContain("100");
            csvOutput.ShouldContain("105");
            csvOutput.ShouldContain("Microsoft.Compute/virtualMachines");
            csvOutput.ShouldContain("East US");
            
            // Validate it's parseable CSV with the explicit CSV culture (host-independent)
            var records = ReadCsv(csvOutput, settings.CsvCulture!);
            records.Count.ShouldBe(1);
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }

    [Theory]
    [InlineData("en-US", false, false, "12.50000000")]
    [InlineData("de-DE", false, false, "12,50000000")]
    [InlineData("de-DE", true, false, "12,50000000")]
    [InlineData("en-US", true, true, "12,50000000")]
    public async Task WriteDailyCost_UsesCurrentCultureForNumbers(
        string cultureName, bool includeTags, bool commaDecimal, string expectedCost)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalOut = Console.Out;
        using var output = new StringWriter();
        try
        {
            var culture = (CultureInfo)CultureInfo.GetCultureInfo(cultureName).Clone();
            if (commaDecimal)
                culture.NumberFormat.NumberDecimalSeparator = ",";
            CultureInfo.CurrentCulture = culture;
            Console.SetOut(output);

            var costs = new[]
            {
                new CostDailyItem(new DateOnly(2023, 1, 15), "Test Resource", 12.5, 13.75, "USD",
                    new Dictionary<string, string> { ["Team"] = "One, Two" })
            };
            await _formatter.WriteDailyCost(new DailyCostSettings { IncludeTags = includeTags }, costs);

            var records = ReadCsv(output.ToString(), culture);
            records.Count.ShouldBe(1);
            records[0]["Cost"].ShouldBe(expectedCost);
            double.Parse(records[0]["Cost"], culture).ShouldBe(12.5);
            double.Parse(records[0]["CostUsd"], culture).ShouldBe(13.75);
            if (includeTags)
                records[0]["Team"].ShouldBe("One, Two");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            Console.SetOut(originalOut);
        }
    }

    [Theory]
    [InlineData("en-US", "12.5000", "13.7500")]
    [InlineData("de-DE", "12,5000", "13,7500")]
    public async Task WriteThreshold_UsesCurrentCultureForNumbers(
        string cultureName, string expectedActual, string expectedThreshold)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalOut = Console.Out;
        using var output = new StringWriter();
        try
        {
            var culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentCulture = culture;
            Console.SetOut(output);

            await _formatter.WriteThreshold(new ThresholdSettings(),
                new ThresholdResult("daily-change", true, 12.5, 13.75, "A, B"));
            await _formatter.WriteThreshold(new ThresholdSettings(),
                new ThresholdResult("daily-change", false, null, null, "No values"));

            // Two threshold results: header, row, header, row.
            var records = ReadCsv(output.ToString(), culture);
            records.Count.ShouldBe(3);
            records[0]["ActualValue"].ShouldBe(expectedActual);
            records[0]["ThresholdValue"].ShouldBe(expectedThreshold);
            double.Parse(records[0]["ActualValue"], culture).ShouldBe(12.5);
            double.Parse(records[0]["ThresholdValue"], culture).ShouldBe(13.75);
            records[0]["Message"].ShouldBe("A, B");
            records[2]["ActualValue"].ShouldBeEmpty();
            records[2]["ThresholdValue"].ShouldBeEmpty();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            Console.SetOut(originalOut);
        }
    }

    [Theory]
    [InlineData("de-DE", "en-US", "12.50000000")]
    [InlineData("en-US", "de-DE", "12,50000000")]
    public async Task CsvCultureOverride_AppliesToDailyThresholdAndWhatIf(
        string currentCultureName, string csvCultureName, string expectedCost)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalOut = Console.Out;
        using var output = new StringWriter();
        try
        {
            var currentCulture = CultureInfo.GetCultureInfo(currentCultureName);
            var csvCulture = CultureInfo.GetCultureInfo(csvCultureName);
            CultureInfo.CurrentCulture = currentCulture;
            Console.SetOut(output);

            var costs = new[]
            {
                new CostDailyItem(new DateOnly(2023, 1, 15), "Resource", 12.5, 13.75, "USD", null)
            };
            await _formatter.WriteDailyCost(new DailyCostSettings { CsvCulture = csvCulture }, costs);
            var daily = ReadCsv(output.ToString(), csvCulture).Single();
            daily["Cost"].ShouldBe(expectedCost);
            double.Parse(daily["CostUsd"], csvCulture).ShouldBe(13.75);
            DateOnly.Parse(daily["Date"], csvCulture).ShouldBe(new DateOnly(2023, 1, 15));

            output.GetStringBuilder().Clear();
            await _formatter.WriteThreshold(new ThresholdSettings { CsvCulture = csvCulture },
                new ThresholdResult("daily-change", true, 12.5, 13.75, "A, B"));
            var threshold = ReadCsv(output.ToString(), csvCulture).Single();
            double.Parse(threshold["ActualValue"], csvCulture).ShouldBe(12.5);
            double.Parse(threshold["ThresholdValue"], csvCulture).ShouldBe(13.75);
            threshold["Message"].ShouldBe("A, B");

            output.GetStringBuilder().Clear();
            var comparison = new DevTestComparisonItem("resource", "group", "product", "meter",
                "region", "USD", "hour", 12.5, 1.0, 12.5, null, null, null, null);
            await _formatter.WriteDevTestComparison(new WhatIfSettings { CsvCulture = csvCulture }, new[] { comparison });
            ReadCsv(output.ToString(), csvCulture).Single()["Quantity"].ShouldBe(expectedCost);

            CultureInfo.CurrentCulture.ShouldBe(currentCulture);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            Console.SetOut(originalOut);
        }
    }

    // Reads CSV written with the list separator of the culture into records keyed by header name.
    private static List<Dictionary<string, string>> ReadCsv(string csv, CultureInfo culture)
    {
        using var reader = CsvReader.Create(new StringReader(csv),
            new CsvReaderOptions { Separator = culture.TextInfo.ListSeparator.Single() });
        var records = new List<Dictionary<string, string>>();
        while (reader.Read())
            records.Add(reader.Current.ToDictionary().ToDictionary(a => a.Key, a => a.Value ?? ""));
        return records;
    }
}

[Collection("ConsoleOutputTests")]
public class CsvCultureOptionTests
{
    [Theory]
    [InlineData("cost")]
    [InlineData("what-if")]
    public async Task CsvCultureOption_ParsesAndRejectsInvalidValues(string command)
    {
        var app = new CommandApp();
        app.Configure(config =>
        {
            config.PropagateExceptions();
            config.AddCommand<CostCultureCommand>("cost");
            config.AddCommand<WhatIfCultureCommand>("what-if");
        });

        (await app.RunAsync(new[] { command, "--csv-culture", "en-US" })).ShouldBe(0);
        var exception = await Should.ThrowAsync<CommandRuntimeException>(
            () => app.RunAsync(new[] { command, "--csv-culture", "not_a_valid_culture!" }));
        exception.Message.ShouldContain("not_a_valid_culture!");
    }

    public class CostCultureCommand : AsyncCommand<AzureCostCli.Commands.CostSettings>
    {
        public override Task<int> ExecuteAsync(CommandContext context, AzureCostCli.Commands.CostSettings settings,
            CancellationToken cancellationToken) => Task.FromResult(settings.CsvCulture?.Name == "en-US" ? 0 : 1);
    }

    public class WhatIfCultureCommand : AsyncCommand<WhatIfSettings>
    {
        public override Task<int> ExecuteAsync(CommandContext context, WhatIfSettings settings,
            CancellationToken cancellationToken) => Task.FromResult(settings.CsvCulture?.Name == "en-US" ? 0 : 1);
    }
}

[Collection("ConsoleOutputTests")]
public class TextOutputFormatterTests
{
    private readonly TextOutputFormatter _formatter;

    public TextOutputFormatterTests()
    {
        _formatter = new TextOutputFormatter();
    }

    [Fact]
    public async Task WriteBudgets_WithBudgets_ShouldNotThrow()
    {
        // Arrange
        var settings = new BudgetsSettings();
        var budgets = new List<BudgetItem>
        {
            new("Test Budget", "/subscriptions/123/budgets/test", 1000.0, "Monthly", 
                new DateTime(2023, 1, 1), new DateTime(2023, 12, 31), 
                250.0, "USD", 800.0, "USD", new List<Notification>())
        };

        // Act & Assert - Should not throw
        await _formatter.WriteBudgets(settings, budgets);
    }

    [Fact]
    public async Task WriteCostByResource_WithResources_ShouldNotThrow()
    {
        // Arrange
        var settings = new AzureCostCli.Commands.CostByResource.CostByResourceSettings();
        var resources = new List<CostResourceItem>
        {
            new(100.0, 105.0, "/subscriptions/123/resourceGroups/test/providers/Microsoft.Compute/virtualMachines/test-vm", 
                "Microsoft.Compute/virtualMachines", "East US", "Usage", "test-rg", "Microsoft", 
                "Virtual Machines", "Standard", "D2s v3", new Dictionary<string, string>(), "USD")
        };

        // Act & Assert - Should not throw
        await _formatter.WriteCostByResource(settings, resources);
    }

    [Fact]
    public async Task WriteBudgets_ProducesReadableTextOutput()
    {
        // Arrange
        var originalCulture = CultureInfo.CurrentCulture;
        var originalOut = Console.Out;
        var output = new StringWriter();
        Console.SetOut(output);
        
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var settings = new BudgetsSettings();
            var budgets = new List<BudgetItem>
            {
                new("Test Budget", "/subscriptions/123/budgets/test", 1000.0, "Monthly", 
                    new DateTime(2023, 1, 1), new DateTime(2023, 12, 31), 
                    250.0, "USD", 800.0, "USD", new List<Notification>())
            };

            // Act
            await _formatter.WriteBudgets(settings, budgets);
            var textOutput = output.ToString();

            // Assert - Validate readable text format
            textOutput.ShouldContain("Azure Budgets");
            textOutput.ShouldContain("Test Budget");
            // Check for 1000 or 1,000 or 1.000 (culture-invariant amount check)
            Regex.IsMatch(textOutput, @"1[.,]?000").ShouldBeTrue("Should contain 1000 in some culture format");
            textOutput.ShouldContain("Monthly");
            textOutput.ShouldContain("2023");  // Check for the year without specific date format
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            Console.SetOut(originalOut);
        }
    }

    [Fact]
    public async Task WriteCostByResource_ProducesReadableTextOutput()
    {
        // Arrange
        var originalOut = Console.Out;
        var output = new StringWriter();
        Console.SetOut(output);
        
        try
        {
            var settings = new AzureCostCli.Commands.CostByResource.CostByResourceSettings();
            var resources = new List<CostResourceItem>
            {
                new(100.0, 105.0, "/subscriptions/123/resourceGroups/test/providers/Microsoft.Compute/virtualMachines/test-vm", 
                    "Microsoft.Compute/virtualMachines", "East US", "Usage", "test-rg", "Microsoft", 
                    "Virtual Machines", "Standard", "D2s v3", new Dictionary<string, string>(), "USD")
            };

            // Act
            await _formatter.WriteCostByResource(settings, resources);
            var textOutput = output.ToString();

            // Assert - Validate readable text format
            textOutput.ShouldContain("Azure Cost Overview");
            textOutput.ShouldContain("test-vm");
            textOutput.ShouldContain("Microsoft.Compute/virtualMachines");
            textOutput.ShouldContain("East US");
            textOutput.ShouldContain("test-rg");
            textOutput.ShouldContain("100");  // Check for the number without specific formatting
            textOutput.ShouldContain("USD");
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }

    [Fact]
    public async Task WriteAccumulatedCost_WithEmptyCosts_ShouldNotThrow()
    {
        // Arrange
        var originalOut = Console.Out;
        var output = new StringWriter();
        Console.SetOut(output);
        
        try
        {
            var settings = new AzureCostCli.Commands.AccumulatedCost.AccumulatedCostSettings();
            var subscription = new Subscription("123", "Test Subscription", new object[0], "Test", "Test", "Test Subscription", "Active", new SubscriptionPolicies("", "", ""));
            var accumulatedCostDetails = new AccumulatedCostDetails(
                subscription,
                null,
                new List<CostItem>(), // Empty costs list
                new List<CostItem>(),
                new List<CostNamedItem>(),
                new List<CostNamedItem>(),
                new List<CostNamedItem>(),
                null
            );

            // Act & Assert - Should not throw
            await _formatter.WriteAccumulatedCost(settings, accumulatedCostDetails);
            var textOutput = output.ToString();

            // Assert - Validate it shows a "No data found" message
            textOutput.ShouldContain("Azure Cost Overview");
            textOutput.ShouldContain("No data found");
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }
}

[Collection("ConsoleOutputTests")]
public class MarkdownOutputFormatterTests
{
    private readonly MarkdownOutputFormatter _formatter;

    public MarkdownOutputFormatterTests()
    {
        _formatter = new MarkdownOutputFormatter();
    }

    [Fact]
    public async Task WriteBudgets_WithBudgets_ShouldNotThrow()
    {
        // Arrange
        var settings = new BudgetsSettings();
        var budgets = new List<BudgetItem>
        {
            new("Test Budget", "/subscriptions/123/budgets/test", 1000.0, "Monthly", 
                new DateTime(2023, 1, 1), new DateTime(2023, 12, 31), 
                250.0, "USD", 800.0, "USD", new List<Notification>())
        };

        // Act & Assert - Should not throw
        await _formatter.WriteBudgets(settings, budgets);
    }

    [Fact]
    public async Task WriteCostByResource_WithResources_ShouldNotThrow()
    {
        // Arrange
        var settings = new AzureCostCli.Commands.CostByResource.CostByResourceSettings();
        var resources = new List<CostResourceItem>
        {
            new(100.0, 105.0, "/subscriptions/123/resourceGroups/test/providers/Microsoft.Compute/virtualMachines/test-vm", 
                "Microsoft.Compute/virtualMachines", "East US", "Usage", "test-rg", "Microsoft", 
                "Virtual Machines", "Standard", "D2s v3", new Dictionary<string, string>(), "USD")
        };

        // Act & Assert - Should not throw
        await _formatter.WriteCostByResource(settings, resources);
    }

    [Fact]
    public async Task WriteBudgets_ProducesValidMarkdownOutput()
    {
        // Arrange
        var originalCulture = CultureInfo.CurrentCulture;
        var originalOut = Console.Out;
        var output = new StringWriter();
        Console.SetOut(output);
        
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var settings = new BudgetsSettings();
            var budgets = new List<BudgetItem>
            {
                new("Test Budget", "/subscriptions/123/budgets/test", 1000.0, "Monthly", 
                    new DateTime(2023, 1, 1), new DateTime(2023, 12, 31), 
                    250.0, "USD", 800.0, "USD", new List<Notification>())
            };

            // Act
            await _formatter.WriteBudgets(settings, budgets);
            var markdownOutput = output.ToString();

            // Assert - Validate markdown structure
            markdownOutput.ShouldContain("# Azure Budgets");
            markdownOutput.ShouldContain("## Budget `Test Budget`");
            // Check for 1000 or 1,000 or 1.000 (culture-invariant amount check)
            Regex.IsMatch(markdownOutput, @"1[.,]?000").ShouldBeTrue("Should contain 1000 in some culture format");
            markdownOutput.ShouldContain("Monthly");
            markdownOutput.ShouldContain("<sup>Generated at");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            Console.SetOut(originalOut);
        }
    }

    [Fact]
    public async Task WriteCostByResource_ProducesValidMarkdownOutput()
    {
        // Arrange
        var originalOut = Console.Out;
        var output = new StringWriter();
        Console.SetOut(output);
        
        try
        {
            var settings = new AzureCostCli.Commands.CostByResource.CostByResourceSettings();
            var resources = new List<CostResourceItem>
            {
                new(100.0, 105.0, "/subscriptions/123/resourceGroups/test/providers/Microsoft.Compute/virtualMachines/test-vm", 
                    "Microsoft.Compute/virtualMachines", "East US", "Usage", "test-rg", "Microsoft", 
                    "Virtual Machines", "Standard", "D2s v3", new Dictionary<string, string>(), "USD")
            };

            // Act
            await _formatter.WriteCostByResource(settings, resources);
            var markdownOutput = output.ToString();

            // Assert - Validate markdown table structure
            markdownOutput.ShouldContain("# Azure Cost by Resource");
            markdownOutput.ShouldContain("| ResourceName | ResourceType | Location | ResourceGroupName |");
            markdownOutput.ShouldContain("|---|---|---|---|");
            markdownOutput.ShouldContain("|test-vm | Microsoft.Compute/virtualMachines | East US | test-rg |");
            markdownOutput.ShouldContain("100");  // Check for the number without specific formatting
            markdownOutput.ShouldContain("USD");
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }

    [Fact]
    public async Task WriteAccumulatedCost_WithEmptyCosts_ShouldNotThrow()
    {
        // Arrange
        var originalOut = Console.Out;
        var output = new StringWriter();
        Console.SetOut(output);
        
        try
        {
            var settings = new AzureCostCli.Commands.AccumulatedCost.AccumulatedCostSettings();
            var subscription = new Subscription("123", "Test Subscription", new object[0], "Test", "Test", "Test Subscription", "Active", new SubscriptionPolicies("", "", ""));
            var accumulatedCostDetails = new AccumulatedCostDetails(
                subscription,
                null,
                new List<CostItem>(), // Empty costs list
                new List<CostItem>(),
                new List<CostNamedItem>(),
                new List<CostNamedItem>(),
                new List<CostNamedItem>(),
                null
            );

            // Act & Assert - Should not throw
            await _formatter.WriteAccumulatedCost(settings, accumulatedCostDetails);
            var markdownOutput = output.ToString();

            // Assert - Validate it shows a "No data found" message
            markdownOutput.ShouldContain("# Azure Cost Overview");
            markdownOutput.ShouldContain("No data found");
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }

    [Fact]
    public async Task WriteAccumulatedCost_WithOnlyForecastedCosts_ShouldShowForecasts()
    {
        // Arrange
        var originalOut = Console.Out;
        var output = new StringWriter();
        Console.SetOut(output);
        
        try
        {
            var settings = new AzureCostCli.Commands.AccumulatedCost.AccumulatedCostSettings();
            var subscription = new Subscription("123", "Test Subscription", new object[0], "Test", "Test", "Test Subscription", "Active", new SubscriptionPolicies("", "", ""));
            var forecastedCosts = new List<CostItem>
            {
                new CostItem(DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1)), 50.0, 50.0, "USD"),
                new CostItem(DateOnly.FromDateTime(DateTime.UtcNow.AddDays(2)), 60.0, 60.0, "USD")
            };
            var accumulatedCostDetails = new AccumulatedCostDetails(
                subscription,
                null,
                new List<CostItem>(), // Empty costs list
                forecastedCosts, // But has forecasted costs
                new List<CostNamedItem>(),
                new List<CostNamedItem>(),
                new List<CostNamedItem>(),
                null
            );

            // Act & Assert - Should not throw
            await _formatter.WriteAccumulatedCost(settings, accumulatedCostDetails);
            var markdownOutput = output.ToString();

            // Assert - Validate it shows forecasted costs
            markdownOutput.ShouldContain("# Azure Cost Overview");
            markdownOutput.ShouldContain("Forecasted cost");
            markdownOutput.ShouldContain("No historical cost data available");
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }

    [Fact]
    public async Task WriteAccumulatedDiffCost_WithValidData_ProducesValidMarkdownOutput()
    {
        // Arrange
        var originalOut = Console.Out;
        var output = new StringWriter();
        Console.SetOut(output);
        
        try
        {
            var settings = new AzureCostCli.Commands.Diff.DiffSettings
            {
                UseUSD = false
            };

            var sourceCosts = new List<CostItem>
            {
                new CostItem(DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-2)), 50.0, 52.5, "EUR"),
                new CostItem(DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)), 60.0, 63.0, "EUR")
            };

            var targetCosts = new List<CostItem>
            {
                new CostItem(DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-2)), 55.0, 57.75, "EUR"),
                new CostItem(DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)), 65.0, 68.25, "EUR")
            };

            var sourceServiceCosts = new List<CostNamedItem>
            {
                new CostNamedItem("Storage", 30.0, 31.5, "EUR"),
                new CostNamedItem("Compute", 80.0, 84.0, "EUR")
            };

            var targetServiceCosts = new List<CostNamedItem>
            {
                new CostNamedItem("Storage", 35.0, 36.75, "EUR"),
                new CostNamedItem("Compute", 85.0, 89.25, "EUR")
            };

            var accumulatedCostSource = new AccumulatedCostDetails(
                null,
                null,
                sourceCosts,
                new List<CostItem>(),
                sourceServiceCosts,
                new List<CostNamedItem> { new CostNamedItem("westeurope", 110.0, 115.5, "EUR") },
                new List<CostNamedItem> { new CostNamedItem("rg-test", 110.0, 115.5, "EUR") },
                null
            );

            var accumulatedCostTarget = new AccumulatedCostDetails(
                null,
                null,
                targetCosts,
                new List<CostItem>(),
                targetServiceCosts,
                new List<CostNamedItem> { new CostNamedItem("westeurope", 120.0, 126.0, "EUR") },
                new List<CostNamedItem> { new CostNamedItem("rg-test", 120.0, 126.0, "EUR") },
                null
            );

            // Act
            await _formatter.WriteAccumulatedDiffCost(settings, accumulatedCostSource, accumulatedCostTarget);
            var markdownOutput = output.ToString();

            // Assert - Validate markdown structure
            markdownOutput.ShouldContain("# Azure Cost Diff");
            markdownOutput.ShouldContain("**Source**:");
            markdownOutput.ShouldContain("**Target**:");
            
            // Check for section headers
            markdownOutput.ShouldContain("## By Service Name");
            markdownOutput.ShouldContain("## By Location");
            markdownOutput.ShouldContain("## By Resource Group");
            markdownOutput.ShouldContain("## Summary");
            
            // Check for markdown table structure
            markdownOutput.ShouldContain("|Name|Source|Target|Change|");
            markdownOutput.ShouldContain("|---|---:|---:|---:|");
            
            // Check for data presence
            markdownOutput.ShouldContain("Storage");
            markdownOutput.ShouldContain("Compute");
            markdownOutput.ShouldContain("westeurope");
            markdownOutput.ShouldContain("rg-test");
            markdownOutput.ShouldContain("TOTAL COSTS");
            markdownOutput.ShouldContain("SUBTOTAL");
            
            // Check for currency
            markdownOutput.ShouldContain("EUR");
            
            // Check that changes are shown with +/- signs
            var hasChangeIndicator = markdownOutput.Contains("+") || markdownOutput.Contains("-");
            hasChangeIndicator.ShouldBeTrue("Should contain change indicators (+ or -)");
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }
}

[Collection("ConsoleOutputTests")]
public class ConsoleOutputFormatterTests
{
    private readonly ConsoleOutputFormatter _formatter;

    public ConsoleOutputFormatterTests()
    {
        _formatter = new ConsoleOutputFormatter();
    }

    [Fact]
    public async Task WriteAnomalyDetectionResults_WithNoAnomalies_WritesNoAnomaliesMessage()
    {
        // Arrange
        var settings = new DetectAnomalySettings();
        var anomalies = new List<AnomalyDetectionResult>();

        // Act - capture AnsiConsole output
        AnsiConsole.Record();
        await _formatter.WriteAnomalyDetectionResults(settings, anomalies);
        var result = AnsiConsole.ExportText();

        // Assert - friendly message shown, confusing red header is absent
        result.ShouldContain("No Anomalies Detected");
        result.ShouldNotContain("Detected Anomalies");
    }
}
