using System.Text.Json.Nodes;
using AzureCostCli.Commands;
using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using Shouldly;
using Xunit;

namespace AzureCostCli.Tests.OutputFormatters;

/// <summary>
/// Today, Yesterday, Last 7 days and Last 30 days of accumulatedCost in json, text, markdown and console.
/// A live run keeps counting from today (UTC); only periods that ended more than 29 days ago (then all four old values were 0), and --input, count from their end.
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

    // The totals of earlier versions: always counted from today (UTC).
    private static void ShouldBeMeasuredFromToday(JsonNode json, AccumulatedCostDetails details)
    {
        Total(json, "todaysCost").ShouldBe(Sum(details, c => c.Date == Today));
        Total(json, "yesterdayCost").ShouldBe(Sum(details, c => c.Date == Today.AddDays(-1)));
        Total(json, "lastSevenDaysCost").ShouldBe(Sum(details, c => c.Date >= Today.AddDays(-6)));
        Total(json, "lastThirtyDaysCost").ShouldBe(Sum(details, c => c.Date >= Today.AddDays(-29)));
        json["totals"]!["anchorDate"]!.GetValue<string>().ShouldBe("2026-12-15");
    }

    [Fact]
    public async Task Live_DataEndingToday_CountsFromToday()
    {
        var details = Details(Today);
        var json = await Json(new AccumulatedCostSettings(), details);

        ShouldBeMeasuredFromToday(json, details);
        Total(json, "todaysCost").ShouldBe(15);
        Total(json, "yesterdayCost").ShouldBe(14);
    }

    [Fact]
    public async Task Live_DataEndingYesterday_KeepsTheOldMeaning_TodayIsZero()
    {
        var details = Details(Today.AddDays(-1));
        var json = await Json(new AccumulatedCostSettings(), details);

        ShouldBeMeasuredFromToday(json, details);
        Total(json, "todaysCost").ShouldBe(0);
        Total(json, "yesterdayCost").ShouldBe(14);

        (await Text(new AccumulatedCostSettings(), details)).ShouldContain("  Today: 0.00 EUR");
        (await Text(new AccumulatedCostSettings(), details)).ShouldContain("  Yesterday: 14.00 EUR");
        (await Markdown(new AccumulatedCostSettings(), details)).ShouldContain("|Today|0.00 EUR|");
    }

    [Fact]
    public async Task Live_CustomPeriodEndingYesterday_KeepsTheOldMeaning()
    {
        var details = Details(Today.AddDays(-1));
        var json = await Json(new AccumulatedCostSettings { Timeframe = TimeframeType.Custom, From = new(2026, 11, 1), To = Today.AddDays(-1) }, details);

        ShouldBeMeasuredFromToday(json, details);
    }

    [Fact]
    public async Task Live_CustomPeriodWithoutTo_CountsFromToday()
    {
        var details = Details(Today.AddDays(-1));
        var json = await Json(new AccumulatedCostSettings { Timeframe = TimeframeType.Custom, From = new(2026, 11, 1) }, details);

        ShouldBeMeasuredFromToday(json, details);
    }

    [Fact]
    public async Task Live_CustomPeriodEndingMonthsAgo_CountsFromTheEnd()
    {
        var end = new DateOnly(2026, 3, 31);
        var details = Details(end);
        var json = await Json(new AccumulatedCostSettings { Timeframe = TimeframeType.Custom, From = new(2026, 2, 1), To = end }, details);

        Total(json, "todaysCost").ShouldBe(31);
        Total(json, "yesterdayCost").ShouldBe(30);
        Total(json, "lastSevenDaysCost").ShouldBe(Sum(details, c => c.Date >= end.AddDays(-6)));
        Total(json, "lastThirtyDaysCost").ShouldBe(Sum(details, c => c.Date >= end.AddDays(-29)));
        json["totals"]!["anchorDate"]!.GetValue<string>().ShouldBe("2026-03-31");
        json["totals"]!["totalCostInTimeframe"]!.GetValue<double>().ShouldBe(Sum(details, _ => true));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(29)]
    public async Task Live_CustomPeriodEndedTwoToTwentyNineDaysAgo_KeepsExactlyTheOldTotals(int daysAgo)
    {
        var end = Today.AddDays(-daysAgo);
        var details = Details(end);
        var json = await Json(new AccumulatedCostSettings { Timeframe = TimeframeType.Custom, From = end.AddDays(-28), To = end }, details);

        // Old values: counted from today, so the last 7 days are mostly empty and the last 30 days still hold part of the period.
        ShouldBeMeasuredFromToday(json, details);
        Total(json, "todaysCost").ShouldBe(0);
        Total(json, "lastThirtyDaysCost").ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Live_PeriodEndedTwentyNineDaysAgo_Example_1December_To_29December_On_1January()
    {
        var today = new DateOnly(2027, 1, 1);
        var end = new DateOnly(2026, 12, 29);
        var details = Details(end);
        var json = await Json(new AccumulatedCostSettings { Timeframe = TimeframeType.Custom, From = new(2026, 12, 1), To = end }, details, today);

        Total(json, "lastSevenDaysCost").ShouldBe(Sum(details, c => c.Date >= today.AddDays(-6)));
        Total(json, "lastThirtyDaysCost").ShouldBe(Sum(details, c => c.Date >= today.AddDays(-29)));
        json["totals"]!["anchorDate"]!.GetValue<string>().ShouldBe("2027-01-01");
    }

    [Theory]
    [InlineData(30)]
    [InlineData(40)]
    public async Task Live_CustomPeriodEndedMoreThanTwentyNineDaysAgo_CountsFromTheEnd(int daysAgo)
    {
        var end = Today.AddDays(-daysAgo);
        var details = Details(end);
        var json = await Json(new AccumulatedCostSettings { Timeframe = TimeframeType.Custom, From = end.AddDays(-35), To = end }, details);

        // The old values were all 0 here.
        Sum(details, c => c.Date >= Today.AddDays(-29)).ShouldBe(0);
        Total(json, "todaysCost").ShouldBe(end.Day);
        Total(json, "yesterdayCost").ShouldBe(end.AddDays(-1).Day);
        Total(json, "lastSevenDaysCost").ShouldBe(Sum(details, c => c.Date >= end.AddDays(-6)));
        Total(json, "lastThirtyDaysCost").ShouldBe(Sum(details, c => c.Date >= end.AddDays(-29)));
        json["totals"]!["anchorDate"]!.GetValue<string>().ShouldBe(end.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(TimeframeType.TheLastMonth)]
    [InlineData(TimeframeType.TheLastBillingMonth)]
    public async Task Live_TheLastMonth_CountsFromTheLastDayWithCosts(TimeframeType timeframe)
    {
        var end = new DateOnly(2026, 10, 31);
        var json = await Json(new AccumulatedCostSettings { Timeframe = timeframe }, Details(end, 31));

        Total(json, "todaysCost").ShouldBe(31);
        json["totals"]!["anchorDate"]!.GetValue<string>().ShouldBe("2026-10-31");
    }

    [Fact]
    public async Task Live_TheLastMonthEndedThreeWeeksAgo_KeepsTheOldMeaning()
    {
        var details = Details(Today.AddDays(-15), 30);
        var json = await Json(new AccumulatedCostSettings { Timeframe = TimeframeType.TheLastMonth }, details);

        ShouldBeMeasuredFromToday(json, details);
    }

    [Fact]
    public async Task Live_TheLastMonthEndingYesterday_KeepsTheOldMeaning()
    {
        var details = Details(Today.AddDays(-1), 30);
        var json = await Json(new AccumulatedCostSettings { Timeframe = TimeframeType.TheLastMonth }, details);

        ShouldBeMeasuredFromToday(json, details);
    }

    [Fact]
    public async Task Live_TheClockIsUtc_AtTheEdgeOfTheDay()
    {
        // 23:30 UTC on 15 December is already 16 December in Kiritimati, and 15 December in Los Angeles.
        var details = Details(Today);
        (await Json(new AccumulatedCostSettings(), details))["totals"]!["anchorDate"]!.GetValue<string>().ShouldBe("2026-12-15");
    }

    [Fact]
    public async Task Input_OldFileWithQueryTo_CountsFromTo()
    {
        var end = new DateOnly(2026, 3, 31);
        var details = Details(end);
        var json = await Json(new AccumulatedCostSettings
            { Input = "costs.json", Timeframe = TimeframeType.Custom, From = new(2026, 2, 1), To = end }, details);

        Total(json, "todaysCost").ShouldBe(31);
        Total(json, "lastSevenDaysCost").ShouldBe(Sum(details, c => c.Date >= end.AddDays(-6)));
    }

    [Fact]
    public async Task Input_OldFileWithoutQuery_CountsFromTheLastDateInTheData()
    {
        var end = new DateOnly(2026, 3, 20);
        var details = Details(end);
        var json = await Json(new AccumulatedCostSettings { Input = "costs.json" }, details);

        Total(json, "todaysCost").ShouldBe(20);
        Total(json, "yesterdayCost").ShouldBe(19);
        json["totals"]!["anchorDate"]!.GetValue<string>().ShouldBe("2026-03-20");
    }

    [Fact]
    public async Task Input_OldFileWithQueryToLaterThanTheData_UsesTheEarlierDate()
    {
        var end = new DateOnly(2026, 3, 20);
        var details = Details(end);
        var json = await Json(new AccumulatedCostSettings { Input = "costs.json", To = new DateOnly(2026, 3, 31) }, details);

        Total(json, "todaysCost").ShouldBe(20);
        json["totals"]!["anchorDate"]!.GetValue<string>().ShouldBe("2026-03-20");
    }

    [Fact]
    public async Task Input_OldFileWithPeriodEndedTwoWeeksAgo_KeepsTheOldMeaning()
    {
        var details = Details(Today.AddDays(-14));
        ShouldBeMeasuredFromToday(await Json(new AccumulatedCostSettings { Input = "costs.json", To = Today.AddDays(-14) }, details), details);
    }

    [Fact]
    public async Task Input_AnchorDateInTheFile_IsUsedExactly_AlsoForAPeriodThatEndedMonthsAgo()
    {
        var end = new DateOnly(2026, 3, 31);
        var details = Details(end, anchorDate: new DateOnly(2026, 4, 2));
        var json = await Json(new AccumulatedCostSettings { Input = "costs.json" }, details);

        json["totals"]!["anchorDate"]!.GetValue<string>().ShouldBe("2026-04-02");
        Total(json, "todaysCost").ShouldBe(0);
        Total(json, "yesterdayCost").ShouldBe(0);
        Total(json, "lastSevenDaysCost").ShouldBe(Sum(details, c => c.Date >= new DateOnly(2026, 3, 27) && c.Date <= new DateOnly(2026, 4, 2)));
    }

    [Fact]
    public async Task Input_OldFileWithDataEndingYesterday_KeepsTheOldMeaning()
    {
        var details = Details(Today.AddDays(-1));
        ShouldBeMeasuredFromToday(await Json(new AccumulatedCostSettings { Input = "costs.json" }, details), details);
    }

    [Fact]
    public async Task Input_JsonRoundTrip_KeepsTheTotals_AlsoWhenReadLater()
    {
        // Created by a live run, with data up to yesterday.
        var details = Details(Today.AddDays(-1));
        var settings = new AccumulatedCostSettings();
        var written = await Capture(() => new JsonOutputFormatter { TimeProvider = Clock() }
            .WriteAccumulatedCost(new AccumulatedCostSettings { Output = OutputFormat.Json }, details));
        var original = JsonNode.Parse(written)!;

        var retriever = JsonCostRetriever.Parse(written, JsonCostRetriever.AccumulatedCost);
        var read = retriever.Accumulated;
        read.AnchorDate.ShouldBe(Today);

        // Three months later, the file is read again.
        var later = new DateOnly(2027, 3, 15);
        settings.Input = "costs.json";
        var again = await Json(settings, read, later);

        foreach (var name in new[] { "todaysCost", "yesterdayCost", "lastSevenDaysCost", "lastThirtyDaysCost", "totalCostInTimeframe" })
            Total(again, name).ShouldBe(Total(original, name), name);
        again["totals"]!["anchorDate"]!.GetValue<string>().ShouldBe("2026-12-15");

        // And the labels say which days these are.
        (await Text(settings, read, later)).ShouldContain("  2026-12-15: 0.00 EUR");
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
