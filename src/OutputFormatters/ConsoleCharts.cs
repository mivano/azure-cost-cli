using System.Globalization;
using AzureCostCli.Commands;
using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.Commands.Budgets;
using AzureCostCli.Commands.CostByResource;
using AzureCostCli.Commands.DailyCost;
using AzureCostCli.Commands.Diff;
using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters.SpectreConsole;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace AzureCostCli.OutputFormatters;

/// <summary>The optional charts of the console output, selected with --chart.</summary>
internal static class ConsoleCharts
{
    private const string OthersLabel = "Others";

    // ---- diff ----

    public static void WriteDiff(DiffSettings settings, AccumulatedCostDetails source, AccumulatedCostDetails target)
    {
        var currency = BaseOutputFormatter.GetCurrency(settings, source, target);

        AnsiConsole.Write(new Rows(
            new Markup("[bold]Azure Cost Diff[/]").Centered(),
            new Markup($"Source: [green]{GetRange(source)}[/]   Target: [green]{GetRange(target)}[/]").Centered()));

        Write("By Service name", source.ByServiceNameCosts, target.ByServiceNameCosts);
        Write("By Location", source.ByLocationCosts, target.ByLocationCosts);
        Write("By Resource Group", source.ByResourceGroupCosts, target.ByResourceGroupCosts);

        static string GetRange(AccumulatedCostDetails details) => details.Costs.Any()
            ? $"{details.Costs.Min(c => c.Date)} to {details.Costs.Max(c => c.Date)}"
            : "no costs";

        void Write(string title, IEnumerable<CostNamedItem> from, IEnumerable<CostNamedItem> to)
        {
            Dictionary<string, double> Sum(IEnumerable<CostNamedItem> items) => items.GroupBy(i => i.ItemName)
                .ToDictionary(g => g.Key, g => g.Sum(i => settings.UseUSD ? i.CostUsd : i.Cost));
            var before = Sum(from);
            var after = Sum(to);
            if (before.Count == 0 && after.Count == 0)
                return;

            var total = before.Values.Sum();
            var change = after.Values.Sum() - total;
            var percentage = total > 0 ? $" ({(change > 0 ? "+" : "")}{change / total:P1})" : "";
            var summary = new Text($"Change: {FormatChange(change, currency)}{percentage}", ChartColors.Bold);

            if (settings.Chart == DiffChart.Treemap)
            {
                WritePanel(title, [.. CreateChangeTreemap(before, after, settings.OthersCutoff, currency), summary]);
                return;
            }

            var waterfall = new Waterfall
            {
                StartLabel = "Source",
                EndLabel = "Target",
                StartValue = total,
                MaxSteps = settings.OthersCutoff,
                ValueFormatter = value => Format(value, currency)
            };
            waterfall.Steps.AddRange(before.Keys.Union(after.Keys).Select(name =>
                new WaterfallStep(name, after.GetValueOrDefault(name) - before.GetValueOrDefault(name))));

            WritePanel(title, waterfall, summary);
        }
    }

    /// <summary>A treemap of the costs in the target period, colored by the change, and notes about costs without a box.</summary>
    private static List<IRenderable> CreateChangeTreemap(Dictionary<string, double> before, Dictionary<string, double> after,
        int maxItems, string currency)
    {
        // Smaller amounts are shown as zero, so treat them as no costs.
        const double minimum = 0.005;
        const int maxRemoved = 3;

        var items = before.Keys.Union(after.Keys).Select(name => (
            Name: string.IsNullOrWhiteSpace(name) ? "(none)" : name,
            Before: before.GetValueOrDefault(name),
            After: after.GetValueOrDefault(name))).ToList();
        var result = new List<IRenderable>();

        var sources = new Dictionary<TreemapItem, double>(ReferenceEqualityComparer.Instance);
        foreach (var item in items.Where(i => i.After >= minimum))
        {
            var (color, detail) = Describe(item.Before, item.After);
            sources.Add(new TreemapItem(item.Name, item.After, color, Detail: detail), item.Before);
        }

        if (sources.Count > 0)
        {
            var treemap = new Treemap
            {
                // One box says nothing about proportions, so keep it small.
                Height = sources.Count == 1 ? 5 : 16,
                MaxItems = maxItems,
                // The size shows the share. A second percentage would be confusing.
                ShowPercentage = false,
                DescribeOthers = others => Describe(others.Sum(i => sources[i]), others.Sum(i => i.Value)),
                ValueFormatter = value => Format(value, currency)
            };
            treemap.Items.AddRange(sources.Keys);
            result.Add(treemap);

            // The border and padding of the panel take 4 cells.
            result.Add(ChangeScale.GetLegend(AnsiConsole.Profile.Width - 4, AnsiConsole.Profile.Capabilities));
        }
        else
        {
            result.Add(new Text("There are no costs in the target period to draw.", ChartColors.Dim));
        }

        // Costs that turned into a credit are in both notes: the costs are gone, and there is a credit.
        var removed = items.Where(i => i.Before >= minimum && i.After < minimum).OrderByDescending(i => i.Before).ToList();
        if (removed.Count > 0)
        {
            var names = removed.Take(maxRemoved).Select(i => $"{ChartText.Clean(i.Name)} ({FormatChange(-i.Before, currency)})").ToList();
            if (removed.Count > maxRemoved)
                names.Add($"{removed.Count - maxRemoved} more ({FormatChange(-removed.Skip(maxRemoved).Sum(i => i.Before), currency)})");
            result.Add(new Text($"No longer in the target: {string.Join(", ", names)}"));
        }

        var credits = items.Where(i => i.After <= -minimum || (i.After < minimum && i.Before <= -minimum)).ToList();
        if (credits.Count > 0)
            result.Add(new Text($"Credits and refunds, not in the chart: {Format(credits.Sum(i => i.After), currency)} " +
                                $"(source: {Format(credits.Sum(i => Math.Min(i.Before, 0)), currency)})", ChartColors.Dim));
        return result;

        (Color Color, string? Detail) Describe(double from, double to)
        {
            // There is no percentage when there were no costs, or only credits.
            if (from < minimum)
                return (ChangeScale.GetColor(1), from > -minimum ? "new" : FormatChange(to - from, currency));

            // Round first, so the color always matches the text.
            var change = Math.Round(to / from - 1, 3);
            var text = change >= 10 ? ">+999%" : change.ToString("+0.0%;-0.0%;0.0%", CultureInfo.CurrentCulture);
            return (ChangeScale.GetColor(change), text);
        }
    }

    // ---- accumulatedCost ----

    public static void WriteCumulative(AccumulatedCostSettings settings, AccumulatedCostDetails details, string currency, DateOnly today)
    {
        double Cost(CostItem item) => settings.UseUSD ? item.CostUsd : item.Cost;

        var from = details.Costs.Min(c => c.Date);
        var lastActual = details.Costs.Max(c => c.Date);
        var forecast = details.ForecastedCosts.Where(c => c.Date > lastActual).ToList();
        var to = forecast.Select(c => c.Date).Append(lastActual).Max();

        var chart = new AreaChart { ProjectedLabel = "Forecast" };
        var sum = 0.0;
        var days = ChartData.FillDays(details.Costs.Concat(forecast).Select(c => (c.Date, Cost(c))), from, to);
        for (var i = 0; i < days.Count; i++)
        {
            sum += days[i];
            var date = from.AddDays(i);
            chart.Points.Add(new AreaChartPoint(date.ToString("d MMM", CultureInfo.CurrentCulture), sum, date > lastActual));
        }

        var notes = new List<IRenderable>();
        // The last days of a whole month may have no costs.
        if (settings.Timeframe is TimeframeType.TheLastMonth or TimeframeType.TheLastBillingMonth)
            to = new DateOnly(to.Year, to.Month, DateTime.DaysInMonth(to.Year, to.Month));
        // A file has the date on which it was made, except when the period had ended. For custom dates, that is not known.
        var asOf = settings.Input == null ? today
            : settings.Timeframe is TimeframeType.BillingMonthToDate or TimeframeType.MonthToDate ? details.AnchorDate
            : null;
        var sumLabel = forecast.Count > 0 ? "The forecast" : "The total";
        var budgets = GetComparableBudgets(settings, details, from, to, currency, out var note);
        foreach (var (budget, periodEnd) in budgets)
        {
            chart.Lines.Add(new AreaChartLine($"{budget.Name}: {Format(budget.Amount, currency)}", budget.Amount));
            var total = $"{sumLabel} of {Format(sum, currency)}";
            if (sum > budget.Amount)
                notes.Add(new Markup($"[red]Over budget:[/] {total.EscapeMarkup()} is {Format(sum - budget.Amount, currency).EscapeMarkup()} over {budget.Name.EscapeMarkup()}."));
            else if (to >= periodEnd && (forecast.Count > 0 || asOf is null || asOf > periodEnd))
                notes.Add(new Markup($"[green]Within budget:[/] {total.EscapeMarkup()} is {Format(budget.Amount - sum, currency).EscapeMarkup()} below {budget.Name.EscapeMarkup()}."));
            else // The rest of the period, or of its last day, can still bring the costs over the budget.
                notes.Add(new Text($"Below budget so far: {total} up to {to.ToString("d MMM", CultureInfo.CurrentCulture)} is {Format(budget.Amount - sum, currency)} " +
                                   $"below {budget.Name}, which runs until {periodEnd.ToString("d MMM", CultureInfo.CurrentCulture)}."));
        }

        if (budgets.Count > 0 && settings.Metric == MetricType.AmortizedCost)
            notes.Add(new Text("Azure compares budgets with the actual costs, but this chart shows the amortized costs.", ChartColors.Dim));

        if (note != null)
            notes.Add(new Text(note, ChartColors.Dim));

        // The axis starts at zero, so without a budget line there is nothing to draw when there are only credits.
        IRenderable content = chart.Lines.Count > 0 || chart.Points.Any(p => p.Value > 0)
            ? chart
            : new Text($"The accumulated cost is never above zero, so there is nothing to draw. {sumLabel} is {Format(sum, currency)}.");
        WritePanel($"Accumulated cost in {currency}", [content, .. notes]);
    }

    /// <summary>
    /// Returns the budgets that cover the same costs and period as the chart, with the last day of their period.
    /// Comparing with other budgets would be wrong.
    /// </summary>
    private static List<(BudgetItem Budget, DateOnly PeriodEnd)> GetComparableBudgets(AccumulatedCostSettings settings, AccumulatedCostDetails details,
        DateOnly firstCost, DateOnly to, string currency, out string? note)
    {
        note = null;
        if (details.Budgets == null)
        {
            note = settings.Input != null ? "The input has no budgets. Add --chart cumulative when you create the file to include them." : "The budgets could not be retrieved.";
            return [];
        }

        if (details.Budgets.Count == 0)
        {
            note = "There are no budgets to compare with.";
            return [];
        }

        if (settings.Filter.Length > 0)
        {
            note = "Budgets are not shown, as the costs are filtered.";
            return [];
        }

        // The first days may have no costs, so use the requested start date when it is known.
        var from = settings.Timeframe switch
        {
            TimeframeType.Custom => settings.GetFromDate(),
            TimeframeType.MonthToDate or TimeframeType.TheLastMonth => new DateOnly(firstCost.Year, firstCost.Month, 1),
            _ => firstCost
        };

        var budgets = details.Budgets
            .Where(b => !b.HasFilter && b.Amount > 0 &&
                        (b.CurrentSpendCurrency == null || b.CurrentSpendCurrency.Equals(currency, StringComparison.OrdinalIgnoreCase)))
            .Select(b => (Budget: b, Period: GetPeriod(b)))
            .Where(b => b.Period is var (start, end) && start == from && to <= end)
            .Select(b => (b.Budget, PeriodEnd: b.Period!.Value.To))
            .OrderBy(b => b.Budget.Amount)
            .Take(3)
            .ToList();
        if (budgets.Count == 0)
            note = "No budget covers exactly the same costs and period, so there is no budget line.";
        return budgets;

        (DateOnly From, DateOnly To)? GetPeriod(BudgetItem budget)
        {
            // Azure decides when a billing month starts. When it returns costs from the first day of the month
            // for the billing month, that is also the period of the budget.
            var isBillingMonth = "BillingMonth".Equals(budget.TimeGrain, StringComparison.OrdinalIgnoreCase) && firstCost.Day == 1 &&
                                 settings.Timeframe is (TimeframeType.BillingMonthToDate or TimeframeType.TheLastBillingMonth);
            return ChartData.GetBudgetPeriod(isBillingMonth ? budget with { TimeGrain = "Monthly" } : budget, firstCost);
        }
    }

    // ---- budgets ----

    /// <param name="budgets">The budgets to draw.</param>
    /// <param name="date">The date of the spending, or null when it is not known. Then there is no comparison with an even pace.</param>
    public static void WriteGauges(IEnumerable<BudgetItem> budgets, DateOnly? date)
    {
        var any = false;
        foreach (var budget in budgets.OrderBy(b => b.Name))
        {
            any = true;
            var currency = budget.CurrentSpendCurrency ?? budget.ForecastCurrency ?? "";
            var title = $"{budget.Name} ({budget.TimeGrain})";
            if (budget.CurrentSpendAmount is not { } spend || budget.Amount <= 0)
            {
                WritePanel(title, new Text($"Budget: {Format(budget.Amount, currency)}. There is no spend data yet.", ChartColors.Dim));
                continue;
            }

            var status = BudgetStatusHelper.GetStatus(budget);
            var (color, colorName) = status switch
            {
                "EXCEEDED" => (ChartColors.Red, "red"),
                "AT-RISK" => (ChartColors.Yellow, "yellow"),
                _ => (ChartColors.Aqua, "green")
            };

            var forecastShare = BudgetStatusHelper.GetForecastPercentage(budget) / 100;
            var projected = forecastShare == null ? null : budget.ForecastAmount;
            var gauge = new Gauge { Value = spend, ProjectedValue = projected, Maximum = budget.Amount, Color = color };
            if (Math.Max(spend, projected ?? 0) > budget.Amount)
                gauge.Markers.Add(new GaugeMarker("Budget", budget.Amount));

            var lines = new List<IRenderable> { gauge };
            var text = $"[bold {colorName}]{status}[/]  Spent [bold]{Format(spend, currency).EscapeMarkup()}[/] of " +
                       $"{Format(budget.Amount, currency).EscapeMarkup()} ({(spend / budget.Amount).ToString("P1", CultureInfo.CurrentCulture)})";
            if (budget.ForecastAmount is { } forecast)
                text += $", forecast {Format(forecast, budget.ForecastCurrency ?? currency).EscapeMarkup()}" +
                        (forecastShare is { } share ? $" ({share.ToString("P1", CultureInfo.CurrentCulture)})" : "");

            if (date is { } today && ChartData.GetBudgetPeriod(budget, today) is var (from, to))
            {
                var passed = (today.DayNumber - from.DayNumber + 1) / (double)(to.DayNumber - from.DayNumber + 1);
                gauge.Markers.Add(new GaugeMarker("Even spending up to today", budget.Amount * passed));
                var difference = spend - budget.Amount * passed;
                text += $"\n{passed.ToString("P0", CultureInfo.CurrentCulture)} of the period has passed. The spending is " +
                        $"{Format(Math.Abs(difference), currency).EscapeMarkup()} {(difference > 0 ? "ahead of" : "behind")} an even pace.";
            }

            lines.Add(new Markup(text));
            WritePanel(title, [.. lines]);
        }

        if (!any)
            AnsiConsole.WriteLine("No budgets found.");
    }

    // ---- dailyCosts ----

    public static void WriteDailyCosts(DailyCostSettings settings, IReadOnlyCollection<CostDailyItem> costs)
    {
        double Cost(CostDailyItem item) => settings.UseUSD ? item.CostUsd : item.Cost;

        var currency = settings.UseUSD ? "USD" : costs.First().Currency;
        var from = costs.Min(c => c.Date);
        var to = costs.Max(c => c.Date);
        var days = ChartData.FillDays(costs.Select(c => (c.Date, Cost(c))), from, to);

        // The largest items, and the rest combined.
        var groups = costs.GroupBy(c => c.Name).OrderByDescending(g => g.Sum(Cost)).ToList();
        var keep = settings.OthersCutoff > 0 && groups.Count > settings.OthersCutoff ? settings.OthersCutoff - 1 : groups.Count;
        var rows = groups.Take(keep).Select(g => (Name: string.IsNullOrWhiteSpace(g.Key) ? "(none)" : g.Key, Items: g.ToList())).ToList();
        if (keep < groups.Count)
            rows.Add(($"{OthersLabel} ({groups.Count - keep})", groups.Skip(keep).SelectMany(g => g).ToList()));
        List<double> Days(List<CostDailyItem> items) => ChartData.FillDays(items.Select(c => (c.Date, Cost(c))), from, to);

        var peak = days.IndexOf(days.Max());
        var summary = new Text(
            $"Total {Format(days.Sum(), currency)}, {Format(days.Average(), currency)} per day on average. " +
            $"Highest on {from.AddDays(peak).ToString("ddd d MMM", CultureInfo.CurrentCulture)}: {Format(days[peak], currency)}.");

        switch (settings.Chart)
        {
            case DailyCostChart.Calendar:
                var calendar = new CalendarHeatmap { ValueFormatter = value => Format(value, currency) };
                for (var i = 0; i < days.Count; i++)
                    calendar.Values[from.AddDays(i)] = days[i];
                WritePanel($"Costs per day, {from} to {to}", calendar, Text.Empty, summary);
                break;

            case DailyCostChart.Heatmap:
                var heatmap = new Heatmap
                {
                    GroupSize = 7,
                    AverageCaption = count => $"Each cell is the average per day over {count} days.",
                    ValueFormatter = value => Format(value, currency)
                };
                heatmap.ColumnLabels.AddRange(days.Select((_, i) => from.AddDays(i).ToString("d MMM", CultureInfo.CurrentCulture)));
                heatmap.Rows.AddRange(rows.Select(r => new HeatmapRow(r.Name, Days(r.Items))));
                WritePanel($"Costs per day by {settings.Dimension}, {from} to {to}", heatmap, Text.Empty, summary);
                break;

            default:
                var table = new Table().Border(TableBorder.Simple).Expand()
                    .AddColumn(settings.Dimension.EscapeMarkup())
                    .AddColumn($"{from.ToString("d MMM", CultureInfo.CurrentCulture)} to {to.ToString("d MMM", CultureInfo.CurrentCulture)}")
                    .AddColumn("Total", c => c.RightAligned().NoWrap())
                    .AddColumn("Per day", c => c.RightAligned().NoWrap())
                    .AddColumn("Change", c => c.RightAligned().NoWrap());
                foreach (var row in rows)
                {
                    var values = Days(row.Items);
                    table.AddRow(new Text(row.Name), new Sparkline(values) { GroupSize = 7 },
                        new Text(Format(values.Sum(), currency)), new Text(Format(values.Average(), currency)),
                        GetChange(values));
                }

                WritePanel($"Trends by {settings.Dimension}", table,
                    new Text("Every trend has its own scale, and shows averages when the days do not fit. Change compares the second half of the period with the first half.", ChartColors.Dim),
                    summary);
                break;
        }

        static IRenderable GetChange(List<double> values)
        {
            var half = values.Count / 2;
            var first = values.Take(half).Sum();
            var second = values.TakeLast(half).Sum();
            if (half == 0 || (first <= 0 && second <= 0))
                return new Text("-");
            // When credits were higher than the costs, it is not new, but there is no percentage either.
            if (first <= 0)
                return values.Take(half).All(v => v == 0) ? new Markup("[red]new[/]") : new Text("-");

            var change = second / first - 1;
            var text = change.ToString("+0%;-0%;0%", CultureInfo.CurrentCulture);
            return text == 0.0.ToString("0%", CultureInfo.CurrentCulture) ? new Text(text) : new Markup($"[{(change > 0 ? "red" : "green")}]{text}[/]");
        }
    }

    // ---- detectAnomalies ----

    public static IRenderable CreateAnomalyTrend(IReadOnlyCollection<CostDailyItem> costs, DateOnly detectionDate)
    {
        // A removed cost is detected on the day after the last cost, which may not be in the data.
        var from = costs.Min(c => c.Date);
        var to = costs.Max(c => c.Date);
        to = detectionDate > to ? detectionDate : to;
        var days = ChartData.FillDays(costs.Select(c => (c.Date, c.Cost)), from, to);

        var grid = new Grid().AddColumn(new GridColumn().NoWrap().Padding(0, 0, 1, 0)).AddColumn().AddColumn(new GridColumn().NoWrap());
        grid.AddRow(
            new Text(from.ToString("d MMM", CultureInfo.CurrentCulture), ChartColors.Dim),
            new Sparkline(days) { GroupSize = 7, HighlightIndex = detectionDate.DayNumber - from.DayNumber },
            new Text($"{to.ToString("d MMM", CultureInfo.CurrentCulture)}, highest {days.Max():N2}", ChartColors.Dim));
        return grid;
    }

    // ---- costByResource ----

    public static void WriteResources(CostByResourceSettings settings, IEnumerable<CostResourceItem> resources,
        int totalCount, double totalCost, string currency, ResourceTotals? totals = null)
    {
        currency = settings.UseUSD ? "USD" : currency;

        // There can be several rows per resource, one for each meter.
        var items = resources
            .GroupBy(r => r.ResourceId ?? "", StringComparer.OrdinalIgnoreCase)
            .Select(g => (
                Name: string.IsNullOrEmpty(g.Key) ? "(no resource)" : g.First().GetResourceName(),
                Group: string.IsNullOrEmpty(g.First().ResourceGroupName) ? "(no resource group)" : g.First().ResourceGroupName,
                Cost: g.Sum(r => settings.UseUSD ? r.CostUSD : r.Cost)))
            .ToList();
        var positive = items.Where(i => i.Cost > 0).ToList();
        if (positive.Count == 0)
        {
            AnsiConsole.MarkupLine("[red]No data found[/]");
            return;
        }

        // With --top, the other resources are not in the list, but do count for the total.
        // The charts compare positive costs, so they do not use the net total, which includes credits.
        var count = totals?.PositiveCount ?? (totalCount > items.Count ? totalCount : positive.Count);
        var notes = new List<IRenderable>();
        if (settings.Chart == ResourceChart.Pareto)
        {
            var chart = new ParetoChart
            {
                Total = totals?.PositiveCost ?? (totalCount > items.Count ? totalCost : null),
                TotalCount = count,
                MaxItems = settings.OthersCutoff,
                ValueFormatter = value => Format(value, currency)
            };
            chart.Items.AddRange(positive.Select(i => new ParetoItem(i.Name, i.Cost)));
            var share = chart.Threshold.ToString("P0", CultureInfo.CurrentCulture);
            notes.Add(new Text(chart.CountToThreshold is { } needed
                ? $"{needed} of {count} resources make up {share} of the costs."
                : $"The {positive.Count} resources in this list make up less than {share} of the costs.", ChartColors.Bold));
            AddCredits();
            WritePanel("Resources by cost, with the running total", [chart, .. notes]);
            return;
        }

        var treemap = new Treemap
        {
            Height = 26,
            MaxItems = settings.OthersCutoff,
            ValueFormatter = value => Format(value, currency)
        };
        treemap.Items.AddRange(positive.GroupBy(i => i.Group, StringComparer.OrdinalIgnoreCase).Select(g =>
            new TreemapItem(g.Key, g.Sum(i => i.Cost), Children: g.Select(i => new TreemapItem(i.Name, i.Cost)).ToList())));
        if (count > positive.Count)
            notes.Add(new Text($"Shows the top {positive.Count} of {count} resources. The percentages are shares of these resources.", ChartColors.Dim));
        AddCredits();
        WritePanel("Resources by resource group", [treemap, .. notes]);

        void AddCredits()
        {
            var credits = totals?.Credits ?? items.Where(i => i.Cost < 0).Sum(i => i.Cost);
            if (credits < 0)
                notes.Add(new Text($"Credits and refunds, not in the chart: {Format(credits, currency)}", ChartColors.Dim));
        }
    }

    private static string Format(double value, string currency) =>
        $"{value.ToString("N2", CultureInfo.CurrentCulture)} {currency}".TrimEnd();

    private static string FormatChange(double value, string currency) => (value > 0 ? "+" : "") + Format(value, currency);

    private static void WritePanel(string title, params IRenderable[] content) =>
        AnsiConsole.Write(new Panel(new Rows(content)).Header(title.EscapeMarkup()).Expand().Border(BoxBorder.Rounded));
}
