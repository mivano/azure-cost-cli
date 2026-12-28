using System.Net;
using System.Reflection;
using System.Text;
using AzureCostCli.Commands;
using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.CostApi;
using AzureCostCli.Infrastructure;
using AzureCostCli.Tests.OutputFormatters;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Shouldly;
using Spectre.Console.Cli;
using Xunit;

namespace AzureCostCli.Tests.Commands;

/// <summary>Checks that the budgets for the cumulative chart are only fetched when needed, and never break the command.</summary>
[Collection("ConsoleOutputTests")]
public class CumulativeChartBudgetTests
{
    [Fact]
    public async Task Command_StillShowsTheCosts_WhenTheBudgetsCannotBeRetrieved()
    {
        var retriever = CreateRetriever();
        retriever.Setup(r => r.RetrieveBudgets(It.IsAny<bool>(), It.IsAny<Scope>())).ThrowsAsync(new HttpRequestException("403"));

        var output = await Run(retriever, "--chart", "Cumulative");

        output.ShouldContain("Accumulated cost in EUR");
        output.ShouldContain("The budgets could not be retrieved.");
    }

    [Fact]
    public async Task Command_DoesNotFetchBudgets_ForOtherCharts()
    {
        var retriever = CreateRetriever();

        await Run(retriever);

        retriever.Verify(r => r.RetrieveBudgets(It.IsAny<bool>(), It.IsAny<Scope>()), Times.Never);
    }

    [Fact]
    public async Task Retriever_RecognizesBudgetsWithAFilter()
    {
        const string budget = """
            { "id": "x", "name": "NAME", "properties": { "amount": 100, "timeGrain": "Monthly", FILTER
              "timePeriod": { "startDate": "2026-01-01T00:00:00Z", "endDate": "2027-01-01T00:00:00Z" } } }
            """;
        var json = $$"""
            { "value": [
              {{budget.Replace("NAME", "all").Replace("FILTER", "")}},
              {{budget.Replace("NAME", "empty").Replace("FILTER", "\"filter\": {},")}},
              {{budget.Replace("NAME", "group").Replace("FILTER", "\"filter\": { \"dimensions\": { \"name\": \"ResourceGroupName\" } },")}}
            ] }
            """;
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient("CostApi")).Returns(new HttpClient(new FakeApi(json)));
        var retriever = new AzureCostApiRetriever(factory.Object) { CostApiAddress = "https://management.azure.com/" };

        // Pretend there is a token already, so no Azure credentials are needed.
        typeof(AzureCostApiRetriever).GetField("_tokenRetrieved", BindingFlags.Instance | BindingFlags.NonPublic)
            .ShouldNotBeNull().SetValue(retriever, true);

        var budgets = await retriever.RetrieveBudgets(false, Scope.Subscription(Guid.NewGuid()));

        budgets.Select(b => (b.Name, b.HasFilter)).ShouldBe([("all", false), ("empty", false), ("group", true)]);
    }

    private static Mock<ICostRetriever> CreateRetriever()
    {
        var retriever = new Mock<ICostRetriever> { DefaultValue = DefaultValue.Empty };
        retriever.Setup(r => r.RetrieveSubscription(It.IsAny<bool>(), It.IsAny<Guid>()))
            .ReturnsAsync(new Subscription("id", "", [], "sub", "tenant", "My subscription", "Enabled", new SubscriptionPolicies("", "", "")));
        retriever.Setup(r => r.RetrieveCosts(It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(), It.IsAny<MetricType>(),
                It.IsAny<TimeframeType>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync([new CostItem(new DateOnly(2026, 12, 1), 10, 10, "EUR")]);
        return retriever;
    }

    private static Task<string> Run(Mock<ICostRetriever> retriever, params string[] args) => ConsoleCapture.Run(120, false, async () =>
    {
        var services = new ServiceCollection();
        services.AddSingleton(retriever.Object);
        var app = new CommandApp<AccumulatedCostCommand>(new TypeRegistrar(services));
        app.Configure(config => config.PropagateExceptions());
        (await app.RunAsync(["-s", Guid.NewGuid().ToString(), "--quiet", .. args])).ShouldBe(0);
    });

    private sealed class FakeApi(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }
}
