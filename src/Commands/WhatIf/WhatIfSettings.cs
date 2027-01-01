using System.ComponentModel;
using System.Globalization;
using Spectre.Console;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands.WhatIf;

public class WhatIfSettings : CommandSettings, ICostSettings //:CostSettings
{
    [CommandOption("--debug")]
    [Description("Increase logging verbosity to show all debug logs.")]
    [DefaultValue(false)]
    public bool Debug { get; set; }
    
    [CommandOption("--no-color")]
    [Description("Disable ANSI color output.")]
    [DefaultValue(false)]
    public bool NoColor { get; set; }

    [CommandOption("--quiet")]
    [Description("Suppress all status/progress messages.")]
    [DefaultValue(false)]
    public bool Quiet { get; set; }
    
    [CommandOption("-s|--subscription")]
    [Description("The subscription id to use. Will try to fetch the active id if not specified.")]
    public Guid? Subscription { get; set; }

    [CommandOption("-g|--resource-group")]
    [Description("The resource group to scope the request to. Need to be used in combination with the subscription id.")]
    public string? ResourceGroup { get; set; }

    [CommandOption("-b|--billing-account")]
    [Description("The billing account id to use.")]
    public string? BillingAccountId { get; set; }
    
    [CommandOption("-e|--enrollment-account")]
    [Description("The enrollment account id to use.")]
    public string? EnrollmentAccountId { get; set; }

    [CommandOption("-o|--output")] 
    [Description("The output format to use. Defaults to Console (Console, Json, JsonC, Text, Markdown, Csv)")]
    public OutputFormat Output { get; set; } = OutputFormat.Console;
    
    [CommandOption("-t|--timeframe")]
    [Description(  "Only Custom is supported, which is the same as leaving it out. Use --from and --to to choose the period.")]
    public TimeframeType Timeframe { get; set; } = TimeframeType.BillingMonthToDate;
    
    [CommandOption("--from")]
    [Description("The start date to use for the costs. Defaults to the first day of the previous month.")]
    public DateOnly? From { get; set; }
    
    [CommandOption("--to")]
    [Description("The end date to use for the costs. Defaults to the current date.")]
    public DateOnly? To { get; set; }
    
    [CommandOption("--others-cutoff")]
    [Description("The number of items to show before collapsing the rest into an 'Others' item.")]
    [DefaultValue(10)]
    public int OthersCutoff { get; set; } = 10;
    
    [CommandOption("--query")]
    [Description("JMESPath query string, applicable for the Json output only. See http://jmespath.org/ for more information and examples.")]
    public string Query { get; set; } = string.Empty;
    
    [CommandOption("--useUSD")]
    [Description("Force the use of USD for the currency. Defaults to false to use the currency returned by the API.")]
    [DefaultValue(false)]
    public bool UseUSD { get; set; }
    
    [CommandOption("--skipHeader")]
    [Description("Skip header creation for specific output formats. Useful when appending the output from multiple runs into one file. Defaults to false.")]
    [DefaultValue(false)]
    public bool SkipHeader { get; set; }

    [CommandOption("--csv-culture <CULTURE>")]
    [Description("Culture for CSV numbers, dates and delimiter (e.g. en-US). Defaults to the system culture.")]
    public CultureInfo? CsvCulture { get; set; }

    [CommandOption("--filter")]
    [Description("Filter the output by the specified properties. Defaults to no filtering and can be multiple values.")]
    public string[] Filter { get; set; }

    [CommandOption("-m|--metric")]
    [Description("The metric to use for the costs. Defaults to ActualCost. (ActualCost, AmortizedCost)")]
    [DefaultValue(MetricType.ActualCost)]
    public MetricType Metric { get; set; } = MetricType.ActualCost;
    
    [CommandOption("--costApiBaseAddress <BASE_ADDRESS>")]
    [Description("The base address for the Cost API. Defaults to https://management.azure.com/")]
    public string CostApiAddress { get; set; } = "https://management.azure.com/";
    
    [CommandOption("--priceApiBaseAddress <BASE_ADDRESS>")]
    [Description("The base address for the Price API. Defaults to https://prices.azure.com/")]
    public string PriceApiAddress { get; set; } = "https://prices.azure.com/";
    
    public override ValidationResult Validate() => CostSettings.ValidateValues(this);

    /// <summary>
    /// The usage details are always read from --from until --to, so another timeframe than Custom would have no effect.
    /// </summary>
    internal ValidationResult ValidateTimeframe(CommandContext context) =>
        Timeframe == TimeframeType.Custom
            ? ValidationResult.Success()
            : CommandHelpers.RefuseOptions(context, ["-t", "--timeframe"],
                "what-if. Use --from and --to. Without these, the period is the first day of the previous month until today.");
    
    /// <summary>
    /// Gets the effective From date, applying defaults if not explicitly set.
    /// </summary>
    public DateOnly GetFromDate()
    {
        return From ?? DateOnly.FromDateTime(new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1).AddMonths(-1));
    }
    
    /// <summary>
    /// Gets the effective To date, applying defaults if not explicitly set.
    /// </summary>
    public DateOnly GetToDate()
    {
        return To ?? DateOnly.FromDateTime(DateTime.UtcNow);
    }
    
    public Scope GetScope
    {
        get {
            if ((Subscription==null || Subscription == Guid.Empty) && EnrollmentAccountId != null && BillingAccountId != null)
            {
                return Scope.EnrollmentAccount(BillingAccountId, EnrollmentAccountId);
            }
            else if (Subscription != null && !string.IsNullOrWhiteSpace(ResourceGroup))
            {
                return Scope.ResourceGroup(Subscription.Value, ResourceGroup);
            }
            else if (BillingAccountId != null)
            {
                return Scope.BillingAccount(BillingAccountId);
            }
            else // default to subscription
            {
                return Scope.Subscription(Subscription.GetValueOrDefault(Guid.Empty));
            }
        }
    }
}