using AzureCostCli.Commands;
using AzureCostCli.CostApi;
using Shouldly;
using Xunit;

namespace AzureCostCli.Tests.CostApi;

public class AggregateByResourceTests
{
    [Fact]
    public void RepeatedLocation_IsShownOnce()
    {
        var result = CostResourceAggregator.AggregateByResource(new[]
        {
            Item("vm-example", "EU North"),
            Item("vm-example", "EU North"),
            Item("vm-example", "eu north")
        });

        result.ShouldHaveSingleItem().ResourceLocation.ShouldBe("EU North");
    }

    [Fact]
    public void DifferentLocations_AreKeptInFirstSeenOrder()
    {
        var result = CostResourceAggregator.AggregateByResource(new[]
        {
            Item("vm-example", "US West"),
            Item("vm-example", "US East 2"),
            Item("vm-example", "US West")
        });

        result.ShouldHaveSingleItem().ResourceLocation.ShouldBe("US West, US East 2");
    }

    [Fact]
    public void Costs_AreSummedPerResource_IncludingRowsInTheSameLocation()
    {
        var result = CostResourceAggregator.AggregateByResource(new[]
        {
            Item("vm-example", "EU North", 1.5, 2),
            Item("vm-other", "EU North", 10, 20),
            Item("vm-example", "EU North", 2.5, 3)
        });

        result.Count.ShouldBe(2);
        result[0].Cost.ShouldBe(4);
        result[0].CostUSD.ShouldBe(5);
        result[1].Cost.ShouldBe(10);
        result[1].CostUSD.ShouldBe(20);
    }

    [Fact]
    public void ResourceIds_ThatDifferInCase_AreMergedIntoOneLine()
    {
        var result = CostResourceAggregator.AggregateByResource(new[]
        {
            Item("vm-example", "EU North", 1, 2),
            Item("VM-Example", "EU North", 3, 4) with { ResourceId = Id("VM-Example").ToUpperInvariant() }
        });

        var line = result.ShouldHaveSingleItem();
        line.Cost.ShouldBe(4);
        line.CostUSD.ShouldBe(6);
        line.ResourceId.ShouldBe(Id("vm-example"));
    }

    [Fact]
    public void Tags_OnlyContainTheTagsThatAreEqualOnAllRows()
    {
        var result = CostResourceAggregator.AggregateByResource(new[]
        {
            Item("vm-example", "EU North", tags: new() { ["env"] = "prod", ["owner"] = "a", ["only-first"] = "x" }),
            Item("vm-example", "EU North", tags: new() { ["ENV"] = "PROD", ["owner"] = "b" }),
            Item("vm-example", "EU North", tags: new() { ["env"] = "prod", ["owner"] = "a" })
        });

        var tags = result.ShouldHaveSingleItem().Tags;
        tags.Keys.ShouldBe(["env"]);
        tags["env"].ShouldBe("prod");
    }

    [Fact]
    public void Tags_AreEmpty_WhenOneRowHasNone()
    {
        var result = CostResourceAggregator.AggregateByResource(new[]
        {
            Item("vm-example", "EU North", tags: new() { ["env"] = "prod" }),
            Item("vm-example", "EU North")
        });

        result.ShouldHaveSingleItem().Tags.ShouldBeEmpty();
    }

    [Fact]
    public void SingleRow_KeepsItsTags()
    {
        var result = CostResourceAggregator.AggregateByResource(new[]
        {
            Item("vm-example", "EU North", tags: new() { ["env"] = "prod", ["owner"] = "a" })
        });

        result.ShouldHaveSingleItem().Tags.Count.ShouldBe(2);
    }

    [Fact]
    public void MeterDetails_AreRemoved()
    {
        var result = CostResourceAggregator.AggregateByResource(new[]
        {
            Item("vm-example", "EU North") with { ServiceName = "Virtual Machines", ServiceTier = "Dv5", Meter = "D2s" }
        });

        var line = result.ShouldHaveSingleItem();
        line.ServiceName.ShouldBeNull();
        line.ServiceTier.ShouldBeNull();
        line.Meter.ShouldBeNull();
    }

    [Fact]
    public async Task JsonCostRetriever_UsesTheSameAggregation()
    {
        var rows = new[]
        {
            Item("vm-example", "EU North", 1, 2, new() { ["env"] = "prod", ["owner"] = "a" }) with { Meter = "D2s" },
            Item("vm-example", "EU North", 3, 4, new() { ["env"] = "prod", ["owner"] = "b" }) with
                { Meter = "D4s", ResourceId = Id("vm-example").ToUpperInvariant() }
        };
        var json = System.Text.Json.JsonSerializer.Serialize(rows);
        var retriever = JsonCostRetriever.Parse(json, "costByResource");

        var result = (await retriever.RetrieveCostForResources(false, Scope.Subscription(Guid.Empty), [], default, true,
            default, default, default)).ToList();

        result.ShouldBeEquivalentTo(CostResourceAggregator.AggregateByResource(rows));
        result.ShouldHaveSingleItem().Tags.Keys.ShouldBe(["env"]);
    }

    [Fact]
    public async Task DemoCostRetriever_UsesTheSameAggregation()
    {
        var demo = new DemoCostRetriever(new DateOnly(2026, 6, 15));
        var scope = Scope.Subscription(DemoCostRetriever.SubscriptionId);

        var detailed = (await demo.RetrieveCostForResources(false, scope, [], default, false, TimeframeType.MonthToDate,
            default, default)).ToList();
        var merged = (await demo.RetrieveCostForResources(false, scope, [], default, true, TimeframeType.MonthToDate,
            default, default)).ToList();

        merged.ShouldBeEquivalentTo(CostResourceAggregator.AggregateByResource(detailed));
        merged.Select(m => m.ResourceId).Distinct(StringComparer.OrdinalIgnoreCase).Count().ShouldBe(merged.Count);
    }

    [Fact]
    public void GetCommonTags_KeepsAllTags_ForManyRowsAndTags()
    {
        var rows = Enumerable.Range(0, 2_000).Select(_ =>
            Item("vm-example", "EU North", tags: Enumerable.Range(0, 500).ToDictionary(t => $"tag{t}", _ => "same"))).ToList();

        CostResourceAggregator.AggregateByResource(rows).ShouldHaveSingleItem().Tags.Count.ShouldBe(500);
    }

    [Fact]
    public void GetCommonTags_UsesTheFirstKey_WhenKeysOnlyDifferInCase()
    {
        // costByTag also uses the first one
        Dictionary<string, string> a = new() { ["Team"] = "a" }, ba = new() { ["team"] = "b", ["Team"] = "a" };

        CostResourceAggregator.GetCommonTags([Item("vm", "EU North", tags: a), Item("vm", "EU North", tags: ba)]).ShouldBeEmpty();
        CostResourceAggregator.GetCommonTags([Item("vm", "EU North", tags: ba)]).ShouldBe([new("team", "b")]);
    }

    [Fact]
    public void Currencies_AreNotAdded()
    {
        var rows = CostResourceAggregator.AggregateByResource(
            [Item("vm", "EU North", 1, 2), Item("vm", "EU North", 3, 3) with { Currency = "USD" }, Item("vm", "EU North", 5, 6)]);

        rows.Select(r => (r.Cost, r.CostUSD)).ShouldBe([(6, 8), (3, 3)]);
    }

    [Theory]
    [InlineData("EUR 9 10", "EUR 5 6", " 3 3", "USD 0 0", "EUR 1 1")] // no currency, and no costs
    [InlineData("EUR 9 10", " 3 3", "USD 0 0", "eur 6 7")] // also when these come first
    [InlineData("EUR 8 9,USD 2 2", " 3 3", "EUR 5 6", "USD 2 2", "JPY 0 0")] // the first currency
    [InlineData("EUR 0 5", "EUR 0 5", "USD 0 0")] // only dollars
    [InlineData("EUR 0 0,USD 0 0", "EUR 0 0", "USD 0 0")]
    [InlineData(" 3 3", " 1 1", " 2 2")]
    public void RowsWithoutCostsOrCurrency_AreAddedToTheCurrencyWithCosts(string expected, params string[] rows)
    {
        var items = rows.Select(r => r.Split(' ')).Select(r => Item("vm", "EU North", int.Parse(r[1]), int.Parse(r[2])) with { Currency = r[0] });

        string.Join(',', CostResourceAggregator.AggregateByResource(items).Select(r => $"{r.Currency.ToUpperInvariant()} {r.Cost} {r.CostUSD}")).ShouldBe(expected);
    }

    [Fact]
    public void GetCommonTags_WithoutRows_IsEmpty() =>
        CostResourceAggregator.GetCommonTags([]).ShouldBeEmpty();

    [Fact]
    public async Task JsonCostRetriever_MergesRowsWithoutMeterDetails()
    {
        // An older file: no meter details, but case-variant IDs and tags that differ between the rows.
        var rows = new[]
        {
            Item("vm-example", "EU North", 1, 2, new() { ["env"] = "prod", ["owner"] = "a" }),
            Item("vm-example", "EU North", 3, 4, new() { ["env"] = "prod", ["owner"] = "b" }) with
                { ResourceId = Id("vm-example").ToUpperInvariant() }
        };
        var retriever = JsonCostRetriever.Parse(System.Text.Json.JsonSerializer.Serialize(rows), "costByResource");

        var result = (await retriever.RetrieveCostForResources(false, Scope.Subscription(Guid.Empty), [], default, true,
            default, default, default)).ToList();

        var item = result.ShouldHaveSingleItem();
        item.Cost.ShouldBe(4);
        item.Tags.Keys.ShouldBe(["env"]);
    }

    private static string Id(string name) =>
        $"/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-example/providers/Microsoft.Compute/virtualMachines/{name}";

    private static CostResourceItem Item(string name, string location, double cost = 1, double costUsd = 1,
        Dictionary<string, string>? tags = null) =>
        new(cost, costUsd, Id(name), "microsoft.compute/virtualmachines", location, "Usage", "rg-example", "Azure", null, null, null,
            tags ?? new Dictionary<string, string>(), "EUR");
}
