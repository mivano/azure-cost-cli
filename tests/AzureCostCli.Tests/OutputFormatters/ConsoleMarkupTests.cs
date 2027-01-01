using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.Commands.CostByTag;
using AzureCostCli.Commands.DetectAnomaly;
using AzureCostCli.Commands.WhatIf;
using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using Shouldly;
using Spectre.Console;
using StatusContext = AzureCostCli.OutputFormatters.SpectreConsole.StatusContext;

namespace AzureCostCli.Tests.OutputFormatters;

[Collection("ConsoleOutputTests")]
public class ConsoleMarkupTests
{
    [Theory]
    [InlineData(CostChart.Breakdown, "Contoso [Prod]")]
    [InlineData(CostChart.Treemap, "Contoso [Prod]")]
    [InlineData(CostChart.Cumulative, "Contoso [Prod]")]
    [InlineData(CostChart.Breakdown, "Contoso [red]Prod[/]")]
    [InlineData(CostChart.Treemap, "Contoso [red]Prod[/]")]
    [InlineData(CostChart.Cumulative, "Contoso [red]Prod[/]")]
    public async Task AccumulatedCost_RendersSubscriptionNameLiterally(CostChart chart, string displayName)
    {
        var details = new AccumulatedCostDetails(
            new Subscription("id", "", [], "sub", "tenant", displayName, "Enabled", new SubscriptionPolicies("", "", "")), null,
            [new CostItem(new DateOnly(2026, 1, 1), 10, 10, "EUR")], [],
            [new CostNamedItem("Virtual Machines", 10, 10, "EUR")],
            [new CostNamedItem("EU West", 10, 10, "EUR")],
            [new CostNamedItem("rg-app", 10, 10, "EUR")], []);
        var settings = new AccumulatedCostSettings { Chart = chart };

        var output = await ConsoleCapture.Run(160, false,
            () => new ConsoleOutputFormatter().WriteAccumulatedCost(settings, details));

        output.ShouldContain(displayName);
    }

    [Theory]
    [InlineData("key", "data [x]")]
    [InlineData("value", "data [x]")]
    [InlineData("group", "data [x]")]
    [InlineData("type", "data [x]")]
    [InlineData("location", "data [x]")]
    [InlineData("key", "data [red]x[/]")]
    [InlineData("value", "data [red]x[/]")]
    [InlineData("group", "data [red]x[/]")]
    [InlineData("type", "data [red]x[/]")]
    [InlineData("location", "data [red]x[/]")]
    public async Task CostByTag_RendersDataLiterally(string field, string value)
    {
        var tagKey = field == "key" ? value : "environment";
        var tagValue = field == "value" ? value : "production";
        var resource = new CostResourceItem(10, 10, "/subscriptions/sub/vm [x]",
            field == "type" ? value : "type",
            field == "location" ? value : "westeurope", "Usage",
            field == "group" ? value : "rg", "Azure", "Virtual Machines", "Standard", "D2s v3", [], "EUR");
        var settings = new CostByTagSettings { Tags = [tagKey] };
        var byTags = new Dictionary<string, Dictionary<string, List<CostResourceItem>>>
        {
            [tagKey] = new() { [tagValue] = [resource] }
        };

        var output = await ConsoleCapture.Run(160, false,
            () => new ConsoleOutputFormatter().WriteCostByTag(settings, byTags));

        output.ShouldContain(value);
        output.ShouldContain("vm [x]");
    }

    [Theory]
    [InlineData(AnomalyChart.Bars, "Contoso [Prod]")]
    [InlineData(AnomalyChart.Sparkline, "Contoso [Prod]")]
    [InlineData(AnomalyChart.Bars, "Contoso [red]Prod[/]")]
    public async Task DetectAnomalies_RendersNameLiterally(AnomalyChart chart, string name)
    {
        var day = new DateOnly(2026, 1, 2);
        var anomaly = new AnomalyDetectionResult
        {
            Name = name, DetectionDate = day, CostDifference = 90, AnomalyType = AnomalyType.SignificantChange,
            Data = [new CostDailyItem(day.AddDays(-1), name, 10, 10, "EUR", []), new CostDailyItem(day, name, 100, 100, "EUR", [])]
        };
        var settings = new DetectAnomalySettings { Chart = chart, Dimension = "SubscriptionName" };

        var output = await ConsoleCapture.Run(160, false,
            () => new ConsoleOutputFormatter().WriteAnomalyDetectionResults(settings, [anomaly]));

        output.ShouldContain(name);
    }

    [Theory]
    [InlineData("data [x]")]
    [InlineData("data [red]x[/]")]
    public async Task PricesPerRegion_RendersDataLiterally(string value)
    {
        var resource = new UsageDetails
        {
            properties = new UsageProperties
            {
                resourceName = "name " + value, resourceGroup = "group " + value, product = "product " + value,
                resourceLocation = "location " + value, quantity = 1, effectivePrice = 1, billingCurrency = "EUR"
            }
        };
        List<PriceRecord> prices =
        [
            new() { Location = "location " + value, RetailPrice = 1, CurrencyCode = "EUR", UnitOfMeasure = "unit " + value },
            new() { Location = "other " + value, RetailPrice = 2, CurrencyCode = "EUR", UnitOfMeasure = "unit " + value }
        ];

        var output = await ConsoleCapture.Run(250, false,
            () => new ConsoleOutputFormatter().WritePricesPerRegion(new WhatIfSettings(),
                new Dictionary<UsageDetails, List<PriceRecord>> { [resource] = prices }));

        foreach (var field in new[] { "name", "group", "product", "location", "other", "unit" })
            output.ShouldContain($"{field} {value}");
    }

    [Fact]
    public async Task InitialStatus_IsPlainText()
    {
        using var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.Yes, Interactive = InteractionSupport.Yes, Out = new AnsiConsoleOutput(output)
        });
        var status = "";

        await new AzureCostCli.OutputFormatters.SpectreConsole.StatusExt(console) { AutoRefresh = false }.StartAsync<object?>("Costs of [Prod]", context =>
        {
            status = context.Status;
            context.Refresh();
            return Task.FromResult<object?>(null);
        });

        status.ShouldBe("Costs of [Prod]");
        output.ToString().ShouldContain("Costs of [Prod]");
    }

    [Fact]
    public async Task Status_IsPlainText_AlsoAfterRestoringIt()
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(new StringWriter()) });
        await new Progress(console).StartAsync(ctx =>
        {
            var task = ctx.AddTask("Start");
            var status = new StatusContext(ctx, task, new SpinnerColumn());
            status.Status.ShouldBe("Start");

            status.Status = "Prices for D2 [x]";
            var previous = status.Status;
            status.Status = "Waiting";
            status.Status = previous;

            status.Status.ShouldBe("Prices for D2 [x]");
            task.Description.ShouldBe("Prices for D2 [[x]]");
            return Task.CompletedTask;
        });
    }
}
