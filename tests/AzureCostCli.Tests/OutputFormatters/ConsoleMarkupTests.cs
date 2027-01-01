using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.Commands.CostByTag;
using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using Shouldly;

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
}
