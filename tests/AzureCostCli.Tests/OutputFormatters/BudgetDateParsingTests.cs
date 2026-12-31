using System.Globalization;
using System.Net;
using System.Text.Json;
using AzureCostCli.Commands;
using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using AzureCostCli.Tests.CostApi;
using Shouldly;

namespace AzureCostCli.Tests.OutputFormatters;

[Collection("ConsoleOutputTests")]
public class BudgetDateParsingTests
{
    [Fact]
    public async Task Budgets_KeepTheUtcDatesOfTheApi_InEveryTimeZone()
    {
        var retriever = new FakeAzure((_, _) => FakeAzure.Json("""
            {"value":[
              {"id":"/b/1","name":"quarterly","properties":{"amount":100,"timeGrain":"Quarterly",
                "timePeriod":{"startDate":"2026-01-01T00:00:00Z","endDate":"2026-12-31T00:00:00Z"}}},
              {"id":"/b/2","name":"annual","properties":{"amount":100,"timeGrain":"Annually",
                "timePeriod":{"startDate":"2026-02-01T00:00:00Z","endDate":"2027-01-31T00:00:00Z"}}}
            ]}
            """)).CreateRetriever();

        var budgets = (await retriever.RetrieveBudgets(false, Scope.Subscription(FakeAzure.SubscriptionId))).ToList();

        budgets.ForEach(b =>
        {
            b.StartDate.Kind.ShouldBe(DateTimeKind.Utc);
            b.EndDate.Kind.ShouldBe(DateTimeKind.Utc);
        });
        budgets[0].StartDate.ShouldBe(new DateTime(2026, 1, 1));
        budgets[0].EndDate.ShouldBe(new DateTime(2026, 12, 31));
        budgets[1].StartDate.ShouldBe(new DateTime(2026, 2, 1));
        budgets[1].EndDate.ShouldBe(new DateTime(2027, 1, 31));
        // Not null: the period of a quarterly budget that starts on 1 January is known.
        ChartData.GetBudgetPeriod(budgets[0], new DateOnly(2026, 5, 15)).ShouldBe((new DateOnly(2026, 4, 1), new DateOnly(2026, 6, 30)));
        // Not January: the start of an annual budget in February is not read as a January start.
        ChartData.GetBudgetPeriod(budgets[1], new DateOnly(2026, 5, 15)).ShouldBeNull();
    }

    private const string OldBudget = """
        {"Name":"b","Id":"/subscriptions/00000000-0000-0000-0000-000000000001/budgets/b","Amount":100,"TimeGrain":"Quarterly",
         "StartDate":"2025-12-31T16:00:00-08:00","EndDate":"2026-12-30T16:00:00-08:00",
         "CurrentSpendAmount":null,"CurrentSpendCurrency":null,"ForecastAmount":null,"ForecastCurrency":null,"Notifications":null}
        """;

    [Theory]
    [InlineData("budgets", "[" + OldBudget + "]")]
    [InlineData("accumulatedCost", """{"totals":{},"cost":[],"forecastedCosts":[],"byServiceNames":[],"ByLocation":[],"ByResourceGroup":[],"budgets":[""" + OldBudget + "]}")]
    public async Task InputFiles_WithOffsetBudgetDatesFromEarlierVersions_AreReadAsUtc(string command, string json)
    {
        // The same moment in time as 2026-01-01 00:00 UTC, whatever the time zone of the host.
        var retriever = JsonCostRetriever.Parse(json, command);

        var budget = (await retriever.RetrieveBudgets(false, Scope.Subscription(FakeAzure.SubscriptionId))).Single();

        budget.StartDate.ShouldBe(new DateTime(2026, 1, 1));
        budget.StartDate.Kind.ShouldBe(DateTimeKind.Utc);
        budget.EndDate.ShouldBe(new DateTime(2026, 12, 31));
        budget.EndDate.Kind.ShouldBe(DateTimeKind.Utc);
        ChartData.GetBudgetPeriod(budget, new DateOnly(2026, 5, 15)).ShouldNotBeNull();
    }

    [Fact]
    public void NormalizeBudgetDates_ConvertsLocalDatesToUtc()
    {
        var local = new DateTime(2026, 1, 1, 1, 0, 0, DateTimeKind.Local);
        var budget = new BudgetItem("b", "/b", 1, "Monthly", local, local, null, "", null, "", []);

        var result = JsonCostRetriever.NormalizeBudgetDates(budget);

        result.StartDate.ShouldBe(local.ToUniversalTime());
        result.StartDate.Kind.ShouldBe(DateTimeKind.Utc);
    }

    [Theory]
    [InlineData("2026-01-01T00:00:00Z", 2026, 1, 1)]
    [InlineData("2026-12-31T00:00:00+00:00", 2026, 12, 31)]
    public void ParseBudgetDate_IsUtcMidnight(string value, int year, int month, int day)
    {
        var date = AzureCostApiRetriever.ParseBudgetDate(value);

        date.ShouldBe(new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc));
        date.Kind.ShouldBe(DateTimeKind.Utc);
    }
}
