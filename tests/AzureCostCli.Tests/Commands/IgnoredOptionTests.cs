using System.Diagnostics;
using System.Text.Json.Nodes;
using AzureCostCli.Commands;
using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.Commands.Diff;
using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using AzureCostCli.Tests.OutputFormatters;
using Moq;
using Shouldly;
using Spectre.Console.Cli;
using Xunit;

namespace AzureCostCli.Tests.Commands;

/// <summary>Checks that options and costs are never left out without a message.</summary>
[Collection("ConsoleOutputTests")]
public class IgnoredOptionTests
{
    private static readonly ICostRetriever NoAzure = new Mock<ICostRetriever>(MockBehavior.Strict).Object;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    [Fact]
    public async Task Program_RefusesAMistypedOption()
    {
        // Runs the real tool, as the parser is set up in Program.cs.
        var start = new ProcessStartInfo("dotnet",
            [typeof(CostSettings).Assembly.Location, "accumulatedCost", "--demo", "--quiet", "--fail-if-ovr", "5"])
        {
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        process.ExitCode.ShouldNotBe(0);
        error.ShouldContain("Unknown option 'fail-if-ovr'");
        (await output).ShouldBeEmpty();
    }

    [Fact]
    public void From_WithoutTo_RunsUntilToday()
    {
        var settings = new CostSettings { From = Today.AddDays(-3) };

        CommandHelpers.ValidateTimeframe(settings).Successful.ShouldBeTrue();

        settings.Timeframe.ShouldBe(TimeframeType.Custom);
        (settings.GetFromDate(), settings.GetToDate()).ShouldBe((Today.AddDays(-3), Today));
    }

    [Fact]
    public void To_WithoutFrom_StartsInThePreviousMonth()
    {
        var settings = new CostSettings { To = Today };

        CommandHelpers.ValidateTimeframe(settings).Successful.ShouldBeTrue();

        settings.Timeframe.ShouldBe(TimeframeType.Custom);
        settings.GetFromDate().ShouldBe(new DateOnly(Today.Year, Today.Month, 1).AddMonths(-1));
    }

    [Fact]
    public void To_BeforeTheDefaultStart_ExplainsTheDefault() =>
        CommandHelpers.ValidateTimeframe(new CostSettings { To = new DateOnly(2020, 1, 1) }).Message!
            .ShouldContain("Without --from, it is");

    [Fact]
    public void WithoutDates_KeepsTheTimeframe()
    {
        var settings = new CostSettings { Timeframe = TimeframeType.TheLastMonth };

        CommandHelpers.ValidateTimeframe(settings);

        settings.Timeframe.ShouldBe(TimeframeType.TheLastMonth);
    }

    [Theory]
    [InlineData("100000", 0)]
    [InlineData("1", 1)]
    public async Task CostByTag_ChecksTheTotal(string limit, int exitCode) =>
        (await CommandRunner.Run(NoAzure, ["costByTag", "--tag", "owner", "--demo", "-o", "text", "--fail-if-over", limit]))
            .ExitCode.ShouldBe(exitCode);

    [Fact]
    public async Task CostByTag_CountsEachCostOnce()
    {
        var limits = new[] { new[] { "--tag", "owner" }, ["--tag", "owner", "--tag", "environment"] };

        var errors = new List<string>();
        foreach (var tags in limits)
            errors.Add((await CommandRunner.Run(NoAzure, ["costByTag", .. tags, "--demo", "-o", "text", "--fail-if-over", "1"])).Error);

        errors[0].ShouldContain("Cost threshold exceeded");
        errors[1].ShouldBe(errors[0]);
    }

    [Fact]
    public async Task CostByTag_OnlyChecksTheCostsThatAreShown()
    {
        string[] args = ["costByTag", "--tag", "owner", "--filter", "ResourceGroupName=rg-legacy-reports", "--from", $"{Today.AddDays(-29):yyyy-MM-dd}",
            "--demo", "-o", "text", "--fail-if-over", "1"];

        (await CommandRunner.Run(NoAzure, args)).ExitCode.ShouldBe(1);
        (await CommandRunner.Run(NoAzure, [.. args, "--include-untagged", "false"])).ExitCode.ShouldBe(0);
    }

    [Theory]
    [InlineData("budgets")]
    [InlineData("diff")]
    [InlineData("detectAnomalies")]
    [InlineData("threshold", "daily-change", "--percentage", "5")]
    public async Task FailIfOver_IsRefused_WhenThereIsNoTotal(params string[] command)
    {
        var exception = await Should.ThrowAsync<CommandRuntimeException>(() =>
            CommandRunner.Run(NoAzure, [.. command, "--demo", "--fail-if-over", "5"]));

        exception.Message.ShouldContain("does not support --fail-if-over");
    }

    [Theory]
    [InlineData(false, 3, 5)]
    [InlineData(true, 6, 10)]
    public async Task DiffJson_HasNewAndRemovedItems_AndTheTotal(bool useUsd, double total, double newCost)
    {
        // The periods have no day in common. The resource group is there twice, as for each charge type.
        var source = Details(new DateOnly(2026, 10, 1), 10, ("removed", 4), ("same", 6));
        var target = Details(new DateOnly(2026, 11, 1), 13, ("same", 6), ("new", 3), ("new", 2), ("grown", 2));

        var json = JsonNode.Parse(await Write(new JsonOutputFormatter(), source, target, useUsd))!;

        json["totals"]!["totalCostInTimeframe"]!.GetValue<double>().ShouldBe(total);
        var property = useUsd ? "CostUsd" : "Cost";
        json["byServiceNames"]!.AsArray().ToDictionary(i => i!["ServiceName"]!.GetValue<string>(), i => i![property]!.GetValue<double>())
            .ShouldBe(new Dictionary<string, double> { ["new"] = newCost, ["grown"] = 2 * total / 3, ["removed"] = -4 * total / 3 }, ignoreOrder: true);
    }

    [Fact]
    public async Task DiffJson_LeavesOutRoundingDifferences()
    {
        // 0.1 + 0.2 - 0.3 is 5.5E-17, such as for a resource group with rows per charge type.
        var source = Details(new DateOnly(2026, 10, 1), 0.3, ("same", 0.1), ("same", 0.2), ("tiny", 0));
        var target = Details(new DateOnly(2026, 10, 1), 0.1 + 0.2, ("same", 0.3), ("tiny", 0.0001));

        var json = JsonNode.Parse(await Write(new JsonOutputFormatter(), source, target, false))!;

        json["byServiceNames"]!.AsArray().ShouldHaveSingleItem()!["ServiceName"]!.GetValue<string>().ShouldBe("tiny");
        json["cost"]!.AsArray().ShouldBeEmpty();
    }

    [Fact]
    public async Task DiffJson_AppliesTheQuery()
    {
        var details = Details(new DateOnly(2026, 10, 1), 10, ("a", 10));

        (await Write(new JsonOutputFormatter(), details, details, false, "totals.totalCostInTimeframe")).Trim().ShouldBe("0");
    }

    [Theory]
    [InlineData(OutputFormat.Json)]
    [InlineData(OutputFormat.Text)]
    [InlineData(OutputFormat.Markdown)]
    [InlineData(OutputFormat.Console)]
    public async Task LastDays_CountTodayAsOneOfTheDays(OutputFormat format)
    {
        // One per day, for more days than needed
        var costs = Enumerable.Range(0, 40).Select(i => new CostItem(Today.AddDays(-i), 1, 1, "EUR")).ToList();
        var details = new AccumulatedCostDetails(new Subscription("", "", [], "", "", "Test", "", new SubscriptionPolicies("", "", "")),
            null, costs, [], [], [], [], null);
        var formatter = OutputFormatterFactory.Create()[format];

        var output = await Capture(() => formatter.WriteAccumulatedCost(new AccumulatedCostSettings { Output = format }, details));

        var (week, month) = format == OutputFormat.Json ? ("SevenDaysCost\\W+", "ThirtyDaysCost\\W+") : ("Last 7 days\\W+", "Last 30 days\\W+");
        output.ShouldMatch(week + "7\\b");
        output.ShouldMatch(month + "30\\b");
    }

    private static AccumulatedCostDetails Details(DateOnly date, double total, params (string Name, double Cost)[] items) => new(null, null,
        [new CostItem(date, total, total * 2, "EUR")], [],
        items.Select(i => new CostNamedItem(i.Name, i.Cost, i.Cost * 2, "EUR")).ToList(), [], [], null);

    private static Task<string> Write(JsonOutputFormatter formatter, AccumulatedCostDetails source, AccumulatedCostDetails target,
        bool useUsd, string query = "") => Capture(() => formatter.WriteAccumulatedDiffCost(
        new DiffSettings { UseUSD = useUsd, Query = query, Output = OutputFormat.Json }, source, target));

    private static async Task<string> Capture(Func<Task> write)
    {
        var original = Console.Out;
        using var output = new StringWriter();
        Console.SetOut(output);
        try
        {
            return await ConsoleCapture.Run(160, false, write) + output;
        }
        finally
        {
            Console.SetOut(original);
        }
    }
}
