using System.Globalization;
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

    private static Task<string> DiffTreemap(CostNamedItem[] source, CostNamedItem[] target, bool useUsd = false,
        int cutoff = 10, int width = 120, bool color = false, bool unicode = true) =>
        ConsoleCapture.Run(width, color, () => new ConsoleOutputFormatter().WriteAccumulatedDiffCost(
            new DiffSettings { Subscription = Subscription, Chart = DiffChart.Treemap, UseUSD = useUsd, OthersCutoff = cutoff },
            Details(source), Details(target)), unicode);

    [Theory]
    [InlineData(false, "90.00 EUR  +12.5%", "40.00 EUR  new", "Removed (-20.00 EUR)", "+30.00 EUR (+30.0")]
    [InlineData(true, "180.00 USD  +12.5%", "80.00 USD  new", "Removed (-40.00 USD)", "+60.00 USD (+30.0")]
    public async Task Diff_Treemap_ShowsTheChangeAsText(bool useUsd, string kept, string added, string removed, string change)
    {
        var output = await DiffTreemap([Named("Kept", 80), Named("Removed", 20)], [Named("Kept", 90), Named("New", 40)], useUsd);

        output.ShouldContain("Source: 12/01/2026 to 12/01/2026");
        output.ShouldContain(kept);
        output.ShouldContain(added);
        Line(output, "No longer in the target:").ShouldContain(removed);
        Line(output, "Change:").ShouldContain(change);
    }

    [Fact]
    public async Task Diff_Treemap_CalculatesTheChangeOfOthersFromItsItems()
    {
        // Others is B, C and D: from 20 to 60. The removed item and the credit are not part of it.
        var output = await DiffTreemap(
            [Named("A", 100), Named("B", 15), Named("C", 5), Named("Removed", 500), Named("Credit", -7)],
            [Named("A", 100), Named("B", 25), Named("C", 20), Named("D", 15), Named("Credit", -9)], cutoff: 2);

        output.ShouldContain("Others");
        output.ShouldContain("60.00 EUR  +200.0%");
        output.ShouldContain("100.00 EUR  0.0%");
        Line(output, "Credits and refunds").ShouldContain("-9.00 EUR (source: -7.00 EUR)");
    }

    [Fact]
    public async Task Diff_Treemap_CalculatesTheChangeOfOthers_WhenItIsListedBelowTheChart()
    {
        var output = await DiffTreemap([Named("A", 10000), Named("B", 2), Named("C", 2)],
            [Named("A", 10000), Named("B", 2), Named("C", 1)]);

        output.ShouldContain("+ Others: 3.00 EUR, -25.0%");
    }

    [Fact]
    public async Task Diff_Treemap_SplitsCostsThatBecameACredit()
    {
        var output = await DiffTreemap([Named("Kept", 50), Named("Turned", 100), Named("Credit", -7)],
            [Named("Kept", 50), Named("Turned", -5), Named("Credit", -9)]);

        // Together, these are the change: -100 - 14 + 7.
        Line(output, "No longer in the target:").ShouldContain("Turned (-100.00 EUR)");
        Line(output, "Credits and refunds").ShouldContain("-14.00 EUR (source: -7.00 EUR)");
        Line(output, "Change:").ShouldContain("-107.00 EUR");
    }

    [Theory]
    [InlineData(100, 104, "+4.0%", "150;150;150")]
    [InlineData(100, 96, "-4.0%", "150;150;150")]
    [InlineData(100, 105, "+5.0%", "175;121;117")]
    [InlineData(100, 70, "-30.0%", "66;120;196")]
    [InlineData(100, 40, "-60.0%", "10;92;205")]
    [InlineData(100, 5000, ">+999%", "205;28;45")]
    [InlineData(0, 50, "new", "205;28;45")]
    [InlineData(-10, 50, "+60.00 EUR", "205;28;45")]
    public async Task Diff_Treemap_ColorsTheBoxByTheChange(double from, double to, string text, string color)
    {
        var output = await DiffTreemap([Named("Item", from)], [Named("Item", to)], color: true);

        output.ShouldContain(FormattableString.Invariant($"48;2;{color}m{to:N2} EUR  {text}"));
        output.ShouldContain("Lower");
    }

    [Fact]
    public async Task Diff_Treemap_HandlesEmptyPeriods()
    {
        CostNamedItem[] items = [Named("A", 40), Named("B", 30), Named("C", 20), Named("D", 5), Named("E", 5)];

        var noTarget = await DiffTreemap(items, []);
        noTarget.ShouldContain("There are no costs in the target period");
        noTarget.ShouldContain("A (-40.00 EUR), B (-30.00 EUR), C (-20.00 EUR), 2 more (-10.00 EUR)");
        noTarget.ShouldContain("Change: -100.00 EUR (-100.0");

        var noSource = await DiffTreemap([], items);
        noSource.ShouldContain("40.00 EUR  new");
        Line(noSource, "Change:").ShouldNotContain("(");

        (await DiffTreemap([], [])).ShouldNotContain("Change:");
    }

    [Theory]
    [InlineData(12)]
    [InlineData(40)]
    [InlineData(80)]
    public async Task Diff_Treemap_FitsNarrowTerminals_WithoutUnicode(int width)
    {
        CostNamedItem[] source = [Named("Virtual Machines", 500), Named("Storage", 300), Named("Bandwidth", 80)];
        CostNamedItem[] target = [Named("Virtual Machines", 700), Named("Storage", 200), Named("Bandwidth", 90)];

        foreach (var color in new[] { false, true })
        {
            var output = await DiffTreemap(source, target, width: width, color: color, unicode: false);
            var plain = System.Text.RegularExpressions.Regex.Replace(output, @"\x1b\[[\d;]*m", "");

            plain.Split('\n').ShouldAllBe(line => line.TrimEnd('\r').Length <= width);
            if (width < 40)
                continue; // Spectre.Console shortens the title of the panel with a non-ASCII character.

            // The borders are always box-drawing characters. Everything else is ASCII.
            plain.Where(c => c is > '\u007F' and < '\u2500' or > '\u257F').ShouldBeEmpty();
            plain.ShouldContain("+40.0%");
        }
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

    private static Task<string> CumulativeCosts(IReadOnlyList<BudgetItem>? budgets, Action<AccumulatedCostSettings> change, params (DateOnly Date, double Cost)[] costs) =>
        CumulativeDetails(change, costs, details => details with { Budgets = budgets });

    private static Task<string> CumulativeDetails(Action<AccumulatedCostSettings> change, (DateOnly Date, double Cost)[] costs,
        Func<AccumulatedCostDetails, AccumulatedCostDetails> with, DateOnly? today = null)
    {
        var settings = new AccumulatedCostSettings { Subscription = Subscription, Chart = CostChart.Cumulative };
        change(settings);
        var details = new AccumulatedCostDetails(
            new Subscription("id", "", [], "sub", "tenant", "My subscription", "Enabled", new SubscriptionPolicies("", "", "")), null,
            [.. costs.Select(c => new CostItem(c.Date, c.Cost, c.Cost, "EUR"))], [], [], [], [], null);
        return Capture(f => f.WriteAccumulatedCost(settings, with(details)), today);
    }

    [Fact]
    public async Task Cumulative_GivesNoVerdict_ForAPartOfTheBudgetPeriod()
    {
        void FirstDays(AccumulatedCostSettings s) =>
            (s.Timeframe, s.From, s.To) = (TimeframeType.Custom, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 10));
        (DateOnly, double)[] costs = [(new DateOnly(2026, 10, 1), 60), (new DateOnly(2026, 10, 10), 40)];

        var below = await CumulativeCosts([Budget(150)], FirstDays, costs);
        below.ShouldNotContain("Within budget");
        below.ShouldContain("Below budget so far: The total of 100.00 EUR up to 10 Oct is 50.00 EUR below My budget, which runs until 31 Oct.");

        // More costs cannot change this.
        (await CumulativeCosts([Budget(80)], FirstDays, costs)).ShouldContain("Over budget: The total of 100.00 EUR is 20.00 EUR over My budget.");
    }

    [Theory]
    [InlineData("Monthly", TimeframeType.TheLastMonth, "Within budget: The total of 100.00 EUR is 50.00 EUR below My budget.")]
    [InlineData("BillingMonth", TimeframeType.TheLastBillingMonth, "Within budget: The total of 100.00 EUR is 50.00 EUR below My budget.")]
    [InlineData("Quarterly", TimeframeType.TheLastMonth, "Below budget so far: The total of 100.00 EUR up to 31 Oct is 50.00 EUR below My budget, which runs until 31 Dec.")]
    public async Task Cumulative_KnowsThatLastMonthIsComplete_WithoutCostsOnItsLastDay(string grain, TimeframeType timeframe, string expected) =>
        (await CumulativeCosts([Budget(150, grain)], s => s.Timeframe = timeframe,
            (new DateOnly(2026, 10, 1), 60), (new DateOnly(2026, 10, 29), 40))).ShouldContain(expected);

    [Theory]
    [InlineData("2026-10-31", null, TimeframeType.MonthToDate, false)]
    [InlineData("2026-11-01", null, TimeframeType.Custom, true)]
    [InlineData("2026-10-31", null, TimeframeType.Custom, false)]
    // For a file, the day on which it was made counts.
    [InlineData("2026-12-15", "2026-10-31", TimeframeType.MonthToDate, false)]
    // The anchor date of a period that has ended is its last day with costs.
    [InlineData("2026-12-15", "2026-10-31", TimeframeType.TheLastMonth, true)]
    [InlineData("2026-12-15", "2026-10-31", TimeframeType.Custom, true)]
    public async Task Cumulative_GivesNoVerdict_OnTheLastDayOfTheBudgetPeriod(string today, string? anchorDate, TimeframeType timeframe, bool isFinal)
    {
        static DateOnly Date(string date) => DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);

        var output = await CumulativeDetails(s =>
            {
                (s.Timeframe, s.Input) = (timeframe, anchorDate == null ? null : "costs.json");
                if (timeframe == TimeframeType.Custom)
                    (s.From, s.To) = (new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31));
            },
            [(new DateOnly(2026, 10, 1), 60), (new DateOnly(2026, 10, 31), 40)],
            details => details with { Budgets = [Budget(150)], AnchorDate = anchorDate == null ? null : Date(anchorDate) }, Date(today));

        output.ShouldContain(isFinal
            ? "Within budget: The total of 100.00 EUR is 50.00 EUR below My budget."
            : "Below budget so far: The total of 100.00 EUR up to 31 Oct is 50.00 EUR below My budget, which runs until 31 Oct.");
    }

    [Fact]
    public async Task Cumulative_NamesTheForecast_WhenThereIsNothingToDraw() =>
        (await CumulativeDetails(_ => { }, [(new DateOnly(2026, 12, 1), -10)],
            details => details with { Budgets = [], ForecastedCosts = [new CostItem(new DateOnly(2026, 12, 31), 5, 5, "EUR")] }))
        .ShouldContain("nothing to draw. The forecast is -5.00 EUR.");

    [Fact]
    public async Task Cumulative_MentionsThatBudgetsUseActualCosts()
    {
        const string note = "this chart shows the amortized costs";
        (await Cumulative([Budget(150)], s => s.Metric = MetricType.AmortizedCost)).ShouldContain(note);
        (await Cumulative([Budget(150)])).ShouldNotContain(note);
        (await Cumulative([], s => s.Metric = MetricType.AmortizedCost)).ShouldNotContain(note);
    }

    [Fact]
    public async Task Cumulative_ExplainsWhyThereIsNoChart_WithOnlyCredits()
    {
        const string text = "nothing to draw. The total is -12.00 EUR.";
        (DateOnly, double)[] credits = [(new DateOnly(2026, 12, 1), -10), (new DateOnly(2026, 12, 2), -2)];

        var output = await CumulativeCosts([], _ => { }, credits);
        output.ShouldContain(text);
        output.ShouldContain("There are no budgets");

        // The budget line is drawn as usual.
        var withBudget = await CumulativeCosts([Budget(150)], _ => { }, credits);
        withBudget.ShouldNotContain(text);
        withBudget.ShouldContain("My budget: 150.00 EUR ─");
    }

    // ---- budgets ----

    [Theory]
    [InlineData("Monthly", 1, "2026-12-01", "2026-12-31")]
    [InlineData("Quarterly", 4, "2026-10-01", "2026-12-31")]
    [InlineData("Annually", 1, "2026-01-01", "2026-12-31")]
    [InlineData("Quarterly", 2, null, null)]
    [InlineData("Annually", 4, null, null)]
    [InlineData("BillingMonth", 1, null, null)]
    [InlineData("Monthly", 1, "2026-12-01", "2026-12-31", "fa-IR")]
    [InlineData("Quarterly", 4, "2026-10-01", "2026-12-31", "fa-IR")]
    [InlineData("Annually", 1, "2026-01-01", "2026-12-31", "fa-IR")]
    public void BudgetPeriod_IsOnlyUsedWhenItIsKnown(string grain, int startMonth, string? from, string? to, string? cultureName = null)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            if (cultureName != null)
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);

            var period = ChartData.GetBudgetPeriod(Budget(100, grain, start: new DateTime(2025, startMonth, 1)), new DateOnly(2026, 12, 15));

            period.ShouldBe(from == null ? null : (
                DateOnly.ParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateOnly.ParseExact(to!, "yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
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

    [Fact]
    public async Task Budgets_Gauge_ShowsTheForecastInItsOwnCurrency()
    {
        var settings = new BudgetsSettings { Subscription = Subscription, Chart = BudgetChart.Gauge };

        var output = await Capture(f => f.WriteBudgets(settings, [Budget(1000, spend: 600, forecast: 1200) with { ForecastCurrency = "USD" }]));

        output.ShouldContain("Spent 600.00 EUR of 1,000.00 EUR");
        output.ShouldContain("forecast 1,200.00 USD");
        // Cannot be compared with the budget
        output.ShouldNotContain("120.0");
        output.ShouldNotContain("▲ Budget");
        output.ShouldNotContain("Budget ▲");
        var withoutForecast = await Capture(f => f.WriteBudgets(settings, [Budget(1000, spend: 600)]));
        output.Split('\n')[1].ShouldBe(withoutForecast.Split('\n')[1]); // the bar
    }

    [Fact]
    public async Task Budgets_Gauge_HasNoPace_ForAFile()
    {
        // The file can be saved on any earlier day, so the place of today in the period says nothing about its spending.
        var settings = new BudgetsSettings { Subscription = Subscription, Chart = BudgetChart.Gauge, Input = "budgets.json" };

        var output = await Capture(f => f.WriteBudgets(settings, [Budget(1000, spend: 30, forecast: 1200)]), new DateOnly(2026, 12, 31));

        output.ShouldContain("Spent 30.00 EUR of 1,000.00 EUR (3.0");
        output.ShouldContain("forecast 1,200.00 EUR");
        output.ShouldContain("▲ Budget");
        output.ShouldNotContain("pace");
        output.ShouldNotContain("Even spending");
    }

    [Fact]
    public async Task Budgets_Table_FitsInAnOrdinaryTerminal()
    {
        var budget = Budget(1000, forecast: 1200) with
        {
            Notifications = [new Notification("Actual_GreaterThan_80_Percent", true, "GreaterThan", 80, [], [], [])]
        };

        var output = await Capture(f => f.WriteBudgets(new BudgetsSettings { Subscription = Subscription }, [budget]));

        output.ShouldContain("100.00 EUR (10.0");
        Line(output, "Actual_GreaterThan_80_Percent").ShouldContain("80.00");
        output.Split('\n').ShouldAllBe(line => line.TrimEnd().Length <= 120);

        (await Capture(f => f.WriteBudgets(new BudgetsSettings(), [Budget(1000)]))).ShouldNotContain("Notifications");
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
    public async Task DailyCosts_Bars_AreNotBlack()
    {
        var output = await ConsoleCapture.Run(120, true, () => new ConsoleOutputFormatter().WriteDailyCost(new DailyCostSettings(), Daily));

        output.ShouldContain("\e[38;5;1m");
        output.ShouldNotContain("\e[38;5;0m");
    }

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
    public async Task DailyCosts_Sparkline_IsNotNew_WhenThereWereCredits()
    {
        CostDailyItem Item(int day, string name, double cost) => new(new DateOnly(2026, 11, day), name, cost, cost, "EUR", null);

        var output = await Capture(f => f.WriteDailyCost(new DailyCostSettings { Subscription = Subscription, Chart = DailyCostChart.Sparkline },
            [Item(1, "started", 0), Item(4, "started", 30), Item(1, "refunded", 10), Item(2, "refunded", -15), Item(4, "refunded", 20)]));

        Line(output, "started").ShouldMatch(@" new\s+│$");
        Line(output, "refunded").ShouldMatch(@" -\s+│$");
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

    [Fact]
    public async Task Resources_Treemap_CountsOnlyTheResourcesInTheChart()
    {
        // The top 3 of 6 resources, of which 2 have only credits.
        CostResourceItem[] top = [Resource("rg", "a", 60), Resource("rg", "b", 20), Resource("rg", "c", 10)];
        Task<string> Write(CostResourceItem[] items, ResourceTotals totals) => Capture(f => f.WriteCostByResource(
            new CostByResourceSettings { Subscription = Subscription, Chart = ResourceChart.Treemap }, items, 6, 85, "EUR", totals));

        (await Write(top, new ResourceTotals(4, 95, -10))).ShouldContain("Shows the top 3 of 4 resources.");

        // All resources with costs are in the chart.
        var all = await Write([.. top, Resource("rg", "refund", -5)], new ResourceTotals(3, 90, -10));
        all.ShouldNotContain("Shows the top");
        all.ShouldContain("Credits and refunds, not in the chart: -10.00 EUR");
    }

    private static string Line(string output, string text) =>
        output.Split('\n').Select(l => l.TrimEnd('\r', ' ')).First(l => l.Contains(text));
}
