using System.Net;
using AzureCostCli.Commands;
using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.CostApi;
using AzureCostCli.Tests.CostApi;
using Moq;
using Shouldly;
using Spectre.Console.Cli;
using Xunit;

namespace AzureCostCli.Tests.Commands;

[Collection("ConsoleOutputTests")]
public class RetrievalEdgeCaseTests
{
    private static readonly ICostRetriever NoAzure = new Mock<ICostRetriever>(MockBehavior.Strict).Object;

    [Theory]
    [InlineData(TimeframeType.BillingMonthToDate, "2026-11-01")]
    [InlineData(TimeframeType.MonthToDate, "2026-11-01")]
    [InlineData(TimeframeType.WeekToDate, "2026-10-25")] // the week starts on Sunday
    [InlineData(TimeframeType.Custom, "2026-11-01")]
    [InlineData(TimeframeType.TheLastMonth, null)]
    [InlineData(TimeframeType.TheLastBillingMonth, null)]
    public void Forecast_StartsFromTheGivenDate_AndNotTheLocalOne(TimeframeType timeframe, string? expected)
    {
        // Saturday at the end of a month, and Sunday 1 November.
        var today = timeframe == TimeframeType.WeekToDate ? new DateOnly(2026, 10, 31) : new DateOnly(2026, 11, 1);

        AccumulatedCostCommand.GetForecastStart(timeframe, today, today)
            .ShouldBe(expected == null ? default : DateOnly.ParseExact(expected, "yyyy-MM-dd"));
    }

    [Fact]
    public void Forecast_IsNotNeeded_ForACustomPeriodInThePast() =>
        AccumulatedCostCommand.GetForecastStart(TimeframeType.Custom, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 1))
            .ShouldBe(default);

    [Theory]
    [InlineData("no content")]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("""{"properties":{"rows":[[1.0,1.0,"Storage"]]}}""")]
    [InlineData("""{"properties":{"rows":[["Storage","EU West","rg-shop","Usage","EUR",1.0,1.0]]}}""")]
    public async Task UnusableBreakdown_FallsBackToSeparateQueries(string response)
    {
        var azure = new FakeAzure((path, body) =>
        {
            if (path.Contains("/forecast")) return FakeAzure.Rows([]);
            if (!path.Contains("/query"))
                return FakeAzure.Json($$"""{"subscriptionId":"{{FakeAzure.SubscriptionId}}","displayName":"Example"}""");
            if (!body.Contains("grouping")) return FakeAzure.Rows([[1.0, 1.0, 20240101, "EUR"]]);
            if (body.Contains("ServiceName") && body.Contains("ResourceLocation"))
                return response == "no content" ? new HttpResponseMessage(HttpStatusCode.NoContent) : FakeAzure.Json(response);
            return body.Contains("ResourceGroupName")
                ? FakeAzure.Rows([[1.0, 1.0, "rg-shop", "Usage", "EUR"]])
                : FakeAzure.Rows([[1.0, 1.0, "Example", "EUR"]]);
        });

        var result = await CommandRunner.Run(azure.CreateRetriever(),
            ["accumulatedCost", "-s", FakeAzure.SubscriptionId.ToString(), "-o", "json"]);

        result.ExitCode.ShouldBe(0);
        result.Output.ShouldContain("rg-shop");
        azure.Requests.Count.ShouldBe(7);
    }

    [Theory]
    [InlineData("accumulatedCost", "--input")]
    [InlineData("dailyCosts", "--input", "-o", "json")]
    public async Task InputWithoutAValue_IsExplained(params string[] args) =>
        (await GetError("", args)).ShouldBe("--input needs the name of a file, or - to read from the standard input.");

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    public async Task HttpTimeout_MustBePositive(string timeout)
    {
        var azure = new FakeAzure((_, _) => FakeAzure.Rows([]));

        var error = await Should.ThrowAsync<CommandRuntimeException>(() => CommandRunner.Run(azure.CreateRetriever(),
            ["dailyCosts", "-s", FakeAzure.SubscriptionId.ToString(), $"--httpTimeout={timeout}"]));

        error.Message.ShouldBe("--httpTimeout must be at least 1 second.");
    }

    private const string Resource = """
        [{"Cost":1,"CostUSD":1,"ResourceId":"/subscriptions/x/vm-a","ResourceType":"vm","ResourceLocation":"EU West","ChargeType":"Usage",
        "ResourceGroupName":"rg-a","PublisherType":"Microsoft","ServiceName":"VM","ServiceTier":"D","Meter":"D2","Tags":{},"Currency":"EUR"}]
        """;

    [Fact]
    public async Task Input_WithoutAResourceId_IsRejected() =>
        (await GetError(Resource.Replace("\"/subscriptions/x/vm-a\"", "null"), "costByResource", "--input", "-"))
            .ShouldContain("It has a resource without a ResourceId.");

    [Theory]
    [InlineData("costByResource")]
    [InlineData("costByTag", "--tag", "owner")]
    [InlineData("allocationCoverage", "--tag", "owner")]
    public async Task Input_WithNullTags_HasNoTags(params string[] command)
    {
        var expected = await CommandRunner.Run(NoAzure, [.. command, "--input", "-"], Resource);
        var actual = await CommandRunner.Run(NoAzure, [.. command, "--input", "-"], Resource.Replace("{}", "null"));

        actual.Output.ShouldBe(expected.Output);
    }

    [Theory]
    [InlineData("ResourceType\":\"vm\"", "ResourceType\":null")]
    [InlineData("ResourceGroupName\":\"rg-a\"", "ResourceGroupName\":null")]
    public async Task Input_WithNullNames_IsShown(string original, string replacement) =>
        (await CommandRunner.Run(NoAzure, ["costByTag", "--tag", "owner", "--input", "-"],
            Resource.Replace("\"Tags\":{}", "\"Tags\":{\"owner\":\"team\"}").Replace(original, replacement))).Output.ShouldContain("team");

    [Fact]
    public async Task DailyInput_WithANullName_IsShown() =>
        (await CommandRunner.Run(NoAzure, ["dailyCosts", "--input", "-"],
            """[{"Date":"2026-11-01","Items":[{"Name":null,"Cost":12,"CostUsd":12,"Currency":"EUR"}]}]""")).Output.ShouldContain("12.00");

    [Theory]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("""[{"Name":"80","Enabled":true,"Operator":null,"Threshold":80,"ContactEmails":[],"ContactRoles":[],"ContactGroups":[]}]""")]
    [InlineData("""[{"Name":"80","Enabled":true,"Operator":"GreaterThan","Threshold":80,"ContactEmails":null,"ContactRoles":null,"ContactGroups":null}]""")]
    public async Task BudgetInput_WithNullNotifications_IsShown(string notifications)
    {
        var json = $$"""
            [{"Name":"team","Id":"x","Amount":100,"TimeGrain":"Monthly","StartDate":"2026-01-01T00:00:00Z","EndDate":"2027-01-01T00:00:00Z",
            "CurrentSpendAmount":10,"CurrentSpendCurrency":"EUR","ForecastAmount":null,"ForecastCurrency":null,"Notifications":{{notifications}}}]
            """;

        foreach (var output in new[] { "text", "markdown", "console", "csv", "json" })
            (await CommandRunner.Run(NoAzure, ["budgets", "--input", "-", "-o", output], json)).Output.ShouldContain("team");
    }

    [Theory]
    [InlineData("")]
    [InlineData(""","notifications":{"first":{"enabled":true,"operator":"GreaterThan","threshold":80,"contactEmails":[],"contactRoles":["Owner"]}}""")]
    public async Task Budget_WithoutNotificationsOrContactGroups_IsShown(string notifications)
    {
        var azure = new FakeAzure((_, _) => FakeAzure.Json($$"""
            {"value":[{"id":"x","name":"team","properties":{"amount":100,"timeGrain":"Monthly",
            "timePeriod":{"startDate":"2026-01-01T00:00:00Z","endDate":"2027-01-01T00:00:00Z"}{{notifications}}
            } }]}
            """));

        var result = await CommandRunner.Run(azure.CreateRetriever(),
            ["budgets", "-s", FakeAzure.SubscriptionId.ToString(), "-o", "text"]);

        result.Output.ShouldContain("team");
    }

    private static async Task<string> GetError(string json, params string[] args) =>
        (await Should.ThrowAsync<CommandRuntimeException>(() => CommandRunner.Run(NoAzure, args, json))).Message;
}
