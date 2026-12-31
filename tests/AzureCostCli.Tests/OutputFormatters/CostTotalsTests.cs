using System.Globalization;
using System.Net;
using System.Text.Json;
using AzureCostCli.Commands;
using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using AzureCostCli.Tests.CostApi;
using Shouldly;

namespace AzureCostCli.Tests.OutputFormatters;

/// <summary>The totals of all formatters count back from the data, not from the clock, so old files still have totals.</summary>
[Collection("ConsoleOutputTests")]
public class CostTotalsTests
{
    // The data ends in 2020, well before the clock. Day 10 is the last day.
    private static readonly DateOnly Last = new(2020, 10, 10);

    private static List<CostItem> OldCosts() =>
    [
        new(Last, 5, 6, "EUR"),
        new(Last.AddDays(-1), 4, 5, "EUR"),
        new(Last.AddDays(-6), 3, 4, "EUR"),
        new(Last.AddDays(-7), 2, 3, "EUR"),
        new(Last.AddDays(-29), 1, 2, "EUR"),
        new(Last.AddDays(-30), 100, 200, "EUR")
    ];

    private static AccumulatedCostDetails Details() => new(
        new Subscription("id", "", [], "sub", "tenant", "My subscription", "Enabled", new SubscriptionPolicies("", "", "")),
        null, OldCosts(), [], [], [], [], null);

    [Fact]
    public void Anchor_IsTheLastDayInTheData_WhenThatIsBeforeToday()
    {
        CostTotals.GetAnchor(OldCosts(), new DateOnly(2026, 12, 31)).ShouldBe(Last);
    }

    [Fact]
    public void Anchor_IsToday_WhenTheDataEndsToday()
    {
        CostTotals.GetAnchor(OldCosts(), Last).ShouldBe(Last);
        CostTotals.GetAnchor(OldCosts(), Last.AddDays(-3)).ShouldBe(Last.AddDays(-3));
    }

    [Fact]
    public void Anchor_IsToday_WhenThereAreNoCosts()
    {
        CostTotals.GetAnchor([], Last).ShouldBe(Last);
    }

    [Theory]
    [InlineData(false, 5, 4, 12, 15)]
    [InlineData(true, 6, 5, 15, 20)]
    public void Calculate_CountsBackFromTheLastDayOfOldData(bool useUsd, double today, double yesterday, double week, double month)
    {
        var totals = CostTotals.Calculate(OldCosts(), new DateTime(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc), useUsd);

        totals.TodayLabel.ShouldBe(Last.ToString("d"));
        totals.YesterdayLabel.ShouldBe(Last.AddDays(-1).ToString("d"));
        totals.Anchor.ShouldBe(Last);
        totals.Today.ShouldBe(today);
        totals.Yesterday.ShouldBe(yesterday);
        totals.LastSevenDays.ShouldBe(week);
        totals.LastThirtyDays.ShouldBe(month);
    }

    [Fact]
    public async Task Json_HasTotalsForOldData()
    {
        var output = await Capture(() => new JsonOutputFormatter().WriteAccumulatedCost(
            new AccumulatedCostSettings { Output = OutputFormat.Json }, Details()));

        var totals = JsonDocument.Parse(output).RootElement.GetProperty("totals");
        totals.GetProperty("anchorDate").GetString().ShouldBe("2020-10-10");
        totals.GetProperty("todaysCost").GetDouble().ShouldBe(5);
        totals.GetProperty("yesterdayCost").GetDouble().ShouldBe(4);
        totals.GetProperty("lastSevenDaysCost").GetDouble().ShouldBe(12);
        totals.GetProperty("lastThirtyDaysCost").GetDouble().ShouldBe(15);
    }

    [Fact]
    public async Task Text_HasTotalsForOldData()
    {
        var output = await Capture(() => new TextOutputFormatter().WriteAccumulatedCost(
            new AccumulatedCostSettings { Output = OutputFormat.Text }, Details()));

        output.ShouldContain("10/10/2020: 5.00 EUR");
        output.ShouldContain("10/09/2020: 4.00 EUR");
        output.ShouldNotContain("Today:");
        output.ShouldContain("Last 7 days: 12.00 EUR");
        output.ShouldContain("Last 30 days: 15.00 EUR");
    }

    [Fact]
    public async Task Markdown_HasTotalsForOldData()
    {
        var output = await Capture(() => new MarkdownOutputFormatter().WriteAccumulatedCost(
            new AccumulatedCostSettings { Output = OutputFormat.Markdown }, Details()));

        output.ShouldContain("|10/10/2020|5.00 EUR|");
        output.ShouldContain("|10/09/2020|4.00 EUR|");
        output.ShouldNotContain("|Today|");
        output.ShouldContain("|Last 7 days|12.00 EUR|");
        output.ShouldContain("|Last 30 days|15.00 EUR|");
    }

    private static async Task<string> Capture(Func<Task> write)
    {
        var originalOut = Console.Out;
        var originalCulture = CultureInfo.CurrentCulture;
        using var writer = new StringWriter();
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            Console.SetOut(writer);
            await write();
            return writer.ToString();
        }
        finally
        {
            Console.SetOut(originalOut);
            CultureInfo.CurrentCulture = originalCulture;
        }
    }
}

[Collection("ConsoleOutputTests")]
public class BudgetDateParsingTests
{
    [Fact]
    public async Task Budgets_KeepTheUtcDatesOfTheApi_InEveryTimeZone()
    {
        var retriever = new FakeAzure((_, _) => FakeAzure.Json("""
            {"value":[
              {"id":"/b/1","name":"quarterly","properties":{"amount":100,"timeGrain":"Quarterly",
                "timePeriod":{"startDate":"2026-01-01T00:00:00Z","endDate":"2026-12-31T00:00:00Z"}}},
              {"id":"/b/2","name":"annual","properties":{"amount":100,"timeGrain":"Annually",
                "timePeriod":{"startDate":"2026-02-01T00:00:00Z","endDate":"2027-01-31T00:00:00Z"}}}
            ]}
            """)).CreateRetriever();

        var budgets = (await retriever.RetrieveBudgets(false, Scope.Subscription(FakeAzure.SubscriptionId))).ToList();

        budgets.ForEach(b =>
        {
            b.StartDate.Kind.ShouldBe(DateTimeKind.Utc);
            b.EndDate.Kind.ShouldBe(DateTimeKind.Utc);
        });
        budgets[0].StartDate.ShouldBe(new DateTime(2026, 1, 1));
        budgets[0].EndDate.ShouldBe(new DateTime(2026, 12, 31));
        budgets[1].StartDate.ShouldBe(new DateTime(2026, 2, 1));
        budgets[1].EndDate.ShouldBe(new DateTime(2027, 1, 31));
        // Not null: the period of a quarterly budget that starts on 1 January is known.
        ChartData.GetBudgetPeriod(budgets[0], new DateOnly(2026, 5, 15)).ShouldBe((new DateOnly(2026, 4, 1), new DateOnly(2026, 6, 30)));
        // Not January: the start of an annual budget in February is not read as a January start.
        ChartData.GetBudgetPeriod(budgets[1], new DateOnly(2026, 5, 15)).ShouldBeNull();
    }

    private const string OldBudget = """
        {"Name":"b","Id":"/subscriptions/00000000-0000-0000-0000-000000000001/budgets/b","Amount":100,"TimeGrain":"Quarterly",
         "StartDate":"2025-12-31T16:00:00-08:00","EndDate":"2026-12-30T16:00:00-08:00",
         "CurrentSpendAmount":null,"CurrentSpendCurrency":null,"ForecastAmount":null,"ForecastCurrency":null,"Notifications":null}
        """;

    [Theory]
    [InlineData("budgets", "[" + OldBudget + "]")]
    [InlineData("accumulatedCost", """{"totals":{},"cost":[],"forecastedCosts":[],"byServiceNames":[],"ByLocation":[],"ByResourceGroup":[],"budgets":[""" + OldBudget + "]}")]
    public async Task InputFiles_WithOffsetBudgetDatesFromEarlierVersions_AreReadAsUtc(string command, string json)
    {
        // The same moment in time as 2026-01-01 00:00 UTC, whatever the time zone of the host.
        var retriever = JsonCostRetriever.Parse(json, command);

        var budget = (await retriever.RetrieveBudgets(false, Scope.Subscription(FakeAzure.SubscriptionId))).Single();

        budget.StartDate.ShouldBe(new DateTime(2026, 1, 1));
        budget.StartDate.Kind.ShouldBe(DateTimeKind.Utc);
        budget.EndDate.ShouldBe(new DateTime(2026, 12, 31));
        budget.EndDate.Kind.ShouldBe(DateTimeKind.Utc);
        ChartData.GetBudgetPeriod(budget, new DateOnly(2026, 5, 15)).ShouldNotBeNull();
    }

    [Fact]
    public void NormalizeBudgetDates_ConvertsLocalDatesToUtc()
    {
        var local = new DateTime(2026, 1, 1, 1, 0, 0, DateTimeKind.Local);
        var budget = new BudgetItem("b", "/b", 1, "Monthly", local, local, null, "", null, "", []);

        var result = JsonCostRetriever.NormalizeBudgetDates(budget);

        result.StartDate.ShouldBe(local.ToUniversalTime());
        result.StartDate.Kind.ShouldBe(DateTimeKind.Utc);
    }

    [Theory]
    [InlineData("2026-01-01T00:00:00Z", 2026, 1, 1)]
    [InlineData("2026-12-31T00:00:00+00:00", 2026, 12, 31)]
    public void ParseBudgetDate_IsUtcMidnight(string value, int year, int month, int day)
    {
        var date = AzureCostApiRetriever.ParseBudgetDate(value);

        date.ShouldBe(new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc));
        date.Kind.ShouldBe(DateTimeKind.Utc);
    }
}
