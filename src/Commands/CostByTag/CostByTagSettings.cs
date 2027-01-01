using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands.CostByTag;

public class CostByTagSettings : CostSettings
{
    protected override bool SupportsFailIfOver => true;

    
    [CommandOption("--tag <TAG>", isRequired: true)]
    [Description("The tags to return, for example: Cost Center or Owner. You can specify multiple tags by using the --tag option multiple times.")]
    public string[] Tags { get; set; } = Array.Empty<string>();

    [CommandOption("--include-untagged <INCLUDE_UNTAGGED>")]
    [Description("Include resources without the specified tag(s) in an '(untagged)' group. Defaults to true.")]
    [DefaultValue(true)]
    public bool IncludeUntagged { get; set; } = true;

    public override ValidationResult Validate() =>
        Tags.Any(string.IsNullOrWhiteSpace)
            ? ValidationResult.Error("The name of a tag cannot be empty. Use for example --tag owner.")
            : base.Validate();
}