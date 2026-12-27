using AzureCostCli.Commands;
using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.Commands.Budgets;
using AzureCostCli.Commands.CostByResource;
using AzureCostCli.Commands.DailyCost;
using AzureCostCli.Commands.DetectAnomaly;
using AzureCostCli.Commands.Diff;
using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using Moq;
using Shouldly;
using Xunit;

namespace AzureCostCli.Tests.OutputFormatters;

/// <summary>Checks that the optional charts in the console output get the right numbers.</summary>
[Collection("ConsoleOutputTests")]
public class ConsoleChartTests
{
    private static readonly Guid Subscription = Guid.NewGuid();

    private static Task<string> Capture(Func<ConsoleOutputFormatter, Task> write, DateOnly? today = null)
    {
        var time = new Mock<TimeProvider>();
        time.Setup(t => t.GetUtcNow()).Returns(new DateTimeOffset((today ?? new(2026, 12, 15)).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
        return ConsoleCapture.Run(120, false, () => write(new ConsoleOutputFormatter { TimeProvider = time.Object }));
    }

    [Fact]
    public void DefaultCharts_AreTheExistingOutput()
    {
        new AccumulatedCostSettings().Chart.ShouldBe(CostChart.Breakdown);
        new BudgetsSettings().Chart.ShouldBe(BudgetChart.Table);
        new CostByResourceSettings().Chart.ShouldBe(ResourceChart.Table);
        new DailyCostSettings().Chart.ShouldBe(DailyCostChart.Bars);
        new DetectAnomalySettings().Chart.ShouldBe(AnomalyChart.Bars);
        new DiffSettings().Chart.ShouldBe(DiffChart.Table);
    }

    // ---- diff ----

    private static CostNamedItem Named(string name, double cost) => new(name, cost, cost * 2, "EUR");

    private static AccumulatedCostDetails Details(params CostNamedItem[] services) => new(null, null,
        [new CostItem(new DateOnly(2026, 12, 1), 999, 999, "EUR")], [], services, [], [], null);

    [Theory]
    [InlineData(false, "100.00 EUR", "130.00 EUR", "+30.00 EUR (+30.0")]
    [InlineData(true, "200.00 USD", "260.00 USD", "+60.00 USD (+30.0")]
    public async Task Diff_Waterfall_AddsUpToTheItems(bool useUsd, string source, string target, string change)
    {
        var output = await Capture(f => f.WriteAccumulatedDiffCost(
            new DiffSettings { Subscription = Subscription, Chart = DiffChart.Waterfall, UseUSD = useUsd },
            Details(Named("Kept", 80), Named("Removed", 20)), Details(Named("Kept", 90), Named("New", 40))));

        Line(output, "Source  ").ShouldContain(source);
        Line(output, "Target  ").ShouldContain(target);
        Line(output, "New").ShouldContain("+");
        Line(output, "Removed").ShouldContain("-");
        Line(output, "Change:").ShouldContain(change);
    }

    // ---- accumulatedCost ----

    private static BudgetItem Budget(double amount, string grain = "Monthly", double? spend = 100, double? forecast = null,
        bool hasFilter = false, DateTime? start = null) =>
        new("My budget", "id", amount, grain, start ?? new DateTime(2025, 1, 1), new DateTime(2027, 12, 31),
            spend, "EUR", forecast, "EUR", []) { HasFilter = hasFilter };

    private static Task<string> Cumulative(IReadOnlyList<BudgetItem>? budgets, Action<AccumulatedCostSettings>? change = null, int firstDay = 1)
    {
        var settings = new AccumulatedCostSettings { Subscription = Subscription, Chart = CostChart.Cumulative };
        change?.Invoke(settings);
        CostItem Item(int day, double cost) => new(new DateOnly(2026, 12, day), cost, cost, "EUR");
        var details = new AccumulatedCostDetails(
            new Subscription("id", "", [], "sub", "tenant", "My subscription", "Enabled", new SubscriptionPolicies("", "", "")), null,
            [Item(firstDay, 10), Item(5, 20)], [Item(5, 1000), Item(31, 70)], [], [], [], null) { Budgets = budgets };
        return Capture(f => f.WriteAccumulatedCost(settings, details));
    }

    [Fact]
    public async Task Cumulative_ComparesTheForecastWithTheBudget()
    {
        // 10 + 20 actual and 70 forecast. The forecast for a day with actual costs does not count.
        (await Cumulative([Budget(80)])).ShouldContain("Over budget: The forecast of 100.00 EUR is 20.00 EUR over My budget.");
        (await Cumulative([Budget(150)])).ShouldContain("Within budget: The forecast of 100.00 EUR is 50.00 EUR below My budget.");
    }

    [Fact]
    public async Task Cumulative_LeavesOutBudgetsThatCoverOtherCosts()
    {
        const string none = "No budget covers exactly the same costs and period";
        (await Cumulative([Budget(80, "Annually")])).ShouldContain(none);
        (await Cumulative([Budget(80, "BillingMonth")], s => s.Timeframe = TimeframeType.MonthToDate)).ShouldContain(none);
        (await Cumulative([Budget(80, "BillingMonth")], firstDay: 3)).ShouldContain(none);
        (await Cumulative([Budget(80, hasFilter: true)])).ShouldContain(none);
        (await Cumulative([Budget(80)], s => s.UseUSD = true)).ShouldContain(none);
        (await Cumulative([Budget(80)], firstDay: 3)).ShouldContain(none);
        (await Cumulative([Budget(80)], s => s.Filter = ["ResourceGroupName=x"])).ShouldContain("the costs are filtered");
        (await Cumulative([])).ShouldContain("There are no budgets");
        (await Cumulative(null)).ShouldContain("could not be retrieved");
    }

    [Fact]
    public async Task Cumulative_ComparesBillingMonthBudgets_WithTheBillingMonth() =>
        (await Cumulative([Budget(80, "BillingMonth")])).ShouldContain("Over budget");

    [Fact]
    public async Task Cumulative_KnowsThatTheMonthStartedBeforeTheFirstCost() =>
        (await Cumulative([Budget(80)], s => s.Timeframe = TimeframeType.MonthToDate, firstDay: 3)).ShouldContain("Over budget");

    // ---- budgets ----

    [Theory]
    [InlineData("Monthly", 1, "2026-12-01", "2026-12-31")]
    [InlineData("Quarterly", 4, "2026-10-01", "2026-12-31")]
    [InlineData("Annually", 1, "2026-01-01", "2026-12-31")]
    [InlineData("Quarterly", 2, null, null)]
    [InlineData("Annually", 4, null, null)]
    [InlineData("BillingMonth", 1, null, null)]
    public void BudgetPeriod_IsOnlyUsedWhenItIsKnown(string grain, int startMonth, string? from, string? to)
    {
        var period = ChartData.GetBudgetPeriod(Budget(100, grain, start: new DateTime(2025, startMonth, 1)), new DateOnly(2026, 12, 15));

        period.ShouldBe(from == null ? null : (DateOnly.Parse(from), DateOnly.Parse(to!)));
    }

    [Fact]
    public void BudgetPeriod_IsUnknown_OutsideTheLifetimeOfTheBudget() =>
        ChartData.GetBudgetPeriod(Budget(100), new DateOnly(2030, 1, 1)).ShouldBeNull();

    [Fact]
    public async Task Budgets_Gauge_ComparesWithAnEvenPace()
    {
        var settings = new BudgetsSettings { Subscription = Subscription, Chart = BudgetChart.Gauge };

        // 15 of 30 days is half of the budget.
        var output = await Capture(f => f.WriteBudgets(settings, [Budget(1000, spend: 600, forecast: 1200)]), new DateOnly(2026, 11, 15));

        output.ShouldContain("Spent 600.00 EUR of 1,000.00 EUR (60.0");
        output.ShouldContain("100.00 EUR ahead of an even pace");
        output.ShouldContain("▲ Even spending up to today");
        output.ShouldContain("▲ Budget");

        (await Capture(f => f.WriteBudgets(settings, [Budget(1000, "BillingMonth")]))).ShouldNotContain("pace");
        (await Capture(f => f.WriteBudgets(settings, [Budget(1000, spend: null)]))).ShouldContain("no spend data yet");
        (await Capture(f => f.WriteBudgets(settings, []))).ShouldContain("No budgets found");
    }

    // ---- dailyCosts ----

    private static readonly CostDailyItem[] Daily =
    [
        new(new DateOnly(2026, 11, 1), "steady", 10, 20, "EUR", null),
        new(new DateOnly(2026, 11, 4), "steady", 10, 20, "EUR", null),
        new(new DateOnly(2026, 11, 4), "new", 30, 60, "EUR", null),
        new(new DateOnly(2026, 11, 4), "new", 2, 4, "EUR", null)
    ];

    [Fact]
    public void FillDays_AddsMissingDays_AndSumsDuplicates() =>
        ChartData.FillDays(Daily.Select(d => (d.Date, d.Cost)), new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 4))
            .ShouldBe([10, 0, 0, 42]);

    [Theory]
    [InlineData(DailyCostChart.Calendar)]
    [InlineData(DailyCostChart.Heatmap)]
    [InlineData(DailyCostChart.Sparkline)]
    public async Task DailyCosts_Charts_CountDaysWithoutCosts(DailyCostChart chart)
    {
        var output = await Capture(f => f.WriteDailyCost(new DailyCostSettings { Subscription = Subscription, Chart = chart }, Daily));

        output.ShouldContain("Total 52.00 EUR, 13.00 EUR per day on average. Highest on Wed 4 Nov: 42.00 EUR.");
    }

    [Fact]
    public async Task DailyCosts_Sparkline_ShowsTheChange()
    {
        var output = await Capture(f => f.WriteDailyCost(new DailyCostSettings { Subscription = Subscription, Chart = DailyCostChart.Sparkline }, Daily));

        Line(output, "steady").ShouldContain("█··█");
        Line(output, "steady").ShouldContain("0%");
        Line(output, "new ").ShouldContain("···█");
        Line(output, "new ").ShouldMatch(@"new\s+│$");
    }

    [Fact]
    public async Task DailyCosts_CombinesTheSmallestGroups()
    {
        var settings = new DailyCostSettings { Subscription = Subscription, Chart = DailyCostChart.Heatmap, OthersCutoff = 2 };
        var costs = new[] { 50.0, 5, 3 }.Select((c, i) => new CostDailyItem(new DateOnly(2026, 11, 1), $"g{i}", c, c, "EUR", null));

        Line(await Capture(f => f.WriteDailyCost(settings, costs)), "Others (2)").ShouldContain("8.00 EUR");
    }

    // ---- detectAnomalies ----

    [Fact]
    public async Task Anomalies_Sparkline_ReachesTheDetectionDate()
    {
        var anomaly = new AnomalyDetectionResult
        {
            Name = "group", AnomalyType = AnomalyType.RemovedCost, DetectionDate = new DateOnly(2026, 11, 5), CostDifference = -42, Data = [.. Daily]
        };

        var output = await Capture(f => f.WriteAnomalyDetectionResults(
            new DetectAnomalySettings { Subscription = Subscription, Chart = AnomalyChart.Sparkline }, [anomaly]));

        output.ShouldContain("1 Nov ▂··█· ");
        output.ShouldContain("5 Nov, highest 42.00");
    }

    // ---- costByResource ----

    private static CostResourceItem Resource(string group, string name, double cost) => new(cost, cost * 2,
        $"/subscriptions/x/resourceGroups/{group}/providers/p/t/{name}", "type", "EU West", "Usage", group, "Microsoft", "s", "t", "m", [], "EUR");

    private static Task<string> Resources(ResourceChart chart, CostResourceItem[] items, int count, double total, bool useUsd = false) =>
        Capture(f => f.WriteCostByResource(new CostByResourceSettings { Subscription = Subscription, Chart = chart, UseUSD = useUsd },
            items, count, total, "EUR"));

    [Fact]
    public async Task Resources_Charts_MergeTheMetersOfAResource_AndMentionCredits()
    {
        CostResourceItem[] items = [Resource("rg1", "small", 20), Resource("rg1", "vm", 50), Resource("rg1", "VM", 30), Resource("rg2", "refund", -5)];

        var pareto = await Resources(ResourceChart.Pareto, items, 3, 95);
        Line(pareto, "vm ").ShouldContain("80.00 EUR");
        pareto.ShouldContain("1 of 2 resources make up 80");
        pareto.ShouldContain("not in the chart: -5.00 EUR");

        var treemap = await Resources(ResourceChart.Treemap, items, 3, 190, useUsd: true);
        treemap.ShouldContain("rg1: 200.00 USD");
        treemap.ShouldContain("160.00 USD");
        treemap.ShouldContain("not in the chart: -10.00 USD");
    }

    [Fact]
    public async Task Resources_Pareto_CountsResourcesOutsideTheTop()
    {
        var output = await Resources(ResourceChart.Pareto, [Resource("rg", "a", 60), Resource("rg", "b", 20)], 10, 200);

        Line(output, "Others (8)").ShouldContain("120.00 EUR");
        output.ShouldContain("make up less than 80");
    }

    private static string Line(string output, string text) =>
        output.Split('\n').Select(l => l.TrimEnd('\r', ' ')).First(l => l.Contains(text));
}
