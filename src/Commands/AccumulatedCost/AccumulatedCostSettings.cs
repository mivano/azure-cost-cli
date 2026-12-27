using System.ComponentModel;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands.AccumulatedCost;

public class AccumulatedCostSettings : CostSettings
{
    [CommandOption("--chart <CHART>")]
    [Description("The chart to use in the Console output (Breakdown, Treemap). Ignored for other output formats. Defaults to Breakdown.")]
    [DefaultValue(CostChart.Breakdown)]
    public CostChart Chart { get; set; } = CostChart.Breakdown;
}

public enum CostChart
{
    Breakdown,
    Treemap
}
