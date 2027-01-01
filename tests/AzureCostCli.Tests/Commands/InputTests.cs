using System.Text.Json.Nodes;
using AzureCostCli.Commands;
using AzureCostCli.CostApi;
using Moq;
using Shouldly;
using Spectre.Console.Cli;
using Xunit;

namespace AzureCostCli.Tests.Commands;

/// <summary>Checks that the JSON output of a command can be used as input for the next one, without calling Azure.</summary>
[Collection("ConsoleOutputTests")]
public class InputTests
{
    private const string Subscription = "11111111-2222-3333-4444-555555555555";
    private const string Id = $"/subscriptions/{Subscription}/resourceGroups/rg-a/providers/Microsoft.Compute/virtualMachines/";
    private static readonly DateOnly Day = new(2026, 11, 1);

    // Every call fails, as there may be no calls at all with --input.
    private static readonly ICostRetriever NoAzure = new Mock<ICostRetriever>(MockBehavior.Strict).Object;

    [Theory]
    [InlineData("accumulatedCost")]
    [InlineData("accumulatedCost", "--from", "2026-11-01", "--to", "2026-11-03", "--filter", "ResourceGroupName=rg-a;rg-b", "--metric", "AmortizedCost")]
    [InlineData("accumulatedCost", "-g", "rg-a", "--timeframe", "TheLastMonth", "--useUSD")]
    [InlineData("accumulatedCost", "-b", "1234", "-e", "5678")]
    [InlineData("dailyCosts")]
    [InlineData("dailyCosts", "--dimension", "ServiceName", "--includeTags")]
    [InlineData("costByResource")]
    [InlineData("costByResource", "--exclude-meter-details")]
    [InlineData("costByResource", "--top", "1", "--sort", "name")]
    [InlineData("budgets")]
    public async Task Json_IsTheSame_AfterARoundTrip(string command, params string[] options)
    {
        string[] scope = options.Contains("-b") ? [] : ["-s", Subscription];
        // Presentation options have to be repeated.
        var presentation = options.Contains("--useUSD") ? new[] { "--useUSD" } : options.Contains("--sort") ? ["--sort", "name"] : [];

        var first = await CommandRunner.Run(CreateRetriever(), [command, "-o", "json", .. scope, .. options], culture: "nl-NL");
        var second = await CommandRunner.Run(NoAzure, [command, "--input", "-", "-o", "json", .. presentation], first.Output, "nl-NL");

        first.Output.Length.ShouldBeGreaterThan(100);
        second.Output.ShouldBe(first.Output);
    }

    [Theory]
    [InlineData("accumulatedCost", "--chart", "breakdown")]
    [InlineData("accumulatedCost", "--chart", "treemap")]
    [InlineData("accumulatedCost", "--chart", "cumulative")]
    [InlineData("accumulatedCost", "-o", "text")]
    [InlineData("accumulatedCost", "-o", "csv")]
    [InlineData("dailyCosts", "--chart", "bars")]
    [InlineData("dailyCosts", "--chart", "heatmap")]
    [InlineData("dailyCosts", "-o", "text")]
    [InlineData("costByResource", "--chart", "table")]
    [InlineData("costByResource", "--chart", "treemap")]
    [InlineData("costByResource", "--exclude-meter-details")]
    [InlineData("costByResource", "-o", "text")]
    [InlineData("budgets", "--chart", "table")]
    [InlineData("budgets", "-o", "text")]
    public async Task OtherOutput_IsTheSameAsWithoutInput(string command, params string[] options)
    {
        // Budgets have their own period.
        string[] period = command == "budgets" ? [] : ["--from", "2026-11-01", "--to", "2026-11-03"];
        string[] scope = ["-s", Subscription, .. period];

        var expected = await CommandRunner.Run(CreateRetriever(), [command, .. scope, .. options]);
        // The file only has the budgets when that chart is given.
        string[] chart = options.Contains("cumulative") ? options : [];
        var json = await CommandRunner.Run(CreateRetriever(), [command, .. scope, .. chart, "-o", "json"]);
        var actual = await CommandRunner.Run(NoAzure, [command, "--input", "-", .. options], json.Output);

        expected.Output.ShouldNotBeEmpty();
        actual.Output.ShouldBe(expected.Output);
    }

    [Fact]
    public async Task BudgetGauge_DoesNotCompareTheFileWithToday()
    {
        var json = await CommandRunner.Run(CreateRetriever(), ["budgets", "-s", Subscription, "-o", "json"]);

        var actual = await CommandRunner.Run(NoAzure, ["budgets", "--input", "-", "--chart", "gauge"], json.Output);

        actual.Output.ShouldContain("Spent 0.30 EUR of 40.00 EUR");
        actual.Output.ShouldNotContain("pace");
        actual.Output.ShouldNotContain("Even spending");
    }

    [Fact]
    public async Task BillingAccount_ShowsTheSubscriptions()
    {
        var json = await CommandRunner.Run(CreateRetriever(), ["accumulatedCost", "-b", "1234", "-o", "json"]);

        var actual = await CommandRunner.Run(NoAzure, ["accumulatedCost", "--input", "-", "--chart", "treemap"], json.Output);

        actual.Output.ShouldContain("BillingAccount");
        actual.Output.ShouldContain("By Subscription");
        actual.Output.ShouldContain("Subscription A");
    }

    [Fact]
    public async Task CumulativeChart_IgnoresBudgetsWithAFilter()
    {
        var json = await CommandRunner.Run(CreateRetriever(),
            ["accumulatedCost", "-s", Subscription, "--from", "2026-11-01", "--to", "2026-11-30", "--chart", "cumulative", "-o", "json"]);

        var actual = await CommandRunner.Run(NoAzure, ["accumulatedCost", "--input", "-", "--chart", "cumulative"], json.Output);

        actual.Output.ShouldContain("all-costs");
        actual.Output.ShouldNotContain("only-rg-a");
        json.Output.ShouldNotContain("someone@example.com");
    }

    [Theory]
    [InlineData("TheLastMonth", "2026-11-30", "Within budget: The total of")]
    [InlineData("MonthToDate", "2026-11-30", "Below budget so far: The total of")]
    [InlineData("MonthToDate", null, "Within budget: The total of")] // Files of earlier versions do not tell when they were made.
    public async Task CumulativeChart_KnowsWhetherThePeriodOfTheFileHadEnded(string timeframe, string? anchorDate, string expected)
    {
        var output = await CommandRunner.Run(CreateRetriever(),
            ["accumulatedCost", "-s", Subscription, "--from", "2026-11-01", "--to", "2026-11-30", "--chart", "cumulative", "-o", "json"]);
        var json = JsonNode.Parse(output.Output)!;
        // Only a custom timeframe has dates.
        (json["query"]!["timeframe"], json["query"]!["from"], json["query"]!["to"]) = (timeframe, null, null);
        json["totals"]!["anchorDate"] = anchorDate;
        json["cost"]![2]!["Date"] = "2026-11-30";
        json["forecastedCosts"] = new JsonArray();

        var actual = await CommandRunner.Run(NoAzure, ["accumulatedCost", "--input", "-", "--chart", "cumulative"], json.ToJsonString());

        actual.Output.ShouldContain(expected);
    }

    [Fact]
    public async Task Json_DoesNotFetchBudgets_WithoutTheCumulativeChart()
    {
        var json = await CommandRunner.Run(CreateRetriever(), ["accumulatedCost", "-s", Subscription, "-o", "json"]);

        JsonNode.Parse(json.Output)!["budgets"].ShouldBeNull();
        var actual = await CommandRunner.Run(NoAzure, ["accumulatedCost", "--input", "-", "--chart", "cumulative"], json.Output);
        actual.Output.ShouldContain("The input has no budgets.");
    }

    [Theory]
    [InlineData("USD", true)]
    [InlineData("USD", false, "--useUSD")]
    [InlineData("USD", true, "--quiet")]
    [InlineData("USD", true, "-o", "text")]
    [InlineData("USD", true, "-o", "csv")]
    [InlineData("EUR", false)]
    public async Task Diff_RefusesDifferentCurrencies(string targetCurrency, bool refuses, params string[] options)
    {
        var json = (await CommandRunner.Run(CreateRetriever(), ["accumulatedCost", "-s", Subscription, "-o", "json"])).Output;
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var source = Path.Combine(folder.FullName, "source.json");
            var target = Path.Combine(folder.FullName, "target.json");
            await File.WriteAllTextAsync(source, json);
            await File.WriteAllTextAsync(target, json.Replace("\"EUR\"", $"\"{targetCurrency}\""));

            var run = () => CommandRunner.Run(NoAzure, ["diff", "--compare-from", source, "--compare-to", target, .. options]);

            if (refuses)
                (await Should.ThrowAsync<InvalidOperationException>(run)).Message.ShouldContain("different currencies (EUR, USD)");
            else
                (await run()).ExitCode.ShouldBe(0);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Theory]
    [InlineData("breakdown")]
    [InlineData("treemap")]
    [InlineData("cumulative")]
    public async Task FileOfAnOlderVersion_StillLoads(string chart)
    {
        var json = await CommandRunner.Run(CreateRetriever(), ["accumulatedCost", "-s", Subscription, "-o", "json"]);
        var file = JsonNode.Parse(json.Output)!.AsObject();
        foreach (var property in new[] { "BySubscription", "subscription", "query", "budgets" })
            file.Remove(property).ShouldBeTrue();

        var actual = await CommandRunner.Run(NoAzure, ["--input", "-", "--chart", chart], file.ToJsonString());

        actual.Output.ShouldContain("Azure Cost Overview for unknown subscription");
        if (chart == "cumulative")
            actual.Output.ShouldContain("The input has no budgets.");
    }

    [Theory]
    [InlineData("unknown dimension")]
    [InlineData("ServiceName", "--dimension", "ServiceName")]
    public async Task DailyCostsOfAnOlderVersion_CanGetADimension(string expected, params string[] options)
    {
        const string json = """[{ "Date": "2026-11-01", "Items": [{ "Name": "a", "Cost": 1.5, "Currency": "EUR", "CostUsd": 2 }] }]""";

        var actual = await CommandRunner.Run(NoAzure, ["dailyCosts", "--input", "-", .. options], json);

        actual.Output.ShouldContain($"Daily costs grouped by");
        actual.Output.ShouldContain(expected);
    }

    [Theory]
    [InlineData("detectAnomalies", "dailyCosts")]
    [InlineData("costByTag", "costByResource", "--tag", "env")]
    [InlineData("allocationCoverage", "costByResource", "--tag", "env")]
    public async Task OutputOfAnotherCommand_GivesTheSameResultAsAzure(string command, string source, params string[] options)
    {
        var expected = await CommandRunner.Run(CreateRetriever(), [command, "-s", Subscription, "-o", "csv", .. options]);
        var json = await CommandRunner.Run(CreateRetriever(), [source, "-s", Subscription, "-o", "json"]);

        var actual = await CommandRunner.Run(NoAzure, [command, "--input", "-", "-o", "csv", .. options], json.Output);

        expected.Output.Length.ShouldBeGreaterThan(100);
        // The resources in the file are sorted by costs, so the order can differ.
        actual.Output.Split('\n').ShouldBe(expected.Output.Split('\n'), ignoreOrder: true);
    }

    [Fact]
    public async Task DetectAnomalies_MergesTheTags()
    {
        const string json = """
            [{ "Date": "2026-11-01", "Dimension": "ServiceName", "Items": [
              { "Name": "a", "Cost": 0, "Currency": "EUR", "CostUsd": 0, "Tags": {} } ] },
             { "Date": "2026-11-02", "Dimension": "ServiceName", "Items": [
              { "Name": "a", "Cost": 10, "Currency": "EUR", "CostUsd": 10, "Tags": {} },
              { "Name": "a", "Cost": 5, "Currency": "EUR", "CostUsd": 5, "Tags": { "env": "prod" } } ] }]
            """;

        var actual = await CommandRunner.Run(NoAzure, ["detectAnomalies", "--input", "-", "-o", "json"], json);

        var anomaly = JsonNode.Parse(actual.Output)!.AsArray().ShouldHaveSingleItem()!;
        anomaly["CostDifference"]!.GetValue<double>().ShouldBe(15);
        anomaly["Data"]!.AsArray().Count.ShouldBe(2);
    }

    [Fact]
    public async Task CostByTag_RejectsAFileWithoutMeterDetails()
    {
        var json = await CommandRunner.Run(CreateRetriever(), ["costByResource", "-s", Subscription, "-o", "json", "--exclude-meter-details"]);

        (await GetError(json.Output, "costByTag", "--tag", "env", "--input", "-")).ShouldContain("--exclude-meter-details");
    }

    [Theory]
    [InlineData("--from", "2026-11-01")]
    [InlineData("--to=2026-11-01")]
    [InlineData("-t", "BillingMonthToDate")] // The default, but given.
    [InlineData("--metric", "ActualCost")]
    [InlineData("--filter", "ResourceGroupName=rg-a")]
    [InlineData("-s", Subscription)]
    [InlineData("--resource-group", "rg-a")]
    public async Task QueryOptions_AreRejected(params string[] options)
    {
        var error = await GetError("[]", ["dailyCosts", "--input", "-", .. options]);

        error.ShouldContain(options[0].Split('=')[0]);
        error.ShouldContain("cannot be used with --input");
    }

    [Theory]
    [InlineData("contains the costs by ResourceGroupName, not by ServiceName", "--dimension", "ServiceName")]
    [InlineData("The input has no tags", "--includeTags")]
    public async Task DailyCostOptions_AreRejected_WhenTheFileDoesNotMatch(string expected, params string[] options)
    {
        var json = await CommandRunner.Run(CreateRetriever(), ["dailyCosts", "-s", Subscription, "-o", "json"]);

        (await GetError(json.Output, ["dailyCosts", "--input", "-", .. options])).ShouldContain(expected);
    }

    [Theory]
    [InlineData("dailyCosts", "accumulatedCost")]
    [InlineData("accumulatedCost", "dailyCosts")]
    [InlineData("budgets", "costByResource")]
    [InlineData("costByResource", "budgets")]
    [InlineData("detectAnomalies", "dailyCosts")]
    [InlineData("costByTag", "costByResource", "--tag", "env")]
    [InlineData("allocationCoverage", "costByResource", "--tag", "env")]
    public async Task OutputOfTheWrongCommand_IsRejected(string source, string command, params string[] sourceOptions)
    {
        var json = await CommandRunner.Run(CreateRetriever(), [source, "-s", Subscription, "-o", "json", .. sourceOptions]);

        (await GetError(json.Output, command, "--input", "-"))
            .ShouldContain($"contains the output of {source}, but the output of {command} is needed");
    }

    [Theory]
    [InlineData("", "It is empty")]
    [InlineData("{ \"cost\": [", "not valid JSON")]
    [InlineData("42", "does not contain the output of accumulatedCost")]
    [InlineData("[]", "does not contain the output of accumulatedCost")]
    [InlineData("""{ "cost": [{}], "forecastedCosts": [], "byServiceNames": [], "ByLocation": [], "ByResourceGroup": [] }""", "not the output of accumulatedCost")]
    public async Task InvalidInput_IsRejected(string json, string expected) =>
        (await GetError(json, "accumulatedCost", "--input", "-")).ShouldContain(expected);

    [Fact]
    public async Task MissingFile_IsRejected() =>
        (await GetError("", "budgets", "--input", "does-not-exist.json")).ShouldBe("Cannot find the input file 'does-not-exist.json'.");

    [Theory]
    [InlineData("--compare-from", "diff")]
    [InlineData("--fail-if-over", "threshold", "daily-change", "--percentage", "10")]
    public async Task UnsupportedCommands_RejectInput(string alternative, params string[] args)
    {
        var error = await GetError("[]", [.. args, "--input", "-"]);

        error.ShouldContain("not support --input");
        error.ShouldContain(alternative);
    }

    [Fact]
    public async Task FailIfOver_AndQuery_WorkWithAFile()
    {
        var path = Path.GetTempFileName();
        try
        {
            var json = await CommandRunner.Run(CreateRetriever(), ["accumulatedCost", "-s", Subscription, "-o", "json"]);
            await File.WriteAllTextAsync(path, json.Output);

            var result = await CommandRunner.Run(NoAzure,
                ["accumulatedCost", "--input", path, "--fail-if-over", "5", "-o", "json", "--query", "query.timeframe"]);

            result.ExitCode.ShouldBe(1);
            result.Output.Trim().ShouldBe("\"BillingMonthToDate\"");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Diff_ReadsFilesWithAndWithoutTheNewProperties()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var json = (await CommandRunner.Run(CreateRetriever(), ["accumulatedCost", "-s", Subscription, "-o", "json"])).Output;
            var old = JsonNode.Parse(json)!.AsObject();
            foreach (var property in new[] { "BySubscription", "subscription", "query", "budgets" })
                old.Remove(property);
            var (from, to) = (Path.Combine(folder.FullName, "from.json"), Path.Combine(folder.FullName, "to.json"));
            await File.WriteAllTextAsync(from, old.ToJsonString());
            await File.WriteAllTextAsync(to, json);

            var result = await CommandRunner.Run(NoAzure, ["diff", "--compare-from", from, "--compare-to", to, "-o", "csv"]);

            result.Output.ShouldContain("ServiceName,Virtual Machines,");
        }
        finally
        {
            folder.Delete(true);
        }
    }

    private static async Task<string> GetError(string json, params string[] args)
    {
        var exception = await Should.ThrowAsync<CommandRuntimeException>(() => CommandRunner.Run(NoAzure, args, json));
        return exception.Message;
    }

    /// <summary>A small set of costs, with values that are easy to lose: rounding, repeated names, credits and tags.</summary>
    private static ICostRetriever CreateRetriever()
    {
        const double inexact = 0.1 + 0.2;
        var tags = new Dictionary<string, string> { ["env"] = "prod", ["Eigenaar"] = "Zoë: \"team\"" };
        var retriever = new Mock<ICostRetriever> { DefaultValue = DefaultValue.Empty };

        retriever.Setup(r => r.RetrieveSubscription(It.IsAny<bool>(), It.IsAny<Guid>())).ReturnsAsync(
            new Subscription("id", "", [], Subscription, "tenant", "Test subscription", "Enabled", new SubscriptionPolicies("", "", "")));
        retriever.Setup(r => r.RetrieveCosts(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
            It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>())).ReturnsAsync(
            [new CostItem(Day, 10.5, 12, "EUR"), new CostItem(Day.AddDays(1), inexact, 1.0 / 3, "EUR"), new CostItem(Day.AddDays(2), 20, 24, "EUR")]);
        retriever.Setup(r => r.RetrieveForecastedCosts(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
            It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>())).ReturnsAsync(
            [new CostItem(Day.AddDays(3), 11, 11, "EUR"), new CostItem(Day.AddDays(4), 12, 12, "EUR")]);

        List<CostNamedItem> Named(string first, string second) =>
            [new(first, inexact, 1, "EUR"), new(second, 40, 48, "EUR"), new("", 5, 6, "EUR"), new("Refund", -3, -4, "EUR")];
        retriever.Setup(r => r.RetrieveCostByServiceName(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
            It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>())).ReturnsAsync(Named("Storage", "Virtual Machines"));
        retriever.Setup(r => r.RetrieveCostByLocation(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
            It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>())).ReturnsAsync(Named("West Europe", "North Europe"));
        retriever.Setup(r => r.RetrieveCostByResourceGroup(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
            It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>())).ReturnsAsync(Named("rg-a", "rg-b"));
        retriever.Setup(r => r.RetrieveCostBySubscription(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
            It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>())).ReturnsAsync(Named("Subscription A", "Subscription B"));

        retriever.Setup(r => r.RetrieveDailyCost(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
                It.IsAny<string>(), It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<bool>()))
            .ReturnsAsync((bool _, Scope _, string[] _, MetricType _, string _, TimeframeType _, DateOnly _, DateOnly _, bool includeTags) =>
            [
                new CostDailyItem(Day, "a", 0, 0, "EUR", includeTags ? tags : null),
                new CostDailyItem(Day, "b", inexact, 1, "EUR", includeTags ? [] : null),
                new CostDailyItem(Day, "b", 4, 5, "EUR", includeTags ? tags : null),
                new CostDailyItem(Day.AddDays(1), "a", 25, 30, "EUR", includeTags ? tags : null)
            ]);
        retriever.Setup(r => r.RetrieveCostRowsForTags(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(),
            It.IsAny<MetricType>(), It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>())).CallBase();
        retriever.Setup(r => r.RetrieveCostForResources(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
                It.IsAny<bool>(), It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync((bool _, Scope _, string[] _, MetricType _, bool excludeMeterDetails, TimeframeType _, DateOnly _, DateOnly _) =>
            {
                List<CostResourceItem> rows =
                [
                    new(inexact, 1, Id + "vm-a", "microsoft.compute/virtualmachines", "West Europe", "Usage", "rg-a", "Microsoft", "Virtual Machines", "Dv5", "D2s", tags, "EUR"),
                    new(2, 3, Id + "vm-b", "microsoft.compute/virtualmachines", "West Europe", "Usage", "rg-a", "Microsoft", "Virtual Machines", "Dv5", "D4s", [], "EUR"),
                    new(0.05, 0.06, Id + "vm-b", "microsoft.compute/virtualmachines", "Unknown", "Usage", "rg-a", "Microsoft", "Bandwidth", "Standard", "Data", tags, "EUR")
                ];
                rows = excludeMeterDetails ? CostResourceAggregator.AggregateByResource(rows) : rows;
                return rows;
            });

        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        List<Notification> notifications = [new("80", true, "GreaterThan", 80, ["someone@example.com"], ["Owner"], [])];
        retriever.Setup(r => r.RetrieveBudgets(It.IsAny<bool>(), It.IsAny<Scope>())).ReturnsAsync(
        [
            new BudgetItem("all-costs", $"/subscriptions/{Subscription}/budgets/all", 40, "Monthly", start, start.AddYears(5), 0.30000000000000004, "EUR", 38, "EUR", notifications),
            new BudgetItem("only-rg-a", $"/subscriptions/{Subscription}/budgets/a", 30, "Monthly", start, start.AddYears(5), null, null!, null, null!, notifications) { HasFilter = true }
        ]);
        return retriever.Object;
    }
}
