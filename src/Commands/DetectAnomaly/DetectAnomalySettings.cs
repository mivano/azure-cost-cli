using System.ComponentModel;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands.DetectAnomaly;

public class DetectAnomalySettings : CostSettings
{
    [CommandOption("--dimension")]
    [Description(
        "The grouping to use. E.g. ResourceGroupName, Meter, ResourceLocation, etc. Defaults to ResourceGroupName.")]
    [DefaultValue("ResourceGroupName")]

    public string Dimension { get; set; } = "ResourceGroupName";

    [CommandOption("--recent-activity-days")]
    [Description("The number of days to use for recent activity. Defaults to 7.")]
    [DefaultValue(7)]
    public int RecentActivityDays { get; set; }

    [CommandOption("--significant-change")]
    [Description("The significant change in cost to use. Defaults to 0.75 (75%).")]
    [DefaultValue(0.75)]
    public double SignificantChange { get; set; }

    [CommandOption("--steady-growth-days")]
    [Description("The number of days to use for steady growth. Defaults to 7.")]
    [DefaultValue(7)]
    public int SteadyGrowthDays { get; set; }

    [CommandOption("--threshold-cost")]
    [Description("The thresshold cost to use. Values lower than this are excluded. Defaults to 2.00.")]
    [DefaultValue(2.00D)]
    public double ThresholdCost { get; set; }

    [CommandOption("--exclude-removed-costs")]
    [Description("Exclude removed costs. Defaults to false.")]
    [DefaultValue(false)]
    public bool ExcludeRemovedCosts { get; set; }

    [CommandOption("--ingestion-lag-days")]
    [Description("Trailing days to treat as potential billing ingestion lag before reporting removed costs. Defaults to 2. Set to 0 to disable.")]
    [DefaultValue(2)]
    public int IngestionLagDays { get; set; } = 2;

    [CommandOption("--chart <CHART>")]
    [Description("The chart to use in the Console output (Bars, Sparkline). Ignored for other output formats. Defaults to Bars.")]
    [DefaultValue(AnomalyChart.Bars)]
    public AnomalyChart Chart { get; set; } = AnomalyChart.Bars;
}

public enum AnomalyChart
{
    Bars,
    Sparkline
}
