using AzureCostCli.Commands.DetectAnomaly;
using AzureCostCli.CostApi;
using Shouldly;
using Xunit;
using AnomalyType = AzureCostCli.Commands.DetectAnomaly.AnomalyType;

namespace AzureCostCli.Tests.Commands;

public class CostAnalyzerTests
{
    private static DetectAnomalySettings DefaultSettings(int ingestionLagDays = 2) => new()
    {
        RecentActivityDays = 7,
        SignificantChange = 0.75,
        SteadyGrowthDays = 7,
        ThresholdCost = 2.00,
        ExcludeRemovedCosts = false,
        IngestionLagDays = ingestionLagDays
    };

    private static CostDailyItem Item(DateOnly date, double cost, string name = "rg-app") =>
        new(date, name, cost, cost, "USD", null);

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    private static List<CostDailyItem> BuildWeeklyPattern(int days, double weekdayCost, double weekendCost, DateOnly endDate)
    {
        var items = new List<CostDailyItem>(days);
        var start = endDate.AddDays(-(days - 1));
        for (int i = 0; i < days; i++)
        {
            var date = start.AddDays(i);
            var isWeekend = date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            items.Add(Item(date, isWeekend ? weekendCost : weekdayCost));
        }

        return items;
    }

    [Fact]
    public void AnalyzeCost_EmptyInput_ReturnsEmptyList()
    {
        var analyzer = new CostAnalyzer(DefaultSettings());

        analyzer.AnalyzeCost(new List<CostDailyItem>()).ShouldBeEmpty();
    }

    [Fact]
    public void Settings_IngestionLagDays_DefaultsToTwo()
    {
        new DetectAnomalySettings().IngestionLagDays.ShouldBe(2);
    }

    [Theory]
    [InlineData(14)]
    [InlineData(28)]
    public void AnalyzeCost_RepeatingWeekendPattern_DoesNotFlagMondayAsSignificantChange(int days)
    {
        var items = BuildWeeklyPattern(days, weekdayCost: 100, weekendCost: 20, endDate: Today);
        var analyzer = new CostAnalyzer(DefaultSettings());

        var results = analyzer.AnalyzeCost(items);

        results.ShouldNotContain(r => r.AnomalyType == AnomalyType.SignificantChange);
    }

    [Fact]
    public void AnalyzeCost_RealSpikeAboveSeasonalBaseline_DetectsSignificantChange()
    {
        var items = BuildWeeklyPattern(28, weekdayCost: 100, weekendCost: 20, endDate: Today);
        items[^1] = items[^1] with { Cost = 250, CostUsd = 250 };
        var expectedBaseline = items[^1].Date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 20 : 100;
        var analyzer = new CostAnalyzer(DefaultSettings());

        var results = analyzer.AnalyzeCost(items);

        var anomaly = results.Where(r => r.AnomalyType == AnomalyType.SignificantChange).ShouldHaveSingleItem();
        anomaly.DetectionDate.ShouldBe(Today);
        anomaly.CostDifference.ShouldBe(250 - expectedBaseline);
    }

    [Fact]
    public void AnalyzeCost_PriorSingleOutlier_DoesNotMaskNewSpikeWithMedianMad()
    {
        var today = Today;
        var items = new List<CostDailyItem>
        {
            Item(today.AddDays(-21), 100),
            Item(today.AddDays(-14), 500), // historical spike
            Item(today.AddDays(-7), 100),
            Item(today, 200)
        };
        var analyzer = new CostAnalyzer(DefaultSettings());

        var results = analyzer.AnalyzeCost(items);

        var anomaly = results.Where(r => r.AnomalyType == AnomalyType.SignificantChange).ShouldHaveSingleItem();
        anomaly.DetectionDate.ShouldBe(today);
        anomaly.CostDifference.ShouldBe(100);
    }

    [Fact]
    public void AnalyzeCost_HighVarianceSameWeekday_SuppressesNormalSwingWithMad()
    {
        var today = Today;
        var items = new List<CostDailyItem>
        {
            Item(today.AddDays(-21), 50),
            Item(today.AddDays(-14), 100),
            Item(today.AddDays(-7), 150),
            Item(today, 180) // +80% over median, but modified z-score is ~1.08 <= 3.5
        };
        var analyzer = new CostAnalyzer(DefaultSettings());

        var results = analyzer.AnalyzeCost(items);

        results.ShouldNotContain(r => r.AnomalyType == AnomalyType.SignificantChange);
    }

    [Fact]
    public void AnalyzeCost_HighVarianceSameWeekday_DetectsExtremeOutlier()
    {
        var today = Today;
        var items = new List<CostDailyItem>
        {
            Item(today.AddDays(-21), 50),
            Item(today.AddDays(-14), 100),
            Item(today.AddDays(-7), 150),
            Item(today, 400) // modified z-score > 3.5
        };
        var analyzer = new CostAnalyzer(DefaultSettings());

        var results = analyzer.AnalyzeCost(items);

        var anomaly = results.Where(r => r.AnomalyType == AnomalyType.SignificantChange).ShouldHaveSingleItem();
        anomaly.DetectionDate.ShouldBe(today);
        anomaly.CostDifference.ShouldBe(300);
    }

    [Fact]
    public void AnalyzeCost_PriorLaggedZeroWeekday_DoesNotCauseFalseRecoverySpike()
    {
        var today = Today;
        var items = new List<CostDailyItem>
        {
            Item(today.AddDays(-14), 100),
            Item(today.AddDays(-7), 0),
            Item(today, 100)
        };
        var analyzer = new CostAnalyzer(DefaultSettings());

        var results = analyzer.AnalyzeCost(items);

        results.ShouldNotContain(r => r.AnomalyType == AnomalyType.SignificantChange);
    }

    [Fact]
    public void AnalyzeCost_ShortHistoryWithoutSeasonalBaseline_DetectsAdjacentDaySpike()
    {
        var today = Today;
        var items = new List<CostDailyItem>
        {
            Item(today.AddDays(-2), 10),
            Item(today.AddDays(-1), 10),
            Item(today, 50)
        };
        var analyzer = new CostAnalyzer(DefaultSettings());

        var results = analyzer.AnalyzeCost(items);

        var anomaly = results.Where(r => r.AnomalyType == AnomalyType.SignificantChange).ShouldHaveSingleItem();
        anomaly.DetectionDate.ShouldBe(today);
        anomaly.CostDifference.ShouldBe(40);
    }

    [Fact]
    public void AnalyzeCost_MissingDayGapInShortHistory_DoesNotTriggerCrossGapSpike()
    {
        var today = Today;
        var items = new List<CostDailyItem>
        {
            Item(today.AddDays(-2), 10),
            Item(today, 50)
        };
        var analyzer = new CostAnalyzer(DefaultSettings());

        var results = analyzer.AnalyzeCost(items);

        results.ShouldNotContain(r => r.AnomalyType == AnomalyType.SignificantChange);
    }

    [Fact]
    public void AnalyzeCost_ZeroPriorDayCost_DoesNotEmitDuplicateSignificantChange()
    {
        var today = Today;
        var items = new List<CostDailyItem>
        {
            Item(today.AddDays(-1), 0),
            Item(today, 50)
        };
        var analyzer = new CostAnalyzer(DefaultSettings());

        var results = analyzer.AnalyzeCost(items);

        results.ShouldContain(r => r.AnomalyType == AnomalyType.NewCost && r.DetectionDate == today);
        results.ShouldNotContain(r => r.AnomalyType == AnomalyType.SignificantChange);
    }

    [Fact]
    public void AnalyzeCost_TrailingZeroWithinIngestionLag_SuppressesRemovedCost()
    {
        var today = Today;
        var items = new List<CostDailyItem>
        {
            Item(today.AddDays(-3), 50),
            Item(today.AddDays(-2), 50),
            Item(today.AddDays(-1), 0),
            Item(today, 0)
        };
        var analyzer = new CostAnalyzer(DefaultSettings(ingestionLagDays: 2));

        var results = analyzer.AnalyzeCost(items);

        results.ShouldNotContain(r => r.AnomalyType == AnomalyType.RemovedCost);
    }

    [Fact]
    public void AnalyzeCost_TrailingZeroBeyondIngestionLag_ReportsRemovedCost()
    {
        var today = Today;
        var items = new List<CostDailyItem>
        {
            Item(today.AddDays(-3), 50),
            Item(today.AddDays(-2), 0),
            Item(today.AddDays(-1), 0),
            Item(today, 0)
        };
        var analyzer = new CostAnalyzer(DefaultSettings(ingestionLagDays: 2));

        var results = analyzer.AnalyzeCost(items);

        var anomaly = results.Where(r => r.AnomalyType == AnomalyType.RemovedCost).ShouldHaveSingleItem();
        anomaly.DetectionDate.ShouldBe(today.AddDays(-2));
        anomaly.CostDifference.ShouldBe(-50);
    }

    [Fact]
    public void AnalyzeCost_IngestionLagZero_ReportsImmediateRemovedCost()
    {
        var today = Today;
        var items = new List<CostDailyItem>
        {
            Item(today.AddDays(-1), 50),
            Item(today, 0)
        };
        var analyzer = new CostAnalyzer(DefaultSettings(ingestionLagDays: 0));

        var results = analyzer.AnalyzeCost(items);

        var anomaly = results.Where(r => r.AnomalyType == AnomalyType.RemovedCost).ShouldHaveSingleItem();
        anomaly.DetectionDate.ShouldBe(today);
        anomaly.CostDifference.ShouldBe(-50);
    }

    [Fact]
    public void AnalyzeCost_NegativeIngestionLag_ClampsToZero()
    {
        var today = Today;
        var items = new List<CostDailyItem>
        {
            Item(today.AddDays(-1), 50),
            Item(today, 0)
        };
        var analyzer = new CostAnalyzer(DefaultSettings(ingestionLagDays: -3));

        var results = analyzer.AnalyzeCost(items);

        results.ShouldContain(r => r.AnomalyType == AnomalyType.RemovedCost && r.DetectionDate == today);
    }

    [Fact]
    public void AnalyzeCost_ZeroRowOnSameDayAsOtherGroupLag_UsesDatasetLatestDate()
    {
        var today = Today;
        var items = new List<CostDailyItem>
        {
            Item(today.AddDays(-2), 50, name: "rg-a"),
            Item(today.AddDays(-1), 0, name: "rg-a"),
            Item(today.AddDays(-2), 50, name: "rg-b"),
            Item(today.AddDays(-1), 50, name: "rg-b"),
            Item(today, 50, name: "rg-b")
        };
        var analyzer = new CostAnalyzer(DefaultSettings(ingestionLagDays: 2));

        var results = analyzer.AnalyzeCost(items);

        results.ShouldNotContain(r => r.Name == "rg-a" && r.AnomalyType == AnomalyType.RemovedCost);
    }

    [Fact]
    public void AnalyzeCost_MultipleChargeRowsOnSameDate_AreAggregated()
    {
        var today = Today;
        var items = new List<CostDailyItem>
        {
            Item(today.AddDays(-2), 100),
            Item(today.AddDays(-1), 100),
            Item(today, 100),
            Item(today, 0) // e.g., second charge-type row with zero cost
        };
        var analyzer = new CostAnalyzer(DefaultSettings(ingestionLagDays: 0));

        var results = analyzer.AnalyzeCost(items);

        results.ShouldNotContain(r => r.AnomalyType == AnomalyType.RemovedCost);
    }

    [Fact]
    public void AnalyzeCost_SteadyGrowth_DetectsContiguousIncreaseAndIgnoresGaps()
    {
        var today = Today;
        var contiguous = Enumerable.Range(0, 7)
            .Select(i => Item(today.AddDays(-(6 - i)), 10 + i * 2, name: "rg-contiguous"))
            .ToList();
        var gapped = Enumerable.Range(0, 7)
            .Select(i => Item(today.AddDays(-(7 - i) - (i < 3 ? 1 : 0)), 10 + i * 2, name: "rg-gapped"))
            .ToList();
        var analyzer = new CostAnalyzer(DefaultSettings());

        var results = analyzer.AnalyzeCost(contiguous.Concat(gapped).ToList());

        results.ShouldContain(r => r.Name == "rg-contiguous" && r.AnomalyType == AnomalyType.SteadyGrowth && r.CostDifference == 12);
        results.ShouldNotContain(r => r.Name == "rg-gapped" && r.AnomalyType == AnomalyType.SteadyGrowth);
    }

    [Fact]
    public void AnalyzeCost_SteadyGrowthDaysLessThanTwo_DoesNotThrowOrEmitSteadyGrowth()
    {
        var today = Today;
        var settings = DefaultSettings();
        settings.SteadyGrowthDays = 0;
        var analyzer = new CostAnalyzer(settings);

        var results = analyzer.AnalyzeCost(new List<CostDailyItem> { Item(today, 10) });

        results.ShouldNotContain(r => r.AnomalyType == AnomalyType.SteadyGrowth);
    }
}
