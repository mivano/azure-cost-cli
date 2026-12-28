using System.ComponentModel;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands.AccumulatedCost;

public class AccumulatedCostSettings : CostSettings
{
    protected override bool SupportsFailIfOver => true;

    [CommandOption("--chart <CHART>")]
    [Description("The chart to use in the Console output (Breakdown, Treemap, Cumulative). Ignored for other output formats. Defaults to Breakdown.")]
    [DefaultValue(CostChart.Breakdown)]
    public CostChart Chart { get; set; } = CostChart.Breakdown;
}

public enum CostChart
{
    Breakdown,
    Treemap,
    Cumulative
}
