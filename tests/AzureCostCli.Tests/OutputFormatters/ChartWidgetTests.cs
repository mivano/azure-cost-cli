using AzureCostCli.OutputFormatters.SpectreConsole;
using Shouldly;
using Spectre.Console;
using Spectre.Console.Rendering;
using Xunit;

namespace AzureCostCli.Tests.OutputFormatters;

[Collection("ConsoleOutputTests")]
public class ChartWidgetTests
{
    private static string[] Lines(IRenderable chart, int width = 80, bool unicode = true) =>
        ConsoleCapture.Render(chart, width, unicode: unicode).Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

    // ---- Waterfall ----

    private static Waterfall CreateWaterfall(double start, params (string Label, double Change)[] steps)
    {
        var chart = new Waterfall { StartValue = start };
        chart.Steps.AddRange(steps.Select(s => new WaterfallStep(s.Label, s.Change)));
        return chart;
    }

    [Fact]
    public void Waterfall_BarsConnect_FromStartToEnd()
    {
        var lines = Lines(CreateWaterfall(100, ("Up", 50), ("Down", -70)));

        lines[0].ShouldStartWith("Start");
        lines[1].ShouldStartWith("Up");
        lines[2].ShouldStartWith("Down");
        lines[3].ShouldStartWith("End");
        lines[1].IndexOf('█').ShouldBe(lines[0].LastIndexOf('█') + 1);
        lines[2].LastIndexOfAny(['█', '▒']).ShouldBe(lines[1].LastIndexOf('█'));
        lines[2].IndexOfAny(['█', '▒']).ShouldBe(lines[3].LastIndexOf('█') + 1);
        lines[3].ShouldEndWith("80.00");
    }

    [Fact]
    public void Waterfall_CombinesTheSmallestChanges_WithoutLosingValue()
    {
        var chart = CreateWaterfall(100, ("A", 40), ("B", -30), ("C", 5), ("D", -2), ("Same", 0));
        chart.MaxSteps = 3;

        var steps = chart.GetVisibleSteps();

        steps.Select(s => s.Label).ShouldBe(["A", "B", "Others (2)"]);
        steps[2].Change.ShouldBe(3);
        (chart.StartValue + steps.Sum(s => s.Change)).ShouldBe(chart.EndValue);
    }

    [Fact]
    public void Waterfall_CountsSmallChanges_WhenTheyAddUp()
    {
        // The last one is the rounding noise of adding up the same costs.
        var chart = CreateWaterfall(100, ("A", 40), ("B", 0.004), ("C", 0.003), ("Same", 0), ("Noise", -5.5e-17));

        chart.GetVisibleSteps().Select(s => s.Label).ShouldBe(["A", "Others (2)"]);
    }

    [Fact]
    public void Waterfall_SmallChangesOnLargeTotals_StayVisible_AndMentionTheAxis()
    {
        var lines = Lines(CreateWaterfall(10_000, ("Up", 200), ("Down", -100)));

        lines[1].Count(c => c == '█').ShouldBeGreaterThan(10);
        lines[0].ShouldContain("╱╱");
        lines[4].ShouldBe("The bars do not start at zero, but at 9,900.00.");
    }

    [Theory]
    [InlineData(100, 300, 0)] // Large changes: start at zero.
    [InlineData(100, 100, 0)] // No changes.
    [InlineData(100, 150, 75)]
    [InlineData(-20, 100, -20)]
    [InlineData(900, 1000, 850)]
    public void Waterfall_AxisStart(double low, double high, double expected) =>
        Waterfall.GetAxisStart([low, high]).ShouldBe(expected);

    [Theory]
    [InlineData(0, 100)]
    [InlineData(100, -150)]
    [InlineData(0, 0)]
    public void Waterfall_HandlesZeroAndNegativeTotals(double start, double change) =>
        Lines(CreateWaterfall(start, ("Step", change))).ShouldContain(l => l.StartsWith("End"));

    // ---- Calendar ----

    [Fact]
    public void Calendar_PutsEveryDayInTheRowOfItsWeekday()
    {
        var chart = new CalendarHeatmap();
        for (var date = new DateOnly(2026, 11, 1); date.Month == 11; date = date.AddDays(1))
            chart.Values[date] = date.Day;

        var lines = Lines(chart);

        // The first of November 2026 is a Sunday, the first day of the week in the invariant culture.
        lines[0].ShouldContain("Nov");
        lines[1].ShouldStartWith("Sun");
        Numbers(lines[1]).ShouldBe([1, 8, 15, 22, 29]);
        Numbers(lines[7]).ShouldBe([7, 14, 21, 28]);
        Enumerable.Range(1, 7).SelectMany(i => Numbers(lines[i])).Order().ShouldBe(Enumerable.Range(1, 30));
    }

    [Theory]
    [InlineData("2026-09-28", "2026-10-31", "Sep  Oct")] // The first of October is in the first week.
    [InlineData("2026-10-01", "2026-11-14", "Oct                      Nov")]
    [InlineData("2026-10-20", "2026-11-14", "Oct       Nov")]
    [InlineData("2026-10-25", "2026-11-14", "Oct  Nov")]
    [InlineData("2026-09-28", "2026-10-03", "Sep/Oct")] // One week
    [InlineData("2026-12-27", "2027-01-02", "Dec/Jan")]
    [InlineData("2026-10-04", "2026-10-10", "Oct")]
    public void Calendar_NamesEveryMonth(string from, string to, string expected)
    {
        var chart = new CalendarHeatmap();
        var last = DateOnly.ParseExact(to, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        for (var date = DateOnly.ParseExact(from, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture); date <= last; date = date.AddDays(1))
            chart.Values[date] = 1;

        var lines = Lines(chart);
        lines[0].Trim().ShouldBe(expected);
        Enumerable.Range(1, 7).Sum(i => Numbers(lines[i]).Count).ShouldBe(chart.Values.Count);
    }

    [Fact]
    public void Calendar_ContinuesOnANextBlock_WhenItDoesNotFit()
    {
        var chart = new CalendarHeatmap();
        for (var i = 0; i < 365; i++)
            chart.Values[new DateOnly(2026, 1, 1).AddDays(i)] = 1;

        var lines = Lines(chart, 60);

        lines.Where(l => l.Length > 3 && "Sun Mon Tue Wed Thu Fri Sat".Contains(l[..3])).Sum(l => Numbers(l).Count).ShouldBe(365);
        lines.ShouldAllBe(l => l.Length <= 60);
    }

    private static List<int> Numbers(string line) =>
        System.Text.RegularExpressions.Regex.Matches(line, @"\d+").Select(m => int.Parse(m.Value)).ToList();

    // ---- Heatmap ----

    private static Heatmap CreateHeatmap(int columns)
    {
        var chart = new Heatmap { GroupSize = 7 };
        chart.ColumnLabels.AddRange(Enumerable.Range(1, columns).Select(i => $"c{i}"));
        chart.Rows.Add(new HeatmapRow("low", Enumerable.Repeat(1.0, columns).ToList()));
        chart.Rows.Add(new HeatmapRow("high", Enumerable.Repeat(100.0, columns).ToList()));
        chart.Rows.Add(new HeatmapRow("none", new double[columns]));
        return chart;
    }

    [Fact]
    public void Heatmap_WithoutColors_ShowsLevelsAsCharacters()
    {
        var lines = Lines(CreateHeatmap(5));

        lines[1].ShouldContain(new string('·', 20));
        lines[2].ShouldContain(new string('█', 20));
        lines[3].ShouldMatch(@"^none\s+0\.00$");
        lines.ShouldNotContain(l => l.Contains("average"));
    }

    [Fact]
    public void Heatmap_AveragesWholeWeeks_WhenThereAreTooManyColumns()
    {
        var lines = Lines(CreateHeatmap(365));

        lines[2].Count(c => c == '█').ShouldBe(53);
        lines[2].ShouldEndWith("36,500.00");
        lines.ShouldContain("Each cell is the average of 7 columns.");
        lines.ShouldAllBe(l => l.Length <= 80);
    }

    [Fact]
    public void Charts_ShowCharacters_WhenColorsAreNotWritten()
    {
        // Such as when the output goes to a file, while the terminal supports colors.
        ConsoleCapture.Render(CreateHeatmap(5), 80, color: true, ansi: false).ShouldContain(new string('█', 20));
        ConsoleCapture.Render(new AreaChart { Points = { new("a", 1), new("b", 1) } }, 80, color: true, ansi: false)
            .ShouldContain(new string('█', 20));
    }

    // ---- Sparkline ----

    [Fact]
    public void Sparkline_ScalesFromZero()
    {
        ConsoleCapture.Render(new Sparkline([0, 1, 4, 8]), 80).Trim().ShouldBe("·▁▄█");
        ConsoleCapture.Render(new Sparkline([100, 101]), 80).Trim().ShouldBe("██");
        ConsoleCapture.Render(new Sparkline([]), 80).Trim().ShouldBe("");
        ConsoleCapture.Render(new Sparkline([0, 8]), 80, unicode: false).Trim().ShouldBe("_#");
    }

    [Fact]
    public void Sparkline_AveragesAndKeepsTheHighlight_WhenItDoesNotFit()
    {
        var values = Enumerable.Range(0, 140).Select(i => i / 7 == 10 ? 10.0 : 1).ToList();

        var output = ConsoleCapture.Render(new Sparkline(values) { GroupSize = 7, MaxWidth = 30, HighlightIndex = 72 }, 80, color: true);

        output.Count(c => "▁▂▃▄▅▆▇█".Contains(c)).ShouldBe(20);
        output.ShouldContain("38;2;235;98;99m█");
    }

    // ---- Area chart ----

    [Theory]
    [InlineData(4, 1)]
    [InlineData(100, 25)]
    [InlineData(12_209, 5000)]
    [InlineData(0.8, 0.2)]
    public void AreaChart_UsesRoundTicks(double max, double expected) =>
        AreaChart.GetTickSize(max).ShouldBe(expected, tolerance: 0.0001);

    [Theory]
    [InlineData(3)]
    [InlineData(31)]
    [InlineData(500)]
    public void AreaChart_ReachesTheLastPoint_AndShowsLines(int count)
    {
        var chart = new AreaChart { Lines = { new("Limit", count * 2) } };
        chart.Points.AddRange(Enumerable.Range(1, count).Select(i => new AreaChartPoint($"p{i}", i, i == count)));

        var lines = Lines(chart);

        lines.ShouldContain(l => l.Contains("Limit ──"));
        lines.ShouldContain(l => l.Contains("Projected"));
        lines[13].ShouldEndWith("▒");
        lines.ShouldAllBe(l => l.Length <= 80);
    }

    [Fact]
    public void AreaChart_ShowsEveryCharacterOfALineLabel()
    {
        var chart = new AreaChart { Points = { new("a", 1), new("b", 2) }, Lines = { new("予算👩‍💻 limit: 1.50", 1.5) } };

        var line = Lines(chart).Single(l => l.Contains('─') && !l.Contains('└'));

        line.ShouldContain("─ 予算👩‍💻 limit: 1.50 ─");
        new Segment(line).CellCount().ShouldBe(Lines(chart).Where(l => l.Contains('│')).Max(l => new Segment(l).CellCount()));
    }

    // ---- Gauge ----

    [Fact]
    public void Gauge_ShowsValueProjectionAndMarkers()
    {
        var lines = Lines(new Gauge { Value = 50, ProjectedValue = 75, Markers = { new("Now", 60) } }, 40);

        lines[0].ShouldBe(new string('█', 20) + new string('▒', 10) + new string('░', 10));
        lines[1].IndexOf('▲').ShouldBe(23);
        lines[1].ShouldEndWith("▲ Now");
    }

    [Fact]
    public void Gauge_GrowsBeyondTheMaximum_AndKeepsAllMarkers()
    {
        var lines = Lines(new Gauge { Value = 200, Markers = { new("Limit", 100), new("Close", 98), new("End", 200) } }, 40);

        lines[0].ShouldBe(new string('█', 40));
        var text = string.Join('\n', lines);
        text.ShouldContain("Limit");
        text.ShouldContain("Close");
        text.ShouldContain("End ▲");
        lines.ShouldAllBe(l => l.Length <= 40);
    }

    // ---- Pareto ----

    [Fact]
    public void Pareto_SortsItems_AndCountsUpToTheThreshold()
    {
        var chart = new ParetoChart { MaxItems = 3, Items = { new("small", 5), new("big", 60), new("credit", -10), new("medium", 25), new("tiny", 10) } };

        chart.CountToThreshold.ShouldBe(2);
        var lines = Lines(chart);
        lines[0].ShouldMatch(@"^big .*█.* 60\.00 +60\.0 ?%$");
        lines[1].ShouldMatch(@"^medium .* 25\.00 +85\.0 ?%$");
        lines[2].ShouldMatch(@"^Others \(2\) +15\.00 +100\.0 ?%$");
    }

    [Fact]
    public void Pareto_UsesTheFullTotal_WhenItemsAreMissing()
    {
        var chart = new ParetoChart { Total = 200, TotalCount = 12, Items = { new("a", 60), new("b", 40) } };

        chart.CountToThreshold.ShouldBeNull();
        Lines(chart)[2].ShouldMatch(@"^Others \(10\) +100\.00 +100\.0 ?%$");
    }

    // ---- Nested treemap ----

    [Fact]
    public void Treemap_DrawsChildrenBelowTheTitleOfTheirGroup()
    {
        var lines = Lines(new Treemap
        {
            Height = 12,
            Items = { new("group", 100, Children: [new("first", 60), new("second", 40)]) }
        });

        lines[0].ShouldContain("group: 100.00");
        string.Join('\n', lines.Skip(1)).ShouldContain("first");
        string.Join('\n', lines.Skip(1)).ShouldContain("second");
        lines.Take(12).ShouldAllBe(l => l.Length <= 80);
    }

    // ---- All ----

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(30)]
    [InlineData(200)]
    public void EveryChart_FitsAnyWidth(int width)
    {
        var calendar = new CalendarHeatmap { Values = { [new DateOnly(2026, 1, 1)] = 1 } };
        var pareto = new ParetoChart { Items = { new("仮想マシン [x]\n", 5), new("b", 1) } };
        var area = new AreaChart { Points = { new("a", 1), new("b", 2) }, Lines = { new("仮想マシン", 1) } };
        IRenderable[] charts =
        [
            CreateWaterfall(5, ("仮想マシン [x]\n", 3), ("b", -1)), calendar, CreateHeatmap(30), pareto, area,
            new Sparkline([1, 2, 3]), new Gauge { Value = 5, Markers = { new("仮想マシン", 50) } }
        ];

        foreach (var chart in charts)
            foreach (var unicode in new[] { true, false })
                foreach (var line in Lines(chart, width, unicode))
                    if (width >= 30) // Numbers are never shortened, so they need some room.
                        new Segment(line).CellCount().ShouldBeLessThanOrEqualTo(width, $"{chart.GetType().Name}: {line}");
    }
}
