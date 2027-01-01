using System.Globalization;
using AzureCostCli.Commands;
using AzureCostCli.CostApi;
using Moq;
using Shouldly;
using Xunit;

namespace AzureCostCli.Tests.Commands;

/// <summary>Checks that --top, the resource count and the charts of costByResource use the same totals and the same resource comparer.</summary>
[Collection("ConsoleOutputTests")]
public class CostByResourceTopTests
{
    private const string Prefix = "/subscriptions/x/resourceGroups/";

    private static CostResourceItem Row(string resourceId, double cost, string meter = "m") => new(cost, cost * 2,
        resourceId, "type", "EU West", "Usage", "rg1", "Microsoft", "svc", "tier", meter, [], "EUR");

    private static CostResourceItem Res(string name, double cost, string meter = "m") => Row($"{Prefix}rg1/providers/p/t/{name}", cost, meter);

    private static async Task<string> Run(IEnumerable<CostResourceItem> rows, params string[] args)
    {
        var retriever = new Mock<ICostRetriever>();
        retriever.Setup(r => r.RetrieveCostForResources(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
                It.IsAny<bool>(), It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(rows);
        retriever.Setup(r => r.RetrieveCostRowsForTags(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
            It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>())).ReturnsAsync(rows);
        var result = await CommandRunner.Run(retriever.Object,
            ["costByResource", "-s", Guid.NewGuid().ToString(), "--quiet", .. args], culture: "en-US");
        result.ExitCode.ShouldBe(0, result.Error + result.Output);
        return result.Output;
    }

    // A=100, B=50, C=30, six others of about 3.33 (20 in total) and a credit of -60.
    private static List<CostResourceItem> IssueExample() =>
    [
        Res("A", 100), Res("B", 50), Res("C", 30),
        .. Enumerable.Range(1, 6).Select(i => Res($"other{i}", 20.0 / 6)),
        Res("J", -60)
    ];

    private static string Line(string output, string text) => output.Split('\n').Select(l => l.TrimEnd('\r', ' ')).First(l => l.Contains(text));

    [Theory]
    [InlineData("text")]
    [InlineData("console")]
    public async Task SortByLocation_UsesTheLocationsThatAreShown(string format)
    {
        // vm1 gets "eastus, westus", so it comes after vm2.
        var output = await Run([Res("vm1", 1) with { ResourceLocation = "eastus" }, Res("vm2", 1) with { ResourceLocation = "eastus" },
            Res("vm1", 1) with { ResourceLocation = "westus" }], "--sort", "location", "-o", format);

        output.IndexOf("vm2", StringComparison.Ordinal).ShouldBeInRange(0, output.IndexOf("vm1", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData()]
    [InlineData("--top", "3")]
    [InlineData("--top", "5")]
    public async Task Pareto_DoesNotDependOnTop(params string[] top)
    {
        var output = await Run(IssueExample(), ["--chart", "pareto", .. top]);

        output.ShouldContain("3 of 9 resources make up 80");
        output.ShouldContain("not in the chart: -60.00 EUR");
    }

    [Fact]
    public async Task Pareto_WithTop_ShowsTheOthersAndAllCredits()
    {
        var output = await Run(IssueExample(), "--chart", "pareto", "--top", "3");

        output.ShouldContain("3 of 9 resources make up 80");
        output.ShouldContain("90.0%");
        Line(output, "Others (6)").ShouldContain("20.00 EUR");
        output.ShouldContain("not in the chart: -60.00 EUR");
    }

    [Fact]
    public async Task Pareto_WithTop_ReportsCreditsOutsideTheTopList()
    {
        // The credit is the smallest "cost", so it is never in the top list.
        var output = await Run(IssueExample(), "--chart", "pareto", "--top", "2");

        output.ShouldContain("not in the chart: -60.00 EUR");
        Line(output, "Others (7)").ShouldContain("50.00 EUR");
    }

    [Fact]
    public async Task Treemap_WithTop_ReportsAllCredits()
    {
        var output = await Run(IssueExample(), "--chart", "treemap", "--top", "3");

        output.ShouldContain("not in the chart: -60.00 EUR");
        output.ShouldContain("Shows the top 3 of 9 resources");
    }

    [Fact]
    public async Task Pareto_CountsCaseVariantIds_AsOneResource()
    {
        // vm and VM are one resource: 2 resources, and vm makes up 80 %.
        List<CostResourceItem> rows = [Res("vm", 50), Res("VM", 30), Res("small", 20)];

        var output = await Run(rows, "--chart", "pareto");
        output.ShouldContain("1 of 2 resources make up 80");

        output = await Run(rows, "--chart", "pareto", "--top", "5");
        output.ShouldContain("1 of 2 resources make up 80");
    }

    [Fact]
    public async Task Top_TreatsCaseVariantIds_AsOneResource()
    {
        List<CostResourceItem> rows = [Res("vm", 50, "m1"), Res("VM", 30, "m2"), Res("small", 20), Res("tiny", 1)];

        var text = await Run(rows, "-o", "text", "--top", "1");

        text.ShouldContain("Showing top 1 of 3 resources");
        text.ShouldContain("m1");
        text.ShouldContain("m2");
        text.ShouldNotContain("small");
    }

    [Fact]
    public async Task Text_ShowsEachResourceAndMeterOnce()
    {
        List<CostResourceItem> rows = [Res("vm", 50, "m1"), Res("other", 40, "m3"), Res("VM", 30, "m2")];

        var detailed = await Run(rows, "-o", "text");
        detailed.ReplaceLineEndings("\n").ShouldEndWith(string.Join('\n',
            "vm \t type \t EU West \t rg1 \t 80.00 EUR",
            "  + svc \t tier \t m1 \t 50.00 EUR",
            "  + svc \t tier \t m2 \t 30.00 EUR",
            "other \t type \t EU West \t rg1 \t 40.00 EUR",
            "  + svc \t tier \t m3 \t 40.00 EUR",
            ""));

        var merged = await Run(rows, "-o", "text", "--exclude-meter-details");
        merged.ShouldNotContain("+ svc");
    }

    [Theory]
    [InlineData("cost", "many,one,small")]
    [InlineData("cost-asc", "small,one,many")]
    [InlineData("name", "many,one,small")]
    public async Task Text_SortsByTheTotalOfTheResource(string sort, string expected)
    {
        // The most expensive meter is not of the most expensive resource.
        List<CostResourceItem> rows = [Res("one", 60), Res("many", 50, "m1"), Res("many", 45, "m2"), Res("small", 47)];

        var output = await Run(rows, "-o", "text", "--sort", sort);

        output.Split('\n').Where(l => l.Contains(" \t type")).Select(l => l.Split(' ')[0]).ShouldBe(expected.Split(','));
    }

    [Fact]
    public async Task Text_WithUsd_ShowsTheMetersInUsd()
    {
        var output = await Run([Res("vm", 50, "m1")], "-o", "text", "--useUSD");

        Line(output, "+ svc").ShouldEndWith("100.00 USD");
        output.ShouldNotContain("EUR");
    }

    [Theory]
    [InlineData(5, "--exclude-meter-details")]
    [InlineData(8)]
    public async Task Markdown_TableRowsHaveTheSameNumberOfCells(int cells, params string[] options)
    {
        var output = await Run([Res("vm", 50, "m1")], ["-o", "markdown", .. options]);

        var table = output.Split('\n').Where(l => l.StartsWith('|')).ToList();
        table.Count.ShouldBe(3);
        table.ShouldAllBe(l => l.Count(c => c == '|') == cells + 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Console_Table_ShowsEachResourceAndMeterOnce(bool excludeMeterDetails)
    {
        List<CostResourceItem> rows = [Res("vm", 50, "meter-one"), Res("VM", 30, "meter-two")];
        string[] options = excludeMeterDetails ? ["--exclude-meter-details"] : [];

        var output = await Run(rows, options);

        if (excludeMeterDetails)
        {
            output.ShouldNotContain("meter-one");
            output.ShouldNotContain("meter-two");
        }
        else
        {
            output.Split('\n').Count(l => l.Contains("meter-one")).ShouldBe(1);
            output.Split('\n').Count(l => l.Contains("meter-two")).ShouldBe(1);
            output.Split('\n').Count(l => l.Contains("80.00 EUR")).ShouldBe(1);
        }
    }
}
