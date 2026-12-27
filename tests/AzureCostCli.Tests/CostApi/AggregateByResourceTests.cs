using AzureCostCli.CostApi;
using Shouldly;
using Xunit;

namespace AzureCostCli.Tests.CostApi;

public class AggregateByResourceTests
{
    [Fact]
    public void RepeatedLocation_IsShownOnce()
    {
        var result = AzureCostApiRetriever.AggregateByResource(new[]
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
        var result = AzureCostApiRetriever.AggregateByResource(new[]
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
        var result = AzureCostApiRetriever.AggregateByResource(new[]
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

    private static CostResourceItem Item(string name, string location, double cost = 1, double costUsd = 1) =>
        new(cost, costUsd,
            $"/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-example/providers/Microsoft.Compute/virtualMachines/{name}",
            "microsoft.compute/virtualmachines", location, "Usage", "rg-example", "Azure", null, null, null,
            new Dictionary<string, string>(), "EUR");
}
