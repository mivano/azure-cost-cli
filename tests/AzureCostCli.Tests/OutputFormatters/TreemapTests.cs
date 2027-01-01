using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using AzureCostCli.OutputFormatters.SpectreConsole;
using Shouldly;
using Spectre.Console;
using Spectre.Console.Rendering;
using Xunit;

namespace AzureCostCli.Tests.OutputFormatters;

[Collection("ConsoleOutputTests")]
public class TreemapTests
{
    private static readonly double[] ManyValues = [4210, 2380, 1420, 960, 780, 620, 410, 330, 280, 190, 12, 0.4, 0.01];

    [Theory]
    [InlineData(100, 20)]
    [InlineData(61, 13)]
    [InlineData(37, 7)]
    [InlineData(20, 40)]
    [InlineData(5, 3)]
    [InlineData(1, 1)]
    public void Boxes_CoverEveryCellExactlyOnce(int width, int height)
    {
        var covered = new int[height, width];

        foreach (var (_, box) in Layout(ManyValues, width, height).Boxes)
            for (var y = box.Top; y < box.Bottom; y++)
            for (var x = box.Left; x < box.Right; x++)
                covered[y, x]++;

        covered.Cast<int>().ShouldAllBe(count => count == 1);
    }

    [Fact]
    public void Boxes_HaveAnAreaProportionalToTheirValue()
    {
        const int width = 200, height = 60;
        var (layout, notDrawn) = Layout([50, 25, 15, 10], width, height);

        notDrawn.ShouldBeNull();

        foreach (var (item, box) in layout)
            ((double)box.Width * box.Height / (width * height)).ShouldBe(item.Value / 100, tolerance: 0.01);
    }

    [Fact]
    public void ItemsTooSmallToDraw_AreCombined_WithoutLosingValue()
    {
        var (layout, notDrawn) = Layout(ManyValues, 80, 16);

        layout.Select(l => l.Item).Append(notDrawn).Count(i => i?.Label == "Others").ShouldBe(1);
        (layout.Sum(l => l.Item.Value) + (notDrawn?.Value ?? 0)).ShouldBe(ManyValues.Sum(), tolerance: 0.0001);
        layout.ShouldAllBe(l => l.Box.Width >= 4 && l.Box.Height >= 1);
    }

    [Theory]
    [InlineData(3, 3)]
    [InlineData(1, 1)]
    [InlineData(0, 5)]
    [InlineData(null, 5)]
    [InlineData(5, 5)]
    public void MaxItems_LimitsTheNumberOfBoxes(int? maxItems, int expected)
    {
        var (layout, _) = Layout([5, 4, 3, 2, 1], 100, 30, maxItems);

        layout.Count.ShouldBe(expected);
        layout.Sum(l => l.Item.Value).ShouldBe(15);
    }

    [Fact]
    public void ManyItems_DoNotTryALayoutForEveryItem()
    {
        var attempts = 0;
        var treemap = new Treemap
        {
            MaxItems = 0,
            DescribeOthers = _ =>
            {
                attempts++;
                return (Color.Black, null);
            }
        };

        var (boxes, notDrawn) = treemap.Layout(Enumerable.Range(0, 3000).Select(i => new TreemapItem($"{i}", 3000 - i)).ToList(), 40, 10);

        // Every box takes at least 4 of the 400 cells. The last attempt combines all items.
        attempts.ShouldBeLessThanOrEqualTo(101);
        (boxes.Sum(b => b.Item.Value) + (notDrawn?.Value ?? 0)).ShouldBe(3000 * 3001 / 2);
    }

    [Fact]
    public void Render_ShowsLabelValueAndPercentage_AndIgnoresValuesItCannotDraw()
    {
        var output = Render(new Treemap
        {
            Height = 8,
            ValueFormatter = value => $"{value:0} kg",
            Items = { new("[Apples]", 75), new("Pears", 25), new("Refund", -10), new("Nothing", 0), new("Bad", double.NaN) }
        }, 60);

        output.ShouldContain("[Apples]");
        output.ShouldContain("75 kg");
        output.ShouldContain("Pears");
        output.ShouldContain(FormattableString.Invariant($"{0.25:P1}"));
        output.ShouldNotContain("Refund");
        output.ShouldNotContain("Nothing");
        output.ShouldNotContain("Bad");
    }

    [Fact]
    public void ItemTooSmallToDraw_IsListedBelowTheChart_InsteadOfHidingTheLargeItem()
    {
        var output = Render(new Treemap { Height = 8, Items = { new("Large", 381.77), new("Tiny", 1.53) } }, 100);

        output.ShouldContain("Large");
        output.ShouldContain(FormattableString.Invariant($"+ Tiny: {1.53:N2}, {0.004:P1}"));
        output.ShouldNotContain("Others");
    }

    [Fact]
    public void Render_WrapsLongLabels_AndKeepsTheNumbers()
    {
        var output = Render(new Treemap { Height = 6, Items = { new("Azure Database for PostgreSQL", 10) } }, 18);

        output.ShouldContain("Azure Database");
        output.ShouldContain("for PostgreSQL");
        output.ShouldContain(FormattableString.Invariant($"{10:N2}"));
        output.ShouldContain(FormattableString.Invariant($"{1:P1}"));
    }

    [Fact]
    public void Render_WithoutDrawableItems_WritesNothing() =>
        Render(new Treemap { Items = { new("Refund", -10) } }, 60).ShouldBeEmpty();

    [Fact]
    public void Render_LeavesOutNumbersThatDoNotFit()
    {
        var output = Render(new Treemap { Height = 5, ShowPercentage = false, Items = { new("Long label", 1234567) } }, 8);

        output.ShouldContain("Long");
        output.ShouldNotContain("1");
    }

    [Theory]
    [InlineData("仮想マシンの名前", 11)]
    [InlineData("👩‍💻 team", 12)]
    [InlineData("line\nbreak", 20)]
    public void Render_KeepsLinesAtTheSameWidth_ForSpecialCharacters(string label, int width)
    {
        var lines = Render(new Treemap { Height = 5, Items = { new(label, 1) } }, width)
            .ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

        lines.Length.ShouldBe(5);
        lines.ShouldAllBe(line => new Segment(line).CellCount() == width);
    }

    [Fact]
    public void Render_UsesTheColorOfTheItem()
    {
        var output = Render(new Treemap { Height = 3, Items = { new("A", 1, new Color(1, 2, 3)) } }, 20, color: true);

        output.ShouldContain("48;2;1;2;3m");
    }

    [Fact]
    public void Render_UsesEachPaletteColorOnce_ThenTheFallback()
    {
        var treemap = new Treemap
        {
            Height = 10,
            Palette = [new Color(1, 1, 1), new Color(2, 2, 2)],
            FallbackColor = new Color(9, 9, 9),
            Items = { new("Small", 10), new("Large", 50), new("Own", 30, new Color(7, 7, 7)), new("Medium", 20) }
        };

        var output = Render(treemap, 80, color: true);

        ColorOf("Large").ShouldBe("1;1;1");
        ColorOf("Own").ShouldBe("7;7;7");
        ColorOf("Medium").ShouldBe("2;2;2");
        ColorOf("Small").ShouldBe("9;9;9");

        string ColorOf(string label) =>
            System.Text.RegularExpressions.Regex.Match(output, $@"48;2;([\d;]+)m{label}").Groups[1].Value;
    }

    [Theory]
    [InlineData(100, 16)]
    [InlineData(60, 10)]
    [InlineData(30, 8)]
    [InlineData(16, 5)]
    public void Detail_IsShownForEveryBox(int width, int height)
    {
        var treemap = new Treemap
        {
            Height = height,
            DescribeOthers = items => (new Color(1, 2, 3), $"sum{items.Count}")
        };
        treemap.Items.AddRange(ManyValues.Select((v, i) => new TreemapItem($"Item {i}", v, Detail: $"<{i}>")));

        var output = Render(treemap, width);

        var (boxes, _) = treemap.Layout(treemap.Items, width, height);
        boxes.ShouldAllBe(b => output.Contains(b.Item.Detail!));
        boxes.Count.ShouldBeGreaterThan(1);
    }

    [Fact]
    public void ChangeScale_HasReadableText_OnEveryColor()
    {
        foreach (var change in new[] { -1, -0.3, -0.1, 0, 0.1, 0.3, 1 })
        {
            var background = ChangeScale.GetColor(change);
            var (a, b) = (Luminance(background), Luminance(ChartText.GetReadableForeground(background)));
            ((Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05)).ShouldBeGreaterThan(4.5, $"{change}");
        }

        static double Luminance(Color color)
        {
            double Linear(byte c) => c / 255.0 <= 0.04045 ? c / 255.0 / 12.92 : Math.Pow((c / 255.0 + 0.055) / 1.055, 2.4);
            return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        }
    }

    [Fact]
    public async Task AccumulatedCost_WithTreemap_ShowsCostsAndMentionsCredits()
    {
        var output = await RenderAccumulatedCost(CostChart.Treemap);

        output.ShouldContain("Virtual Machines");
        output.ShouldContain(FormattableString.Invariant($"{300:N2} EUR"));
        output.ShouldContain("Credits and refunds");
        output.ShouldContain(FormattableString.Invariant($"{-50:N2} EUR"));
        output.ShouldContain("rg-app");
        output.ShouldNotContain("Accumulated cost in EUR");
    }

    [Theory]
    [InlineData(false, 0, "By Service name:18 By Location:5 By Resource Group:10", "60.00 EUR", "30.00 EUR")]
    [InlineData(true, 2, "By Service name:18 By Location:5 By Resource Group:10", "600.00 USD", "Others")]
    public async Task AccumulatedCost_WithTreemap_UsesTheSettings(bool useUsd, int cutoff, string heights, string first, string second)
    {
        CostNamedItem Item(string name, double cost) => new(name, cost, cost * 10, "EUR");
        var output = await RenderAccumulatedCost(new AccumulatedCostSettings { Subscription = Guid.NewGuid(), Chart = CostChart.Treemap, UseUSD = useUsd, OthersCutoff = cutoff },
            [Item("A", 60), Item("B", 30), Item("C", 10)], [Item("EU West", 100)], [Item("rg-a", 60), Item("rg-b", 40)]);

        output.ShouldContain(first);
        output.ShouldContain(second);
        output.Contains("Others").ShouldBe(cutoff == 2);
        output.ShouldNotContain(useUsd ? "EUR" : "USD");

        // The number of lines between the title and the bottom of each panel.
        var panels = output.ReplaceLineEndings("\n").Split("╭─").Skip(2)
            .Select(p => $"{p[..p.IndexOf('─')]}:{p.Split('\n').TakeWhile(l => !l.StartsWith('╰')).Count() - 1}");
        string.Join(' ', panels).ShouldBe(heights);
    }

    [Fact]
    public async Task AccumulatedCost_ByDefault_KeepsTheExistingCharts()
    {
        new AccumulatedCostSettings().Chart.ShouldBe(CostChart.Breakdown);

        (await RenderAccumulatedCost(CostChart.Breakdown)).ShouldContain("Accumulated cost in EUR");
    }

    private static (List<(TreemapItem Item, Treemap.Box Box)> Boxes, TreemapItem? NotDrawn) Layout(double[] values, int width, int height, int? maxItems = null) =>
        new Treemap { MaxItems = maxItems }.Layout(
            values.OrderDescending().Select((v, i) => new TreemapItem($"item{i}", v)).ToList(), width, height);

    private static string Render(IRenderable renderable, int width, bool color = false) =>
        ConsoleCapture.Render(renderable, width, color);

    private static Task<string> RenderAccumulatedCost(CostChart chart)
    {
        CostNamedItem Item(string name, double cost) => new(name, cost, cost, "EUR");
        return RenderAccumulatedCost(new AccumulatedCostSettings { Subscription = Guid.NewGuid(), Chart = chart },
            [Item("Virtual Machines", 300), Item("Storage", 100), Item("Refund", -50)], [Item("EU West", 350)], [Item("rg-app", 350)]);
    }

    private static Task<string> RenderAccumulatedCost(AccumulatedCostSettings settings, CostNamedItem[] services, CostNamedItem[] locations, CostNamedItem[] groups)
    {
        var details = new AccumulatedCostDetails(
            new Subscription("id", "", [], "sub", "tenant", "My subscription", "Enabled", new SubscriptionPolicies("", "", "")), null,
            [new CostItem(new DateOnly(2026, 1, 1), 350, 350, "EUR")], [],
            services, locations, groups, []);

        return ConsoleCapture.Run(160, false, () => new ConsoleOutputFormatter().WriteAccumulatedCost(settings, details));
    }
}
