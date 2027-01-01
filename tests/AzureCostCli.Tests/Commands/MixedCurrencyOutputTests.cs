using System.Text.Json;
using System.Text.Json.Nodes;
using AzureCostCli.Commands;
using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.Commands.WhatIf;
using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using AzureCostCli.Tests.OutputFormatters;
using Moq;
using Shouldly;
using Xunit;

namespace AzureCostCli.Tests.Commands;

/// <summary>Checks the output for costs in several currencies: a row per currency, and never a total of them.</summary>
[Collection("ConsoleOutputTests")]
public class MixedCurrencyOutputTests
{
    private static readonly ICostRetriever NoAzure = new Mock<ICostRetriever>(MockBehavior.Strict).Object;

    // ---- Output with totals or rankings ----

    [Theory]
    [InlineData("accumulatedCost", "-o", "console")]
    [InlineData("accumulatedCost", "-o", "text")]
    [InlineData("accumulatedCost", "-o", "markdown")]
    [InlineData("accumulatedCost", "-o", "json")] // has totals
    [InlineData("accumulatedCost", "-o", "jsonc")]
    [InlineData("accumulatedCost", "--chart", "treemap")]
    [InlineData("accumulatedCost", "--chart", "cumulative")]
    [InlineData("dailyCosts", "-o", "console")]
    [InlineData("dailyCosts", "-o", "text")]
    [InlineData("dailyCosts", "-o", "markdown")]
    [InlineData("dailyCosts", "--chart", "heatmap")]
    [InlineData("costByResource", "-o", "console")]
    [InlineData("costByResource", "-o", "text")]
    [InlineData("costByResource", "-o", "markdown", "--exclude-meter-details")]
    [InlineData("costByResource", "--chart", "pareto")]
    [InlineData("costByResource", "-o", "json", "--top", "1")]
    [InlineData("costByResource", "-o", "csv", "--top", "1")]
    [InlineData("costByTag", "--tag", "owner", "-o", "console")]
    [InlineData("costByTag", "--tag", "owner", "-o", "text")]
    [InlineData("costByTag", "--tag", "owner", "-o", "markdown")]
    public async Task Totals_AreRefused_BeforeAnyOutput(params string[] command)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var input = Path.Combine(folder.FullName, "costs.json");
            await File.WriteAllTextAsync(input, Input(command[0]));

            // In its own process, to see what is written before the error.
            var mixed = await CommandRunner.RunProgram([.. command, "--input", input, "--quiet"]);

            mixed.ExitCode.ShouldBeOneOf(-1, 255);
            mixed.Output.ShouldBeEmpty();
            mixed.Error.ShouldContain("The costs are in different currencies (EUR, USD) and cannot be added. Use --useUSD");
            (await Run(Input(command[0]), [.. command, "--useUSD"])).ExitCode.ShouldBe(0);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Theory]
    [InlineData("markdown", true)]
    [InlineData("text", false)] // has no forecast
    [InlineData("json", false)] // only lists the forecast
    public async Task AccumulatedCost_OnlyChecksTheForecast_WhenItIsAdded(string output, bool refused)
    {
        var run = () => Run(Accumulated([Cost(100, 110, "EUR")], forecast: [Cost(100, 100, "USD", "2024-01-02")]), "accumulatedCost", "-o", output);

        if (refused)
            (await Should.ThrowAsync<InvalidOperationException>(run)).Message.ShouldContain("(EUR, USD)");
        else
            (await run()).ExitCode.ShouldBe(0);
    }

    [Theory]
    [InlineData("breakdown", "2024-01-02", true)]
    [InlineData("breakdown", "2024-01-01", false)] // starts after the last day with costs
    [InlineData("cumulative", "2024-01-02", true)]
    [InlineData("cumulative", "2024-01-01", false)]
    [InlineData("treemap", "2024-01-02", false)] // has no forecast
    public async Task Charts_OnlyCheckTheForecastThatTheyUse(string chart, string date, bool refused)
    {
        var json = Accumulated([Cost(100, 110, "EUR")], forecast: [Cost(100, 100, "USD", date)]);
        var run = () => Run(json, "accumulatedCost", "--chart", chart);

        if (refused)
            (await Should.ThrowAsync<InvalidOperationException>(run)).Message.ShouldContain("(EUR, USD)");
        else
            (await run()).Output.ShouldContain("100.00 EUR");
    }

    [Fact]
    public async Task WithoutCosts_OnlyMarkdownUsesTheForecast()
    {
        var json = Accumulated([], forecast: [Cost(100, 110, "EUR"), Cost(100, 100, "USD", "2024-01-02")]);

        (await Run(json, "accumulatedCost", "-o", "console")).Output.ShouldContain("No data found");
        await Should.ThrowAsync<InvalidOperationException>(() => Run(json, "accumulatedCost", "-o", "markdown"));
    }

    [Fact]
    public async Task CumulativeChart_IgnoresTheServices()
    {
        var json = Accumulated([Cost(100, 110, "EUR")], service: "USD");
        var withoutDollars = Accumulated([Cost(100, 110, "EUR")]).Replace("\"Cost\":100,\"CostUsd\":110,\"Currency\":\"EUR\"}],\"ByLocation", "\"Cost\":100,\"CostUsd\":0,\"Currency\":\"EUR\"}],\"ByLocation");

        (await Run(json, "accumulatedCost", "--chart", "cumulative")).Output.ShouldContain("100.00 EUR");
        (await Run(withoutDollars, "accumulatedCost", "--chart", "cumulative", "--useUSD")).Output.ShouldContain("110.00 USD");
        await ShouldMissDollars(() => Run(withoutDollars, "accumulatedCost", "--chart", "treemap", "--useUSD"));
    }

    [Theory]
    [InlineData(OutputFormat.Json, false, true, true)]
    [InlineData(OutputFormat.Json, true, true, true)]
    [InlineData(OutputFormat.Console, false, true, false)]
    [InlineData(OutputFormat.Console, true, false, true)]
    [InlineData(OutputFormat.Text, true, false, true)]
    [InlineData(OutputFormat.Markdown, true, false, false)]
    [InlineData(OutputFormat.Csv, false, false, false)]
    public void GetUsedCosts_HasTheBreakdownsOfTheOutput(OutputFormat output, bool billingAccount, bool groups, bool subscriptions)
    {
        CostNamedItem[] items = [new("a", 1, 1, "EUR")];
        var details = new AccumulatedCostDetails(null, null, [new(default, 1, 1, "EUR")], [], items, items, items, items);
        var settings = new AccumulatedCostSettings { Output = output, Subscription = billingAccount ? null : Guid.NewGuid(), BillingAccountId = billingAccount ? "1" : null };

        var used = AccumulatedCostCommand.GetUsedCosts(details, settings);

        used.ByServiceNameCosts.Any().ShouldBe(output != OutputFormat.Csv);
        used.ByLocationCosts.Any().ShouldBe(output != OutputFormat.Csv);
        used.ByResourceGroupCosts.Any().ShouldBe(groups);
        used.BySubscriptionCosts!.Any().ShouldBe(subscriptions);
        // Without costs, these only write that there is no data.
        if (output is OutputFormat.Console or OutputFormat.Text)
            AccumulatedCostCommand.GetUsedCosts(details with { Costs = [] }, settings).ByServiceNameCosts.ShouldBeEmpty();
    }

    [Fact]
    public async Task CostByTag_IgnoresMissingDollars_OfCostsThatAreNotShown()
    {
        var json = Rows(Resource("vm-a", 100, 110, "EUR"), Resource("vm-b", 50, 0, "EUR", tags: []));
        string[] args = ["costByTag", "--tag", "owner", "-o", "text", "--useUSD"];

        (await Run(json, [.. args, "--include-untagged", "false"])).Output.ShouldContain("110.00 USD");
        await ShouldMissDollars(() => Run(json, args));
    }

    [Fact]
    public async Task CostByTag_IgnoresTheCurrency_OfCostsThatAreNotShown()
    {
        var json = Rows(Resource("vm-a", 100, 110, "EUR"), Resource("vm-b", 50, 50, "USD", tags: []));

        var result = await Run(json, "costByTag", "--tag", "owner", "--include-untagged", "false", "-o", "text");

        result.Output.ShouldContain("100.00 EUR");
    }

    // ---- Lists ----

    [Theory]
    [InlineData("accumulatedCost", "-o", "csv")]
    [InlineData("dailyCosts", "-o", "csv")]
    [InlineData("dailyCosts", "-o", "json")]
    [InlineData("costByResource", "-o", "csv")]
    [InlineData("costByResource", "-o", "json")]
    [InlineData("costByResource", "-o", "csv", "--exclude-meter-details")]
    [InlineData("costByResource", "-o", "json", "--exclude-meter-details")]
    [InlineData("costByTag", "-o", "csv", "--tag", "owner")]
    [InlineData("costByTag", "-o", "json", "--tag", "owner")]
    public async Task Lists_HaveARowPerCurrency(params string[] command)
    {
        foreach (var options in new string[][] { [], ["--useUSD"] })
        {
            var result = await Run(Input(command[0]), [.. command, .. options]);

            result.ExitCode.ShouldBe(0);
            result.Output.ShouldContain("100");
            result.Output.ShouldContain("50");
            result.Output.ShouldNotContain("150");
            result.Output.Split("EUR").Length.ShouldBe(2);
            result.Output.Split("\"USD\"").Concat(result.Output.Split(",USD")).Count().ShouldBe(3);
        }
    }

    [Theory]
    [InlineData("cost", "vm-b vm-a vm-d vm-c")]
    [InlineData("cost-asc", "vm-a vm-b vm-c vm-d")]
    public async Task CostByResource_SortsEachCurrencySeparately(string sort, string expected)
    {
        var json = Rows(Resource("vm-a", 1, 1, "EUR"), Resource("vm-c", 2, 2, "USD"), Resource("vm-b", 3, 3, "EUR"), Resource("vm-d", 4, 4, "USD"));

        var result = await Run(json, "costByResource", "-o", "json", "--sort", sort);

        string.Join(' ', JsonNode.Parse(result.Output)!.AsArray().Select(r => r!["ResourceId"]!.ToString().Split('/').Last())).ShouldBe(expected);
    }

    [Fact]
    public async Task CostByResource_KeepsTheOrder_WhenOneCurrencyHasCosts()
    {
        var json = Rows(Resource("vm-a", 0, 0, "AUD"), Resource("vm-b", 9, 9, ""), Resource("vm-c", 5, 5, "EUR"));

        var list = await Run(json, "costByResource", "-o", "json");
        string.Join(' ', JsonNode.Parse(list.Output)!.AsArray().Select(r => r!["ResourceId"]!.ToString().Split('/').Last())).ShouldBe("vm-b vm-c vm-a");

        (await Run(json, "costByResource", "--chart", "pareto")).Output.ShouldContain("9.00 EUR");
    }

    // ---- The rows of one resource ----

    [Fact]
    public async Task ResourceWithARowWithoutCurrency_IsListedOnce()
    {
        var json = Rows(Resource("vm-a", 100, 110, "EUR"), Resource("vm-a", 5, 5, ""));

        var result = await Run(json, "costByResource", "-o", "text");

        result.Output.Split("vm-a").Length.ShouldBe(2);
        result.Output.ShouldContain("105.00 EUR");
    }

    [Theory]
    [InlineData("costByResource", "--exclude-meter-details")]
    [InlineData("costByTag", "--tag", "owner")]
    public async Task RowsWithoutCosts_GiveNoExtraRow(params string[] command) =>
        (await Run(Input("costByResource", firstCost: 0), [.. command, "-o", "json"])).Output.ShouldNotContain("EUR", Case.Sensitive);

    [Fact]
    public async Task WithoutMeterDetails_FailIfOver_SeesAllCurrencies() =>
        (await Should.ThrowAsync<InvalidOperationException>(() =>
            Run(Input("costByResource"), "costByResource", "--exclude-meter-details", "-o", "csv", "--fail-if-over", "120")))
        .Message.ShouldContain("(EUR, USD)");

    [Theory]
    [InlineData("text")]
    [InlineData("markdown")]
    [InlineData("console")]
    public async Task WithoutMeterDetails_InDollars_ShowsTheResourceOnce(string output)
    {
        // The locations and tags also differ, and the ID is in another case.
        var json = Rows(
            Resource("vm-a", 100, 110, "EUR"),
            Resource("vm-a", 10, 11, "EUR", location: "Intercontinental"),
            Resource("VM-A", 50, 50, "USD", tags: [], location: "Intercontinental"));

        var result = await Run(json, "costByResource", "--exclude-meter-details", "-o", output, "--useUSD");

        result.Output.ShouldContain("171.00 USD");
        result.Output.ToLowerInvariant().Split("vm-a").Length.ShouldBe(2);
    }

    [Fact]
    public async Task Meters_InDollars_AreMerged_WhenTheIdsOnlyDifferInCase()
    {
        var json = Rows(Resource("vm-a", 100, 110, "EUR"), Resource("VM-A", 50, 50, "USD"));

        var result = await Run(json, "costByResource", "-o", "markdown", "--useUSD", "--skipHeader");

        result.Output.ShouldContain("160.00 USD");
        result.Output.ShouldNotContain("50.00 USD");
    }

    [Fact]
    public async Task TagsThatLookTheSame_AreNotMerged()
    {
        var json = Rows(
            Resource("vm-a", 100, 110, "EUR", new() { ["a=b"] = "c" }),
            Resource("vm-a", 50, 50, "USD", new() { ["a"] = "b=c" }));

        var result = await Run(json, "costByTag", "--tag", "a", "-o", "text", "--useUSD");

        result.Output.ShouldContain("50.00 USD");
        result.Output.ShouldNotContain("160.00 USD");
    }

    // ---- Rows without costs in another currency ----

    [Theory]
    [InlineData("accumulatedCost")]
    [InlineData("dailyCosts")]
    [InlineData("costByResource")]
    [InlineData("costByTag", "--tag", "owner")]
    public async Task RowsWithoutCosts_DoNotChangeTheCurrency(params string[] command)
    {
        var json = Input(command[0], firstCost: 0);

        foreach (var output in new[] { "console", "text", "markdown" })
        {
            var result = await Run(json, [.. command, "-o", output]);

            result.Output.ShouldContain("USD");
            result.Output.ShouldNotContain("EUR", Case.Sensitive);
        }
    }

    [Fact]
    public async Task RowsWithoutCosts_AreNotADifference()
    {
        var source = Accumulated([Cost(0, 0, "EUR"), Cost(100, 100, "USD")], service: "USD");
        var target = Accumulated([Cost(150, 150, "USD")], service: "USD");

        foreach (var options in new string[][] { [], ["--useUSD"] })
        {
            var diff = JsonNode.Parse((await Diff(source, target, ["-o", "json", .. options])).Output)!;
            diff["cost"]!.AsArray().ShouldHaveSingleItem()!["Cost"]!.GetValue<double>().ShouldBe(50);
        }
    }

    // ---- diff ----

    [Fact]
    public async Task Diff_RefusesTotalsAndServicesInDifferentCurrencies()
    {
        var json = Accumulated([Cost(100, 110, "EUR")], service: "USD");

        (await Should.ThrowAsync<InvalidOperationException>(() => Diff(json, json, "-o", "text"))).Message.ShouldContain("(EUR, USD)");
    }

    [Theory]
    [InlineData(false, "-o", "csv")]
    [InlineData(false, "--chart", "waterfall")]
    [InlineData(false, "--chart", "treemap")]
    [InlineData(true, "-o", "console")]
    [InlineData(true, "-o", "json")]
    public async Task Diff_OnlyChecksTheCostsPerDay_WhenTheOutputHasThem(bool refused, params string[] options)
    {
        var json = Accumulated([Cost(100, 100, "USD")]); // the services are in EUR
        var run = () => Diff(json, json, options);

        if (refused)
            await Should.ThrowAsync<InvalidOperationException>(run);
        else
            (await run()).Output.ShouldContain("EUR");
    }

    [Fact]
    public async Task Diff_IgnoresTheSubscriptions_AsNoOutputHasThem()
    {
        var json = Accumulated([Cost(100, 110, "EUR")]).Replace("\"ByResourceGroup\":[]",
            "\"ByResourceGroup\":[],\"BySubscription\":[{\"Subscription\":\"s\",\"Cost\":50,\"CostUsd\":0,\"Currency\":\"USD\"}]");

        (await Diff(json, json, "-o", "text")).Output.ShouldContain("100.00 EUR");
        (await Diff(json, json, "-o", "text", "--useUSD")).Output.ShouldContain("110.00 USD");
    }

    [Fact]
    public async Task Diff_OfTheSameForecasts_HasNoChanges()
    {
        var json = Accumulated([], forecast: [Cost(100, 110, "EUR"), Cost(50, 50, "USD")]);

        var diff = JsonNode.Parse((await Diff(json, json, "-o", "json", "--useUSD")).Output)!;

        diff["forecastedCosts"]!.AsArray().ShouldBeEmpty();
    }

    [Fact]
    public async Task DiffCsv_InDollars_AddsTheCurrencies()
    {
        var mixed = Input("accumulatedCost").Replace("\"ByLocation\":[]",
            "\"ByLocation\":[{\"Location\":\"EU\",\"Cost\":100,\"CostUsd\":110,\"Currency\":\"EUR\"},{\"Location\":\"EU\",\"Cost\":50,\"CostUsd\":50,\"Currency\":\"USD\"}]");

        (await Diff(mixed, mixed, "-o", "csv", "--useUSD", "--csv-culture", "en-US")).Output.ShouldContain("Location,EU,160.00000000,160.00000000,0.00000000,USD");
    }

    [Theory]
    [InlineData("console")]
    [InlineData("text")]
    [InlineData("markdown")]
    public async Task Diff_NamesTheCurrency_WhenAPeriodHasNoCosts(string output)
    {
        var (none, costs) = (Accumulated([]), Accumulated([Cost(100, 110, "EUR")]));

        foreach (var (source, target) in new[] { (none, costs), (costs, none) })
        {
            var result = await Diff(source, target, "-o", output);

            result.Output.ShouldContain("100.00 EUR");
            result.Output.ShouldNotContain("USD", Case.Sensitive);
        }
    }

    // ---- Costs without dollars ----

    [Theory]
    [InlineData(true, "EUR 100 0")]
    [InlineData(true, "EUR 100 110", "EUR 100 0")] // one of the rows
    [InlineData(true, "USD 100 0")]
    [InlineData(true, "EUR -100 0")]
    [InlineData(true, "EUR 100 110", "JPY 100 0")]
    [InlineData(false, "EUR 100 110", "EUR -5 0")] // a credit
    [InlineData(true, "EUR 100 110", "EUR 50 0", "EUR -60 0")] // the credit does not hide the costs
    [InlineData(false, "EUR 100 110", "EUR 0.004 0", "EUR 0.004 0")] // too small to show
    [InlineData(false, "EUR 100 110", "EUR 0.006 0", "EUR 0.006 0")] // each is too small
    [InlineData(true, "EUR 0.006 0", "EUR 0.006 0")] // no row has dollars
    [InlineData(false, "JPY 15000 100", "JPY 1 0")] // less than a cent
    [InlineData(false, "EUR 0.004 0")]
    [InlineData(false, "EUR 0 0")]
    [InlineData(true, "EUR 0 5", "EUR 1000 0")] // no exchange rate
    [InlineData(false, "EUR 0 5", "EUR 0.004 0")]
    public void MissingDollars_AreFound_WhenTheyWouldBeVisible(bool missing, params string[] rows)
    {
        var costs = rows.Select(r => r.Split(' ')).Select(r => new CostItem(default,
            double.Parse(r[1], System.Globalization.CultureInfo.InvariantCulture), int.Parse(r[2]), r[0])).ToList();

        if (missing)
            Should.Throw<InvalidOperationException>(() => UsdCosts.ThrowIfMissing(costs));
        else
            UsdCosts.ThrowIfMissing(costs);
    }

    [Fact]
    public async Task ServicesWithoutDollars_GiveAnError()
    {
        var valid = Accumulated([Cost(100, 110, "EUR")]);
        var missing = valid.Replace("\"ServiceName\":\"VM\",\"Cost\":100,\"CostUsd\":110", "\"ServiceName\":\"VM\",\"Cost\":100,\"CostUsd\":0");
        missing.ShouldNotBe(valid);

        await ShouldMissDollars(() => Run(missing, "accumulatedCost", "-o", "text", "--useUSD"));
        await ShouldMissDollars(() => Diff(valid, missing, "--useUSD"));
        await ShouldMissDollars(() => Diff(missing, valid, "--useUSD"));
        // Has no services
        (await Run(missing, "accumulatedCost", "-o", "csv", "--useUSD")).ExitCode.ShouldBe(0);
    }

    [Theory]
    [InlineData("service")]
    [InlineData("location")]
    [InlineData("resource group")]
    [InlineData("subscription")]
    public void EveryBreakdown_IsChecked(string breakdown)
    {
        static AccumulatedCostDetails Details(string name, CostNamedItem item)
        {
            CostNamedItem[] Rows(string list) => list == name ? [item] : [];
            return new(null, null, [new(default, 100, 110, "EUR")], [],
                Rows("service"), Rows("location"), Rows("resource group"), Rows("subscription"));
        }

        Should.Throw<InvalidOperationException>(() =>
            UsdCosts.ThrowIfMissing(Details(breakdown, new("a", 100, 0, "EUR"))));
        CommandHelpers.HasSeveralCurrencies(Details(breakdown, new("a", 50, 50, "USD")).AllRows()).ShouldBeTrue();
    }

    [Fact]
    public async Task DollarsAreChecked_BeforeTheRowsAreMerged()
    {
        await ShouldMissDollars(() => Run(Rows(Resource("vm-a", 100, 110, "EUR"), Resource("vm-a", 50, 0, "EUR")),
            "costByResource", "--exclude-meter-details", "-o", "json", "--useUSD"));

        const string daily = """
            [{"Date":"2024-01-01","Dimension":"ServiceName","Items":[
              {"Name":"VM","Cost":100,"Currency":"EUR","CostUsd":110,"Tags":{"a":"1"}},
              {"Name":"VM","Cost":100,"Currency":"EUR","CostUsd":0,"Tags":{"a":"2"}}]}]
            """;
        await ShouldMissDollars(() => Run(daily, "dailyCosts", "-o", "text", "--useUSD"));
        await ShouldMissDollars(() => Run(daily, "detectAnomalies", "-o", "text", "--useUSD"));
    }

    // ---- detectAnomalies ----

    [Fact]
    public async Task DetectAnomalies_ChecksTheDollarsOfAFileOnlyBeforeTheTagsAreAddedUp()
    {
        const string daily = """
            [{"Date":"2024-01-01","Dimension":"ServiceName","Items":[
              {"Name":"VM","Cost":100,"Currency":"EUR","CostUsd":110,"Tags":{"a":"1"}},
              {"Name":"VM","Cost":-99,"Currency":"EUR","CostUsd":-110,"Tags":{"a":"2"}},
              {"Name":"Disk","Cost":10,"Currency":"EUR","CostUsd":11,"Tags":{}}]}]
            """;

        (await Run(daily, "detectAnomalies", "-o", "json", "--useUSD")).ExitCode.ShouldBe(0);
    }

    [Theory]
    [InlineData("json", "\"Currency\": \"EUR\"")]
    [InlineData("text", "detected in EUR")]
    [InlineData("markdown", "detected in EUR")]
    [InlineData("csv", "detected in EUR")]
    [InlineData("console", ": 6.00 EUR")]
    public async Task DetectAnomalies_NamesTheCurrency(string output, string expected)
    {
        var days = Enumerable.Range(1, 7).Select(day => new
        {
            Date = $"2024-01-0{day}", Dimension = "ServiceName",
            Items = new[] { new { Name = "VM", Cost = 10 + day, Currency = "EUR", CostUsd = 10 }, new { Name = "VM", Cost = 50 - day, Currency = "USD", CostUsd = 50 - day } }
        });
        string[] args = ["detectAnomalies", "-o", output, "--recent-activity-days", "100000"];

        var mixed = await Run(JsonSerializer.Serialize(days), args);
        var single = await Run(JsonSerializer.Serialize(days).Replace("USD\"", "EUR\""), args);

        mixed.Output.ShouldContain(expected);
        // Together, the costs do not grow.
        single.Output.ShouldNotContain("EUR\"");
        single.Output.ShouldNotContain("detected in");
    }

    [Fact]
    public async Task DetectAnomalies_Csv_HasTheSameColumnsAsBefore()
    {
        var days = Enumerable.Range(1, 7).Select(day => new
        {
            Date = $"2024-01-0{day}", Dimension = "ServiceName", Items = new[] { new { Name = "VM", Cost = 10 + day, Currency = "EUR", CostUsd = 10 } }
        });

        var result = await Run(JsonSerializer.Serialize(days), "detectAnomalies", "-o", "csv", "--recent-activity-days", "100000");

        result.Output.Split('\n')[0].TrimEnd('\r').ShouldBe("Name,DetectionDate,Message,CostDifference,AnomalyType");
    }

    [Fact]
    public async Task DetectAnomalies_Csv_HasTheCurrency_WhenThereAreSeveral()
    {
        var days = Enumerable.Range(1, 7).Select(day => new
        {
            Date = $"2024-01-0{day}", Dimension = "ServiceName",
            Items = new[] { new { Name = "VM", Cost = 10 + day, Currency = "EUR", CostUsd = 10 }, new { Name = "VM", Cost = 20 + day, Currency = "USD", CostUsd = 10 } }
        });

        var lines = (await Run(JsonSerializer.Serialize(days), "detectAnomalies", "-o", "csv", "--recent-activity-days", "100000"))
            .Output.ReplaceLineEndings("\n").Trim().Split('\n');

        lines[0].ShouldBe("Name,DetectionDate,Message,CostDifference,AnomalyType,Currency");
        lines.Skip(1).Select(l => l.Split(',')[^1]).ShouldBe(["EUR", "USD"]);

        // Without a header, the days follow.
        (await Run(JsonSerializer.Serialize(days), "detectAnomalies", "-o", "csv", "--recent-activity-days", "100000", "--skipHeader"))
            .Output.ReplaceLineEndings("\n").Trim().Split('\n').Select(l => l.Split(',')[5]).ShouldBe(["EUR", "USD"]);
    }

    [Theory]
    [InlineData("console")]
    [InlineData("text")]
    [InlineData("markdown")]
    [InlineData("csv")]
    public async Task DetectAnomalies_WorksWithoutACurrency_NextToOthers(string output)
    {
        var days = Enumerable.Range(1, 7).Select(day => new
        {
            Date = $"2024-01-0{day}", Dimension = "ServiceName",
            Items = new[]
            {
                new { Name = "Unknown", Cost = 10 + day, Currency = (string?)null, CostUsd = 10 },
                new { Name = "VM", Cost = 50, Currency = (string?)"EUR", CostUsd = 10 }, new { Name = "Disk", Cost = 50, Currency = (string?)"USD", CostUsd = 10 }
            }
        });

        foreach (var chart in new[] { "bars", "sparkline" })
        {
            var result = await Run(JsonSerializer.Serialize(days), "detectAnomalies", "-o", output, "--chart", chart, "--recent-activity-days", "100000");

            result.ExitCode.ShouldBe(0);
            result.Output.ShouldContain("Unknown");
        }
    }

    [Theory]
    [InlineData(0, "EUR")]
    [InlineData(5, "")] // the currency of these costs is unknown
    public void CostsWithoutCurrency_OnlyGetOne_WhenTheyAreZero(double cost, string expected)
    {
        var date = new DateOnly(2024, 1, 1);

        new CostItem[] { new(date, cost, cost, ""), new(date.AddDays(1), 5, 6, "EUR") }.InCurrency("EUR")[0].Currency.ShouldBe(expected);
        new CostNamedItem[] { new("a", cost, cost, ""), new("b", 5, 6, "EUR") }.InCurrency("EUR")[0].Currency.ShouldBe(expected);
        new CostDailyItem[] { new(date, "a", cost, cost, "", null), new(date.AddDays(1), "a", 5, 6, "EUR", null) }.InCurrency("EUR")[0].Currency.ShouldBe(expected);
        var resource = new CostResourceItem(cost, cost, "a", "", "", "", "", "", "", "", "", [], "");
        new[] { resource, resource with { Cost = 5, ResourceId = "b", Currency = "EUR" } }.InCurrency("EUR")[0].Currency.ShouldBe(expected);
    }

    // ---- what-if ----

    [Fact]
    public async Task DevTest_HasATotalPerCurrency()
    {
        var text = await WhatIf(OutputFormat.Text);
        text.ShouldContain("  Current Cost: 300.00 EUR"); // the ID is in two cases
        text.ShouldContain("Total Current Cost: 300.00 EUR");
        text.ShouldContain("Total Current Cost: 50.00 USD");
        // 2 and 1 hours, with the price in the same currency
        text.ShouldContain("Total DevTest Cost: 20.00 EUR");
        text.ShouldContain("Total DevTest Cost: 20.00 USD");
        text.IndexOf("300.00 EUR", StringComparison.Ordinal).ShouldBeLessThan(text.IndexOf("50.00 USD", StringComparison.Ordinal));

        (await WhatIf(OutputFormat.Markdown)).ShouldContain("**Total Current Cost:** 50.00 USD");
        var console = await WhatIf(OutputFormat.Console);
        console.ShouldContain("Total current cost: 300.00 EUR");
        console.ShouldContain("Total current cost: 50.00 USD");
    }

    [Fact]
    public async Task Regions_HaveTheCostsPerCurrency()
    {
        var resources = JsonNode.Parse(await WhatIf(OutputFormat.Json, region: true))!.AsArray();

        resources.Select(r => r!["UsageDetails"]!["properties"]!).Select(p => (p["cost"]!.GetValue<double>(), p["billingCurrency"]!.ToString()))
            .ShouldBe([(300, "EUR"), (50, "USD")]);
        resources[0]!["UsageDetails"]!["id"]!.ToString().ShouldBe("/vm-a");
    }

    [Fact]
    public async Task Regions_HaveEachMeterOnItsOwn_WithTheSummedCosts()
    {
        // 1 + 2 EUR for the same meter with the ID in another case, and another size.
        UsageDetails[] usage = [Usage(1, "EUR"), Usage(2, "EUR", id: "/VM-A"), Usage(5, "EUR", meter: "m2")];

        var output = await WhatIf(OutputFormat.Console, region: true, usage);

        output.ShouldContain("Current cost: 3.00 EUR");
        output.ShouldContain("Current cost: 5.00 EUR");
        output.ShouldContain("Meter: D2s-m2");
        (await WhatIf(OutputFormat.Console, region: true, Usage(1, "EUR"))).ShouldNotContain("Meter:");
        (await WhatIf(OutputFormat.Json, region: true, usage)).ShouldContain("\"RetailPrice\": 30"); // the price of the other meter
    }

    [Fact]
    public async Task RegionsCsv_OnlyDescribesTheRows_WhenThatIsNeeded()
    {
        static string[] Lines(string csv) => csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();

        Lines(await WhatIf(OutputFormat.Csv, region: true, Usage(1, "EUR"), Usage(2, "EUR")))[0].ShouldEndWith(",westeurope");
        var currencies = Lines(await WhatIf(OutputFormat.Csv, region: true, Usage(1, "EUR", id: "/vm-b"), Usage(2, "USD")));
        currencies[0].ShouldEndWith(",westeurope,Meter,Currency");
        currencies[1].ShouldEndWith(",D2s,EUR");
        currencies[2].ShouldEndWith(",D2s,USD");
        Lines(await WhatIf(OutputFormat.Csv, region: true, Usage(1, "EUR"), Usage(2, "EUR", meter: "m2", id: "/VM-A")))[2].ShouldEndWith(",D2s-m2,EUR");
    }

    private static UsageDetails Usage(double cost, string currency, string id = "/vm-a", string meter = "m") => new()
    {
        name = "usage", properties = new UsageProperties
        {
            consumedService = "Microsoft.Compute", resourceId = id, resourceName = "vm-a", resourceGroup = "rg", meterId = meter,
            resourceLocation = "westeurope", product = "VM", cost = cost, quantity = 1, effectivePrice = cost, billingCurrency = currency,
            meterDetails = new MeterDetails { meterCategory = "Virtual Machines", meterName = meter == "m" ? "D2s" : $"D2s-{meter}", unitOfMeasure = "1 Hour" }
        }
    };

    private static async Task<string> WhatIf(OutputFormat output, bool region = false, params UsageDetails[] usage)
    {
        var costs = new Mock<ICostRetriever>();
        costs.Setup(c => c.RetrieveUsageDetails(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(usage.Length > 0 ? usage : [Usage(100, "EUR"), Usage(50, "USD"), Usage(200, "EUR", id: "/VM-A")]);
        var prices = new Mock<IPriceRetriever>();
        prices.Setup(p => p.GetAzurePricesAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync((string currency, string filter) =>
            [new PriceRecord { MeterId = filter.Contains("D2s-m2") ? "m2" : "m", ProductName = "VM", ArmRegionName = "westeurope", Location = "westeurope", RetailPrice = filter.Contains("D2s-m2") ? 30 : currency == "USD" ? 20 : 10, CurrencyCode = currency, UnitOfMeasure = "1 Hour" }]);
        var settings = new WhatIfSettings { Subscription = Guid.NewGuid(), Output = output, Quiet = true };

        var originalOut = Console.Out;
        using var writer = new StringWriter();
        Console.SetOut(writer);
        try
        {
            var console = await ConsoleCapture.Run(160, false, async () =>
            {
                System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
                if (region)
                    await new RegionWhatIfCommand(prices.Object, costs.Object).ExecuteAsync(null!, settings, default);
                else
                    await new DevTestWhatIfCommand(prices.Object, costs.Object).ExecuteAsync(null!, settings, default);
            });
            return writer + console;
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }

    // ---- Helpers ----

    private static async Task ShouldMissDollars(Func<Task> run) =>
        (await Should.ThrowAsync<InvalidOperationException>(run)).Message.ShouldContain("There are costs in EUR, but without the amounts in US dollars");

    /// <summary>The same day, service or resource with costs in two currencies.</summary>
    private static string Input(string command, double firstCost = 100) => command switch
    {
        "accumulatedCost" => Accumulated([Cost(firstCost, firstCost * 1.1, "EUR"), Cost(50, 50, "USD")], service: "USD"),
        "dailyCosts" => JsonSerializer.Serialize(new[]
        {
            new
            {
                Date = "2024-01-01", Dimension = "ServiceName",
                Items = new[]
                {
                    new { Name = "VM", Cost = firstCost, Currency = "EUR", CostUsd = firstCost * 1.1 },
                    new { Name = "VM", Cost = 50.0, Currency = "USD", CostUsd = 50.0 }
                }
            }
        }),
        _ => Rows(Resource("vm-a", firstCost, firstCost * 1.1, "EUR"), Resource("vm-a", 50, 50, "USD"))
    };

    private static string Accumulated(object[] costs, object[]? forecast = null, string service = "EUR") => JsonSerializer.Serialize(new
    {
        cost = costs, forecastedCosts = forecast ?? [], forecastHasCostUsd = true,
        byServiceNames = costs.Length == 0 ? [] : new[] { new { ServiceName = "VM", Cost = 100, CostUsd = 110, Currency = service } },
        ByLocation = Array.Empty<object>(), ByResourceGroup = Array.Empty<object>()
    });

    private static object Cost(double cost, double costUsd, string currency, string date = "2024-01-01") =>
        new { Date = date, Cost = cost, CostUsd = costUsd, Currency = currency };

    private static string Rows(params CostResourceItem[] rows) => JsonSerializer.Serialize(rows);

    private static CostResourceItem Resource(string name, double cost, double costUsd, string currency, Dictionary<string, string>? tags = null,
        string location = "West Europe") =>
        new(cost, costUsd, $"/subscriptions/x/resourceGroups/rg/providers/p/t/{name}", "t", location, "Usage", "rg", "Microsoft", "S", "T", "M",
            tags ?? new() { ["owner"] = "a" }, currency);

    private static Task<(int ExitCode, string Output, string Error)> Run(string json, params string[] args) =>
        CommandRunner.Run(NoAzure, [.. args, "--input", "-"], json);

    private static async Task<(int ExitCode, string Output, string Error)> Diff(string source, string target, params string[] options)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var (from, to) = (Path.Combine(folder.FullName, "from.json"), Path.Combine(folder.FullName, "to.json"));
            await File.WriteAllTextAsync(from, source);
            await File.WriteAllTextAsync(to, target);
            return await CommandRunner.Run(NoAzure, ["diff", "--compare-from", from, "--compare-to", to, .. options]);
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
