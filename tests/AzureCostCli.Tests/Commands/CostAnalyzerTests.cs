using AzureCostCli.Commands.DetectAnomaly;
using AzureCostCli.CostApi;
using Shouldly;
using Xunit;
using AnomalyType = AzureCostCli.Commands.DetectAnomaly.AnomalyType;

namespace AzureCostCli.Tests.Commands;

public class CostAnalyzerTests
{
    private sealed class FixedTimeProvider(DateTimeOffset utcNow, TimeZoneInfo? localTimeZone = null) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
        public override TimeZoneInfo LocalTimeZone => localTimeZone ?? TimeZoneInfo.Utc;
    }

    private static readonly DateOnly Today = new(2026, 6, 15); // Monday
    private static readonly TimeProvider FixedClock = new FixedTimeProvider(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));

    private static CostAnalyzer CreateAnalyzer(DetectAnomalySettings? settings = null, DateOnly? clockDate = null)
    {
        var clock = clockDate.HasValue
            ? new FixedTimeProvider(new DateTimeOffset(clockDate.Value.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero))
            : FixedClock;
        return new CostAnalyzer(settings ?? DefaultSettings(), clock);
    }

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

    [Fact]
    public void Currencies_AreAnalyzedSeparately()
    {
        // Added together, the costs are the same every day.
        var items = Enumerable.Range(0, 8).SelectMany(i => new[]
        {
            Item(Today.AddDays(i - 7), 10 + i) with { Currency = "EUR" },
            Item(Today.AddDays(i - 7), 90 - i)
        }).ToList();

        var result = CreateAnalyzer().AnalyzeCost(items).ShouldHaveSingleItem();

        (result.AnomalyType, result.Currency).ShouldBe((AnomalyType.SteadyGrowth, "EUR"));
        result.Message.ShouldBe("Steady cost increase over a week detected in EUR");
        result.Data.ShouldAllBe(d => d.Currency == "EUR");
    }

    [Fact]
    public void SameAnomaly_InSeveralCurrencies_IsReportedForEach()
    {
        var items = Enumerable.Range(0, 8).SelectMany(i => new[]
        {
            Item(Today.AddDays(i - 7), 10 + i) with { Currency = "EUR" },
            Item(Today.AddDays(i - 7), 20 + i)
        }).ToList();

        CreateAnalyzer().AnalyzeCost(items).Select(a => a.Currency).ShouldBe(["EUR", "USD"]);
    }

    [Fact]
    public void OtherNames_DoNotChangeTheSeries()
    {
        List<CostDailyItem> items = [Item(Today.AddDays(-5), 0) with { Currency = "EUR" }, Item(Today.AddDays(-4), 10)];

        var alone = CreateAnalyzer().AnalyzeCost(items);
        var together = CreateAnalyzer().AnalyzeCost([.. items, Item(Today, 1, "other") with { Currency = "EUR" }]);

        alone.ShouldContain(a => a.AnomalyType == AnomalyType.NewCost);
        together.Select(a => (a.Name, a.AnomalyType, a.Currency, a.CostDifference)).ShouldBe(alone.Select(a => (a.Name, a.AnomalyType, a.Currency, a.CostDifference)));
    }

    [Fact]
    public void DaysWithoutCosts_BelongToEveryCurrency()
    {
        List<CostDailyItem> items =
        [
            Item(Today.AddDays(-20), 0) with { Currency = "EUR" }, Item(Today.AddDays(-19), 10),
            Item(Today.AddDays(-18), 20) with { Currency = "EUR" }, Item(Today.AddDays(-10), 0) with { Currency = "EUR" }
        ];

        CreateAnalyzer().AnalyzeCost(items).Where(a => a.AnomalyType is AnomalyType.NewCost or AnomalyType.RemovedCost)
            .Select(a => (a.Currency, a.AnomalyType, a.CostDifference)).ShouldBe(
            [("USD", AnomalyType.NewCost, 10), ("USD", AnomalyType.RemovedCost, -10), ("EUR", AnomalyType.NewCost, 20), ("EUR", AnomalyType.RemovedCost, -20)], ignoreOrder: true);
    }

    [Fact]
    public void RowWithoutCosts_InAnotherCurrency_BelongsToTheSameSeries()
    {
        var result = CreateAnalyzer().AnalyzeCost(
            [Item(Today.AddDays(-5), 0) with { Currency = "EUR" }, Item(Today.AddDays(-4), 10)]).First(a => a.AnomalyType == AnomalyType.NewCost);

        (result.Currency, result.CostDifference).ShouldBe(("USD", 10));
    }

    [Fact]
    public void Message_IsComplete_WhenTheCurrencyIsUnknown()
    {
        var items = Enumerable.Range(0, 8).Select(i => Item(Today.AddDays(i - 7), 10 + i) with { Currency = "" })
            .Concat([Item(Today, 1, "a"), Item(Today, 1, "b") with { Currency = "EUR" }]).ToList();

        CreateAnalyzer().AnalyzeCost(items).ShouldHaveSingleItem().Message.ShouldBe("Steady cost increase over a week detected");
    }

    [Fact]
    public void Message_HasNoCurrency_WhenThereIsOne()
    {
        // The row without costs does not count
        var items = Enumerable.Range(0, 8).Select(i => Item(Today.AddDays(i - 7), 10 + i))
            .Append(Item(Today, 0, "free") with { Currency = "EUR" }).ToList();

        var result = CreateAnalyzer().AnalyzeCost(items).ShouldHaveSingleItem();

        result.Currency.ShouldBe("USD");
        result.Message.ShouldBe("Steady cost increase over a week detected");
    }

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

    private static List<CostDailyItem> BuildWeekdayOnlyPattern(DateOnly startMonday, int weeks, double weekdayCost)
    {
        var items = new List<CostDailyItem>(weeks * 5);
        for (int i = 0; i < weeks * 7; i++)
        {
            var date = startMonday.AddDays(i);
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            items.Add(Item(date, weekdayCost));
        }

        return items;
    }

    [Fact]
    public void AnalyzeCost_EmptyInput_ReturnsEmptyList()
    {
        var analyzer = CreateAnalyzer();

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
        var analyzer = CreateAnalyzer();

        var results = analyzer.AnalyzeCost(items);

        results.ShouldNotContain(r => r.AnomalyType == AnomalyType.SignificantChange);
    }

    [Fact]
    public void AnalyzeCost_RealSpikeAboveSeasonalBaseline_DetectsSignificantChange()
    {
        var items = BuildWeeklyPattern(28, weekdayCost: 100, weekendCost: 20, endDate: Today);
        items[^1] = items[^1] with { Cost = 250, CostUsd = 250 };
        var analyzer = CreateAnalyzer();

        var results = analyzer.AnalyzeCost(items);

        var anomaly = results.Where(r => r.AnomalyType == AnomalyType.SignificantChange).ShouldHaveSingleItem();
        anomaly.DetectionDate.ShouldBe(Today);
        anomaly.CostDifference.ShouldBe(150);
    }

    [Fact]
    public void AnalyzeCost_PriorSingleOutlier_DoesNotMaskNewSpikeWithMedianMad()
    {
        var items = new List<CostDailyItem>
        {
            Item(Today.AddDays(-21), 100),
            Item(Today.AddDays(-14), 500), // historical spike
            Item(Today.AddDays(-7), 100),
            Item(Today, 200)
        };
        var analyzer = CreateAnalyzer();

        var results = analyzer.AnalyzeCost(items);

        var anomaly = results.Where(r => r.AnomalyType == AnomalyType.SignificantChange).ShouldHaveSingleItem();
        anomaly.DetectionDate.ShouldBe(Today);
        anomaly.CostDifference.ShouldBe(100);
    }

    [Fact]
    public void AnalyzeCost_HighVarianceSameWeekday_SuppressesNormalSwingWithMad()
    {
        var items = new List<CostDailyItem>
        {
            Item(Today.AddDays(-21), 50),
            Item(Today.AddDays(-14), 100),
            Item(Today.AddDays(-7), 150),
            Item(Today, 180) // +80% over median, but modified z-score is ~1.08 <= 3.5
        };
        var analyzer = CreateAnalyzer();

        var results = analyzer.AnalyzeCost(items);

        results.ShouldNotContain(r => r.AnomalyType == AnomalyType.SignificantChange);
    }

    [Fact]
    public void AnalyzeCost_HighVarianceSameWeekday_DetectsExtremeOutlier()
    {
        var items = new List<CostDailyItem>
        {
            Item(Today.AddDays(-21), 50),
            Item(Today.AddDays(-14), 100),
            Item(Today.AddDays(-7), 150),
            Item(Today, 400) // modified z-score > 3.5
        };
        var analyzer = CreateAnalyzer();

        var results = analyzer.AnalyzeCost(items);

        var anomaly = results.Where(r => r.AnomalyType == AnomalyType.SignificantChange).ShouldHaveSingleItem();
        anomaly.DetectionDate.ShouldBe(Today);
        anomaly.CostDifference.ShouldBe(300);
    }

    [Fact]
    public void AnalyzeCost_PriorLaggedZeroWeekday_DoesNotCauseFalseRecoverySpike()
    {
        var items = new List<CostDailyItem>
        {
            Item(Today.AddDays(-14), 100),
            Item(Today.AddDays(-7), 0),
            Item(Today, 100)
        };
        var analyzer = CreateAnalyzer();

        var results = analyzer.AnalyzeCost(items);

        results.ShouldNotContain(r => r.AnomalyType == AnomalyType.SignificantChange);
    }

    [Fact]
    public void AnalyzeCost_WeekdayOnlySeriesWithoutWeekendRows_NoSpike_ReportsNothing()
    {
        var startMonday = new DateOnly(2026, 6, 1);
        var items = BuildWeekdayOnlyPattern(startMonday, weeks: 3, weekdayCost: 100);
        var analyzer = CreateAnalyzer(clockDate: new DateOnly(2026, 6, 21));

        var results = analyzer.AnalyzeCost(items);

        results.ShouldNotContain(r => r.AnomalyType == AnomalyType.SignificantChange);
    }

    [Fact]
    public void AnalyzeCost_WeekdayOnlySeriesWithoutWeekendRows_DetectsSaturdaySpike()
    {
        var startMonday = new DateOnly(2026, 6, 1);
        var saturday = new DateOnly(2026, 6, 20);
        var items = BuildWeekdayOnlyPattern(startMonday, weeks: 3, weekdayCost: 100);
        items.Add(Item(saturday, 300));
        var analyzer = CreateAnalyzer(clockDate: new DateOnly(2026, 6, 21));

        var results = analyzer.AnalyzeCost(items);

        var anomaly = results.Where(r => r.AnomalyType == AnomalyType.SignificantChange).ShouldHaveSingleItem();
        anomaly.DetectionDate.ShouldBe(saturday);
        anomaly.CostDifference.ShouldBe(200);
    }

    [Fact]
    public void AnalyzeCost_WeekdayOnlySeriesWithoutWeekendRows_DetectsSundaySpikeWithoutSaturdayRow()
    {
        var startMonday = new DateOnly(2026, 6, 1);
        var sunday = new DateOnly(2026, 6, 21);
        var items = BuildWeekdayOnlyPattern(startMonday, weeks: 3, weekdayCost: 100);
        items.Add(Item(sunday, 300));
        var analyzer = CreateAnalyzer(clockDate: sunday);

        var results = analyzer.AnalyzeCost(items);

        var anomaly = results.Where(r => r.AnomalyType == AnomalyType.SignificantChange).ShouldHaveSingleItem();
        anomaly.DetectionDate.ShouldBe(sunday);
        anomaly.CostDifference.ShouldBe(200);
    }

    [Fact]
    public void AnalyzeCost_ShortHistoryWithoutSeasonalBaseline_DetectsAdjacentDaySpike()
    {
        var items = new List<CostDailyItem>
        {
            Item(Today.AddDays(-2), 10),
            Item(Today.AddDays(-1), 10),
            Item(Today, 50)
        };
        var analyzer = CreateAnalyzer();

        var results = analyzer.AnalyzeCost(items);

        var anomaly = results.Where(r => r.AnomalyType == AnomalyType.SignificantChange).ShouldHaveSingleItem();
        anomaly.DetectionDate.ShouldBe(Today);
        anomaly.CostDifference.ShouldBe(40);
    }

    [Fact]
    public void AnalyzeCost_MissingDayGapInShortHistory_DoesNotTriggerCrossGapSpike()
    {
        var items = new List<CostDailyItem>
        {
            Item(Today.AddDays(-2), 10),
            Item(Today, 50)
        };
        var analyzer = CreateAnalyzer();

        var results = analyzer.AnalyzeCost(items);

        results.ShouldNotContain(r => r.AnomalyType == AnomalyType.SignificantChange);
    }

    [Fact]
    public void AnalyzeCost_ZeroPriorDayCost_DoesNotEmitDuplicateSignificantChange()
    {
        var items = new List<CostDailyItem>
        {
            Item(Today.AddDays(-1), 0),
            Item(Today, 50)
        };
        var analyzer = CreateAnalyzer();

        var results = analyzer.AnalyzeCost(items);

        results.ShouldContain(r => r.AnomalyType == AnomalyType.NewCost && r.DetectionDate == Today);
        results.ShouldNotContain(r => r.AnomalyType == AnomalyType.SignificantChange);
    }

    [Fact]
    public void AnalyzeCost_TrailingZeroWithinIngestionLag_SuppressesRemovedCost()
    {
        var items = new List<CostDailyItem>
        {
            Item(Today.AddDays(-3), 50),
            Item(Today.AddDays(-2), 50),
            Item(Today.AddDays(-1), 0),
            Item(Today, 0)
        };
        var analyzer = CreateAnalyzer(DefaultSettings(ingestionLagDays: 2));

        var results = analyzer.AnalyzeCost(items);

        results.ShouldNotContain(r => r.AnomalyType == AnomalyType.RemovedCost);
    }

    [Fact]
    public void AnalyzeCost_TrailingZeroBeyondIngestionLag_ReportsRemovedCost()
    {
        var items = new List<CostDailyItem>
        {
            Item(Today.AddDays(-3), 50),
            Item(Today.AddDays(-2), 0),
            Item(Today.AddDays(-1), 0),
            Item(Today, 0)
        };
        var analyzer = CreateAnalyzer(DefaultSettings(ingestionLagDays: 2));

        var results = analyzer.AnalyzeCost(items);

        var anomaly = results.Where(r => r.AnomalyType == AnomalyType.RemovedCost).ShouldHaveSingleItem();
        anomaly.DetectionDate.ShouldBe(Today.AddDays(-2));
        anomaly.CostDifference.ShouldBe(-50);
    }

    [Fact]
    public void AnalyzeCost_HistoricalWindowWellBeforeClock_ReportsRemovedCost()
    {
        var items = new List<CostDailyItem>
        {
            Item(new DateOnly(2026, 6, 13), 50),
            Item(new DateOnly(2026, 6, 14), 0)
        };
        var analyzer = CreateAnalyzer(DefaultSettings(ingestionLagDays: 2), clockDate: new DateOnly(2026, 6, 23));

        var results = analyzer.AnalyzeCost(items);

        var anomaly = results.Where(r => r.AnomalyType == AnomalyType.RemovedCost).ShouldHaveSingleItem();
        anomaly.DetectionDate.ShouldBe(new DateOnly(2026, 6, 14));
        anomaly.CostDifference.ShouldBe(-50);
    }

    [Fact]
    public void AnalyzeCost_LocalTimeZoneAheadOfUtc_UsesUtcDateForLagWindow()
    {
        var items = new List<CostDailyItem>
        {
            Item(new DateOnly(2026, 6, 13), 50),
            Item(new DateOnly(2026, 6, 14), 0)
        };
        // 2026-06-16 11:30 UTC is already 2026-06-17 00:30 in UTC+13, but the UTC date (Jun 16) must be used:
        // reference = max(Jun 14, Jun 15) -> lag of 1 day < 2 -> still suppressed.
        var zone = TimeZoneInfo.CreateCustomTimeZone("UTC+13", TimeSpan.FromHours(13), "UTC+13", "UTC+13");
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 6, 16, 11, 30, 0, TimeSpan.Zero), zone);
        var analyzer = new CostAnalyzer(DefaultSettings(ingestionLagDays: 2), clock);

        var results = analyzer.AnalyzeCost(items);

        results.ShouldNotContain(r => r.AnomalyType == AnomalyType.RemovedCost);
    }

    [Fact]
    public void AnalyzeCost_HistoricalWindowAtLagBoundary_RespectsClockMinusOneDay()
    {
        var items = new List<CostDailyItem>
        {
            Item(new DateOnly(2026, 6, 13), 50),
            Item(new DateOnly(2026, 6, 14), 0)
        };

        // max(Jun 14, Jun 15) - Jun 14 = 1 < 2 -> still suppressed
        var insideLag = CreateAnalyzer(DefaultSettings(ingestionLagDays: 2), clockDate: new DateOnly(2026, 6, 16))
            .AnalyzeCost(items);
        insideLag.ShouldNotContain(r => r.AnomalyType == AnomalyType.RemovedCost);

        // max(Jun 14, Jun 16) - Jun 14 = 2 >= 2 -> reported
        var pastLag = CreateAnalyzer(DefaultSettings(ingestionLagDays: 2), clockDate: new DateOnly(2026, 6, 17))
            .AnalyzeCost(items);
        var anomaly = pastLag.Where(r => r.AnomalyType == AnomalyType.RemovedCost).ShouldHaveSingleItem();
        anomaly.DetectionDate.ShouldBe(new DateOnly(2026, 6, 14));
        anomaly.CostDifference.ShouldBe(-50);
    }

    [Fact]
    public void AnalyzeCost_IngestionLagZero_ReportsImmediateRemovedCost()
    {
        var items = new List<CostDailyItem>
        {
            Item(Today.AddDays(-1), 50),
            Item(Today, 0)
        };
        var analyzer = CreateAnalyzer(DefaultSettings(ingestionLagDays: 0));

        var results = analyzer.AnalyzeCost(items);

        var anomaly = results.Where(r => r.AnomalyType == AnomalyType.RemovedCost).ShouldHaveSingleItem();
        anomaly.DetectionDate.ShouldBe(Today);
        anomaly.CostDifference.ShouldBe(-50);
    }

    [Fact]
    public void AnalyzeCost_NegativeIngestionLag_ClampsToZero()
    {
        var items = new List<CostDailyItem>
        {
            Item(Today.AddDays(-1), 50),
            Item(Today, 0)
        };
        var analyzer = CreateAnalyzer(DefaultSettings(ingestionLagDays: -3));

        var results = analyzer.AnalyzeCost(items);

        results.ShouldContain(r => r.AnomalyType == AnomalyType.RemovedCost && r.DetectionDate == Today);
    }

    [Fact]
    public void AnalyzeCost_ZeroRowOnSameDayAsOtherGroupLag_UsesDatasetLatestDate()
    {
        var items = new List<CostDailyItem>
        {
            Item(Today.AddDays(-2), 50, name: "rg-a"),
            Item(Today.AddDays(-1), 0, name: "rg-a"),
            Item(Today.AddDays(-2), 50, name: "rg-b"),
            Item(Today.AddDays(-1), 50, name: "rg-b"),
            Item(Today, 50, name: "rg-b")
        };
        var analyzer = CreateAnalyzer(DefaultSettings(ingestionLagDays: 2));

        var results = analyzer.AnalyzeCost(items);

        results.ShouldNotContain(r => r.Name == "rg-a" && r.AnomalyType == AnomalyType.RemovedCost);
    }

    [Fact]
    public void AnalyzeCost_MultipleChargeRowsOnSameDate_AreAggregated()
    {
        var items = new List<CostDailyItem>
        {
            Item(Today.AddDays(-2), 100),
            Item(Today.AddDays(-1), 100),
            Item(Today, 100),
            Item(Today, 0) // e.g., second charge-type row with zero cost
        };
        var analyzer = CreateAnalyzer(DefaultSettings(ingestionLagDays: 0));

        var results = analyzer.AnalyzeCost(items);

        results.ShouldNotContain(r => r.AnomalyType == AnomalyType.RemovedCost);
    }

    [Fact]
    public void AnalyzeCost_SteadyGrowth_DetectsContiguousIncreaseAndIgnoresGaps()
    {
        var contiguous = Enumerable.Range(0, 7)
            .Select(i => Item(Today.AddDays(-(6 - i)), 10 + i * 2, name: "rg-contiguous"))
            .ToList();
        var gapped = Enumerable.Range(0, 7)
            .Select(i => Item(Today.AddDays(-(7 - i) - (i < 3 ? 1 : 0)), 10 + i * 2, name: "rg-gapped"))
            .ToList();
        var analyzer = CreateAnalyzer();

        var results = analyzer.AnalyzeCost(contiguous.Concat(gapped).ToList());

        results.ShouldContain(r => r.Name == "rg-contiguous" && r.AnomalyType == AnomalyType.SteadyGrowth && r.CostDifference == 12);
        results.ShouldNotContain(r => r.Name == "rg-gapped" && r.AnomalyType == AnomalyType.SteadyGrowth);
    }

    [Fact]
    public void AnalyzeCost_SteadyGrowthDaysLessThanTwo_DoesNotThrowOrEmitSteadyGrowth()
    {
        var settings = DefaultSettings();
        settings.SteadyGrowthDays = 0;
        var analyzer = CreateAnalyzer(settings);

        var results = analyzer.AnalyzeCost(new List<CostDailyItem> { Item(Today, 10) });

        results.ShouldNotContain(r => r.AnomalyType == AnomalyType.SteadyGrowth);
    }
}
