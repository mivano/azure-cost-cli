using System.Net;
using System.Text.Json;
using AzureCostCli.Commands;
using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.Commands.Diff;
using AzureCostCli.CostApi;
using Shouldly;
using Xunit;

namespace AzureCostCli.Tests.CostApi;

[Collection("ConsoleOutputTests")]
public class CostBreakdownTests
{
    // Cost, cost in USD, service, location, resource group, charge type, currency
    private static readonly object?[][] CombinedRows =
    [
        [10.5, 11.5, "Storage", "EU West", "rg-shop", "Usage", "EUR"],
        [2.25, 2.5, "Storage", "US East", "rg-shop", "Usage", "EUR"],
        [-4.0, -4.5, "Storage", "EU West", "rg-shop", "Refund", "EUR"],
        [7.0, 7.5, "Virtual Machines", "EU West", "rg-blog", "Usage", "EUR"],
        [100.0, 110.0, "Virtual Machines", "", "", "Purchase", "EUR"],
        [1.0, 1.0, "Virtual Machines", "EU West", "rg-blog", "Usage", "USD"],
        [0.0, 0.0, "Bandwidth", "Unknown", "rg-blog", "Usage", "EUR"]
    ];

    [Fact]
    public async Task Breakdown_IsTheSameAsTheSeparateQueries()
    {
        var retriever = new FakeAzure(RespondWithCosts).CreateRetriever();

        var breakdown = await Try(retriever);

        breakdown.ShouldNotBeNull();
        breakdown.ByServiceName.ShouldBe(await Separate(retriever.RetrieveCostByServiceName));
        breakdown.ByLocation.ShouldBe(await Separate(retriever.RetrieveCostByLocation));
        breakdown.ByResourceGroup.ShouldBe(await Separate(retriever.RetrieveCostByResourceGroup));

        // Spelled out as well, so the test does not depend on the aggregation of the fake.
        breakdown.ByServiceName.ShouldBe(
        [
            new CostNamedItem("Bandwidth", 0, 0, "EUR"),
            new CostNamedItem("Storage", 8.75, 9.5, "EUR"),
            new CostNamedItem("Virtual Machines", 107, 117.5, "EUR"),
            new CostNamedItem("Virtual Machines", 1, 1, "USD")
        ]);
        breakdown.ByResourceGroup.ShouldBe(
        [
            new CostNamedItem("", 100, 110, "EUR"),
            new CostNamedItem("rg-blog", 7, 7.5, "EUR"),
            new CostNamedItem("rg-blog", 1, 1, "USD"),
            new CostNamedItem("rg-shop", -4, -4.5, "EUR"), // one item for each charge type
            new CostNamedItem("rg-shop", 12.75, 14, "EUR")
        ]);
    }

    [Theory]
    [InlineData("rg-shop", "RG-Shop")]
    [InlineData("", null)]
    public void Breakdown_IsNotUsed_WhenAzureMayMergeNamesDifferently(string first, string? second)
    {
        var rows = ToElements(
        [
            [1.0, 1.0, "Storage", "EU West", first, "Usage", "EUR"],
            [1.0, 1.0, "Bandwidth", "EU West", second, "Usage", "EUR"]
        ]);

        AzureCostApiRetriever.AggregateBreakdown(rows).ShouldBeNull();
    }

    [Fact]
    public void Breakdown_WithoutCosts_IsEmpty()
    {
        var breakdown = AzureCostApiRetriever.AggregateBreakdown([]);

        breakdown.ShouldNotBeNull();
        breakdown.ByServiceName.ShouldBeEmpty();
    }

    [Fact]
    public async Task Breakdown_WithMoreThanOnePage_StopsAfterTheFirst()
    {
        var azure = new FakeAzure((_, _) => FakeAzure.Rows(CombinedRows, "https://management.azure.com/next"));
        var retriever = azure.CreateRetriever();

        (await Try(retriever)).ShouldBeNull();
        (await Try(retriever)).ShouldBeNull();

        azure.Requests.Count.ShouldBe(1); // also not tried again for the next period
    }

    [Fact]
    public async Task Breakdown_IsNotTried_ForBillingScopes()
    {
        var azure = new FakeAzure(RespondWithCosts);

        (await Try(azure.CreateRetriever(), Scope.BillingAccount("example"))).ShouldBeNull();

        azure.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task Breakdown_RejectedByAzure_IsNotUsed()
    {
        var azure = new FakeAzure((_, _) => FakeAzure.Error(HttpStatusCode.BadRequest, "BadRequest", "Too many groupings"));

        (await Try(azure.CreateRetriever())).ShouldBeNull();
    }

    [Fact]
    public async Task Breakdown_WithoutAccess_ReportsTheError()
    {
        var azure = new FakeAzure((_, _) => FakeAzure.Error(HttpStatusCode.Forbidden, "AuthorizationFailed", "No access"));

        var exception = await Should.ThrowAsync<AzureApiException>(() => Try(azure.CreateRetriever()));

        exception.Code.ShouldBe("AuthorizationFailed");
    }

    [Theory]
    [InlineData(false, 4)] // subscription, costs, forecast, breakdown
    [InlineData(true, 7)] // the breakdown did not fit in one page
    public async Task AccumulatedCost_NumberOfRequests(bool tooLarge, int expected)
    {
        var azure = new FakeAzure((path, body) => RespondWithCosts(path, body, tooLarge));
        var settings = new AccumulatedCostSettings
            { Subscription = FakeAzure.SubscriptionId, Output = OutputFormat.Json, Quiet = true, UseUSD = true }; // the breakdown has several currencies

        var output = await RunQuietly(() =>
            new AccumulatedCostCommand(azure.CreateRetriever()).ExecuteAsync(null!, settings, CancellationToken.None));

        azure.Requests.Count.ShouldBe(expected);
        using var json = JsonDocument.Parse(output);
        json.RootElement.GetProperty("ByResourceGroup").GetArrayLength().ShouldBe(5);
    }

    [Theory]
    [InlineData(OutputFormat.Json, true)]
    [InlineData(OutputFormat.Csv, false)] // has no breakdown
    public async Task MissingDollars_AreFound_BeforeTheBreakdownIsAddedUp(OutputFormat output, bool isError)
    {
        // Every service, location and resource group has dollars.
        object?[][] rows = [[10.0, 11.0, "Storage", "EU West", "rg-a", "Usage", "EUR"], [50.0, 0.0, "Storage", "US East", "rg-a", "Usage", "EUR"],
            [20.0, 22.0, "Bandwidth", "US East", "rg-b", "Usage", "EUR"]];
        var retriever = new FakeAzure((path, body) => body.Contains("ServiceName") ? FakeAzure.Rows(rows) : RespondWithCosts(path, body)).CreateRetriever();
        var accumulated = new AccumulatedCostSettings
            { Subscription = FakeAzure.SubscriptionId, Output = output, Quiet = true, UseUSD = true };
        var diff = new DiffSettings
        {
            Subscription = FakeAzure.SubscriptionId, Output = OutputFormat.Json, Quiet = true, UseUSD = true,
            SourceFrom = new DateOnly(2024, 1, 1), SourceTo = new DateOnly(2024, 1, 31), From = new DateOnly(2024, 2, 1), To = new DateOnly(2024, 2, 29)
        };

        var run = () => RunQuietly(() => new AccumulatedCostCommand(retriever).ExecuteAsync(null!, accumulated, CancellationToken.None));
        if (!isError)
        {
            await run();
            return;
        }

        (await Should.ThrowAsync<InvalidOperationException>(run)).Message.ShouldContain("without the amounts in US dollars");
        (await Should.ThrowAsync<InvalidOperationException>(() =>
            RunQuietly(() => new DiffCommand(retriever).ExecuteAsync(null!, diff, CancellationToken.None)))).Message.ShouldContain("without the amounts in US dollars");
    }

    [Theory]
    [InlineData(false, 5)] // subscription, and twice costs and breakdown
    [InlineData(true, 10)]
    public async Task Diff_NumberOfRequests(bool tooLarge, int expected)
    {
        var azure = new FakeAzure((path, body) => RespondWithCosts(path, body, tooLarge));
        var settings = new DiffSettings
        {
            Subscription = FakeAzure.SubscriptionId, Output = OutputFormat.Json, Quiet = true, UseUSD = true, // the breakdown has several currencies
            SourceFrom = new DateOnly(2024, 1, 1), SourceTo = new DateOnly(2024, 1, 31),
            From = new DateOnly(2024, 2, 1), To = new DateOnly(2024, 2, 29)
        };

        await RunQuietly(() =>
            new DiffCommand(azure.CreateRetriever()).ExecuteAsync(null!, settings, CancellationToken.None));

        azure.Requests.Count.ShouldBe(expected);
    }

    [Fact]
    public async Task Query_FollowsNextLink()
    {
        var azure = new FakeAzure((path, _) => path == "/page2"
            ? FakeAzure.Rows([[2.0, 2.0, "Storage", "EUR"]])
            : FakeAzure.Rows([[1.0, 1.0, "Bandwidth", "EUR"]], "https://management.azure.com/page2"));

        var items = await Separate(azure.CreateRetriever().RetrieveCostByServiceName);

        items.Select(item => item.ItemName).ShouldBe(["Bandwidth", "Storage"]);
        azure.Requests[1].Body.ShouldBe(azure.Requests[0].Body);
    }

    [Fact]
    public async Task UsageDetails_FollowsNextLink()
    {
        var azure = new FakeAzure((path, _) => FakeAzure.Json(path == "/page2"
            ? """{"value":[{"id":"second"}]}"""
            : """{"value":[{"id":"first"}],"nextLink":"https://management.azure.com/page2"}"""));

        var items = await azure.CreateRetriever().RetrieveUsageDetails(false,
            Scope.Subscription(FakeAzure.SubscriptionId), "", new DateOnly(2024, 1, 1), new DateOnly(2024, 1, 31));

        items.Select(item => item.id).ShouldBe(["first", "second"]);
    }

    private static HttpResponseMessage RespondWithCosts(string path, string body) => RespondWithCosts(path, body, false);

    // Groups the combined rows the way Azure does.
    private static HttpResponseMessage RespondWithCosts(string path, string body, bool breakdownTooLarge)
    {
        if (path.Contains("/forecast"))
            return FakeAzure.Rows([[1.0, 20240131, "Forecast", "EUR"]]);
        if (!path.Contains("/query"))
            return FakeAzure.Json($$"""{"subscriptionId":"{{FakeAzure.SubscriptionId}}","displayName":"Example"}""");

        using var payload = JsonDocument.Parse(body);
        var dataSet = payload.RootElement.GetProperty("dataSet");
        if (!dataSet.TryGetProperty("grouping", out var grouping))
            return FakeAzure.Rows([[116.75, 129.0, 20240101, "EUR"]]);

        string[] columns = ["", "", "ServiceName", "ResourceLocation", "ResourceGroupName", "ChargeType"];
        var keys = grouping.EnumerateArray()
            .Select(item => Array.IndexOf(columns, item.GetProperty("name").GetString())).ToArray();
        if (keys.Length > 2 && breakdownTooLarge)
            return FakeAzure.Rows(CombinedRows, "https://management.azure.com/next");

        return FakeAzure.Rows(CombinedRows
            .GroupBy(row => string.Join('\u0001', keys.Append(6).Select(key => row[key])))
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new object?[] { group.Sum(row => (double)row[0]!), group.Sum(row => (double)row[1]!) }
                .Concat(keys.Append(6).Select(key => group.First()[key])).ToArray()));
    }

    private static Task<CostBreakdown?> Try(ICostRetriever retriever, Scope? scope = null) =>
        retriever.TryRetrieveCostBreakdown(false, scope ?? Scope.Subscription(FakeAzure.SubscriptionId), [],
            MetricType.ActualCost, TimeframeType.Custom, new DateOnly(2024, 1, 1), new DateOnly(2024, 1, 31));

    private static async Task<List<CostNamedItem>> Separate(
        Func<bool, Scope, string[], MetricType, TimeframeType, DateOnly, DateOnly, Task<IEnumerable<CostNamedItem>>> query) =>
        (await query(false, Scope.Subscription(FakeAzure.SubscriptionId), [], MetricType.ActualCost,
            TimeframeType.Custom, new DateOnly(2024, 1, 1), new DateOnly(2024, 1, 31))).ToList();

    private static List<JsonElement> ToElements(object?[][] rows) =>
        JsonSerializer.SerializeToElement(rows).EnumerateArray().ToList();

    private static async Task<string> RunQuietly(Func<Task<int>> run)
    {
        var original = Console.Out;
        using var writer = new StringWriter();
        try
        {
            Console.SetOut(writer);
            (await run()).ShouldBe(0);
        }
        finally
        {
            Console.SetOut(original);
        }

        return writer.ToString();
    }
}
