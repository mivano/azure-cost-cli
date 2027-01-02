using System.Globalization;
using AzureCostCli.Commands;
using AzureCostCli.CostApi;
using AzureCostCli.Tests.CostApi;
using Moq;
using Shouldly;
using Xunit;

namespace AzureCostCli.Tests.Commands;

/// <summary>Checks that amounts in different currencies are never added, as a check on that total would be wrong.</summary>
[Collection("ConsoleOutputTests")]
public class MixedCurrencyTests
{
    private const string Message =
        "The costs are in different currencies (EUR, USD) and cannot be added. Use --useUSD to show them in US dollars.";

    private static readonly ICostRetriever NoAzure = new Mock<ICostRetriever>(MockBehavior.Strict).Object;

    // ---- Which rows count ----

    [Theory]
    [InlineData("EUR", "EUR 1 1", "eur 1 1")]
    [InlineData("EUR", " 1 1", "EUR 1 1")]
    [InlineData("EUR", "USD 0 0", "EUR 1 1")]
    [InlineData("EUR", "EUR 0 0", "USD 0 0")]
    [InlineData("USD")]
    public void Total_HasOneCurrency(string expected, params string[] costs) =>
        CommandHelpers.GetCurrencyOfTotal(Items(costs), useUsd: false).ShouldBe(expected);

    [Theory]
    [InlineData("USD 1 1", "EUR 1 1")]
    [InlineData("EUR 1 1", "USD -1 -1")]
    [InlineData("EUR 1 1", "USD 0 1")]
    public void Total_OfSeveralCurrencies_IsRefused(params string[] costs)
    {
        Should.Throw<InvalidOperationException>(() => CommandHelpers.GetCurrencyOfTotal(Items(costs), useUsd: false))
            .Message.ShouldBe(Message);
        CommandHelpers.GetCurrencyOfTotal(Items(costs), useUsd: true).ShouldBe("USD");
    }

    // ---- Thresholds ----

    [Theory]
    [InlineData("daily-change")]
    [InlineData("weekly-average")]
    [InlineData("service-spike")]
    [InlineData("forecast-deviation")]
    public async Task Thresholds_AreNotChecked(string threshold)
    {
        var azure = new FakeAzure((path, body) => path.Contains("/forecast") ? Forecast("EUR")
            : body.Contains("grouping")
            ? FakeAzure.Rows([[100.0, 110.0, "VM", "EUR"], [100.0, 100.0, "Storage", "USD"]])
            : FakeAzure.Rows([[100.0, 110.0, 20240101, "EUR"], [100.0, 100.0, 20240101, "USD"]]));

        await ShouldBeRefused(azure, "threshold", threshold, "--quiet");
    }

    [Fact]
    public async Task ServiceSpike_AlsoLooksAtThePreviousPeriod()
    {
        var azure = new FakeAzure((_, body) =>
            FakeAzure.Rows([[100.0, 100.0, "VM", body.Contains("2024-01-31") ? "USD" : "EUR"]]));

        await ShouldBeRefused(azure, "threshold", "service-spike", "--from", "2024-01-01", "--to", "2024-01-31");
    }

    [Fact]
    public async Task ForecastDeviation_AlsoLooksAtTheForecast()
    {
        var azure = new FakeAzure((path, _) => path.Contains("/forecast") ? Forecast("USD") : FakeAzure.Rows([[100.0, 110.0, 20240101, "EUR"]]));

        await ShouldBeRefused(azure, "threshold", "forecast-deviation", "--from", "2024-01-01", "--to", "2024-01-31");
    }

    // ---- Coverage, diff and --fail-if-over ----

    [Theory]
    [InlineData("console")]
    [InlineData("json")]
    [InlineData("csv")]
    public async Task AllocationCoverage_IsNotCalculated(string output)
    {
        string[] args = ["allocationCoverage", "--tag", "owner", "--input", "-", "-o", output, "--quiet"];

        (await Should.ThrowAsync<InvalidOperationException>(() => CommandRunner.Run(NoAzure, args, Resources)))
            .Message.ShouldBe(Message);
        (await CommandRunner.Run(NoAzure, [.. args, "--useUSD"], Resources)).ExitCode.ShouldBe(0);
    }

    [Theory]
    [InlineData("json", "USD", "EUR", true)]
    [InlineData("text", "USD", "EUR", false)] // only the JSON output compares the forecasts
    [InlineData("text", "EUR", "USD", true)]
    [InlineData("text", "EUR", "EUR", false)]
    public async Task Diff_LooksAtAllCostsThatItCompares(string output, string forecast, string service, bool refused)
    {
        await InFolder(async folder =>
        {
            var (from, to) = (Path.Combine(folder, "from.json"), Path.Combine(folder, "to.json"));
            await File.WriteAllTextAsync(from, Accumulated("EUR", "EUR"));
            await File.WriteAllTextAsync(to, Accumulated("EUR", forecast, service: service));
            var run = () => CommandRunner.Run(NoAzure, ["diff", "--compare-from", from, "--compare-to", to, "-o", output]);

            if (refused)
                (await Should.ThrowAsync<InvalidOperationException>(run)).Message.ShouldBe(Message);
            else
                (await run()).ExitCode.ShouldBe(0);
        });
    }

    [Theory]
    [InlineData("accumulatedCost")]
    [InlineData("dailyCosts")]
    [InlineData("costByResource")]
    [InlineData("costByTag", "--tag", "owner")]
    public async Task FailIfOver_WritesTheOutput_AndThenFails(params string[] command)
    {
        await InFolder(async folder =>
        {
            var input = Path.Combine(folder, "costs.json");
            await File.WriteAllTextAsync(input, command[0] switch
            {
                "accumulatedCost" => Accumulated("EUR", "EUR", "USD"),
                "dailyCosts" => Daily,
                _ => Resources
            });
            string[] args = [.. command, "--input", input, "-o", "csv", "--quiet"];

            var expected = await CommandRunner.RunProgram(args);
            // The amount is higher than every sum, so that only the currencies can be the reason.
            var mixed = await CommandRunner.RunProgram([.. args, "--fail-if-over", "1000"]);
            var usd = await CommandRunner.RunProgram([.. args, "--fail-if-over", "1000", "--useUSD"]);

            expected.ExitCode.ShouldBe(0);
            expected.Output.ShouldContain("EUR", Case.Sensitive);
            expected.Output.ShouldContain("USD", Case.Sensitive);
            mixed.ExitCode.ShouldBeOneOf(-1, 255);
            mixed.Error.ShouldContain("Error: " + Message);
            mixed.Output.ShouldBe(expected.Output);
            usd.ExitCode.ShouldBe(0);
        });
    }

    [Fact]
    public async Task FailIfOver_IgnoresCostsThatAreNotShown()
    {
        // The costs in dollars have no tag
        var result = await CommandRunner.Run(NoAzure,
            ["costByTag", "--tag", "owner", "--include-untagged", "false", "--input", "-", "-o", "csv", "--fail-if-over", "50"],
            $"[{Resource("vm-a", "EUR", "\"owner\":\"a\"")},{Resource("vm-b", "USD", "")}]");

        result.ExitCode.ShouldBe(1);
        result.Error.ShouldContain("100.00 EUR > 50.00 EUR");
    }

    // ---- Helpers ----

    private static async Task ShouldBeRefused(FakeAzure azure, params string[] command)
    {
        string[] args = [.. command, "--fixed-amount", "1000", "--fail-on-threshold", "-s", FakeAzure.SubscriptionId.ToString()];

        (await Should.ThrowAsync<InvalidOperationException>(() => CommandRunner.Run(azure.CreateRetriever(), args)))
            .Message.ShouldBe(Message);
        (await CommandRunner.Run(azure.CreateRetriever(), [.. args, "--useUSD"])).ExitCode.ShouldBe(0);
    }

    private static HttpResponseMessage Forecast(string currency) => FakeAzure.Json($$"""
        {"properties":{"columns":[{"name":"Cost"},{"name":"CostUSD"},{"name":"UsageDate"},{"name":"Currency"}],
         "rows":[[100.0,110.0,20240131,"{{currency}}"]]} }
        """);

    /// <summary>Each row is "currency cost costUsd".</summary>
    private static List<CostItem> Items(string[] rows) => rows.Select(r => r.Split(' '))
        .Select(r => new CostItem(new DateOnly(2024, 1, 1), int.Parse(r[1], CultureInfo.InvariantCulture), int.Parse(r[2], CultureInfo.InvariantCulture), r[0])).ToList();

    private static string Accumulated(string currency, string forecastCurrency, string? secondCurrency = null, string service = "EUR") => $$"""
        {"cost":[{{Cost("2024-01-01", currency)}},{{Cost("2024-01-02", secondCurrency ?? currency)}}],
         "forecastedCosts":[{{Cost("2024-01-03", forecastCurrency)}}],"forecastHasCostUsd":true,
         "byServiceNames":[{"ServiceName":"VM","Cost":100,"Currency":"{{service}}","CostUsd":110}],"ByLocation":[],"ByResourceGroup":[]}
        """;

    private static string Cost(string date, string currency) =>
        $$"""{"Date":"{{date}}","Cost":100,"Currency":"{{currency}}","CostUsd":110}""";

    private const string Daily = """
        [{"Date":"2024-01-01","Dimension":"ServiceName","Items":[
          {"Name":"VM","Cost":100,"Currency":"EUR","CostUsd":110},{"Name":"VM","Cost":100,"Currency":"USD","CostUsd":100}]}]
        """;

    private static readonly string Resources =
        $"[{Resource("vm-a", "EUR", "\"owner\":\"a\"")},{Resource("vm-b", "USD", "\"owner\":\"b\"")}]";

    private static string Resource(string name, string currency, string tags) => $$"""
        {"Cost":100,"CostUSD":110,"ResourceId":"/subscriptions/x/{{name}}","ResourceType":"vm","ResourceLocation":"EU West",
         "ChargeType":"Usage","ResourceGroupName":"rg-a","PublisherType":"Microsoft","ServiceName":"VM","ServiceTier":"D",
         "Meter":"D2","Tags":{ {{tags}} },"Currency":"{{currency}}"}
        """;

    private static async Task InFolder(Func<string, Task> test)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            await test(folder.FullName);
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
