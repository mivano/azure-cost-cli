using System.Globalization;
using System.Text.Json.Nodes;
using AzureCostCli.Commands;
using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.Commands.Diff;
using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using Shouldly;
using Xunit;

namespace AzureCostCli.Tests.OutputFormatters;

/// <summary>
/// Today, Yesterday, Last 7 days and Last 30 days of accumulatedCost in json, text, markdown and console.
/// They count back from today (UTC) while the period is running, and from the last day with costs when it has ended.
/// </summary>
[Collection("ConsoleOutputTests")]
public class CostTotalsTests
{
    private static readonly DateOnly Today = new(2026, 12, 15);

    private sealed class FixedTime(DateOnly today) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(today.ToDateTime(new TimeOnly(23, 30)), TimeSpan.Zero);

        // Far from UTC, so that a test fails when the code uses the local date.
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.FindSystemTimeZoneById("Pacific/Kiritimati");
    }

    private static TimeProvider Clock(DateOnly? today = null) => new FixedTime(today ?? Today);

    /// <summary>One row per day, from <paramref name="days"/> days before <paramref name="last"/> up to and including it. The cost of a day is its day number.</summary>
    private static AccumulatedCostDetails Details(DateOnly last, int days = 40, DateOnly? anchorDate = null) => new(
        new Subscription("id", "", [], "sub", "tenant", "My subscription", "Enabled", new SubscriptionPolicies("", "", "")), null,
        Enumerable.Range(0, days).Select(i => last.AddDays(-i)).Reverse().Select(d => new CostItem(d, d.Day, d.Day * 2, "EUR")).ToList(),
        [], [new CostNamedItem("Storage", 1, 2, "EUR")], [], [], null) { AnchorDate = anchorDate };

    private static double Sum(AccumulatedCostDetails details, Func<CostItem, bool> where) => details.Costs.Where(where).Sum(c => c.Cost);

    private static async Task<string> Capture(Func<Task> write)
    {
        var original = Console.Out;
        using var output = new StringWriter();
        Console.SetOut(output);
        try
        {
            // Pins the culture as well.
            return await ConsoleCapture.Run(160, false, write) + output;
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    private static async Task<JsonNode> Json(AccumulatedCostSettings settings, AccumulatedCostDetails details, DateOnly? today = null)
    {
        settings.Output = OutputFormat.Json;
        return JsonNode.Parse(await Capture(() => new JsonOutputFormatter { TimeProvider = Clock(today) }.WriteAccumulatedCost(settings, details)))!;
    }

    private static Task<string> Text(AccumulatedCostSettings settings, AccumulatedCostDetails details, DateOnly? today = null) =>
        Capture(() => new TextOutputFormatter { TimeProvider = Clock(today) }.WriteAccumulatedCost(settings, details));

    private static Task<string> Markdown(AccumulatedCostSettings settings, AccumulatedCostDetails details, DateOnly? today = null) =>
        Capture(() => new MarkdownOutputFormatter { TimeProvider = Clock(today) }.WriteAccumulatedCost(settings, details));

    private static double Total(JsonNode json, string name) => json["totals"]![name]!.GetValue<double>();

    private static void ShouldCountFrom(DateOnly anchor, JsonNode json, AccumulatedCostDetails details)
    {
        Anchor(json).ShouldBe(anchor);
        Total(json, "todaysCost").ShouldBe(Sum(details, c => c.Date == anchor));
        Total(json, "yesterdayCost").ShouldBe(Sum(details, c => c.Date == anchor.AddDays(-1)));
        Total(json, "lastSevenDaysCost").ShouldBe(Sum(details, c => c.Date >= anchor.AddDays(-6) && c.Date <= anchor));
        Total(json, "lastThirtyDaysCost").ShouldBe(Sum(details, c => c.Date >= anchor.AddDays(-29) && c.Date <= anchor));
        Total(json, "totalCostInTimeframe").ShouldBe(Sum(details, _ => true));
    }

    private static DateOnly Anchor(JsonNode json) =>
        DateOnly.ParseExact(json["totals"]!["anchorDate"]!.GetValue<string>(), "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static AccumulatedCostSettings Custom(DateOnly? to) =>
        new() { Timeframe = TimeframeType.Custom, From = new(2026, 2, 1), To = to };

    /// <summary>Reads JSON output as --input does, with the query of the file in the settings.</summary>
    private static (AccumulatedCostSettings Settings, AccumulatedCostDetails Details) Read(JsonNode json)
    {
        var file = JsonCostRetriever.Parse(json.ToJsonString(), JsonCostRetriever.AccumulatedCost);
        return (new AccumulatedCostSettings
        {
            Input = "costs.json", Timeframe = file.Query?.Timeframe ?? default, From = file.Query?.From, To = file.Query?.To
        }, file.Accumulated);
    }

    private static Task<JsonNode> ReadAndSave(JsonNode json, DateOnly today)
    {
        var (settings, details) = Read(json);
        return Json(settings, details, today);
    }

    private static JsonNode WithAnchorDate(JsonNode json, string? anchorDate)
    {
        var copy = json.DeepClone();
        if (anchorDate == null)
            copy["totals"]!.AsObject().Remove("anchorDate");
        else
            copy["totals"]!["anchorDate"] = anchorDate;
        return copy;
    }

    [Fact]
    public async Task Live_DataEndingToday_CountsFromToday()
    {
        var details = Details(Today);
        var json = await Json(new AccumulatedCostSettings(), details);

        ShouldCountFrom(Today, json, details);
        Total(json, "todaysCost").ShouldBe(15);
        Total(json, "yesterdayCost").ShouldBe(14);
    }

    [Fact]
    public async Task Live_DataEndingYesterday_StillCountsFromToday()
    {
        var details = Details(Today.AddDays(-1));
        var json = await Json(new AccumulatedCostSettings(), details);

        ShouldCountFrom(Today, json, details);
        Total(json, "todaysCost").ShouldBe(0);
        Total(json, "yesterdayCost").ShouldBe(14);

        (await Text(new AccumulatedCostSettings(), details)).ShouldContain("  Today: 0.00 EUR");
        (await Text(new AccumulatedCostSettings(), details)).ShouldContain("  Yesterday: 14.00 EUR");
        (await Markdown(new AccumulatedCostSettings(), details)).ShouldContain("|Today|0.00 EUR|");
    }

    [Theory]
    [InlineData(TimeframeType.BillingMonthToDate)]
    [InlineData(TimeframeType.MonthToDate)]
    [InlineData(TimeframeType.WeekToDate)]
    public async Task Live_RunningTimeframe_CountsFromToday_AlsoWhenTheCostsStopEarlier(TimeframeType timeframe)
    {
        var details = Details(Today.AddDays(-3));
        ShouldCountFrom(Today, await Json(new AccumulatedCostSettings { Timeframe = timeframe }, details), details);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(16)]
    [InlineData(null)]
    public async Task Live_CustomPeriodThatIsStillRunning_CountsFromToday(int? daysFromToday)
    {
        var details = Details(Today.AddDays(-1));
        DateOnly? to = daysFromToday is { } days ? Today.AddDays(days) : null;
        ShouldCountFrom(Today, await Json(Custom(to), details), details);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(29)]
    [InlineData(30)]
    [InlineData(260)]
    public async Task Live_CustomPeriodThatHasEnded_CountsFromItsEnd(int daysAgo)
    {
        var end = Today.AddDays(-daysAgo);
        var details = Details(end);
        ShouldCountFrom(end, await Json(Custom(end), details), details);
    }

    [Fact]
    public async Task Live_CostsStopBeforeTheEndOfAnEndedPeriod_CountsFromTheLastDayWithCosts()
    {
        var last = new DateOnly(2026, 11, 20);
        var details = Details(last);
        ShouldCountFrom(last, await Json(Custom(new(2026, 11, 30)), details), details);
    }

    [Theory]
    [InlineData(TimeframeType.TheLastMonth, 15)]
    [InlineData(TimeframeType.TheLastMonth, 1)]
    [InlineData(TimeframeType.TheLastBillingMonth, 15)]
    [InlineData(TimeframeType.TheLastBillingMonth, 1)]
    public async Task Live_TheLastMonth_CountsFromTheLastDayWithCosts(TimeframeType timeframe, int dayOfMonth)
    {
        var end = new DateOnly(2026, 11, 30);
        var details = Details(end, 30);
        ShouldCountFrom(end, await Json(new AccumulatedCostSettings { Timeframe = timeframe }, details, new(2026, 12, dayOfMonth)), details);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0001-01-01")]
    [InlineData("2026-12-01")]
    [InlineData("9999-12-31")]
    public async Task NoCosts_GivesZeros(string? anchorDate)
    {
        var none = Details(Today, 0);
        foreach (var settings in new[] { new AccumulatedCostSettings(), Custom(new(2026, 3, 31)), new AccumulatedCostSettings { Timeframe = TimeframeType.TheLastMonth } })
        {
            var live = await Json(settings, none);
            ShouldCountFrom(Today, live, none);
            ShouldCountFrom(Today, await ReadAndSave(WithAnchorDate(live, anchorDate), Today), none);
            (await Text(settings, none)).ShouldContain("No data found");
            (await Markdown(settings, none)).ShouldContain("No data found");
        }
    }

    [Fact]
    public async Task Live_TheClockIsUtc_AtTheEdgeOfTheDay()
    {
        // 23:30 UTC on 15 December is already 16 December in Kiritimati, and 15 December in Los Angeles.
        var details = Details(Today);
        (await Json(new AccumulatedCostSettings(), details))["totals"]!["anchorDate"]!.GetValue<string>().ShouldBe("2026-12-15");
    }

    public static TheoryData<TimeframeType, DateOnly?, DateOnly> Periods => new()
    {
        // The timeframe, --to and the last day with costs
        { TimeframeType.BillingMonthToDate, null, Today.AddDays(-1) },
        { TimeframeType.MonthToDate, null, Today },
        { TimeframeType.WeekToDate, null, Today.AddDays(-2) },
        { TimeframeType.TheLastMonth, null, new(2026, 11, 30) },
        { TimeframeType.TheLastBillingMonth, null, new(2026, 11, 29) },
        { TimeframeType.Custom, new(2026, 3, 31), new(2026, 3, 31) },
        { TimeframeType.Custom, new(2026, 3, 31), new(2026, 3, 20) },
        { TimeframeType.Custom, Today.AddDays(-1), Today.AddDays(-1) },
        { TimeframeType.Custom, Today, Today.AddDays(-1) },
        { TimeframeType.Custom, new(2026, 12, 31), Today.AddDays(-1) },
    };

    [Theory]
    [MemberData(nameof(Periods))]
    public async Task Input_KeepsTheTotals_WheneverTheFileIsReadAndSavedAgain(TimeframeType timeframe, DateOnly? to, DateOnly last)
    {
        var saved = await Json(new AccumulatedCostSettings { Timeframe = timeframe, From = to == null ? null : new(2026, 2, 1), To = to }, Details(last));
        var expected = saved["totals"]!.ToJsonString();

        foreach (var daysLater in new[] { 0, 1, 20, 90 })
        {
            saved = await ReadAndSave(saved, Today.AddDays(daysLater));
            saved["totals"]!.ToJsonString().ShouldBe(expected, $"{daysLater} days later");
        }
    }

    [Fact]
    public async Task Input_RunningPeriodReadLater_HasTheDatesAsLabels()
    {
        var (settings, details) = Read(await Json(new AccumulatedCostSettings(), Details(Today.AddDays(-1))));

        var text = await Text(settings, details, new DateOnly(2027, 3, 15));
        text.ShouldContain("  2026-12-15: 0.00 EUR");
        text.ShouldContain("  2026-12-14: 14.00 EUR");
    }

    [Fact]
    public async Task Input_EndedPeriodWithALaterAnchorDate_CountsFromTheLastDayWithCosts()
    {
        // Development versions before the release saved the day on which the file was made.
        var end = Today.AddDays(-14);
        var details = Details(end);
        var file = WithAnchorDate(await Json(Custom(end), details), "2026-12-15");

        ShouldCountFrom(end, await ReadAndSave(file, Today.AddDays(60)), details);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0001-01-01")]
    [InlineData("2026-12-16")]
    [InlineData("9999-12-31")]
    public async Task Input_WithoutUsableAnchorDate_CountsFromTheLastDayWithCosts(string? anchorDate)
    {
        var last = Today.AddDays(-1);
        var details = Details(last);
        foreach (var settings in new[] { new AccumulatedCostSettings(), Custom(Today), Custom(last) })
        {
            var file = WithAnchorDate(await Json(settings, details), anchorDate);
            ShouldCountFrom(last, await ReadAndSave(file, Today), details);
        }
    }

    [Fact]
    public async Task Input_FileWithoutQuery_CountsFromTheLastDayWithCosts()
    {
        var last = new DateOnly(2026, 3, 20);
        var details = Details(last);
        var file = WithAnchorDate(await Json(new AccumulatedCostSettings(), details), null);
        file.AsObject().Remove("query");

        ShouldCountFrom(last, await ReadAndSave(file, Today), details);
    }

    [Fact]
    public async Task Diff_CountsFromToday_AlsoForPeriodsThatHaveEnded()
    {
        var target = Details(Today.AddDays(-5));
        var source = target with { Costs = target.Costs.Select(c => c with { Cost = 0, CostUsd = 0 }).ToList() };
        var settings = new DiffSettings { Output = OutputFormat.Json, Timeframe = TimeframeType.Custom, From = new(2026, 11, 1), To = Today.AddDays(-5) };

        var json = JsonNode.Parse(await Capture(() => new JsonOutputFormatter { TimeProvider = Clock() }.WriteAccumulatedDiffCost(settings, source, target)))!;

        ShouldCountFrom(Today, json, target);
    }

    [Fact]
    public void Input_FileWithoutTotals_HasNoAnchor()
    {
        const string json = """{"totals":{},"cost":[],"forecastedCosts":[],"byServiceNames":[],"ByLocation":[],"ByResourceGroup":[]}""";
        JsonCostRetriever.Parse(json, JsonCostRetriever.AccumulatedCost).Accumulated.AnchorDate.ShouldBeNull();
    }

    [Fact]
    public async Task Json_OnlyAddsAnchorDate_ToTheTotals()
    {
        var json = await Json(new AccumulatedCostSettings(), Details(Today));
        json["totals"]!.AsObject().Select(p => p.Key).ShouldBe(
            ["todaysCost", "yesterdayCost", "lastSevenDaysCost", "lastThirtyDaysCost", "totalCostInTimeframe", "anchorDate"]);
    }

    [Fact]
    public async Task TextAndMarkdown_LabelsAreWordsOnLiveRuns_AndInvariantDatesForPastPeriods()
    {
        var live = Details(Today);
        (await Text(new AccumulatedCostSettings(), live)).ShouldContain("  Today: 15.00 EUR");
        (await Markdown(new AccumulatedCostSettings(), live)).ShouldContain("|Yesterday|14.00 EUR|");

        var end = new DateOnly(2026, 3, 31);
        var past = new AccumulatedCostSettings { Timeframe = TimeframeType.Custom, From = new(2026, 2, 1), To = end };
        var text = await Text(past, Details(end));
        text.ShouldContain("  2026-03-31: 31.00 EUR");
        text.ShouldContain("  2026-03-30: 30.00 EUR");
        text.ShouldNotContain("Today:");
        var markdown = await Markdown(past, Details(end));
        markdown.ShouldContain("|2026-03-31|31.00 EUR|");
        markdown.ShouldContain("|2026-03-30|30.00 EUR|");
        markdown.ShouldNotContain("|Today|");
    }

    [Fact]
    public async Task Console_UsesTheClockAndTheSameTotals()
    {
        async Task<string> Console_(DateOnly last, DateOnly today) => await Capture(() => new ConsoleOutputFormatter { TimeProvider = Clock(today) }
            .WriteAccumulatedCost(new AccumulatedCostSettings(), Details(last)));

        var live = await Console_(Today, Today);
        live.ShouldContain("Today:");
        live.ShouldContain("15.00 EUR");

        // As before, the console counts from the last date with costs, also on a live run.
        var yesterday = await Console_(Today.AddDays(-1), Today);
        yesterday.ShouldNotContain("Today:");
        yesterday.ShouldContain("12/14/2026");
        yesterday.ShouldContain("14.00 EUR");

        var old = await Console_(new DateOnly(2026, 3, 31), Today);
        old.ShouldContain("3/31/2026");
        old.ShouldContain("31.00 EUR");
    }

    [Fact]
    public void Calculate_CountsNothingAfterTheAnchor_ButTheTotalHasEverything()
    {
        var anchor = new DateOnly(2026, 3, 10);
        var totals = CostTotals.Calculate(Details(new DateOnly(2026, 3, 20), 30).Costs, anchor, Today, useUsd: false);

        totals.Today.ShouldBe(10);
        totals.LastSevenDays.ShouldBe(Enumerable.Range(4, 7).Sum());
        totals.LastThirtyDays.ShouldBe(Enumerable.Range(19, 10).Sum() + Enumerable.Range(1, 10).Sum());
        totals.Total.ShouldBe(Sum(Details(new DateOnly(2026, 3, 20), 30), _ => true));
    }

    [Fact]
    public void Calculate_UsesUsdWhenAsked()
    {
        var totals = CostTotals.Calculate(Details(Today).Costs, Today, Today, useUsd: true);
        totals.Today.ShouldBe(30);
        totals.IsPast.ShouldBeFalse();
    }
}
