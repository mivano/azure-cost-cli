using System.Globalization;
using System.Text.Json;
using AzureCostCli.Commands;
using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.Commands.AllocationCoverage;
using AzureCostCli.Commands.Budgets;
using AzureCostCli.Commands.CostByResource;
using AzureCostCli.Commands.CostByTag;
using AzureCostCli.Commands.DailyCost;
using AzureCostCli.Commands.DetectAnomaly;
using AzureCostCli.Commands.Diff;
using AzureCostCli.Commands.Regions;
using AzureCostCli.Commands.Threshold;
using AzureCostCli.Commands.WhatIf;
using AzureCostCli.CostApi;
using AzureCostCli.Infrastructure;
using AzureCostCli.OutputFormatters.SpectreConsole;
using Spectre.Console;
using Spectre.Console.Json;
using Spectre.Console.Rendering;
using Columns = Spectre.Console.Columns;

namespace AzureCostCli.OutputFormatters;

public class ConsoleOutputFormatter : BaseOutputFormatter
{
    public override Task WriteAccumulatedCost(AccumulatedCostSettings settings,
        AccumulatedCostDetails accumulatedCostDetails)
    {
        if (accumulatedCostDetails.Costs.Any()==false)
        {
            AnsiConsole.MarkupLine("[red]No data found[/]");
            return Task.CompletedTask;
        }
        
        var today = DateOnly.FromDateTime(TimeProvider.GetUtcNow().UtcDateTime);
        var todaysDate = CostTotals.DataAnchor(accumulatedCostDetails, today);
        var todayTitle = "Today";
        var yesterdayTitle = "Yesterday";

        if (todaysDate < today)
        {
            todayTitle = todaysDate.ToString("d");
            yesterdayTitle = todaysDate.AddDays(-1).ToString("d");
        }

        var totals = CostTotals.Calculate(accumulatedCostDetails.Costs, todaysDate, today, settings.UseUSD);
        var costToday = totals.Today;
        var costYesterday = totals.Yesterday;
        var costLastSevenDays = totals.LastSevenDays;
        var costLastThirtyDays = totals.LastThirtyDays;
        var costSinceStartOfCurrentMonth =
            accumulatedCostDetails.Costs.Where(x => x.Date >= todaysDate.AddDays(-todaysDate.Day + 1))
                .Sum(a => settings.UseUSD ? a.CostUsd : a.Cost);
        var totalCostInTimeframe = totals.Total;

        var currency = settings.UseUSD ? "USD" : accumulatedCostDetails.Costs.FirstOrDefault()?.Currency;

        // Header
        var headerInfo =
            $"[bold]Azure Cost Overview[/] for [blue]{accumulatedCostDetails.Subscription.displayName.EscapeMarkup()}[/] from [green]{accumulatedCostDetails.Costs.Min(a => a.Date)}[/] to [green]{accumulatedCostDetails.Costs.Max(a => a.Date)}[/]";

        var rootTable = new Table();
        rootTable.Expand();
        rootTable.Title = new TableTitle(headerInfo);
        rootTable.Border(TableBorder.None);
        rootTable.ShowHeaders = false;

        rootTable.AddColumn("");

        rootTable.Columns[0].Padding(2, 2).Centered();

        // Create a table
        var table = new Table();
        table.Border(TableBorder.None);
        table.ShowHeaders = false;

        // Add some columns
        table.AddColumn(new TableColumn("").Centered()).Expand();
        table.AddColumn(new TableColumn("").Centered());


        // Add some rows
        table.AddRow(new Markup("[green bold]" + todayTitle + ":[/]"), new Money(costToday, currency));
        table.AddRow(new Markup("[green bold]" + yesterdayTitle + ":[/]"), new Money(costYesterday, currency));
        table.AddRow(new Markup("[blue bold]Since start of " + todaysDate.ToString("MMM") + ":[/]"),
            new Money(costSinceStartOfCurrentMonth, currency));
        table.AddRow(new Markup("[yellow bold]Last 7 days:[/]"), new Money(costLastSevenDays, currency));
        table.AddRow(new Markup("[yellow bold]Last 30 days:[/]"), new Money(costLastThirtyDays, currency));
        table.AddRow(new Markup("[yellow bold]Total in timeframe:[/]"), new Money(totalCostInTimeframe, currency));

        if (settings.Chart is CostChart.Treemap or CostChart.Cumulative)
        {
            AnsiConsole.Write(new Rows(
                new Markup(headerInfo).Centered(),
                new Panel(table).Header("Azure Costs").Expand().Border(BoxBorder.Rounded)));
            if (settings.Chart == CostChart.Treemap)
                WriteTreemaps(settings, accumulatedCostDetails, currency ?? "USD");
            else
                ConsoleCharts.WriteCumulative(settings, accumulatedCostDetails, currency ?? "USD", DateOnly.FromDateTime(TimeProvider.GetUtcNow().UtcDateTime));
            return Task.CompletedTask;
        }

        var accumulatedCostChart = new BarChart()
            .Width(60)
            .Label($"Accumulated cost in {currency}")
            .CenterLabel();

        var accumulatedCost = accumulatedCostDetails.Costs.OrderBy(x => x.Date).ToList();
        double accumulatedCostValue = 0.0;
        foreach (var day in accumulatedCost)
        {
            double costValue = settings.UseUSD ? day.CostUsd : day.Cost;
            accumulatedCostValue += costValue;
            accumulatedCostChart.AddItem(day.Date.ToString("dd MMM"), Math.Round(accumulatedCostValue, 2), Color.Green);
        }

        var forecastedData = accumulatedCostDetails
            .ForecastedCosts
            .Where(x => x.Date > accumulatedCost.Last().Date)
            .OrderBy(x => x.Date)
            .ToList();

        foreach (var day in forecastedData)
        {
            double costValue = settings.UseUSD ? day.CostUsd : day.Cost;
            accumulatedCostValue += costValue;
            accumulatedCostChart.AddItem(day.Date.ToString("dd MMM"), Math.Round(accumulatedCostValue, 2),
                Color.LightGreen);
        }

        // Render the services table
        var servicesBreakdown = new BreakdownChartExt()
            .UseValueFormatter(value => Money.FormatMoney(value, currency))
            .Expand()
            .FullSize();

        var counter = 2;
        foreach (var cost in accumulatedCostDetails.ByServiceNameCosts.TrimList(threshold: settings.OthersCutoff))
        {
            servicesBreakdown.AddItem(cost.ItemName, Math.Round(settings.UseUSD ? cost.CostUsd : cost.Cost, 2),
                Color.FromInt32(counter++));
        }

        // Render the resource groups or subscriptions table depending on scope
        BreakdownChartExt? resourceGroupBreakdown = null;
        BreakdownChartExt? subscriptionBreakdown = null;
        if (settings.GetScope.IsSubscriptionBased)
        {
            resourceGroupBreakdown = new BreakdownChartExt()
                .UseValueFormatter(value => Money.FormatMoney(value, currency))
                .Width(60);

            counter = 2;
            foreach (var rg in accumulatedCostDetails.ByResourceGroupCosts.TrimList(threshold: settings.OthersCutoff))
            {
                resourceGroupBreakdown.AddItem(rg.ItemName, Math.Round(settings.UseUSD ? rg.CostUsd : rg.Cost, 2),
                    Color.FromInt32(counter++));
            }
        }
        else // not subscription based scope, so we don't render resource groups, we render subscription breakdown
        {
            subscriptionBreakdown = new BreakdownChartExt()
                .UseValueFormatter(value => Money.FormatMoney(value, currency))
                .Width(60);

            counter = 2;
            foreach (var rg in accumulatedCostDetails.BySubscriptionCosts.TrimList(threshold: settings.OthersCutoff))
            {
                subscriptionBreakdown.AddItem(rg.ItemName, Math.Round(settings.UseUSD ? rg.CostUsd : rg.Cost, 2),
                    Color.FromInt32(counter++));
            }
        }


        // Render the locations table
        var locationsBreakdown = new BreakdownChartExt()
            .UseValueFormatter(value => Money.FormatMoney(value, currency))
            .Width(60);

        counter = 2;
        foreach (var cost in accumulatedCostDetails.ByLocationCosts.TrimList(threshold: settings.OthersCutoff))
        {
            locationsBreakdown.AddItem(cost.ItemName, Math.Round(settings.UseUSD ? cost.CostUsd : cost.Cost, 2),
                Color.FromInt32(counter++));
        }


        var subTable = new Table();
        subTable.Border(TableBorder.None);
        subTable.ShowHeaders = false;
        subTable.AddColumn("");
        subTable.AddColumn("");
        
        if (resourceGroupBreakdown!=null)
        {
            subTable.AddRow(new Rows(
                    new Panel(table).Header("Azure Costs").Expand().Border(BoxBorder.Rounded),
                    new Panel(servicesBreakdown).Header("By Service name").Expand().Border(BoxBorder.Rounded),
                    new Panel(locationsBreakdown).Header("By Location").Expand().Border(BoxBorder.Rounded),
                    new Panel(resourceGroupBreakdown).Header("By Resource Group").Expand().Border(BoxBorder.Rounded)
                )
                , new Rows(accumulatedCostChart));
        }
        else if (subscriptionBreakdown!=null)
        {
            subTable.AddRow(new Rows(
                    new Panel(table).Header("Azure Costs").Expand().Border(BoxBorder.Rounded),
                    new Panel(servicesBreakdown).Header("By Service name").Expand().Border(BoxBorder.Rounded),
                    new Panel(locationsBreakdown).Header("By Location").Expand().Border(BoxBorder.Rounded),
                    new Panel(subscriptionBreakdown).Header("By Subscription").Expand().Border(BoxBorder.Rounded)
                )
                , new Rows(accumulatedCostChart));
        }
        subTable.Columns[0].Padding(2, 2).Centered();
        subTable.Columns[1].Padding(2, 2).Centered();

        rootTable.AddRow(subTable);

        AnsiConsole.Write(rootTable);

        return Task.CompletedTask;
    }

    private static void WriteTreemaps(AccumulatedCostSettings settings, AccumulatedCostDetails details, string currency)
    {
        WriteTreemap("By Service name", details.ByServiceNameCosts, 18);
        WriteTreemap("By Location", details.ByLocationCosts, 10);
        if (settings.GetScope.IsSubscriptionBased)
            WriteTreemap("By Resource Group", details.ByResourceGroupCosts, 10);
        else
            WriteTreemap("By Subscription", details.BySubscriptionCosts ?? [], 10);

        void WriteTreemap(string title, IEnumerable<CostNamedItem> costs, int height)
        {
            var items = costs.Select(c => new TreemapItem(c.ItemName, settings.UseUSD ? c.CostUsd : c.Cost)).ToList();
            var positiveCount = items.Count(i => i.Value > 0);
            var rows = new List<IRenderable>();

            if (positiveCount > 0)
            {
                var treemap = new Treemap
                {
                    // One box says nothing about proportions, so keep it small.
                    Height = positiveCount == 1 ? 5 : height,
                    MaxItems = settings.OthersCutoff,
                    ValueFormatter = value => $"{value:N2} {currency}"
                };
                treemap.Items.AddRange(items);
                rows.Add(treemap);
            }

            // A box cannot have a negative size, so mention credits separately.
            var credits = items.Where(i => i.Value < 0).Sum(i => i.Value);
            if (credits < 0)
                rows.Add(new Markup($"[dim]Credits and refunds, not in the chart:[/] {credits:N2} {currency.EscapeMarkup()}"));

            if (rows.Count > 0)
                AnsiConsole.Write(new Panel(new Rows(rows)).Header(title).Expand().Border(BoxBorder.Rounded));
        }
    }

    public override Task WriteCostByResource(CostByResourceSettings settings, IEnumerable<CostResourceItem> resources,
        int totalCount = 0, double totalCost = 0, string currency = "USD", ResourceTotals? totals = null)
    {
        if (settings.Chart != ResourceChart.Table)
        {
            ConsoleCharts.WriteResources(settings, resources, totalCount, totalCost, currency, totals);
            return Task.CompletedTask;
        }

        // When we have meter details, we output the tree, otherwise we output a table
        if (settings.ExcludeMeterDetails == false)
        {
            var tree = new Tree("Cost by resources");
            tree.Guide(TreeGuide.Line);

            var meters = resources.ToLookup(a => a.ResourceId ?? string.Empty, StringComparer.OrdinalIgnoreCase);
            foreach (var resource in MergeMeters(settings, resources))
            {
                var table = new Table()
                    .Border(TableBorder.SimpleHeavy)
                    .AddColumn("Resource")
                    .AddColumn("Resource Type")
                    .AddColumn("Location")
                    .AddColumn("Resource group name")
                    .AddColumn("Tags")
                    .AddColumn("Cost", column => column.RightAligned());

                table.AddRow(new Markup("[bold]" + PortalLink.ToMarkup(resource, settings.CostApiAddress) + "[/]"),
                    new Markup(resource.ResourceType.EscapeMarkup()),
                    new Markup(resource.ResourceLocation.EscapeMarkup()),
                    new Markup(resource.ResourceGroupName.EscapeMarkup()),
                    resource.Tags.Any() ? new JsonText(JsonSerializer.Serialize(resource.Tags)) : new Markup(""),
                    settings.UseUSD
                        ? new Money(resource.CostUSD, "USD")
                        : new Money(resource.Cost, resource.Currency));

                var treeNode = tree.AddNode(table);


                var subTable = new Table()
                    .Expand()
                    .Border(TableBorder.Simple)
                    .AddColumn("Service name")
                    .AddColumn("Service tier")
                    .AddColumn("Meter")
                    .AddColumn("Cost", column => column.RightAligned());

                foreach (var metered in meters[resource.ResourceId].OrderByDescending(a => a.Cost))
                {
                    subTable.AddRow(new Markup(metered.ServiceName.EscapeMarkup()),
                        new Markup(metered.ServiceTier.EscapeMarkup()),
                        new Markup(metered.Meter.EscapeMarkup()),
                        settings.UseUSD
                            ? new Money(metered.CostUSD, "USD")
                            : new Money(metered.Cost, metered.Currency));
                }

                treeNode.AddNode(subTable);
            }

            AnsiConsole.Write(tree);
        }
        else
        {
            var table = new Table()
                .RoundedBorder().Expand()
                .AddColumn("Resource")
                .AddColumn("Resource Type")
                .AddColumn("Location")
                .AddColumn("Resource group name")
                .AddColumn("Tags")
                .AddColumn("Cost", column => column.Width(15).RightAligned());

            foreach (var resource in resources)
            {
                table.AddRow(new Markup("[bold]" + PortalLink.ToMarkup(resource, settings.CostApiAddress) + "[/]"),
                    new Markup(resource.ResourceType.EscapeMarkup()),
                    new Markup(resource.ResourceLocation.EscapeMarkup()),
                    new Markup(resource.ResourceGroupName.EscapeMarkup()),
                    resource.Tags.Any() ? new JsonText(JsonSerializer.Serialize(resource.Tags)) : new Markup(""),
                    settings.UseUSD
                        ? new Money(resource.CostUSD, "USD")
                        : new Money(resource.Cost, resource.Currency));
            }

            AnsiConsole.Write(table);
        }

        if (settings.Top > 0 && totalCount > 0 && settings.Top < totalCount)
        {
            var shownCount = Math.Min(settings.Top, totalCount);
            var costDisplay = settings.UseUSD ? $"{totalCost:N2} USD" : $"{totalCost:N2} {currency}";
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine($"[dim]Showing top {shownCount} of {totalCount} resources (total cost: {costDisplay})[/]");
        }

        return Task.CompletedTask;
    }

    public override Task WriteBudgets(BudgetsSettings settings, IEnumerable<BudgetItem> budgets)
    {
        if (settings.Chart == BudgetChart.Gauge)
        {
            // A file does not tell when it was saved, so its spending cannot be compared with today.
            ConsoleCharts.WriteGauges(budgets, settings.Input == null ? DateOnly.FromDateTime(TimeProvider.GetUtcNow().UtcDateTime) : null);
            return Task.CompletedTask;
        }

        var table = new Table()
                .RoundedBorder()
                .Expand()
                .Title("Budgets")
                .AddColumn("Name")
                .AddColumn("Amount")
                .AddColumn("Status")
                .AddColumn("Current Spend")
                .AddColumn("Forecast")
                .AddColumn("Remaining")
                .AddColumn("Time Grain")
            ;

        // In a table of their own, as they do not fit next to the budgets on most terminals.
        var notifications = new Table()
            .RoundedBorder()
            .Title("Notifications")
            .AddColumn("Budget")
            .AddColumn("Name")
            .AddColumn("State")
            .AddColumn("Operator")
            .AddColumn("Threshold");

        foreach (var budget in budgets.OrderByDescending(a => a.Name))
        {
            foreach (var notification in budget.Notifications)
            {
                notifications.AddRow(new Markup(budget.Name.EscapeMarkup()), new Markup(notification.Name.EscapeMarkup()),
                    new Markup(notification.Enabled ? ":check_mark_button: " : ":cross_mark: "),
                    new Markup(notification.Operator), new Markup(notification.Threshold.ToString("N2")));
            }

            // Status with color
            var status = BudgetStatusHelper.GetStatus(budget);
            var statusMarkup = status switch
            {
                "EXCEEDED" => new Markup($"[bold red]{status}[/]"),
                "AT-RISK" => new Markup($"[bold yellow]{status}[/]"),
                _ => new Markup($"[bold green]{status}[/]")
            };

            // Current spend with progress bar
            string spendText;
            if (budget.CurrentSpendAmount.HasValue)
            {
                var spendPct = budget.Amount > 0 ? budget.CurrentSpendAmount.Value / budget.Amount * 100 : 0;
                var barLength = (int)Math.Clamp(Math.Round(spendPct / 5), 0, 20);
                var bar = new string('█', barLength) + new string('░', 20 - barLength);
                var barColor = spendPct >= 100 ? "red" : spendPct >= 80 ? "yellow" : "green";
                spendText = $"[{barColor}]{bar}[/]\n{budget.CurrentSpendAmount.Value:N2} {budget.CurrentSpendCurrency} ({spendPct:N1}%)";
            }
            else
            {
                spendText = "[dim]N/A[/]";
            }

            // Forecast
            string forecastText;
            if (budget.ForecastAmount.HasValue)
            {
                var forecastPct = BudgetStatusHelper.GetForecastPercentage(budget);
                var forecastColor = forecastPct >= 100 ? "red" : forecastPct >= 80 ? "yellow" : forecastPct == null ? "default" : "green";
                var percentage = forecastPct == null ? "" : $" ({forecastPct:N1}%)";
                forecastText = $"[{forecastColor}]{budget.ForecastAmount.Value:N2} {budget.ForecastCurrency}{percentage}[/]";
            }
            else
            {
                forecastText = "[dim]N/A[/]";
            }

            // Remaining
            var remaining = budget.CurrentSpendAmount.HasValue ? budget.Amount - budget.CurrentSpendAmount.Value : budget.Amount;
            var remainingColor = remaining < 0 ? "red" : "green";
            var remainingText = $"[{remainingColor}]{remaining:N2}[/]";

            table.AddRow(
                new Markup($"[bold]{budget.Name.EscapeMarkup()}[/]"),
                new Markup(budget.Amount.ToString("N2")),
                statusMarkup,
                new Markup(spendText),
                new Markup(forecastText),
                new Markup(remainingText),
                new Markup(budget.TimeGrain));
        }

        AnsiConsole.Write(table);
        if (notifications.Rows.Count > 0)
            AnsiConsole.Write(notifications);

        return Task.CompletedTask;
    }

    public override Task WriteDailyCost(DailyCostSettings settings, IEnumerable<CostDailyItem> dailyCosts)
    {
        
        if (dailyCosts.Any()==false)
        {
            AnsiConsole.MarkupLine("[red]No data found[/]");
            return Task.CompletedTask;
        }
        
        if (settings.Chart != DailyCostChart.Bars)
        {
            ConsoleCharts.WriteDailyCosts(settings, dailyCosts.ToList());
            return Task.CompletedTask;
        }

        const string othersLabel = "(others)";

        var t = new Table();
        t.Border(TableBorder.None);
        t.Title($"Daily costs grouped by {settings.Dimension}");
        t.Collapse();
        t.AddColumn("").Collapse();
        t.AddColumn(new TableColumn("").RightAligned()).Collapse();
        t.AddColumn("").Expand();

        t.Columns[1].Width = 15;
        t.Columns[1].Alignment = Justify.Right;

// Keep track of the unique items and their assigned colors
        var colorMap = new Dictionary<string, Color>();
        var colorCounter = 1; // 0 is black, which is not visible on a dark background

// List for storing unique items for the legend
        var legendData = new List<IBreakdownChartItem>();

// Get the top items across all days, according to the OthersCutoff setting
        var topItems = dailyCosts
            .GroupBy(a => a.Name)
            .Select(g => new { Name = g.Key, TotalCost = g.Sum(item => settings.UseUSD ? item.CostUsd : item.Cost) })
            .OrderByDescending(g => g.TotalCost)
            .Take(settings.OthersCutoff)
            .Select(g => g.Name)
            .ToList();

        // Calculate the maximum daily cost
        var maxDailyCost = dailyCosts.GroupBy(a => a.Date)
            .Max(group =>
                group.Sum(item => topItems.Contains(item.Name) ? (settings.UseUSD ? item.CostUsd : item.Cost) : 0));

        foreach (var day in dailyCosts.GroupBy(a => a.Date).OrderBy(a => a.Key))
        {
            var data = new List<IBreakdownChartItem>();
            var dailyCost = 0D; // Keep track of the total cost for this day
            var othersCost = 0D; // Keep track of the total cost for 'Other' items

            foreach (var item in day)
            {
                var itemCost = settings.UseUSD ? item.CostUsd : item.Cost;

                if (topItems.Contains(item.Name))
                {
                    dailyCost += itemCost;

                    // If we haven't seen this item before, add a new color mapping for it
                    if (!colorMap.ContainsKey(item.Name))
                    {
                        colorMap[item.Name] = Color.FromInt32(colorCounter++);
                        legendData.Add(new BreakdownChartItem(item.Name, 0,
                            colorMap[item.Name])); // Add item to legend with initial cost of 0
                    }

                    // Add this item's cost to the data for this day, using the assigned color
                    data.Add(new BreakdownChartItem(item.Name, itemCost, colorMap[item.Name]));
                }
                else
                {
                    othersCost += itemCost;
                }
            }

            // Add 'Other' items, if there are any
            if (othersCost > 0)
            {
                dailyCost += othersCost;
                if (!colorMap.ContainsKey(othersLabel))
                {
                    colorMap[othersLabel] = Color.FromInt32(colorCounter++);
                    legendData.Add(new BreakdownChartItem(othersLabel, 0, colorMap[othersLabel]));
                }

                data.Add(new BreakdownChartItem(othersLabel, othersCost, colorMap[othersLabel]));
            }

            var c = new BreakdownBar(data);

            // Calculate width as a proportion of the maximum daily cost
            // Here we assume a maximum character width of 50, adjust this as per your requirement
            c.Width = (int)Math.Round((dailyCost / maxDailyCost) * 50);

            t.AddRow(
                new Markup(day.Key.ToString(CultureInfo.CurrentCulture)),
                new Money(dailyCost, settings.UseUSD ? "USD" : day.First().Currency, 2, null, Justify.Left),
                c);
        }

        t.AddEmptyRow();

        var tags = new BreakdownTags(legendData)
        {
            ShowTagValues = false
        };

        t.AddRow(new Markup("Legend"), new Markup(""), tags);

        AnsiConsole.Write(t);

        var costGroupedByDay = dailyCosts.GroupBy(a => a.Date).OrderBy(a => a.Key);
        // Calculate trend of the cost, so we can see if we are going up or down
        var previousCost = 0D;
        var trend = 0D;
        foreach (var day in costGroupedByDay)
        {
            var currentCost = day.Sum(a => settings.UseUSD ? a.CostUsd : a.Cost);
            if (previousCost != 0)
            {
                trend += currentCost - previousCost;
            }

            previousCost = currentCost;
        }

        var trendText = trend > 0 ? "up" : "down";
        var totalSum = dailyCosts.Sum(a => settings.UseUSD ? a.CostUsd : a.Cost);

        var avgCost = totalSum / costGroupedByDay.Count();

        var figletTotalCost = new FigletText(totalSum.ToString("N2")).Color(trend > 0 ? Color.Red : Color.Green);
        var textTotalCost =
            new Markup(
                $"Total costs in {(settings.UseUSD ? "USD" : dailyCosts.First().Currency)}, going {trendText} {(trend > 0 ? ":chart_increasing:" : ":chart_decreasing:")}");

        var figletAvgCost = new FigletText(avgCost.ToString("N2")).Color(Color.Blue);
        var textAvgCost = new Markup("Avg daily costs in " + (settings.UseUSD ? "USD" : dailyCosts.First().Currency));


        var rule = new Rule();
        AnsiConsole.WriteLine();
        AnsiConsole.Write(rule);

        AnsiConsole.Write(new Columns(
            new Rows(figletTotalCost, textTotalCost),
            new Rows(figletAvgCost, textAvgCost)));


        return Task.CompletedTask;
    }

    public override Task WriteAnomalyDetectionResults(DetectAnomalySettings settings,
        List<AnomalyDetectionResult> anomalies)
    {
        if (anomalies.Count == 0)
        {
            AnsiConsole.MarkupLine("[green]No Anomalies Detected[/]");
            return Task.CompletedTask;
        }

        var groupedByName = anomalies.GroupBy(a => a.Name);

        var tree = new Tree("[red]Detected Anomalies[/]");


        foreach (var item in groupedByName)
        {
            var n = tree.AddNode($"[dim]{settings.Dimension.EscapeMarkup()}[/]: [bold]{item.Key.EscapeMarkup()}[/]");

            foreach (var anomaly in item.GroupBy(a => a.AnomalyType))
            {
                foreach (var a in anomaly.OrderBy(b => b.DetectionDate))
                {
                    var currency = a.HasSeveralCurrencies ? $" {a.Currency.EscapeMarkup()}" : "";
                    TreeNode subNode = null;
                    switch (anomaly.Key)
                    {
                        case AnomalyType.NewCost:
                            subNode = n.AddNode(new Markup(
                                $":money_bag: [bold]New cost detected[/] on [dim]{a.DetectionDate}[/]: [red]{a.CostDifference:N2}{currency}[/]"));
                            break;
                        case AnomalyType.RemovedCost:
                            subNode = n.AddNode(new Markup(
                                $":money_with_wings: [bold]Removed cost detected[/] on [dim]{a.DetectionDate}[/]: [red]{a.CostDifference:N2}{currency}[/]"));
                            break;
                        case AnomalyType.SteadyGrowth:
                            subNode = n.AddNode(new Markup(
                                $":chart_increasing: [bold]Steady growth in cost detected[/] on [dim]{a.DetectionDate}[/]: [red]{a.CostDifference:N2}{currency}[/]"));
                            break;
                        case AnomalyType.SignificantChange:
                            subNode = n.AddNode(new Markup(
                                $":bar_chart: [bold]Significant change in cost detected[/] on [dim]{a.DetectionDate}[/]: [red]{a.CostDifference:N2}{currency}[/]"));
                            break;
                    }

                    if (subNode != null)
                    {
                        if (settings.Chart == AnomalyChart.Sparkline)
                        {
                            subNode.AddNode(ConsoleCharts.CreateAnomalyTrend(a.Data, a.DetectionDate));
                            continue;
                        }

                        // Only show the relevant data for the anomaly, so from now until the detection date + a couple of days
                        var relevantDays = a.Data.Where(c =>
                            c.Date >= a.DetectionDate.AddDays(-3) && c.Date <= a.DetectionDate.AddDays(3));
                        var chart = new BarChart();
                        chart.Width = 50;

                        foreach (var costData in relevantDays.OrderByDescending(c => c.Date))
                        {
                            chart.AddItem(
                                costData.Date == a.DetectionDate
                                    ? $"[bold]{costData.Date.ToString(CultureInfo.CurrentCulture)}[/]"
                                    : $"[dim]{costData.Date.ToString(CultureInfo.CurrentCulture)}[/]",
                                Math.Round(costData.Cost, 2),
                                costData.Date == a.DetectionDate ? Color.Red : Color.Green);
                        }

                        subNode.AddNode(chart);
                    }
                }
            }
        }

        AnsiConsole.Write(tree);

        return Task.CompletedTask;
    }

    public override Task WriteRegions(RegionsSettings settings, IReadOnlyCollection<AzureRegion> regions)
    {
        var table = new Table();
        table.Border(TableBorder.Rounded);
        table.AddColumn("Region");
        table.AddColumn("Geography");
        table.AddColumn("Display Name");
        table.AddColumn("Location");
        table.AddColumn("Sustainability");
        table.AddColumn("Compliance");

        foreach (var region in regions.OrderBy(a => a.continent).ThenBy(a => a.geographyId))
        {
            table.AddRow(
                new Markup(region.continent),
                new Markup(region.geographyId),
                new Markup((region.isOpen ? "[green]" : "[red]") + region.displayName + "[/]\n[dim](" + region.id +
                           ")[/]"),
                new Markup(region.location),
                new Markup(string.Join(", ", region.sustainabilityIds)),
                new Markup(string.Join(", ", region.complianceIds.OrderBy(a => a))));
        }

        AnsiConsole.Write(table);

        return Task.CompletedTask;
    }

    public override Task WriteCostByTag(CostByTagSettings settings,
        Dictionary<string, Dictionary<string, List<CostResourceItem>>> byTags)
    {
        // When no tags are found, output no results and stop
        if (byTags.Count == 0)
        {
            AnsiConsole.WriteLine();
            AnsiConsole.WriteLine("No resources found with one of the tags in the list: " +
                                  string.Join(',', settings.Tags));
            return Task.CompletedTask;
        }

        // The dates only apply to a custom timeframe.
        var tree = new Tree("[green bold]Cost by Tag[/]" +
                            (settings.Subscription != null ? $" for [bold]{settings.Subscription}[/]" : "") +
                            (settings.Timeframe == TimeframeType.Custom ? $" between [bold]{settings.GetFromDate()}[/] and [bold]{settings.GetToDate()}[/]" : ""));
        AnsiConsole.WriteLine();


        foreach (var tag in byTags)
        {
            var n = tree.AddNode($"[dim]key[/]: [bold]{tag.Key.EscapeMarkup()}[/]");

            foreach (var tagValue in tag.Value)
            {
                var subNode = n.AddNode($"[dim]value[/]: [bold]{tagValue.Key.EscapeMarkup()}[/]");
                var table = new Table();
                table.Border(TableBorder.Rounded);
                table.AddColumn("Name");
                table.AddColumn("Resource Group");
                table.AddColumn("Type");
                table.AddColumn("Location");
                table.AddColumn("Cost");

                foreach (var costResourceItem in tagValue.Value.OrderByDescending(a => a.Cost))
                {
                    table.AddRow(
                        new Markup(PortalLink.ToMarkup(costResourceItem, settings.CostApiAddress)),
                        new Markup(costResourceItem.ResourceGroupName.EscapeMarkup()),
                        new Markup(costResourceItem.ResourceType.EscapeMarkup()),
                        new Markup(costResourceItem.ResourceLocation.EscapeMarkup()),
                        settings.UseUSD
                            ? new Money(costResourceItem.CostUSD, "USD")
                            : new Money(costResourceItem.Cost, costResourceItem.Currency)
                    );
                }

                // End with a total row
                table.AddRow(
                    new Markup(""),
                    new Markup(""),
                    new Markup(""),
                    new Markup("[bold]Total[/]"),
                    settings.UseUSD
                        ? new Money(tagValue.Value.Sum(a => a.CostUSD), "USD")
                        : new Money(tagValue.Value.Sum(a => a.Cost), tagValue.Value.First().Currency)
                );

                subNode.AddNode(table);
            }
        }

        AnsiConsole.Write(tree);

        return Task.CompletedTask;
    }

    public override Task WritePricesPerRegion(WhatIfSettings settings,
        Dictionary<UsageDetails, List<PriceRecord>> pricesByRegion)
    {
        // Loop through each resource in the pricesByRegion dictionary
        // Output the name of the resource, and then a table with the prices per region
        // Highlight the current region in the table

        var tree = new Tree("[green bold]Prices per region[/] for [bold]" + settings.Subscription +
                            "[/] between [bold]" + settings.GetFromDate() + "[/] and [bold]" + settings.GetToDate() + "[/]");


        foreach (var (resource, prices) in pricesByRegion)
        {
            var n = tree.AddNode($"[dim]Resource[/]: [bold]{resource.properties.resourceName.EscapeMarkup()}[/]");
            var currentPriceRegion = prices.First(a => a.Location == resource.properties.resourceLocation);
            
            n.AddNode($"[dim]Group[/]: [bold]{resource.properties.resourceGroup.EscapeMarkup()}[/]");
            n.AddNode($"[dim]Product[/]: [bold]{resource.properties.product.EscapeMarkup()}[/]");
            if (pricesByRegion.Keys.Count(r => string.Equals(r.properties.resourceId, resource.properties.resourceId, StringComparison.OrdinalIgnoreCase)) > 1)
                n.AddNode($"[dim]Meter[/]: [bold]{resource.properties.meterDetails?.meterName.EscapeMarkup()}[/]");
            n.AddNode(
                $"[dim]Total quantity[/]: [bold]{resource.properties.quantity}[/] ([dim]UoM[/] {currentPriceRegion.UnitOfMeasure.EscapeMarkup()})");
            n.AddNode(
                $"[dim]Current cost[/]: [bold]{Money.FormatMoney(resource.properties.cost, resource.properties.billingCurrency)}[/]");

            var resourceTable = new Table();
            resourceTable.Border(TableBorder.Rounded);
            resourceTable.AddColumn("Region");
            resourceTable.AddColumn("Retail Price");
            resourceTable.AddColumn("Cost");
            resourceTable.AddColumn("Deviation"); // The percentage higher or lower from the current region
            resourceTable.AddColumn("1 Year Savings Plan");
            resourceTable.AddColumn("1 Year Deviation");
            resourceTable.AddColumn("3 Years Savings Plan");
            resourceTable.AddColumn("3 Years Deviation");

            foreach (var price in prices.OrderBy(a => a.RetailPrice))
            {
                // Calculate the deviation, so compared to the current region of the resource, determine how much higher or lower the price is in percentage
                // This allows us to compare the different regions to the one currently in use. 
                var deviation =
                    (price.RetailPrice - currentPriceRegion
                        .RetailPrice) / currentPriceRegion
                        .RetailPrice * 100;
                var oneYearSavingsPlan = price.SavingsPlan?.FirstOrDefault(a => a.Term == "1 Year");
                var threeYearSavingsPlan = price.SavingsPlan?.FirstOrDefault(a => a.Term == "3 Years");

                // Also add the deviations for the savings plans
                var oneYearSavingsPlanDeviation = oneYearSavingsPlan != null
                    ? (oneYearSavingsPlan.RetailPrice -
                       currentPriceRegion.RetailPrice) /
                    currentPriceRegion.RetailPrice * 100
                    : 0;
                var threeYearSavingsPlanDeviation = threeYearSavingsPlan != null
                    ? (threeYearSavingsPlan.RetailPrice -
                       currentPriceRegion.RetailPrice) /
                    currentPriceRegion.RetailPrice * 100
                    : 0;

                resourceTable.AddRow(
                    new Markup(price.Location == resource.properties.resourceLocation
                        ? $"[bold green]{price.Location.EscapeMarkup()}[/]"
                        : price.Location.EscapeMarkup()),
                    new Money(price.RetailPrice, price.CurrencyCode, 6),
                    new Money(price.RetailPrice * resource.properties.quantity, price.CurrencyCode),
                    deviation > 0 ? new Markup($"[red]{deviation:N2}%[/]") : new Markup($"[green]{deviation:N2}%[/]"),
                    oneYearSavingsPlan != null
                        ? new Money(oneYearSavingsPlan.RetailPrice, price.CurrencyCode, 6)
                        : new Markup(""),
                    oneYearSavingsPlan != null
                        ? (oneYearSavingsPlanDeviation > 0
                            ? new Markup($"[red]{oneYearSavingsPlanDeviation:N2}%[/]")
                            : new Markup($"[green]{oneYearSavingsPlanDeviation:N2}%[/]"))
                        : new Markup(""),
                    threeYearSavingsPlan != null
                        ? new Money(threeYearSavingsPlan.RetailPrice, price.CurrencyCode, 6)
                        : new Markup(""),
                    threeYearSavingsPlan != null
                        ? (threeYearSavingsPlanDeviation > 0
                            ? new Markup($"[red]{threeYearSavingsPlanDeviation:N2}%[/]")
                            : new Markup($"[green]{threeYearSavingsPlanDeviation:N2}%[/]"))
                        : new Markup("")
                );
            }

            n.AddNode(resourceTable);
        }

        AnsiConsole.Write(tree);


        return Task.CompletedTask;
    }

    public override Task WriteDevTestComparison(WhatIfSettings settings, IEnumerable<DevTestComparisonItem> items)
    {
        var itemList = items.ToList();
        if (itemList.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]No Virtual Machine resources found for DevTest comparison.[/]");
            return Task.CompletedTask;
        }

        var tree = new Tree("[green bold]DevTest pricing comparison[/] for [bold]" + settings.Subscription +
                            "[/] between [bold]" + settings.GetFromDate() + "[/] and [bold]" + settings.GetToDate() + "[/]");

        var table = new Table();
        table.Border(TableBorder.Rounded);
        table.AddColumn("Resource");
        table.AddColumn("Resource Group");
        table.AddColumn("Meter");
        table.AddColumn("Region");
        table.AddColumn("Quantity");
        table.AddColumn("Current Cost");
        table.AddColumn("DevTest Cost");
        table.AddColumn("Savings");
        table.AddColumn("Savings %");

        foreach (var item in SortBySavings(itemList))
        {
            var savingsMarkup = item.Savings.HasValue && item.Savings > 0
                ? $"[green]{item.Savings:N2} {item.Currency}[/]"
                : item.Savings.HasValue
                    ? $"[red]{item.Savings:N2} {item.Currency}[/]"
                    : "[dim]N/A[/]";

            var savingsPctMarkup = item.SavingsPercentage.HasValue && item.SavingsPercentage > 0
                ? $"[green]{item.SavingsPercentage:N1}%[/]"
                : item.SavingsPercentage.HasValue
                    ? $"[red]{item.SavingsPercentage:N1}%[/]"
                    : "[dim]N/A[/]";

            table.AddRow(
                new Markup(Markup.Escape(item.ResourceName)),
                new Markup(Markup.Escape(item.ResourceGroup)),
                new Markup(Markup.Escape(item.MeterName)),
                new Markup(Markup.Escape(item.Region)),
                new Markup($"{item.Quantity:N2}"),
                new Money(item.CurrentCost, item.Currency),
                item.DevTestCost.HasValue
                    ? new Money(item.DevTestCost.Value, item.Currency)
                    : new Markup("[dim]N/A[/]"),
                new Markup(savingsMarkup),
                new Markup(savingsPctMarkup));
        }

        tree.AddNode(table);
        foreach (var (currency, totalCurrent, totalDevTest) in GetTotals(itemList))
        {
            var totalSavings = totalCurrent - totalDevTest;
            tree.AddNode($"[bold]Total current cost:[/] {totalCurrent:N2} {currency}");
            tree.AddNode($"[bold]Total DevTest cost:[/] {totalDevTest:N2} {currency}");
            tree.AddNode(totalSavings > 0
                ? $"[bold green]Total savings: {totalSavings:N2} {currency} ({totalSavings / totalCurrent * 100:N1}%)[/]"
                : $"[bold red]Total savings: {totalSavings:N2} {currency}[/]");
        }

        AnsiConsole.Write(tree);

        return Task.CompletedTask;
    }

    public override Task WriteAccumulatedDiffCost(DiffSettings settings, AccumulatedCostDetails accumulatedCostSource,
            AccumulatedCostDetails accumulatedCostTarget)
        {
            if (settings.Chart != DiffChart.Table)
            {
                ConsoleCharts.WriteDiff(settings, accumulatedCostSource, accumulatedCostTarget);
                return Task.CompletedTask;
            }

            var rootTable = new Table();
            rootTable.Border(TableBorder.None);
            rootTable.AddColumn("").Expand();
            
            // Create header info
            var sourceRange = accumulatedCostSource.Costs.Any()
                ? $"{accumulatedCostSource.Costs.Min(a => a.Date)} to {accumulatedCostSource.Costs.Max(a => a.Date)}"
                : "N/A";
            var targetRange = accumulatedCostTarget.Costs.Any()
                ? $"{accumulatedCostTarget.Costs.Min(a => a.Date)} to {accumulatedCostTarget.Costs.Max(a => a.Date)}"
                : "N/A";
            
            // Set the header
            var headerInfo = $"[bold]Azure Cost Diff[/]\nSource: ([green]{sourceRange}[/])\nTarget: ([green]{targetRange}[/])";
            rootTable.Title = new TableTitle(headerInfo);
            
            var currency = GetCurrency(settings, accumulatedCostSource, accumulatedCostTarget);

            // Compare costs by service names
            var serviceTable = CreateComparisonTable("By Service Name");
            CompareItems(
                accumulatedCostSource.ByServiceNameCosts.ToList(), 
                accumulatedCostTarget.ByServiceNameCosts.ToList(), 
                serviceTable, 
                settings.UseUSD,
                currency);
            
            // Compare costs by location
            var locationTable = CreateComparisonTable("By Location");
            CompareItems(
                accumulatedCostSource.ByLocationCosts.ToList(), 
                accumulatedCostTarget.ByLocationCosts.ToList(), 
                locationTable, 
                settings.UseUSD,
                currency);
            
            // Compare costs by resource group
            var resourceGroupTable = CreateComparisonTable("By Resource Group");
            CompareItems(
                accumulatedCostSource.ByResourceGroupCosts.ToList(), 
                accumulatedCostTarget.ByResourceGroupCosts.ToList(), 
                resourceGroupTable, 
                settings.UseUSD,
                currency);
            
            // Calculate totals
            var totalSource = accumulatedCostSource.Costs.Sum(a => settings.UseUSD ? a.CostUsd : a.Cost);
            var totalTarget = accumulatedCostTarget.Costs.Sum(a => settings.UseUSD ? a.CostUsd : a.Cost);
            var totalDiff = totalTarget - totalSource;
            
            // Create panels for each table
            var panel1 = new Panel(serviceTable)
                .Header("Services")
                .Border(BoxBorder.Rounded);
            
            var panel2 = new Panel(locationTable)
                .Header("Locations")
                .Border(BoxBorder.Rounded);
            
            var panel3 = new Panel(resourceGroupTable)
                .Header("Resource Groups")
                .Border(BoxBorder.Rounded);
            
            rootTable.AddRow(new Rows(panel1, panel2, panel3));
            
            // Create totals table
            var totalsTable = new Table();
            totalsTable.Border(TableBorder.Rounded);
            totalsTable.AddColumn("[bold]Comparison[/]");
            totalsTable.AddColumn("[bold]Source[/]");
            totalsTable.AddColumn("[bold]Target[/]");
            totalsTable.AddColumn("[bold]Change[/]");
            
            var diffFormatted = totalDiff >= 0 
                ? $"[bold red]+{Money.FormatMoney(totalDiff, currency)}[/]" 
                : $"[bold green]{Money.FormatMoney(totalDiff, currency)}[/]";
            
            totalsTable.AddRow(
                "[bold]TOTAL COSTS[/]",
                Money.FormatMoney(totalSource, currency),
                Money.FormatMoney(totalTarget, currency),
                diffFormatted
            );
            
            rootTable.AddRow(new Panel(totalsTable).Header("Summary").Border(BoxBorder.Rounded));
            
            AnsiConsole.Write(rootTable);
            
            return Task.CompletedTask;
        }
    
    private Table CreateComparisonTable(string title)
    {
        var table = new Table();
        table.Border(TableBorder.Simple);
        table.AddColumn("[bold]Name[/]");
        table.AddColumn("[bold]Source[/]");
        table.AddColumn("[bold]Target[/]");
        table.AddColumn("[bold]Change[/]");
        return table;
    }
    
    private void CompareItems(
        List<CostNamedItem> sourceItems, 
        List<CostNamedItem> targetItems, 
        Table table, 
        bool useUSD,
        string currency)
    {
        var allItems = sourceItems.Select(a => a.ItemName)
            .Union(targetItems.Select(a => a.ItemName))
            .OrderByDescending(name => 
                Math.Max(
                    sourceItems.Where(a => a.ItemName == name).Sum(a => useUSD ? a.CostUsd : a.Cost),
                    targetItems.Where(a => a.ItemName == name).Sum(a => useUSD ? a.CostUsd : a.Cost)
                ))
            .ToList();
        
        var totalSource = 0.0;
        var totalTarget = 0.0;
        
        foreach (var item in allItems)
        {
            var sourceCost = sourceItems
                .Where(a => a.ItemName == item)
                .Sum(a => useUSD ? a.CostUsd : a.Cost);
            
            var targetCost = targetItems
                .Where(a => a.ItemName == item)
                .Sum(a => useUSD ? a.CostUsd : a.Cost);
            
            totalSource += sourceCost;
            totalTarget += targetCost;
            
            var diff = targetCost - sourceCost;
            
            var diffFormatted = diff >= 0 
                ? $"[red]+{Money.FormatMoney(diff, currency)}[/]" 
                : $"[green]{Money.FormatMoney(diff, currency)}[/]";
            
            table.AddRow(
                item.EscapeMarkup(),
                Money.FormatMoney(sourceCost, currency),
                Money.FormatMoney(targetCost, currency),
                diffFormatted
            );
        }
        
        // Add subtotal row
        var totalDiff = totalTarget - totalSource;
        var totalDiffFormatted = totalDiff >= 0 
            ? $"[bold red]+{Money.FormatMoney(totalDiff, currency)}[/]" 
            : $"[bold green]{Money.FormatMoney(totalDiff, currency)}[/]";
        
        table.AddRow(
            "[bold]SUBTOTAL[/]",
            $"[bold]{Money.FormatMoney(totalSource, currency)}[/]",
            $"[bold]{Money.FormatMoney(totalTarget, currency)}[/]",
            totalDiffFormatted
        );
    }

    public override Task WriteThreshold(ThresholdSettings settings, ThresholdResult result)
    {
        var statusColor = result.IsThresholdExceeded ? "red" : "green";
        var statusLabel = result.IsThresholdExceeded ? "EXCEEDED" : "OK";
        var icon = result.IsThresholdExceeded ? ":red_circle:" : ":green_circle:";

        var table = new Table()
            .RoundedBorder()
            .Expand()
            .Title($"Threshold Check: [bold]{result.SubCommand}[/]")
            .AddColumn("Field")
            .AddColumn("Value");

        table.AddRow("Status", $"[{statusColor} bold]{icon} {statusLabel}[/]");
        table.AddRow("Sub-command", result.SubCommand);
        table.AddRow("Message", result.Message.EscapeMarkup());
        if (result.ActualValue.HasValue)
            table.AddRow("Actual value", $"{result.ActualValue.Value:N2}");
        if (result.ThresholdValue.HasValue)
            table.AddRow("Threshold", $"{result.ThresholdValue.Value:N2}");

        AnsiConsole.Write(table);

        return Task.CompletedTask;
    }

    public override Task WriteAllocationCoverage(AllocationCoverageSettings settings, AllocationCoverageResult result)
    {
        var (statusColor, statusLabel) = result.Status switch
        {
            AllocationCoverageStatus.Pass => ("green", "PASS"),
            AllocationCoverageStatus.BelowThreshold => ("red", "BELOW THRESHOLD"),
            AllocationCoverageStatus.NoData => ("yellow", "NO DATA"),
            _ => ("blue", "MEASURED")
        };

        var currency = result.Currency.EscapeMarkup();

        var summaryTable = new Table()
            .RoundedBorder()
            .Expand()
            .Title("[bold]Allocation Coverage Summary[/]")
            .AddColumn("Metric")
            .AddColumn(new TableColumn("Value").RightAligned());

        summaryTable.AddRow("Status", $"[{statusColor} bold]{statusLabel}[/]");
        summaryTable.AddRow("Total billed spend", Money.FormatMoney(result.TotalBilledCost, currency));
        summaryTable.AddRow("Attributable spend", Money.FormatMoney(result.AttributableCost, currency));
        summaryTable.AddRow("Tagged spend (all required tags)", Money.FormatMoney(result.TaggedCost, currency));
        summaryTable.AddRow("Untagged resource spend", Money.FormatMoney(result.UntaggedCost, currency));
        summaryTable.AddRow("Unattributed spend (no resource ID)", Money.FormatMoney(result.UnattributedCost, currency));
        if (result.CreditRowCount > 0)
        {
            summaryTable.AddRow("Credits / adjustments", Money.FormatMoney(result.CreditOrAdjustmentCost, currency));
            summaryTable.AddRow("Net cost", Money.FormatMoney(result.NetCost, currency));
        }

        summaryTable.AddRow("Total coverage", result.TotalCoveragePercent.HasValue
            ? $"{result.TotalCoveragePercent.Value:0.00##}%"
            : "N/A");
        summaryTable.AddRow("Attributable coverage", result.AttributableCoveragePercent.HasValue
            ? $"{result.AttributableCoveragePercent.Value:0.00##}%"
            : "N/A");
        if (result.MinCoveragePercent.HasValue)
            summaryTable.AddRow("Minimum coverage target", $"{result.MinCoveragePercent.Value:0.00##}%");

        if (result.Status == AllocationCoverageStatus.NoData)
            summaryTable.AddRow("Message", result.Message.EscapeMarkup());
        AnsiConsole.Write(summaryTable);

        if (result.PerTagCoverage.Count > 0)
        {
            var tagTable = new Table()
                .RoundedBorder()
                .Expand()
                .Title("[bold]Per-Tag Dollar-Weighted Coverage[/]")
                .AddColumn("Tag Key")
                .AddColumn(new TableColumn("Tagged").RightAligned())
                .AddColumn(new TableColumn("Untagged").RightAligned())
                .AddColumn(new TableColumn("Unattributed").RightAligned())
                .AddColumn(new TableColumn("Total %").RightAligned())
                .AddColumn(new TableColumn("Attributable %").RightAligned())
                .AddColumn(new TableColumn("Untagged Resources").RightAligned());

            foreach (var tag in result.PerTagCoverage)
            {
                tagTable.AddRow(
                    tag.TagKey.EscapeMarkup(),
                    Money.FormatMoney(tag.TaggedCost, currency),
                    Money.FormatMoney(tag.UntaggedCost, currency),
                    Money.FormatMoney(tag.UnattributedCost, currency),
                    tag.TotalCoveragePercent.HasValue ? $"{tag.TotalCoveragePercent.Value:0.00##}%" : "N/A",
                    tag.AttributableCoveragePercent.HasValue ? $"{tag.AttributableCoveragePercent.Value:0.00##}%" : "N/A",
                    tag.UntaggedResourceCount.ToString(CultureInfo.CurrentCulture));
            }

            AnsiConsole.Write(tagTable);
        }

        if (result.TopUntaggedResources.Count > 0)
        {
            var untaggedTable = new Table()
                .RoundedBorder()
                .Expand()
                .Title("[bold]Top Untagged Resources[/]")
                .AddColumn("Resource")
                .AddColumn("Resource Group")
                .AddColumn("Missing Tags")
                .AddColumn(new TableColumn("Untagged Spend").RightAligned());

            foreach (var resource in result.TopUntaggedResources)
            {
                untaggedTable.AddRow(
                    PortalLink.ToMarkup(resource.ResourceName, resource.ResourceId, settings.CostApiAddress),
                    resource.ResourceGroupName.EscapeMarkup(),
                    string.Join(", ", resource.MissingTags).EscapeMarkup(),
                    Money.FormatMoney(resource.UntaggedCost, currency));
            }

            AnsiConsole.Write(untaggedTable);
        }

        if (result.UnattributedBreakdown.Count > 0)
        {
            var unattributedTable = new Table()
                .RoundedBorder()
                .Expand()
                .Title("[bold]Unattributed Spend Breakdown[/]")
                .AddColumn("Charge Type")
                .AddColumn("Publisher Type")
                .AddColumn(new TableColumn("Rows").RightAligned())
                .AddColumn(new TableColumn("Spend").RightAligned());

            foreach (var group in result.UnattributedBreakdown)
            {
                unattributedTable.AddRow(
                    group.ChargeType.EscapeMarkup(),
                    group.PublisherType.EscapeMarkup(),
                    group.RowCount.ToString(CultureInfo.CurrentCulture),
                    Money.FormatMoney(group.Cost, currency));
            }

            AnsiConsole.Write(unattributedTable);
        }

        return Task.CompletedTask;
    }
}