using System.ComponentModel;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands.DailyCost;

public class DailyCostSettings : CostSettings
{
    protected override bool SupportsFailIfOver => true;

    [CommandOption("--dimension")]
    [Description("The grouping to use. E.g. ResourceGroupName, Meter, ResourceLocation, etc. Defaults to ResourceGroupName.")]
    [DefaultValue("ResourceGroupName")]
    public string Dimension { get; set; } = "ResourceGroupName";

    [CommandOption("--chart <CHART>")]
    [Description("The chart to use in the Console output (Bars, Calendar, Heatmap, Sparkline). Ignored for other output formats. Defaults to Bars.")]
    [DefaultValue(DailyCostChart.Bars)]
    public DailyCostChart Chart { get; set; } = DailyCostChart.Bars;
}

public enum DailyCostChart
{
    Bars,
    Calendar,
    Heatmap,
    Sparkline
}
