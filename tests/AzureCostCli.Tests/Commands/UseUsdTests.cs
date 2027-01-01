using System.Net;
using System.Text.Json;
using AzureCostCli.Commands;
using AzureCostCli.CostApi;
using AzureCostCli.Infrastructure;
using AzureCostCli.Tests.CostApi;
using Moq;
using Shouldly;
using Xunit;

namespace AzureCostCli.Tests.Commands;

/// <summary>Checks that --useUSD only uses amounts in dollars, also for costs in several currencies.</summary>
[Collection("ConsoleOutputTests")]
public class UseUsdTests
{
    private static readonly ICostRetriever NoAzure = new Mock<ICostRetriever>(MockBehavior.Strict).Object;

    private static readonly string[] Deviation =
        ["threshold", "forecast-deviation", "--percentage", "5", "--fail-on-threshold", "--from", "2024-01-01", "--to", "2024-01-31",
            "-s", FakeAzure.SubscriptionId.ToString(), "-o", "text"];

    // ---- Forecast from Azure ----

    [Theory]
    [InlineData("Cost,CostUSD,UsageDate,CostStatus,Currency", "[105.0, 115.5, 20240131, \"Forecast\", \"EUR\"]")]
    [InlineData("Currency,UsageDate,PreTaxCostUSD,PreTaxCost", "[\"EUR\", 20240131, 115.5, 105.0]")]
    public async Task Forecast_IsReadByColumnName(string columns, string row)
    {
        var azure = new FakeAzure((_, _) => Forecast(columns, row));

        var (items, lacksUsd) = await RetrieveForecast(azure);

        items.ShouldBe([new CostItem(new DateOnly(2024, 1, 31), 105, 115.5, "EUR")]);
        lacksUsd.ShouldBeFalse();
        var aggregation = JsonDocument.Parse(azure.Requests.Single().Body).RootElement.GetProperty("dataSet").GetProperty("aggregation");
        aggregation.EnumerateObject().Select(a => a.Value.GetProperty("name").GetString()).ShouldBe(["Cost", "CostUSD"]);
    }

    [Theory]
    [InlineData("Cost,UsageDate,CostStatus,Currency", "[105.0, 20240131, \"Forecast\", \"EUR\"]", true)]
    [InlineData("Cost,CostUSD,UsageDate,CostStatus,Currency", "[105.0, null, 20240131, \"Forecast\", \"EUR\"]", true)]
    [InlineData("Cost,CostUSD,UsageDate,CostStatus,Currency", "[105.0, 0, 20240131, \"Forecast\", \"EUR\"]", true)]
    [InlineData("Cost,UsageDate,CostStatus,Currency", "[105.0, 20240131, \"Forecast\", \"USD\"]", false)]
    [InlineData("Cost,CostUSD,UsageDate,CostStatus,Currency", "[105.0, 0, 20240131, \"Forecast\", \"USD\"]", false)]
    public async Task Forecast_WithoutDollars_NeverUsesTheBillingAmount(string columns, string row, bool expected)
    {
        var (items, lacksUsd) = await RetrieveForecast(new FakeAzure((_, _) => Forecast(columns, row)));

        lacksUsd.ShouldBe(expected);
        items.Single().Cost.ShouldBe(105);
        items.Single().CostUsd.ShouldBe(expected ? 0 : 105);
    }

    [Fact]
    public async Task Forecast_IsRequestedWithoutDollars_WhenAzureRefusesThem()
    {
        var azure = new FakeAzure((_, body) => body.Contains("CostUSD")
            ? FakeAzure.Error(HttpStatusCode.BadRequest, "BadRequest", "Example")
            : Forecast("Cost,UsageDate,CostStatus,Currency", "[105.0, 20240131, \"Forecast\", \"EUR\"]"));

        var (items, lacksUsd) = await RetrieveForecast(azure);

        items.Single().Cost.ShouldBe(105);
        lacksUsd.ShouldBeTrue();
        azure.Requests.Count.ShouldBe(2);
    }

    [Fact]
    public async Task ForecastDeviation_ComparesDollarsWithDollars()
    {
        var azure = Costs(Forecast("Cost,CostUSD,UsageDate,CostStatus,Currency", "[105.0, 115.5, 20240131, \"Forecast\", \"EUR\"]"));

        var result = await CommandRunner.Run(azure.CreateRetriever(), [.. Deviation, "--useUSD"]);

        result.ExitCode.ShouldBe(0);
        result.Output.ShouldContain("actual=115.50 USD, forecast=115.50 USD");
    }

    [Fact]
    public async Task ForecastDeviation_WithoutDollars_OnlyFailsWithUseUsd()
    {
        FakeAzure Azure() => Costs(Forecast("Cost,UsageDate,CostStatus,Currency", "[105.0, 20240131, \"Forecast\", \"EUR\"]"));

        var error = await Should.ThrowAsync<InvalidOperationException>(
            () => CommandRunner.Run(Azure().CreateRetriever(), [.. Deviation, "--useUSD"]));
        error.Message.ShouldContain("without amounts in US dollars");

        var result = await CommandRunner.Run(Azure().CreateRetriever(), Deviation);
        result.ExitCode.ShouldBe(0);
        result.Output.ShouldContain("actual=105.00 EUR, forecast=105.00 EUR");
    }

    // ---- Forecast from a file ----

    [Theory]
    // Earlier versions wrote the billing amount twice
    [InlineData("EUR", "100", null, false)]
    [InlineData("USD", "100", null, true)]
    [InlineData("EUR", "110", null, true)]
    // The same amount, but this time it is real
    [InlineData("EUR", "100", "true", true)]
    [InlineData("EUR", "null", "false", false)]
    [InlineData("USD", "100", "true", true)]
    public async Task ForecastInAFile_IsOnlyShownWithRealDollars(string currency, string costUsd, string? marker, bool shown)
    {
        var json = Accumulated($$"""[{"Date":"2024-01-02","Cost":100,"Currency":"{{currency}}","CostUsd":{{costUsd}}}]""",
            costs: EurCosts.Replace("EUR", currency), marker: marker);

        var result = await Run(json, "accumulatedCost", "-o", "markdown", "--useUSD");

        result.Output.Contains("done").ShouldBe(shown);
        result.Error.Contains("the forecast is left out").ShouldBe(!shown);

        var billing = await Run(json, "accumulatedCost", "-o", "markdown");
        billing.Output.ShouldContain("done");
        billing.Error.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("100", null, false)]
    [InlineData("100", "true", true)]
    [InlineData("110", null, true)]
    public async Task ForecastInJson_TellsWhetherItHasDollars(string costUsd, string? marker, bool hasDollars)
    {
        var json = Accumulated($$"""[{"Date":"2024-01-02","Cost":100,"Currency":"EUR","CostUsd":{{costUsd}}}]""", costs: EurCosts, marker: marker);

        // Twice, as the output is the input of the next run
        var first = await Run(json, "accumulatedCost", "-o", "json");
        var second = await Run(first.Output, "accumulatedCost", "-o", "json");

        second.Output.ShouldBe(first.Output);
        var root = JsonDocument.Parse(second.Output).RootElement;
        root.GetProperty("forecastHasCostUsd").GetBoolean().ShouldBe(hasDollars);
        var forecast = root.GetProperty("forecastedCosts")[0];
        forecast.GetProperty("Cost").GetDouble().ShouldBe(100);
        forecast.GetProperty("CostUsd").ValueKind.ShouldBe(hasDollars ? JsonValueKind.Number : JsonValueKind.Null);
    }

    // ---- Several currencies ----

    private const string Services = """
        [{"ServiceName":"VM","Cost":9000,"Currency":"JPY","CostUsd":60},
         {"ServiceName":"VM","Cost":200,"Currency":"EUR","CostUsd":220},
         {"ServiceName":"SQL","Cost":15000,"Currency":"JPY","CostUsd":100},
         {"ServiceName":"DNS","Cost":30,"Currency":"EUR","CostUsd":33}]
        """;

    [Theory]
    [InlineData("text", "VM: 280.00 USD")]
    [InlineData("markdown", "|VM|280.00 USD|")]
    [InlineData("console", "VM 280.00 USD")]
    public async Task AccumulatedCost_ShowsEachNameOnce(string output, string expected)
    {
        var result = await Run(Accumulated("[]", Services), "accumulatedCost", "-o", output, "--useUSD");

        result.Output.ShouldContain(expected);
        result.Output.ShouldNotContain("220.00 USD");
    }

    [Fact]
    public async Task AccumulatedCost_ShowsEachDayOnce()
    {
        var result = await Run(Accumulated("[]"), "accumulatedCost", "-o", "markdown", "--useUSD");

        result.Output.Split("section 01 Jan").Length.ShouldBe(2);
        result.Output.ShouldContain("USD 320.00");
    }

    [Fact]
    public async Task OthersCutoff_RanksByDollars()
    {
        var result = await Run(Accumulated("[]", Services), "accumulatedCost", "-o", "text", "--useUSD", "--others-cutoff", "2");

        result.Output.ShouldContain("VM: 280.00 USD");
        result.Output.ShouldContain("Others: 133.00 USD");
    }

    [Theory]
    [InlineData("text")]
    [InlineData("markdown")]
    [InlineData("console")]
    public async Task OthersCutoff_OfOne_ShowsOnlyOthers(string output)
    {
        var services = """[{"ServiceName":"VM","Cost":2,"Currency":"EUR","CostUsd":3},{"ServiceName":"SQL","Cost":1,"Currency":"EUR","CostUsd":2}]""";

        var result = await Run(Accumulated("[]", services, EurCosts), "accumulatedCost", "-o", output, "--others-cutoff", "1");

        result.ExitCode.ShouldBe(0);
        result.Output.ShouldContain("Others");
        result.Output.ShouldContain("3.00 EUR");
    }

    [Fact]
    public async Task Json_KeepsTheOriginalRows()
    {
        var result = await Run(Accumulated("[]", Services), "accumulatedCost", "-o", "json", "--useUSD");

        var services = JsonDocument.Parse(result.Output).RootElement.GetProperty("byServiceNames");
        services.EnumerateArray().Select(s => (s.GetProperty("Cost").GetDouble(), s.GetProperty("Currency").GetString()))
            .ShouldBe([(200, "EUR"), (15000, "JPY"), (9000, "JPY"), (30, "EUR")]);
    }

    private const string Daily = """
        [{"Date":"2024-01-01","Dimension":"ServiceName","Items":[{"Name":"VM","Cost":100,"Currency":"EUR","CostUsd":110}]},
         {"Date":"2024-01-02","Dimension":"ServiceName","Items":[{"Name":"VM","Cost":10,"Currency":"EUR","CostUsd":11},
            {"Name":"VM","Cost":15000,"Currency":"JPY","CostUsd":99}]}]
        """;

    [Theory]
    [InlineData("text", "VM: 110.00 (100.00%)")]
    [InlineData("markdown", "**VM**: `110.00` (_100.00%_)")]
    public async Task DailyCosts_ShowEachNameOncePerDay(string output, string expected)
    {
        var result = await Run(Daily, "dailyCosts", "-o", output, "--useUSD");

        result.Output.Split(expected).Length.ShouldBe(3);
    }

    [Fact]
    public async Task DetectAnomalies_ComparesDollars()
    {
        string[] args = ["detectAnomalies", "-o", "json", "--recent-activity-days", "100000"];

        // The costs in dollars are the same on both days
        (await Run(Daily, [.. args, "--useUSD"])).Output.Trim().ShouldBe("[]");

        var growth = Daily.Replace("\"CostUsd\":99", "\"CostUsd\":599");
        var anomaly = JsonDocument.Parse((await Run(growth, [.. args, "--useUSD"])).Output).RootElement.EnumerateArray().Single();
        anomaly.GetProperty("CostDifference").GetDouble().ShouldBe(500);
        anomaly.GetProperty("Data").EnumerateArray().ShouldAllBe(d => d.GetProperty("Currency").GetString() == "USD");
    }

    private static string Resources(string tagOfSecond = "prod") => $$"""
        [{{Resource("vm1", 9000, 60, "JPY", "prod")}},{{Resource("vm2", 100, 110, "EUR", tagOfSecond)}},{{Resource("vm2", 50, 50, "USD", tagOfSecond)}}]
        """;

    private static string Resource(string name, double cost, double costUsd, string currency, string tag) => $$$"""
        {"Cost":{{{cost}}},"CostUSD":{{{costUsd}}},"ResourceId":"/subscriptions/{{{FakeAzure.SubscriptionId}}}/resourceGroups/rg/providers/x/y/{{{name}}}",
        "ResourceType":"t","ResourceLocation":"West Europe","ChargeType":"Usage","ResourceGroupName":"rg","PublisherType":"Microsoft",
        "ServiceName":"S","ServiceTier":"T","Meter":"M","Tags":{"env":"{{{tag}}}"},"Currency":"{{{currency}}}"}
        """;

    [Theory]
    [InlineData("text")]
    [InlineData("markdown")]
    [InlineData("console")]
    public async Task CostByTag_SortsAndLabelsDollars(string output)
    {
        var result = await Run(Resources("test"), "costByTag", "--tag", "env", "-o", output, "--useUSD");

        result.Output.ShouldContain("160.00 USD");
        result.Output.ShouldContain("60.00 USD");
        result.Output.ShouldNotContain("JPY");
        result.Output.ShouldNotContain(" EUR", Case.Sensitive);
        if (output != "console") // does not sort the values
            result.Output.IndexOf("test", StringComparison.Ordinal).ShouldBeLessThan(result.Output.IndexOf("prod", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CostByTag_SortsTheResourcesByDollars()
    {
        var result = await Run(Resources(), "costByTag", "--tag", "env", "-o", "console", "--useUSD");

        result.Output.IndexOf("vm2", StringComparison.Ordinal).ShouldBeLessThan(result.Output.IndexOf("vm1", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("text")]
    [InlineData("markdown")]
    [InlineData("console")]
    public async Task CostByResource_ShowsEachMeterOnce(string output)
    {
        var result = await Run(Resources(), "costByResource", "-o", output, "--useUSD", "--fail-if-over", "1");

        result.Output.ShouldContain("160.00 USD");
        result.Output.ShouldNotContain("110.00");
        result.Error.Trim().ShouldBe("Cost threshold exceeded: 220.00 USD > 1.00 USD");
    }

    [Fact]
    public async Task ServiceSpike_ComparesTheWholeService()
    {
        var requests = 0;
        // The same costs in both periods, in a different order
        var azure = new FakeAzure((_, _) => requests++ == 0
            ? FakeAzure.Rows([[100.0, 110.0, "VM", "EUR"], [9000.0, 60.0, "VM", "JPY"]])
            : FakeAzure.Rows([[9000.0, 60.0, "VM", "JPY"], [100.0, 110.0, "VM", "EUR"]]));

        var result = await CommandRunner.Run(azure.CreateRetriever(), ["threshold", "service-spike", "--percentage", "20", "--fail-on-threshold",
            "--from", "2024-01-01", "--to", "2024-01-31", "-s", FakeAzure.SubscriptionId.ToString(), "-o", "text", "--useUSD"]);

        result.ExitCode.ShouldBe(0);
        result.Output.ShouldContain("+0.00 USD");
    }

    [Theory]
    [InlineData(0, 110)]
    [InlineData(110, 0)] // would look like a spike
    public async Task ServiceSpike_NeedsDollarsInBothPeriods(double current, double previous)
    {
        var requests = 0;
        var azure = new FakeAzure((_, _) => FakeAzure.Rows([[100.0, requests++ == 0 ? current : previous, "VM", "EUR"]]));

        await Should.ThrowAsync<InvalidOperationException>(() => CommandRunner.Run(azure.CreateRetriever(), ["threshold", "service-spike",
            "--percentage", "20", "--from", "2024-01-01", "--to", "2024-01-31", "-s", FakeAzure.SubscriptionId.ToString(), "-o", "text", "--useUSD"]));
    }

    // ---- diff ----

    [Fact]
    public async Task DiffJson_OfTheSameCosts_HasNoChanges()
    {
        var json = Accumulated("""[{"Date":"2024-01-02","Cost":5,"Currency":"EUR","CostUsd":6},{"Date":"2024-01-02","Cost":5,"Currency":"USD","CostUsd":5}]""", Services);

        var root = JsonDocument.Parse((await Diff(json, json)).Output).RootElement;

        foreach (var name in new[] { "cost", "forecastedCosts", "byServiceNames" })
            root.GetProperty(name).GetArrayLength().ShouldBe(0, name);
    }

    [Fact]
    public async Task DiffJson_BetweenCurrencies_IsInDollars()
    {
        var source = Accumulated("[]", costs: """[{"Date":"2024-01-01","Cost":100,"Currency":"EUR","CostUsd":110}]""");
        var target = Accumulated("[]", costs: """[{"Date":"2024-01-01","Cost":130,"Currency":"USD","CostUsd":130}]""");

        var cost = JsonDocument.Parse((await Diff(source, target)).Output).RootElement.GetProperty("cost").EnumerateArray().Single();

        cost.GetProperty("Cost").GetDouble().ShouldBe(20);
        cost.GetProperty("CostUsd").GetDouble().ShouldBe(20);
        cost.GetProperty("Currency").GetString().ShouldBe("USD");
    }

    [Fact]
    public async Task DiffJson_TellsWhenTheForecastIsLeftOut()
    {
        var json = Accumulated("""[{"Date":"2024-01-02","Cost":5,"Currency":"EUR","CostUsd":5}]""");

        (await Diff(json, json)).Error.ShouldContain("the forecast is left out");
    }

    // ---- Costs without dollars ----

    [Theory]
    [InlineData("accumulatedCost")]
    [InlineData("dailyCosts")]
    [InlineData("detectAnomalies")]
    [InlineData("costByResource")]
    [InlineData("costByTag", "--tag", "env")]
    [InlineData("allocationCoverage", "--tag", "env")]
    public async Task CostsWithoutDollars_GiveAnError(params string[] command)
    {
        var json = command[0] switch
        {
            "accumulatedCost" => Accumulated("[]", costs: """[{"Date":"2024-01-01","Cost":100,"Currency":"EUR","CostUsd":0}]"""),
            "dailyCosts" or "detectAnomalies" => Daily.Replace("\"CostUsd\":99", "\"CostUsd\":0"),
            _ => $"[{Resource("vm1", 9000, 0, "JPY", "prod")}]"
        };

        var error = await Should.ThrowAsync<InvalidOperationException>(() => Run(json, [.. command, "-o", "json", "--useUSD"]));
        error.Message.ShouldContain("without the amounts in US dollars");
        ErrorMessages.Describe(error).ShouldContain("--useUSD");

        (await Run(json, [.. command, "-o", "json"])).ExitCode.ShouldBe(0);
    }

    [Theory]
    [InlineData("daily-change")]
    [InlineData("weekly-average")]
    [InlineData("service-spike")]
    [InlineData("forecast-deviation")]
    public async Task Thresholds_DoNotPass_ForCostsWithoutDollars(string threshold)
    {
        var azure = new FakeAzure((_, body) => body.Contains("grouping")
            ? FakeAzure.Rows([[100.0, 0.0, "VM", "EUR"]])
            : FakeAzure.Rows([[100.0, 0.0, 20240101, "EUR"]]));

        var error = await Should.ThrowAsync<InvalidOperationException>(() => CommandRunner.Run(azure.CreateRetriever(),
            ["threshold", threshold, "--fixed-amount", "1", "-s", FakeAzure.SubscriptionId.ToString(), "--useUSD"]));

        error.Message.ShouldContain("There are costs in EUR, but without the amounts in US dollars");
    }

    // ---- Helpers ----

    private const string EurCosts = """[{"Date":"2024-01-01","Cost":200,"Currency":"EUR","CostUsd":220}]""";

    private static string Accumulated(string forecast, string services = "[]", string? costs = null, string? marker = null) => $$"""
        {"cost":{{costs ?? """
            [{"Date":"2024-01-01","Cost":200,"Currency":"EUR","CostUsd":220},{"Date":"2024-01-01","Cost":100,"Currency":"USD","CostUsd":100}]
            """}},
         "forecastedCosts":{{forecast}},{{(marker == null ? "" : $"\"forecastHasCostUsd\":{marker},")}}
         "byServiceNames":{{services}},"ByLocation":[],"ByResourceGroup":[]}
        """;

    private static Task<(int ExitCode, string Output, string Error)> Run(string json, params string[] args) =>
        CommandRunner.Run(NoAzure, [.. args, "--input", "-"], json);

    private static async Task<(int ExitCode, string Output, string Error)> Diff(string source, string target)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var (from, to) = (Path.Combine(folder.FullName, "from.json"), Path.Combine(folder.FullName, "to.json"));
            await File.WriteAllTextAsync(from, source);
            await File.WriteAllTextAsync(to, target);
            return await CommandRunner.Run(NoAzure, ["diff", "--compare-from", from, "--compare-to", to, "-o", "json", "--useUSD"]);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    private static async Task<(List<CostItem> Items, bool LacksUsd)> RetrieveForecast(FakeAzure azure)
    {
        var retriever = azure.CreateRetriever();
        var items = await retriever.RetrieveForecastedCosts(false, Scope.Subscription(FakeAzure.SubscriptionId), [],
            MetricType.ActualCost, TimeframeType.Custom, new DateOnly(2024, 1, 1), new DateOnly(2024, 1, 31));
        retriever.ForecastError.ShouldBeNull();
        return (items.ToList(), retriever.ForecastLacksUsd);
    }

    private static FakeAzure Costs(HttpResponseMessage forecast) => new((path, _) =>
        path.Contains("/forecast") ? forecast : FakeAzure.Rows([[105.0, 115.5, 20240101, "EUR"]]));

    private static HttpResponseMessage Forecast(string columns, string row)
    {
        var names = string.Join(",", columns.Split(',').Select(name => $"{{\"name\":\"{name}\"}}"));
        return FakeAzure.Json($"{{\"properties\":{{\"columns\":[{names}],\"rows\":[{row}]}}}}");
    }
}
