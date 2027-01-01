using System.Text.Json;
using System.Text.Json.Nodes;
using AzureCostCli.Commands;
using AzureCostCli.Commands.DetectAnomaly;
using AzureCostCli.Commands.Regions;
using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using Moq;
using Shouldly;
using Spectre.Console.Cli;
using Xunit;

namespace AzureCostCli.Tests.Commands;

/// <summary>Checks that the demo data works for every command, on every day, without calling Azure.</summary>
[Collection("ConsoleOutputTests")]
public class DemoTests
{
    private static readonly ICostRetriever NoAzure = new Mock<ICostRetriever>(MockBehavior.Strict).Object;
    private static readonly Scope Scope = Scope.Subscription(DemoCostRetriever.SubscriptionId);

    public static TheoryData<string[]> AllCommands()
    {
        var data = new TheoryData<string[]>();
        foreach (var command in new[] { "accumulatedCost", "dailyCosts", "costByResource", "costByTag --tag owner", "allocationCoverage --tag owner", "detectAnomalies", "budgets", "diff",
                     "threshold daily-change --percentage 1", "threshold forecast-deviation --percentage 1",
                     "threshold service-spike --percentage 1", "threshold weekly-average --fixed-amount 1" })
        foreach (var output in Enum.GetNames<OutputFormat>())
            data.Add([.. command.Split(' '), "-o", output]);
        foreach (var chart in new[] { "accumulatedCost Treemap", "accumulatedCost Cumulative", "dailyCosts Calendar", "dailyCosts Heatmap",
                     "dailyCosts Sparkline", "costByResource Treemap", "costByResource Pareto", "budgets Gauge", "detectAnomalies Sparkline", "diff Waterfall", "diff Treemap" })
            data.Add([chart.Split(' ')[0], "--chart", chart.Split(' ')[1]]);
        return data;
    }

    [Theory]
    [MemberData(nameof(AllCommands))]
    public async Task EveryCommandAndFormat_Works(string[] args)
    {
        var result = await CommandRunner.Run(NoAzure, [.. args, "--demo"]);

        result.ExitCode.ShouldBe(0);
        result.Output.Trim().ShouldNotBeEmpty();
        result.Output.ShouldNotContain("Demo data:");
        result.Output.ShouldNotContain("No data found");
        result.Error.ShouldContain("Demo data:");
        if (args.Contains("Json"))
            Should.NotThrow(() => JsonDocument.Parse(result.Output));
    }

    [Theory]
    [InlineData("region", "--demo")]
    [InlineData("devtest", "--demo")]
    [InlineData("region", "--input", "costs.json")]
    [InlineData("devtest", "--input=costs.json")]
    public async Task WhatIf_RefusesOfflineData_InsteadOfCallingAzure(string command, params string[] options)
    {
        var exception = await Should.ThrowAsync<CommandRuntimeException>(() =>
            CommandRunner.Run(NoAzure, ["what-if", command, "-s", DemoCostRetriever.SubscriptionId.ToString(), .. options]));

        exception.Message.ShouldContain("Unknown option");
    }

    [Fact]
    public async Task Quiet_HidesTheNotice() =>
        (await CommandRunner.Run(NoAzure, ["--demo", "--quiet"])).Error.ShouldBeEmpty();

    [Fact]
    public async Task RoundTrip_WorksWithDemoData()
    {
        foreach (var command in new[] { "accumulatedCost", "dailyCosts", "costByResource", "budgets" })
        {
            var json = await CommandRunner.Run(NoAzure, [command, "--demo", "-o", "json"]);

            (await CommandRunner.Run(NoAzure, [command, "--input", "-", "-o", "json"], json.Output)).Output.ShouldBe(json.Output);
        }
    }

    [Theory]
    [InlineData("has its own subscription", "accumulatedCost", "-s", "11111111-2222-3333-4444-555555555555")]
    [InlineData("has no dimension Color", "dailyCosts", "--dimension", "Color")]
    [InlineData("is not valid", "accumulatedCost", "--filter", "rg-webshop-prod")]
    [InlineData("not both", "accumulatedCost", "--input", "costs.json")]
    [InlineData("not both", "diff", "--compare-from", "a.json", "--compare-to", "b.json")]
    public async Task OptionsThatDoNotApply_AreRejected(string expected, params string[] args) =>
        (await Should.ThrowAsync<CommandRuntimeException>(() => CommandRunner.Run(NoAzure, [.. args, "--demo"]))).Message.ShouldContain(expected);

    [Fact]
    public void Regions_RejectsInputAndDemo()
    {
        var command = new RegionsCommand(new Mock<IRegionsRetriever>(MockBehavior.Strict).Object);

        command.Validate(null!, new RegionsSettings { Demo = true }).Successful.ShouldBeFalse();
        command.Validate(null!, new RegionsSettings { Input = "costs.json" }).Successful.ShouldBeFalse();
        command.Validate(new CommandContext([], Mock.Of<IRemainingArguments>(), "regions", null), new RegionsSettings()).Successful.ShouldBeTrue();
    }

    [Fact]
    public async Task Filter_AppliesToDimensionsAndTags()
    {
        async Task<string[]> GetGroups(string filter)
        {
            var result = await CommandRunner.Run(NoAzure, ["costByResource", "--demo", "-o", "json", "--filter", filter]);
            return JsonNode.Parse(result.Output)!.AsArray().Select(r => r!["ResourceGroupName"]!.GetValue<string>()).Distinct().Order().ToArray();
        }

        (await GetGroups("ResourceGroupName=rg-monitoring;rg-data-prod")).ShouldBe(["rg-data-prod", "rg-monitoring"]);
        (await GetGroups("cost-center=webshop")).ShouldBe(["rg-webshop-prod", "rg-webshop-test"]);
    }

    /// <summary>Includes the first days of a month and of a year, a leap day, and every day of the week.</summary>
    public static TheoryData<string> Dates() =>
    [
        "2026-01-01", "2026-02-02", "2026-03-03", "2026-05-31", "2026-12-24", "2026-12-25", "2026-12-26", "2026-12-27", "2027-01-15", "2028-02-29"
    ];

    [Theory]
    [MemberData(nameof(Dates))]
    public async Task Totals_MatchBetweenCommands(string date)
    {
        var today = DateOnly.Parse(date);
        var demo = new DemoCostRetriever(today);
        (TimeframeType, DateOnly From, DateOnly To)[] periods =
        [
            (TimeframeType.BillingMonthToDate, default, default), (TimeframeType.WeekToDate, default, default),
            (TimeframeType.TheLastMonth, default, default), (TimeframeType.Custom, today.AddDays(-40), today.AddDays(10))
        ];
        foreach (var (timeframe, from, to) in periods)
        {
            var costs = (await demo.RetrieveCosts(false, Scope, [], default, timeframe, from, to)).ToList();
            var total = costs.Sum(c => c.Cost);

            costs.Max(c => c.Date).ShouldBeLessThanOrEqualTo(today);
            total.ShouldBeGreaterThan(50);
            (await demo.RetrieveCostByServiceName(false, Scope, [], default, timeframe, from, to)).Sum(c => c.Cost).ShouldBe(total, 0.001);
            (await demo.RetrieveCostByLocation(false, Scope, [], default, timeframe, from, to)).Sum(c => c.Cost).ShouldBe(total, 0.001);
            (await demo.RetrieveCostByResourceGroup(false, Scope, [], default, timeframe, from, to)).Sum(c => c.Cost).ShouldBe(total, 0.001);
            (await demo.RetrieveCostForResources(false, Scope, [], default, true, timeframe, from, to)).Sum(c => c.Cost).ShouldBe(total, 0.001);
            foreach (var dimension in DemoCostRetriever.DimensionNames)
                (await demo.RetrieveDailyCost(false, Scope, [], default, dimension, timeframe, from, to, true)).Sum(c => c.Cost).ShouldBe(total, 0.001);
        }
    }

    [Theory]
    [MemberData(nameof(Dates))]
    public async Task Budgets_HaveOneOfEachStatus(string date)
    {
        var today = DateOnly.Parse(date);

        var budgets = (await new DemoCostRetriever(today).RetrieveBudgets(false, Scope)).ToList();

        budgets.Select(BudgetStatusHelper.GetStatus).ShouldBe(["OK", "AT-RISK", "EXCEEDED"]);
        // The cumulative chart draws a budget without a filter that starts on the same day as the costs.
        budgets[0].HasFilter.ShouldBeFalse();
        ChartData.GetBudgetPeriod(budgets[0], today)!.Value.From.ShouldBe(new DateOnly(today.Year, today.Month, 1));
    }

    [Theory]
    [MemberData(nameof(Dates))]
    public async Task Anomalies_HaveEveryType(string date)
    {
        var today = DateOnly.Parse(date);
        var costs = await new DemoCostRetriever(today).RetrieveDailyCost(false, Scope, [], default, "ResourceGroupName",
            TimeframeType.Custom, today.AddDays(-29), today, false);
        var time = new Mock<TimeProvider>();
        time.Setup(t => t.GetUtcNow()).Returns(new DateTimeOffset(today.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero));
        // The defaults of the command line options.
        var settings = new DetectAnomalySettings { RecentActivityDays = 7, SignificantChange = 0.75, SteadyGrowthDays = 7, ThresholdCost = 2 };

        var anomalies = new CostAnalyzer(settings, time.Object).AnalyzeCost(costs.ToList());

        anomalies.Select(a => (a.Name, a.AnomalyType)).ShouldBe(
        [
            ("rg-data-prod", AnomalyType.SignificantChange),
            ("rg-monitoring", AnomalyType.SteadyGrowth),
            ("rg-ai-poc", AnomalyType.NewCost),
            ("rg-ai-poc", AnomalyType.SteadyGrowth),
            ("rg-legacy-reports", AnomalyType.RemovedCost)
        ], ignoreOrder: true);
    }

    [Fact]
    public async Task Costs_AreTheSameOnEveryRun()
    {
        // A fixed value, as differences between processes (such as string hash codes) do not show within one test run.
        var costs = await new DemoCostRetriever(new DateOnly(2026, 12, 27))
            .RetrieveCosts(false, Scope, [], default, TimeframeType.BillingMonthToDate, default, default);

        costs.First().ShouldBe(new CostItem(new DateOnly(2026, 12, 1), 147.8198, 172.9492, "EUR"));
    }
}
