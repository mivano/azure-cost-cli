using System.Text.Json.Nodes;
using AzureCostCli.Commands;
using AzureCostCli.Commands.Regions;
using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using AzureCostCli.Tests.OutputFormatters;
using Moq;
using Shouldly;
using Spectre.Console.Cli;
using Xunit;

namespace AzureCostCli.Tests.Commands;

/// <summary>Checks that --fail-if-over and the threshold commands look at the right amounts, and never pass without a check.</summary>
[Collection("ConsoleOutputTests")]
public class CostGateTests
{
    private const string Subscription = "00000000-0000-0000-0000-000000000001";

    private static async Task<(int ExitCode, string Output)> Run(Mock<ICostRetriever> retriever, string command)
    {
        var result = await CommandRunner.Run(retriever.Object, [.. command.Split(' '), "-s", Subscription, "--quiet"]);
        return (result.ExitCode, result.Output);
    }

    private static async Task<(int ExitCode, double Actual, double Threshold)> Check(Mock<ICostRetriever> retriever, string command)
    {
        var (exitCode, output) = await Run(retriever, $"threshold {command} --fail-on-threshold -o json");
        var json = JsonNode.Parse(output)!;
        json["IsThresholdExceeded"]!.GetValue<bool>().ShouldBe(exitCode == 1);
        return (exitCode, Math.Round(json["ActualValue"]!.GetValue<double>(), 6), json["ThresholdValue"]!.GetValue<double>());
    }

    /// <summary>Costs on the first and on the last day of the requested period, so the tests do not depend on the date.</summary>
    private static Mock<ICostRetriever> Days(double first, double last, double usdRate = 1)
    {
        var retriever = new Mock<ICostRetriever> { DefaultValue = DefaultValue.Empty };
        retriever.Setup(r => r.RetrieveCosts(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
                It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync((bool _, Scope _, string[] _, MetricType _, TimeframeType _, DateOnly from, DateOnly to) =>
                [new CostItem(from, first, first * usdRate, "EUR"), new CostItem(to, last, last * usdRate, "EUR")]);
        return retriever;
    }

    private static CostNamedItem Service(string name, double cost, double usdRate = 1, string currency = "EUR") =>
        new(name, cost, cost * usdRate, currency);

    private const string SpikePeriod = "service-spike --from 2026-11-01 --to 2026-11-30";

    private static Mock<ICostRetriever> Services(List<CostNamedItem> previous, List<CostNamedItem> current)
    {
        var retriever = new Mock<ICostRetriever>();
        retriever.Setup(r => r.RetrieveCostByServiceName(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
                It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync((bool _, Scope _, string[] _, MetricType _, TimeframeType _, DateOnly from, DateOnly _) =>
                from == new DateOnly(2026, 11, 1) ? current : previous);
        return retriever;
    }

    // ---- The percentage ----

    [Theory]
    [InlineData(100, 150, 50)]
    [InlineData(100, 50, -50)]
    [InlineData(-50, 100, 300)] // From a credit to costs is an increase.
    [InlineData(-100, -50, 50)] // A smaller credit too.
    [InlineData(-50, -100, -100)]
    [InlineData(-50, 0, 100)]
    [InlineData(0, 10, 100)]
    [InlineData(0, 0, 0)]
    [InlineData(0, -10, 0)]
    public async Task Percentage_HasTheSignOfTheChange(double before, double after, double expected)
    {
        var exitCode = expected > 20 ? 1 : 0;

        (await Check(Days(before, after), "daily-change --percentage 20")).ShouldBe((exitCode, expected, 20));
        (await Check(Services([Service("VM", before)], [Service("VM", after)]), $"{SpikePeriod} --percentage 20"))
            .ShouldBe((exitCode, expected, 20));

        var forecast = Days(after, 0);
        forecast.Setup(r => r.RetrieveForecastedCosts(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
                It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync([new CostItem(new DateOnly(2026, 11, 1), before, before, "EUR")]);
        (await Check(forecast, "forecast-deviation --percentage 20")).ShouldBe((exitCode, expected, 20));
    }

    // ---- The values in the output ----

    // From 50 to 75 is +25 and +50%.
    [Theory]
    [InlineData("--percentage 80 --fixed-amount 20", 1, 25, 20)] // Only the amount triggers.
    [InlineData("--percentage 20 --fixed-amount 80", 1, 50, 20)] // Only the percentage.
    [InlineData("--percentage 40 --fixed-amount 20", 1, 50, 40)] // Both
    [InlineData("--percentage 80 --fixed-amount 90", 0, 50, 80)] // None
    [InlineData("--fixed-amount 20", 1, 25, 20)]
    [InlineData("--fixed-amount 90", 0, 25, 90)]
    public async Task Output_HasTheValuesThatTriggered(string limits, int exitCode, double actual, double threshold)
    {
        var expected = (exitCode, actual, threshold);

        (await Check(Days(50, 75), $"daily-change {limits}")).ShouldBe(expected);
        (await Check(Services([Service("VM", 50)], [Service("VM", 75)]), $"{SpikePeriod} {limits}")).ShouldBe(expected);

        var forecast = Days(75, 0);
        forecast.Setup(r => r.RetrieveForecastedCosts(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
                It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync([new CostItem(new DateOnly(2026, 11, 1), 50, 50, "EUR")]);
        (await Check(forecast, $"forecast-deviation {limits}")).ShouldBe(expected);
    }

    // ---- service-spike ----

    [Fact]
    public async Task ServiceSpike_AddsUpTheRowsOfAService()
    {
        // A row without costs in another currency does not count as a second currency.
        List<CostNamedItem> previous = [Service("VM", 0, currency: "USD"), Service("VM", 60), Service("VM", 40)];
        List<CostNamedItem> current = [Service("VM", 50), Service("VM", 55), Service("VM", 0, currency: "USD")];

        (await Check(Services(previous, current), $"{SpikePeriod} --percentage 20")).ShouldBe((0, 5, 20));
        // Each row is below the limit, but the service is not.
        (await Check(Services([], [Service("VM", 50), Service("VM", 55)]), $"{SpikePeriod} --fixed-amount 100")).ShouldBe((1, 105, 100));
    }

    [Theory]
    [InlineData(-50, 1, 100)] // Without the credit, the costs went up.
    [InlineData(50, 0, -100)]
    public async Task ServiceSpike_AlsoChecksServicesThatAreGone(double previous, int exitCode, double actual)
    {
        (await Check(Services([Service("VM", previous)], []), $"{SpikePeriod} --percentage 20")).ShouldBe((exitCode, actual, 20));
        (await Check(Services([Service("VM", previous), Service("Storage", 10)], [Service("Storage", 10)]), $"{SpikePeriod} --percentage 20"))
            .ExitCode.ShouldBe(exitCode);
    }

    // ---- forecast-deviation ----

    /// <summary>A mock with the given total, and a forecast that failed, is empty, or has no amounts in dollars.</summary>
    private static Mock<ICostRetriever> Forecast(double actual, string forecast, double forecastCost = 0)
    {
        var retriever = Days(actual, 0);
        retriever.Setup(r => r.ForecastError).Returns(forecast == "failed" ? new HttpRequestException("No access") : null);
        retriever.Setup(r => r.ForecastLacksUsd).Returns(forecast == "no dollars");
        retriever.Setup(r => r.RetrieveForecastedCosts(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
                It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(forecast == "no dollars" ? [new CostItem(new DateOnly(2026, 11, 1), forecastCost, 0, "EUR")] : []);
        return retriever;
    }

    [Theory]
    [InlineData(50, "failed")]
    [InlineData(-50, "failed")]
    [InlineData(-50, "empty")]
    [InlineData(-50, "no dollars", -100)]
    [InlineData(0, "no dollars", -100)]
    public async Task ForecastDeviation_WithoutTheForecast_IsNotChecked(double actual, string forecast, double forecastCost = 0) =>
        (await Should.ThrowAsync<InvalidOperationException>(() =>
            Run(Forecast(actual, forecast, forecastCost), "threshold forecast-deviation --percentage 20 --useUSD")))
        .Message.ShouldStartWith("Cannot check the forecast deviation");

    [Fact]
    public async Task ForecastDeviation_OfCostsAndCreditsThatAddUpToZero_NeedsTheForecast()
    {
        var retriever = Days(50, -50);
        retriever.Setup(r => r.ForecastError).Returns(new HttpRequestException("No access"));

        await Should.ThrowAsync<InvalidOperationException>(() => Run(retriever, "threshold forecast-deviation --percentage 20"));
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("empty")]
    [InlineData("no dollars", 100)]
    public async Task ForecastDeviation_WithoutCosts_Passes(string forecast, double forecastCost = 0) =>
        (await Run(Forecast(0, forecast, forecastCost), "threshold forecast-deviation --percentage 20 --useUSD --fail-on-threshold")).ExitCode.ShouldBe(0);

    // ---- The unit ----

    [Theory]
    [InlineData("daily-change --percentage 80 --fixed-amount 20", "EUR")]
    [InlineData("daily-change --percentage 20 --fixed-amount 80", "%")]
    [InlineData("daily-change --fixed-amount 20 --useUSD", "USD")]
    [InlineData("weekly-average --fixed-amount 20", "EUR")]
    public async Task Json_HasTheUnitOfTheValues(string command, string unit) =>
        JsonNode.Parse((await Run(Days(50, 75), $"threshold {command} -o json")).Output)!["Unit"].ShouldNotBeNull().GetValue<string>().ShouldBe(unit);

    // ---- US dollars ----

    [Theory]
    [InlineData("daily-change --fixed-amount 15", 0, 10)]
    [InlineData("daily-change --fixed-amount 15 --useUSD", 1, 20)]
    [InlineData("weekly-average --fixed-amount 15", 0, 10)]
    [InlineData("weekly-average --fixed-amount 15 --useUSD", 1, 20)]
    public async Task Thresholds_WithUseUsd_CheckTheDollars(string command, int exitCode, double actual) =>
        (await Check(command.StartsWith("daily") ? Days(10, 20, usdRate: 2) : Days(30, 40, usdRate: 2), command)).ShouldBe((exitCode, actual, 15));

    [Theory]
    [InlineData("", 0, 10)]
    [InlineData(" --useUSD", 1, 20)]
    public async Task ServiceSpike_WithUseUsd_ChecksTheDollars(string option, int exitCode, double actual) =>
        (await Check(Services([Service("VM", 10, usdRate: 2)], [Service("VM", 20, usdRate: 2)]), $"{SpikePeriod} --fixed-amount 15{option}"))
            .ShouldBe((exitCode, actual, 15));

    [Fact]
    public async Task WeeklyAverage_DividesBySevenDays_AlsoWithoutCostsOnSomeDays() =>
        (await Check(Days(30, 40), "weekly-average --fixed-amount 15")).ShouldBe((0, 10, 15));

    [Theory]
    [InlineData("accumulatedCost")]
    [InlineData("dailyCosts")]
    [InlineData("costByResource")]
    [InlineData("costByTag --tag owner")]
    public async Task FailIfOver_WithUseUsd_ChecksTheDollars(string command)
    {
        (await Run(AllCosts(), $"{command} -o json --fail-if-over 15")).ExitCode.ShouldBe(0);
        (await Run(AllCosts(), $"{command} -o json --fail-if-over 15 --useUSD")).ExitCode.ShouldBe(1);
    }

    [Theory]
    [InlineData("json")]
    [InlineData("text")]
    public async Task FailIfOver_WithTop_ChecksAllResources(string format)
    {
        (await Run(AllCosts(), $"costByResource --top 1 -o {format} --fail-if-over 9")).ExitCode.ShouldBe(1);
        (await Run(AllCosts(), $"costByResource --top 1 -o {format} --fail-if-over 10")).ExitCode.ShouldBe(0);
    }

    /// <summary>10 EUR, which is 20 USD, in two rows.</summary>
    private static Mock<ICostRetriever> AllCosts()
    {
        var day = new DateOnly(2026, 11, 1);
        var retriever = new Mock<ICostRetriever> { DefaultValue = DefaultValue.Empty };
        retriever.Setup(r => r.RetrieveSubscription(It.IsAny<bool>(), It.IsAny<Guid>())).ReturnsAsync(
            new Subscription("id", "", [], Subscription, "tenant", "Test", "Enabled", new SubscriptionPolicies("", "", "")));
        retriever.Setup(r => r.RetrieveCosts(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
            It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync([new CostItem(day, 6, 12, "EUR"), new CostItem(day.AddDays(1), 4, 8, "EUR")]);
        retriever.Setup(r => r.RetrieveDailyCost(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
            It.IsAny<string>(), It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<bool>()))
            .ReturnsAsync([new CostDailyItem(day, "a", 6, 12, "EUR", null), new CostDailyItem(day, "b", 4, 8, "EUR", null)]);

        CostResourceItem Resource(string name, double cost) => new(cost, cost * 2, $"/subscriptions/x/resourceGroups/rg/providers/p/t/{name}",
            "type", "EU West", "Usage", "rg", "Microsoft", "svc", "tier", "meter", new() { ["owner"] = name }, "EUR");
        List<CostResourceItem> resources = [Resource("a", 6), Resource("b", 4)];
        retriever.Setup(r => r.RetrieveCostForResources(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
            It.IsAny<bool>(), It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>())).ReturnsAsync(resources);
        retriever.Setup(r => r.RetrieveCostRowsForTags(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
            It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>())).ReturnsAsync(resources);
        return retriever;
    }

    // ---- Limits that cannot be checked ----

    [Theory]
    [InlineData("accumulatedCost", "--fail-if-over", "NaN")]
    [InlineData("dailyCosts", "--fail-if-over", "1e999")]
    [InlineData("costByResource", "--fail-if-over", "Infinity")]
    [InlineData("costByTag --tag a", "--fail-if-over", "-Infinity")]
    [InlineData("threshold daily-change", "--percentage", "NaN")]
    [InlineData("threshold service-spike", "--fixed-amount", "NaN")]
    [InlineData("threshold forecast-deviation --percentage 5", "--fixed-amount", "Infinity")]
    [InlineData("threshold weekly-average", "--fixed-amount", "NaN")]
    [InlineData("detectAnomalies", "--significant-change", "NaN")]
    [InlineData("detectAnomalies", "--threshold-cost", "NaN")]
    public async Task LimitThatIsNotANumber_IsRefused(string command, string option, string value)
    {
        var exception = await Should.ThrowAsync<CommandRuntimeException>(
            () => Run(new Mock<ICostRetriever>(MockBehavior.Strict), $"{command} {option}={value}"));

        exception.Message.ShouldContain($" is not a valid value for {option}. Use a number.");
    }

    // ---- No costs ----

    private const string Diff = "diff --source-from 2026-10-01 --source-to 2026-10-31 --from 2026-11-01 --to 2026-11-30";

    public static TheoryData<string> CommandsAndFormats()
    {
        string[] commands =
        [
            "accumulatedCost", "dailyCosts", "costByResource", "costByResource --exclude-meter-details", "costByTag --tag a",
            "allocationCoverage --tag a", "detectAnomalies", "budgets", "what-if region", "what-if devtest",
            Diff, "threshold daily-change --percentage 5", "threshold weekly-average --fixed-amount 5",
            "threshold service-spike --percentage 5", "threshold forecast-deviation --percentage 5"
        ];
        string[] charts =
        [
            "accumulatedCost --chart treemap", "accumulatedCost --chart cumulative", "dailyCosts --chart calendar", "dailyCosts --chart heatmap",
            "dailyCosts --chart sparkline", "costByResource --chart treemap", "costByResource --chart pareto", "detectAnomalies --chart sparkline",
            "budgets --chart gauge", $"{Diff} --chart waterfall", $"{Diff} --chart treemap"
        ];
        return new TheoryData<string>([.. commands.SelectMany(c => Enum.GetNames<OutputFormat>().Select(f => $"{c} -o {f}")), .. charts]);
    }

    [Theory]
    [MemberData(nameof(CommandsAndFormats))]
    public async Task Command_WithoutCosts_Succeeds(string command) =>
        (await Run(new Mock<ICostRetriever> { DefaultValue = DefaultValue.Empty }, command)).ExitCode.ShouldBe(0);

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Regions_WithoutRegions_Succeed(OutputFormat format)
    {
        var original = Console.Out;
        Console.SetOut(new StringWriter());
        try
        {
            await ConsoleCapture.Run(120, false, () => OutputFormatterFactory.Create()[format].WriteRegions(new RegionsSettings { Output = format }, []));
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    public static TheoryData<OutputFormat> Formats() => new(Enum.GetValues<OutputFormat>());

    [Theory]
    [InlineData("dailyCosts -o text")]
    [InlineData("dailyCosts -o markdown")]
    public async Task DailyCosts_WithoutCosts_TellThatThereIsNoData(string command) =>
        (await Run(new Mock<ICostRetriever> { DefaultValue = DefaultValue.Empty }, command)).Output.ShouldContain("No data found");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Diff_WithOnePeriodWithoutCosts_ShowsTheOther(bool sourceIsEmpty)
    {
        var target = new DateOnly(2026, 11, 1);
        var retriever = new Mock<ICostRetriever> { DefaultValue = DefaultValue.Empty };
        retriever.Setup(r => r.RetrieveCosts(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
                It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync((bool _, Scope _, string[] _, MetricType _, TimeframeType _, DateOnly from, DateOnly _) =>
                from == target == sourceIsEmpty ? [new CostItem(from, 12, 12, "EUR")] : []);

        var (exitCode, output) = await Run(retriever, Diff);

        exitCode.ShouldBe(0);
        output.ShouldContain(sourceIsEmpty ? "Source: (N/A)" : "Target: (N/A)");
        output.ShouldContain("12.00");
    }
}
