using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands.AllocationCoverage;

public class AllocationCoverageSettings : CostSettings
{
    protected override bool SupportsFailIfOver => true;

    [CommandOption("--tag <TAG>", isRequired: true)]
    [Description("Required tag key to evaluate for dollar-weighted cost allocation coverage. Repeat --tag for multiple required keys.")]
    public string[] Tags { get; set; } = Array.Empty<string>();

    [CommandOption("--min-coverage <PERCENT>")]
    [Description("Minimum required dollar-weighted coverage percentage (0-100) across all specified tags.")]
    public double? MinCoverage { get; set; }

    [CommandOption("--fail-on-threshold")]
    [Description("Return exit code 1 if coverage is below --min-coverage or if no positive billed spend can be evaluated (fail closed). Defaults to false.")]
    [DefaultValue(false)]
    public bool FailOnThreshold { get; set; }

    [CommandOption("--top <COUNT>")]
    [Description("Show only the top N untagged resources by spend. Use 0 to show all. Defaults to 10.")]
    [DefaultValue(10)]
    public int Top { get; set; } = 10;

    public ValidationResult ValidateAllocationCoverageSettings()
    {
        if (Tags == null || Tags.Length == 0 || Tags.Any(string.IsNullOrWhiteSpace))
            return ValidationResult.Error("At least one non-empty required tag key must be specified using --tag.");

        if (MinCoverage.HasValue && (!double.IsFinite(MinCoverage.Value)
                                     || MinCoverage.Value < 0
                                     || MinCoverage.Value > 100))
            return ValidationResult.Error("The --min-coverage value must be between 0 and 100.");

        if (FailOnThreshold && !MinCoverage.HasValue)
            return ValidationResult.Error("The --fail-on-threshold option requires --min-coverage to be specified.");

        if (Top < 0)
            return ValidationResult.Error("The --top value must be 0 or greater.");

        return ValidationResult.Success();
    }
}
