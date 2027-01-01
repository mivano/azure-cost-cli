using AzureCostCli.CostApi;

namespace AzureCostCli.OutputFormatters;

public static class BudgetStatusHelper
{
    /// <summary>
    /// Returns which part of the budget the forecast is, or null when there is no forecast, or when it has another currency
    /// than the spending. The amount of the budget has the currency of the spending.
    /// </summary>
    public static double? GetForecastPercentage(BudgetItem budget)
    {
        if (budget.ForecastAmount is not { } forecast ||
            (!string.IsNullOrWhiteSpace(budget.ForecastCurrency) && !string.IsNullOrWhiteSpace(budget.CurrentSpendCurrency) &&
             !budget.ForecastCurrency.Equals(budget.CurrentSpendCurrency, StringComparison.OrdinalIgnoreCase)))
            return null;

        return budget.Amount > 0 ? forecast / budget.Amount * 100 : 0;
    }

    public static string GetStatus(BudgetItem budget)
    {
        if (!budget.CurrentSpendAmount.HasValue || budget.Amount <= 0)
            return "OK";

        var percentage = budget.CurrentSpendAmount.Value / budget.Amount * 100;

        return percentage switch
        {
            >= 100 => "EXCEEDED",
            >= 80 => "AT-RISK",
            _ => "OK"
        };
    }
}
