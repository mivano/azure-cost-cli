using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using AzureCostCli.Commands;
using AzureCostCli.Commands.CostByTag;
using AzureCostCli.CostApi;
using AzureCostCli.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Shouldly;
using Spectre.Console.Cli;
using Xunit;

namespace AzureCostCli.Tests.Commands;

/// <summary>
/// Runs costByTag and checks to which tag value the cost of each row is attributed.
/// </summary>
[Collection("ConsoleOutputTests")]
public class CostByTagAttributionTests
{
    private const string Vm = "/subscriptions/sub1/resourceGroups/rg1/providers/Microsoft.Compute/virtualMachines/vm1";

    private static Dictionary<string, string> Tags(params (string Key, string Value)[] tags) =>
        tags.ToDictionary(t => t.Key, t => t.Value);

    private static CostResourceItem Row(double cost, Dictionary<string, string>? tags, string resourceId = Vm,
        string location = "westeurope", string chargeType = "Usage", string meter = "D2s v3") =>
        new(cost, cost * 2, resourceId, "microsoft.compute/virtualmachines", location, chargeType, "rg1",
            "Microsoft", "Virtual Machines", "Dsv3 Series", meter, tags!, "EUR");

    [Fact]
    public async Task RealRetriever_TagChangedDuringPeriod_SplitsCostOverBothValues()
    {
        // Goes through the real retriever, as its aggregation used to hide the second set of tags.
        var rows = new[]
        {
            Row(10, Tags(("team", "team-a"))),
            Row(30, Tags(("team", "team-b"))),
            Row(5, Tags())
        };

        var team = (await Run(CreateRealRetriever(rows), "--tag", "team")).GetProperty("team");

        Costs(team).ShouldBe(new Dictionary<string, double>
        {
            ["team-a"] = 10, ["team-b"] = 30, ["(untagged)"] = 5
        }, ignoreOrder: true);
        var changed = team.GetProperty("team-b").EnumerateArray().ShouldHaveSingleItem();
        changed.GetProperty("CostUSD").GetDouble().ShouldBe(60);
        changed.GetProperty("Currency").GetString().ShouldBe("EUR");
    }

    [Fact]
    public async Task RealRetriever_EmptyResourceId_KeepsTheTagsOfEachRow()
    {
        var rows = new[]
        {
            Row(10, Tags(("team", "team-a")), resourceId: ""),
            Row(20, Tags(("team", "team-a")), resourceId: ""),
            Row(30, Tags(), resourceId: "")
        };

        var team = (await Run(CreateRealRetriever(rows), "--tag", "team")).GetProperty("team");

        Costs(team).ShouldBe(new Dictionary<string, double> { ["team-a"] = 30, ["(untagged)"] = 30 },
            ignoreOrder: true);
        team.GetProperty("team-a").GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task SameTagValue_ListsResourceOnceWithSummedCosts()
    {
        var retriever = CreateMockRetriever(
            Row(1, Tags(("Team", "team-a"), ("env", "test"), ("app", "shop")), location: "West Europe"),
            Row(2, Tags(("team", "Team-A"), ("env", "prod"), ("app", "shop")), location: "Unknown", meter: "Disk"),
            Row(4, Tags(("team", "team-a"), ("app", "shop")), Vm.ToUpperInvariant(), "west europe", "Purchase"));

        var item = (await Run(retriever.Object, "--tag", "team"))
            .GetProperty("team").GetProperty("team-a").EnumerateArray().ShouldHaveSingleItem();

        item.GetProperty("Cost").GetDouble().ShouldBe(7);
        item.GetProperty("CostUSD").GetDouble().ShouldBe(14);
        item.GetProperty("ResourceId").GetString().ShouldBe(Vm);
        item.GetProperty("ResourceLocation").GetString().ShouldBe("West Europe, Unknown");

        // Only the tags that hold for the whole amount are shown.
        item.GetProperty("Tags").Deserialize<Dictionary<string, string>>()
            .ShouldBe(Tags(("Team", "team-a"), ("app", "shop")), ignoreOrder: true);
    }

    [Fact]
    public void SingleRow_HasNoMeterDetails()
    {
        var item = Group([Row(1, Tags(("team", "team-a")))], true, "team")["team"]["team-a"].ShouldHaveSingleItem();

        item.ServiceName.ShouldBeNull();
        item.ServiceTier.ShouldBeNull();
        item.Meter.ShouldBeNull();
    }

    [Fact]
    public void TotalPerTag_EqualsTotalCost()
    {
        CostResourceItem[] rows =
        [
            Row(1.1, Tags(("team", "team-a"), ("env", "test"))),
            Row(2.2, Tags(("team", "team-b"))),
            Row(3.3, Tags(("env", "prod")), Vm + "2"),
            Row(4.4, null, "")
        ];

        var result = Group(rows, true, "team", "env");

        foreach (var tag in new[] { "team", "env" })
        {
            var items = result[tag].Values.SelectMany(i => i).ToList();
            items.Sum(i => i.Cost).ShouldBe(rows.Sum(r => r.Cost), 0.0001);
            items.Sum(i => i.CostUSD).ShouldBe(rows.Sum(r => r.CostUSD), 0.0001);
        }
    }

    [Fact]
    public async Task IncludeUntaggedFalse_LeavesOutRowsWithoutTheTag()
    {
        var retriever = CreateMockRetriever(Row(10, Tags(("team", "team-a"))), Row(5, Tags()));

        var team = (await Run(retriever.Object, "--tag", "team", "--include-untagged", "false")).GetProperty("team");

        Costs(team).ShouldBe(new Dictionary<string, double> { ["team-a"] = 10 });
    }

    [Fact]
    public void SameTagKeyTwice_DoesNotDoubleTheCost()
    {
        var result = Group([Row(10, Tags(("team", "team-a")))], true, "team", "TEAM");

        result.ShouldHaveSingleItem().Value["team-a"].ShouldHaveSingleItem().Cost.ShouldBe(10);
    }

    [Fact]
    public void RowWithTagKeysDifferingOnlyInCase_UsesTheFirst()
    {
        var result = Group([Row(10, Tags(("team", "team-a"), ("Team", "team-b")))], true, "team");

        result["team"].ShouldHaveSingleItem().Key.ShouldBe("team-a");
    }

    private static Dictionary<string, Dictionary<string, List<CostResourceItem>>> Group(
        CostResourceItem[] rows, bool includeUntagged, params string[] tags) =>
        CostByTagCommand.GetResourcesByTag(rows, includeUntagged, tags);

    private static Dictionary<string, double> Costs(JsonElement tag) =>
        tag.EnumerateObject().ToDictionary(v => v.Name,
            v => v.Value.EnumerateArray().Sum(i => i.GetProperty("Cost").GetDouble()));

    private static Mock<ICostRetriever> CreateMockRetriever(params CostResourceItem[] rows)
    {
        var retriever = new Mock<ICostRetriever>();
        retriever.Setup(r => r.RetrieveCostRowsForTags(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(),
                It.IsAny<MetricType>(), It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(rows);
        return retriever;
    }

    private static AzureCostApiRetriever CreateRealRetriever(CostResourceItem[] rows)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient("CostApi")).Returns(new HttpClient(new FakeCostApi(rows)));
        var retriever = new AzureCostApiRetriever(factory.Object);

        // Pretend there is a token already, so no Azure credentials are needed.
        var tokenRetrieved = typeof(AzureCostApiRetriever)
            .GetField("_tokenRetrieved", BindingFlags.Instance | BindingFlags.NonPublic).ShouldNotBeNull();
        tokenRetrieved.SetValue(retriever, true);
        return retriever;
    }

    private static async Task<JsonElement> Run(ICostRetriever retriever, params string[] args)
    {
        var services = new ServiceCollection();
        services.AddSingleton(retriever);
        var app = new CommandApp(new TypeRegistrar(services));
        app.Configure(config =>
        {
            config.PropagateExceptions();
            config.AddCommand<CostByTagCommand>("costByTag");
        });

        var originalOut = Console.Out;
        using var output = new StringWriter();
        Console.SetOut(output);
        try
        {
            var exitCode = await app.RunAsync(
                ["costByTag", "-s", Guid.NewGuid().ToString(), "-o", "json", "--quiet", .. args]);
            exitCode.ShouldBe(0);
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        return JsonSerializer.Deserialize<JsonElement>(output.ToString());
    }

    /// <summary>Answers the tag report's resource query with rows that have tags but no meter columns.</summary>
    private sealed class FakeCostApi(CostResourceItem[] items) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            using var query = JsonDocument.Parse(body);
            var dataSet = query.RootElement.GetProperty("dataSet");
            dataSet.GetProperty("include").EnumerateArray().Select(x => x.GetString()).ShouldContain("Tags");
            var dimensions = dataSet.GetProperty("grouping").EnumerateArray().Select(x => x.GetProperty("name").GetString());
            dimensions.ShouldNotContain(x => x == "MeterCategory" || x == "MeterSubcategory" || x == "Meter");

            var rows = items.Select(i =>
            {
                object?[] row =
                [
                    i.Cost, i.CostUSD, i.ResourceId, i.ResourceType, i.ResourceLocation, i.ChargeType,
                    i.ResourceGroupName, i.PublisherType,
                    i.Tags.Select(t => $"\"{t.Key}\":\"{t.Value}\""), i.Currency
                ];
                return row;
            });

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { properties = new { rows } }),
                    Encoding.UTF8, "application/json")
            };
        }
    }
}
