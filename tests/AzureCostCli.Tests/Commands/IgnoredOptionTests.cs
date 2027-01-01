using System.Text.Json.Nodes;
using AzureCostCli.Commands;
using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.Commands.Diff;
using AzureCostCli.Commands.Regions;
using AzureCostCli.Commands.WhatIf;
using AzureCostCli.CostApi;
using AzureCostCli.Infrastructure;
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
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    /// <summary>Runs a check that uses the current date, again when midnight (UTC) passes during it.</summary>
    private static void OnOneDay(Action<DateOnly> check)
    {
        var today = Today;
        try
        {
            check(today);
        }
        catch when (Today != today)
        {
            check(Today);
        }
    }

    [Theory]
    [InlineData("Unknown option 'fail-if-ovr'", "--fail-if-ovr", "5")]
    [InlineData("'--fail-if-over' has no effect after --", "--", "--fail-if-over", "5")]
    public async Task Program_RefusesOptionsWithoutEffect(string message, params string[] options)
    {
        var result = await CommandRunner.RunProgram(["accumulatedCost", "--demo", "--quiet", .. options]);

        result.ExitCode.ShouldNotBe(0);
        result.Error.ShouldContain(message);
        result.Output.ShouldBeEmpty();
    }

    [Fact]
    public void From_WithoutTo_RunsUntilToday() => OnOneDay(today =>
    {
        var settings = new CostSettings { From = today.AddDays(-3) };

        CommandHelpers.ValidateTimeframe(settings).Successful.ShouldBeTrue();

        settings.Timeframe.ShouldBe(TimeframeType.Custom);
        (settings.GetFromDate(), settings.GetToDate()).ShouldBe((today.AddDays(-3), today));
    });

    [Fact]
    public void To_WithoutFrom_StartsInThePreviousMonth() => OnOneDay(today =>
    {
        var settings = new CostSettings { To = today };

        CommandHelpers.ValidateTimeframe(settings).Successful.ShouldBeTrue();

        settings.Timeframe.ShouldBe(TimeframeType.Custom);
        settings.GetFromDate().ShouldBe(new DateOnly(today.Year, today.Month, 1).AddMonths(-1));
    });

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
    [InlineData("regions")]
    [InlineData("threshold", "daily-change", "--percentage", "5")]
    public async Task FailIfOver_IsRefused_WhenThereIsNoTotal(params string[] command)
    {
        var exception = await Should.ThrowAsync<CommandRuntimeException>(() =>
            CommandRunner.Run(NoAzure, [.. command, "--demo", "--fail-if-over", "5"]));

        exception.Message.ShouldContain("does not support --fail-if-over");
    }

    public static TheoryData<string, string> OptionsWithoutEffect()
    {
        string[] period = ["--timeframe MonthToDate", "-t Custom", "--from 2026-11-01", "--to=2026-11-30"];
        string[] query = [.. period, "--filter owner=a", "--metric AmortizedCost", "-m ActualCost"];
        var data = new TheoryData<string, string>();
        foreach (var option in query)
        {
            data.Add("budgets", option);
            data.Add("regions", option);
            data.Add("diff --compare-from a.json --compare-to b.json", option);
        }
        foreach (var option in period)
        {
            data.Add("threshold daily-change --percentage 5", option);
            data.Add("threshold weekly-average --fixed-amount 5", option);
        }
        data.Add("what-if region", "-t MonthToDate");
        data.Add("what-if devtest", "--timeframe BillingMonthToDate");
        return data;
    }

    [Theory]
    [MemberData(nameof(OptionsWithoutEffect))]
    public async Task OptionsWithoutEffect_AreRefused(string command, string option)
    {
        var exception = await Should.ThrowAsync<CommandRuntimeException>(() =>
            CommandRunner.Run(NoAzure, [.. command.Split(' '), .. option.Split(' '), "-s", Guid.NewGuid().ToString()]));

        exception.Message.ShouldStartWith(option.Split(' ', '=')[0] + " cannot be used with");
    }

    [Theory]
    [InlineData("region")]
    [InlineData("devtest")]
    public async Task WhatIf_AcceptsTheCustomTimeframe(string command)
    {
        var retriever = new Mock<ICostRetriever>();

        var result = await CommandRunner.Run(retriever.Object,
            ["what-if", command, "-t", "Custom", "--from", "2026-11-01", "--to", "2026-11-30", "-s", Guid.NewGuid().ToString(), "-o", "json"]);

        result.ExitCode.ShouldBe(0);
        retriever.Verify(r => r.RetrieveUsageDetails(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string>(),
            new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)));
    }

    [Theory]
    [InlineData("regions")]
    [InlineData("threshold", "daily-change", "--percentage", "5")]
    public async Task ScopeOptions_AreStillAccepted(params string[] command) =>
        (await CommandRunner.Run(new Mock<ICostRetriever>().Object, [.. command, "-s", Guid.NewGuid().ToString(), "-o", "json"]))
            .ExitCode.ShouldBe(0);

    [Fact]
    public void TimeframeOfTheConfigFile_IsNotRefused()
    {
        // The config file changes the settings, but not the arguments.
        var context = new CommandContext([], Mock.Of<IRemainingArguments>(), "regions", null);

        new RegionsCommand(Mock.Of<IRegionsRetriever>())
            .Validate(context, new RegionsSettings { Timeframe = TimeframeType.TheLastMonth, Metric = MetricType.AmortizedCost })
            .Successful.ShouldBeTrue();
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("-t", false)]
    public void WhatIf_RefusesTheTimeframeOption_AlsoWithACustomTimeframeInTheConfigFile(string? option, bool isAccepted)
    {
        // The default value, so -t BillingMonthToDate cannot be told apart by the setting only.
        var settings = new WhatIfSettings { Subscription = Guid.NewGuid() };
        ConfigFileLoader.ApplyToWhatIfSettings(settings, new ConfigFileValues { Timeframe = TimeframeType.Custom });
        string[] args = option == null ? [] : [option, "BillingMonthToDate"];

        settings.ValidateTimeframe(new CommandContext(args, Mock.Of<IRemainingArguments>(), "region", null)).Successful.ShouldBe(isAccepted);
    }

    [Theory]
    [InlineData("accumulatedCost", "-o", "console")]
    [InlineData("accumulatedCost", "--output=console")]
    [InlineData("accumulatedCost", "-t", "BillingMonthToDate")]
    [InlineData("accumulatedCost", "--metric:ActualCost")]
    [InlineData("accumulatedCost", "--others-cutoff", "10")]
    [InlineData("accumulatedCost", "--useUSD", "false")]
    public void OptionWithTheDefaultValue_WinsFromTheConfigFile(params string[] args)
    {
        var config = new ConfigFileValues
        {
            Output = OutputFormat.Json, Timeframe = TimeframeType.TheLastMonth, Metric = MetricType.AmortizedCost, OthersCutoff = 3, UseUSD = true
        };
        var settings = new AccumulatedCostSettings();

        config.RemoveGivenOptions(new CommandContext(args, Mock.Of<IRemainingArguments>(), "accumulatedCost", null));
        ConfigFileLoader.ApplyToSettings(settings, config);

        // The other values still come from the file.
        bool IsGiven(string option) => args.Any(a => a.StartsWith(option, StringComparison.Ordinal));
        settings.Output.ShouldBe(IsGiven("-o") || IsGiven("--output") ? OutputFormat.Console : OutputFormat.Json);
        settings.Timeframe.ShouldBe(IsGiven("-t") ? TimeframeType.BillingMonthToDate : TimeframeType.TheLastMonth);
        settings.Metric.ShouldBe(IsGiven("--metric") ? MetricType.ActualCost : MetricType.AmortizedCost);
        settings.OthersCutoff.ShouldBe(IsGiven("--others-cutoff") ? 10 : 3);
        settings.UseUSD.ShouldBe(!IsGiven("--useUSD"));
    }

    [Theory]
    [InlineData("region", "--output", "9")]
    [InlineData("region", "--metric", "9")]
    [InlineData("devtest", "--output", "9")]
    [InlineData("devtest", "--timeframe", "99")]
    public async Task WhatIf_RefusesNumbersWithoutMeaning(string command, string option, string value)
    {
        var exception = await Should.ThrowAsync<CommandRuntimeException>(() =>
            CommandRunner.Run(NoAzure, ["what-if", command, option, value, "-s", Guid.NewGuid().ToString()]));

        exception.Message.ShouldContain($"'{value}' is not a valid value for {option}. Use one of: ");
    }

    [Theory]
    [InlineData("accumulatedCost", "--chart", "7")]
    [InlineData("accumulatedCost", "--chart", "treemap,cumulative")]
    [InlineData("budgets", "--chart", "7")]
    [InlineData("accumulatedCost", "--timeframe", "99")]
    [InlineData("accumulatedCost", "--metric", "9")]
    [InlineData("allocationCoverage", "--output", "9", "--tag", "owner")]
    [InlineData("costByTag", "--output", "9", "--tag", "owner")]
    public async Task NumbersWithoutMeaning_AreRefused(params string[] args)
    {
        var exception = await Should.ThrowAsync<CommandRuntimeException>(() => CommandRunner.Run(NoAzure, [.. args, "--demo"]));

        exception.Message.ShouldContain($"is not a valid value for {args[1]}. Use one of: ");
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DiffJson_KeepsDaysOfWhichOnlyTheUsdAmountChanged(bool forecastLacksUsd)
    {
        var date = new DateOnly(2026, 10, 1);
        AccumulatedCostDetails Costs(double cost, double usd) =>
            new(null, null, [new CostItem(date, cost, usd, "EUR")], [new CostItem(date.AddDays(1), cost, usd, "EUR")], [], [], [], null);
        // A forecast without amounts in dollars has zeros there, which is not a change.
        var source = Costs(0.3, 0.33) with { ForecastLacksUsd = forecastLacksUsd };

        var json = JsonNode.Parse(await Write(new JsonOutputFormatter(), source, Costs(0.1 + 0.2, 0.39), false))!;

        json["cost"]!.AsArray().ShouldHaveSingleItem()!["CostUsd"]!.GetValue<double>().ShouldBe(0.06, 1e-9);
        json["forecastedCosts"]!.AsArray().Count.ShouldBe(forecastLacksUsd ? 0 : 1);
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
        var today = new DateOnly(2026, 12, 15);
        var time = Mock.Of<TimeProvider>(t => t.GetUtcNow() == new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        // One per day, for more days than needed
        var costs = Enumerable.Range(0, 40).Select(i => new CostItem(today.AddDays(-i), 1, 1, "EUR")).ToList();
        var details = new AccumulatedCostDetails(new Subscription("", "", [], "", "", "Test", "", new SubscriptionPolicies("", "", "")),
            null, costs, [], [], [], [], null);
        BaseOutputFormatter formatter = format switch
        {
            OutputFormat.Json => new JsonOutputFormatter { TimeProvider = time },
            OutputFormat.Text => new TextOutputFormatter { TimeProvider = time },
            OutputFormat.Markdown => new MarkdownOutputFormatter { TimeProvider = time },
            _ => new ConsoleOutputFormatter { TimeProvider = time }
        };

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
