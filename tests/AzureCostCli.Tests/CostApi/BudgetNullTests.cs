using AzureCostCli.Commands;
using AzureCostCli.CostApi;
using Shouldly;
using Xunit;

namespace AzureCostCli.Tests.CostApi;

/// <summary>Checks that budgets without amounts, notifications or contacts can be read.</summary>
public class BudgetNullTests
{
    private static async Task<BudgetItem> Retrieve(string notifications)
    {
        var azure = new FakeAzure((_, _) => FakeAzure.Json($$"""
            { "value": [ { "id": "x", "name": "My budget", "properties": { "amount": 100, "timeGrain": "Monthly", {{notifications}}
              "timePeriod": { "startDate": "2026-01-01T00:00:00Z", "endDate": "2027-01-01T00:00:00Z" } } } ] }
            """));
        return (await azure.CreateRetriever().RetrieveBudgets(false, Scope.Subscription(FakeAzure.SubscriptionId))).ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("")]
    [InlineData("\"notifications\": null,")]
    public async Task Budget_WithoutNotifications(string notifications) => (await Retrieve(notifications)).Notifications.ShouldBeEmpty();

    [Theory]
    [InlineData("")]
    [InlineData("\"currentSpend\": null, \"forecastSpend\": null,")]
    public async Task Budget_WithoutAmounts(string amounts)
    {
        var budget = await Retrieve(amounts);

        (budget.CurrentSpendAmount, budget.ForecastAmount).ShouldBe((null, null));
    }

    [Theory]
    [InlineData("\"contactEmails\": [], \"contactRoles\": []")]
    [InlineData("\"contactEmails\": [], \"contactRoles\": [], \"contactGroups\": null")]
    [InlineData("\"contactEmails\": null, \"contactRoles\": null, \"contactGroups\": null")]
    public async Task Notification_WithoutContacts(string contacts)
    {
        var budget = await Retrieve($$"""
            "notifications": { "over": { "enabled": true, "operator": "GreaterThan", "threshold": 80, {{contacts}} } },
            """);

        var notification = budget.Notifications.ShouldHaveSingleItem();
        notification.ContactEmails.ShouldBeEmpty();
        notification.ContactRoles.ShouldBeEmpty();
        notification.ContactGroups.ShouldBeEmpty();
    }
}
