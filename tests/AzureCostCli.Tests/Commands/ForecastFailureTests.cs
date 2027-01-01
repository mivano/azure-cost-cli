using System.Net;
using AzureCostCli.CostApi;
using AzureCostCli.Infrastructure;
using AzureCostCli.Tests.CostApi;
using Shouldly;
using Xunit;

namespace AzureCostCli.Tests.Commands;

/// <summary>Checks what the commands do when Azure gives the costs, but no forecast.</summary>
[Collection("ConsoleOutputTests")]
public class ForecastFailureTests
{
    private static readonly string[] Threshold =
        ["threshold", "forecast-deviation", "--percentage", "10", "-s", FakeAzure.SubscriptionId.ToString(), "-o", "json", "--quiet"];

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "AuthorizationFailed")]
    [InlineData(HttpStatusCode.BadRequest, "BadRequest")]
    [InlineData(HttpStatusCode.FailedDependency, "FailedDependency")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "ServerBusy")]
    public async Task ForecastDeviation_NamesTheCause_WhenTheRequestFails(HttpStatusCode statusCode, string code)
    {
        var message = await GetError(() => FakeAzure.Error(statusCode, code, "Example reason."));

        message.ShouldContain($"the request for the forecast failed (status {(int)statusCode})");
        message.ShouldContain($"{code}: Example reason.");
        message.ShouldNotContain("Azure gives no forecast");
    }

    [Fact]
    public async Task ForecastDeviation_DoesNotUseAnIncompleteForecast()
    {
        var message = await GetError(() => FakeAzure.Rows([[1000.0, 20240131, "Forecast", "EUR"], [1000.0, "?", "Forecast", "EUR"]]));

        message.ShouldContain("the request for the forecast failed.");
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NoContent)]
    public async Task ForecastDeviation_TellsThatThereIsNoForecast_WhenItIsEmpty(HttpStatusCode statusCode)
    {
        var message = await GetError(() => statusCode == HttpStatusCode.OK
            ? FakeAzure.Rows([])
            : new HttpResponseMessage(statusCode));

        message.ShouldContain("Azure returned no forecast");
        message.ShouldNotContain("failed");
    }

    [Fact]
    public async Task ForecastDeviation_TellsThatThereIsNoForecast_ForAPeriodInThePast()
    {
        var requests = 0;
        var message = await GetError(() =>
        {
            requests++;
            return FakeAzure.Error(HttpStatusCode.BadRequest, "CantForecastOnThePast", "CantForecastOnThePast");
        });

        message.ShouldContain("Azure returned no forecast");
        message.ShouldNotContain("failed");
        requests.ShouldBe(1);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NoContent)]
    public async Task AccumulatedCost_WorksWithoutAForecast(HttpStatusCode statusCode)
    {
        var result = await CommandRunner.Run(CreateRetriever(() => new HttpResponseMessage(statusCode)),
            ["accumulatedCost", "-s", FakeAzure.SubscriptionId.ToString(), "-o", "json"]);

        result.ExitCode.ShouldBe(0);
        result.Output.ShouldContain("\"forecastedCosts\": []");
    }

    /// <summary>Returns the error as the tool shows it.</summary>
    private static async Task<string> GetError(Func<HttpResponseMessage> forecast) => ErrorMessages.Describe(
        await Should.ThrowAsync<InvalidOperationException>(() => CommandRunner.Run(CreateRetriever(forecast), Threshold)));

    private static AzureCostApiRetriever CreateRetriever(Func<HttpResponseMessage> forecast) => new FakeAzure((path, body) =>
        path.Contains("/forecast") ? forecast()
        : !path.Contains("/query") ? FakeAzure.Json($$"""{"subscriptionId":"{{FakeAzure.SubscriptionId}}","displayName":"Example"}""")
        : body.Contains("grouping") ? FakeAzure.Rows([])
        : FakeAzure.Rows([[500.0, 500.0, 20240101, "EUR"]])).CreateRetriever();
}
