using System.ComponentModel;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands.Budgets;

public class BudgetsSettings : CostSettings
{
    [CommandOption("--chart <CHART>")]
    [Description("The chart to use in the Console output (Table, Gauge). Ignored for other output formats. Defaults to Table.")]
    [DefaultValue(BudgetChart.Table)]
    public BudgetChart Chart { get; set; } = BudgetChart.Table;
}

public enum BudgetChart
{
    Table,
    Gauge
}
