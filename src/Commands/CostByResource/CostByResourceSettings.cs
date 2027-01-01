using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands.CostByResource;

public class CostByResourceSettings : CostSettings
{
    protected override bool SupportsFailIfOver => true;

    private static readonly string[] ValidSortValues = ["cost", "cost-asc", "name", "resource-group", "resource-type", "location"];

    [CommandOption("--exclude-meter-details")]
    [Description("Exclude meter details from the output. Each resource is listed once (per currency) with its costs summed and locations combined; only the tags that are equal on all of its rows are shown.")]
    [DefaultValue(false)]
    public bool ExcludeMeterDetails { get; set; }

    [CommandOption("--top")]
    [Description("Show only the top N resources. Use 0 to show all. Defaults to 0 (all).")]
    [DefaultValue(0)]
    public int Top { get; set; } = 0;

    [CommandOption("--sort")]
    [Description("Sort resources by field. Defaults to cost (descending). Options: cost, cost-asc, name, resource-group, resource-type, location.")]
    [DefaultValue("cost")]
    public string Sort { get; set; } = "cost";

    [CommandOption("--chart <CHART>")]
    [Description("The chart to use in the Console output (Table, Treemap, Pareto). Ignored for other output formats. Defaults to Table.")]
    [DefaultValue(ResourceChart.Table)]
    public ResourceChart Chart { get; set; } = ResourceChart.Table;

    public ValidationResult ValidateCostByResourceSettings()
    {
        if (Top < 0)
            return ValidationResult.Error("The --top value must be 0 or greater.");

        if (!ValidSortValues.Contains(Sort, StringComparer.OrdinalIgnoreCase))
            return ValidationResult.Error($"Invalid --sort value '{Sort}'. Valid options: {string.Join(", ", ValidSortValues)}");

        return ValidationResult.Success();
    }
}

public enum ResourceChart
{
    Table,
    Treemap,
    Pareto
}
