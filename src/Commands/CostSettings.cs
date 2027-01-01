using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using Spectre.Console;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands;

public interface ICostSettings
{
    bool SkipHeader { get; set; }
    CultureInfo? CsvCulture { get; set; }
    OutputFormat Output { get; set; } 
    string Query { get; set; }
}

public class CostSettings : LogCommandSettings, ICostSettings
{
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
    
    [CommandOption("--input <FILE>")]
    [Description("Use the Json output of an earlier run as input, instead of calling Azure. Use - to read from the standard input. For accumulatedCost, dailyCosts, costByResource and budgets, use the output of the same command. For detectAnomalies, use the output of dailyCosts, and for costByTag and allocationCoverage that of costByResource. Cannot be combined with options for the query, such as --timeframe or --filter.")]
    public string? Input { get; set; }

    [CommandOption("--demo")]
    [Description("Show invented costs instead of calling Azure, to try the tool without an Azure subscription or login.")]
    [DefaultValue(false)]
    public bool Demo { get; set; }

    [CommandOption("-t|--timeframe")]
    [Description(  "The timeframe to use for the costs. Defaults to BillingMonthToDate. When set to Custom, specify the from and to dates using the --from and --to options")]
    public TimeframeType Timeframe { get; set; } = TimeframeType.BillingMonthToDate;
    
    [CommandOption("--from")]
    [Description("The start date to use for the costs. With only --to, defaults to the first day of the previous month.")]
    public DateOnly? From { get; set; }
    
    [CommandOption("--to")]
    [Description("The end date to use for the costs. With only --from, defaults to the current date.")]
    public DateOnly? To { get; set; }
    
    [CommandOption("--others-cutoff")]
    [Description("The number of items to show before collapsing the rest into an 'Others' item.")]
    [DefaultValue(10)]
    public int OthersCutoff { get; set; } = 10;
    
    [CommandOption("--query")]
    [Description("JMESPath query string, applicable for the Json output only. See http://jmespath.org/ for more information and examples.")]
    public string Query { get; set; } = string.Empty;
    
    [CommandOption("--useUSD")]
    [Description("Show US dollars instead of the billing currency. Also needed to add costs in different currencies. Ignored by budgets and regions.")]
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
    public string[] Filter { get; set; } = Array.Empty<string>();

    [CommandOption("-m|--metric")]
    [Description("The metric to use for the costs. Defaults to ActualCost. (ActualCost, AmortizedCost)")]
    [DefaultValue(MetricType.ActualCost)]
    public MetricType Metric { get; set; } = MetricType.ActualCost;

    [CommandOption("--includeTags")]
    [Description("Include Tags from the selected dimension. The option is used for DailyCost report and output to Json, JsonC or Csv. Valid only for DailyCost report and output to Json, JsonC or Csv. Ignored in other reports and output formats.")]
    [DefaultValue(false)]
    public bool IncludeTags { get; set; }

    [CommandOption("--costApiBaseAddress <BASE_ADDRESS>")]
    [Description("The base address for the Cost API. Defaults to https://management.azure.com/")]
    public string CostApiAddress { get; set; } = "https://management.azure.com/";
    
    [CommandOption("--priceApiBaseAddress <BASE_ADDRESS>")]
    [Description("The base address for the Price API. Defaults to https://prices.azure.com/")]
    public string PriceApiAddress { get; set; } = "https://prices.azure.com/";
    
    [CommandOption("--httpTimeout <TIMEOUT>")]
    [Description("The time limit in seconds for one attempt of a request. Waiting because Azure limits the number of requests does not count. Defaults to 100 seconds.")]
    public int HttpTimeout { get; set; } = 100;
    
    [CommandOption("--fail-if-over")]
    [Description("Fail with exit code 1 if total cost exceeds this amount. Useful for CI/CD cost gates. Only for accumulatedCost, dailyCosts, costByResource, costByTag and allocationCoverage. Not set by default.")]
    public double? FailIfOver { get; set; }

    /// <summary>Whether the command has a total to check with --fail-if-over.</summary>
    protected virtual bool SupportsFailIfOver => false;

    public override ValidationResult Validate()
    {
        var valuesResult = ValidateValues(this);
        if (!valuesResult.Successful) return valuesResult;

        return FailIfOver.HasValue && !SupportsFailIfOver
            ? ValidationResult.Error("This command does not support --fail-if-over. Use it with accumulatedCost, dailyCosts, costByResource, costByTag or allocationCoverage. " +
                                     "To check changes in the costs, use the threshold commands.")
            : HttpTimeout < 1
                ? ValidationResult.Error("--httpTimeout must be at least 1 second.")
                : ValidationResult.Success();
    }

    /// <summary>
    /// The parser also accepts numbers for names, such as --chart 7, and would then silently use the default or fail later.
    /// It also accepts NaN and infinity as a number, and no cost is ever higher than those.
    /// </summary>
    internal static ValidationResult ValidateValues(CommandSettings settings)
    {
        foreach (var property in settings.GetType().GetProperties())
        {
            if (property.GetCustomAttribute<CommandOptionAttribute>() is { } option &&
                property.GetValue(settings) is double number && !double.IsFinite(number))
                return ValidationResult.Error($"'{number.ToString(CultureInfo.InvariantCulture)}' is not a valid value for --{option.LongNames[0]}. Use a number.");
        }

        foreach (var property in settings.GetType().GetProperties().Where(p => p.PropertyType.IsEnum))
        {
            var value = property.GetValue(settings)!;
            if (!Enum.IsDefined(property.PropertyType, value))
                return ValidationResult.Error($"'{value}' is not a valid value for --{property.Name.ToLowerInvariant()}. " +
                                              $"Use one of: {string.Join(", ", Enum.GetNames(property.PropertyType))}.");
        }

        return ValidationResult.Success();
    }
    
    /// <summary>
    /// Automatically sets the timeframe to Custom if a From or To date is explicitly provided.
    /// This should be called during validation before using the Timeframe property.
    /// </summary>
    public void ApplyAutoTimeframe()
    {
        // The other date gets its default, see GetFromDate and GetToDate
        if ((From.HasValue || To.HasValue) && Timeframe != TimeframeType.Custom)
        {
            Timeframe = TimeframeType.Custom;
        }
    }
    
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

/// <summary>
/// The scope associated with query and export operations.
/// This includes '/subscriptions/{subscriptionId}/' for subscription scope,
/// '/subscriptions/{subscriptionId}/resourceGroups/{resourceGroupName}' for resourceGroup scope,
/// '/providers/Microsoft.Billing/billingAccounts/{billingAccountId}' for Billing Account scope and
/// '/providers/Microsoft.Billing/billingAccounts/{billingAccountId}/departments/{departmentId}' for Department scope,
/// '/providers/Microsoft.Billing/billingAccounts/{billingAccountId}/enrollmentAccounts/{enrollmentAccountId}' for EnrollmentAccount scope,
/// '/providers/Microsoft.Management/managementGroups/{managementGroupId} for Management Group scope,
/// '/providers/Microsoft.Billing/billingAccounts/{billingAccountId}/billingProfiles/{billingProfileId}' for billingProfile scope,
/// '/providers/Microsoft.Billing/billingAccounts/{billingAccountId}/billingProfiles/{billingProfileId}/invoiceSections/{invoiceSectionId}' for invoiceSection scope, and
/// '/providers/Microsoft.Billing/billingAccounts/{billingAccountId}/customers/{customerId}' specific for partners.
///
/// Note; not all are implemented
/// </summary>
public  class Scope
{
    public static Scope Subscription(Guid subscriptionId) => new("Subscription", "/subscriptions/" + subscriptionId, true);
    public static Scope ResourceGroup(Guid subscriptionId, string resourceGroup) => new("ResourceGroup", $"/subscriptions/{subscriptionId}/resourceGroups/{resourceGroup}", true);
    public static Scope EnrollmentAccount(string billingAccountId, string enrollmentAccountId) => new("EnrollmentAccount", $"/providers/Microsoft.Billing/billingAccounts/{billingAccountId}/enrollmentAccounts/{enrollmentAccountId}", false);
    public static Scope BillingAccount(string billingAccountId) => new("BillingAccount", $"/providers/Microsoft.Billing/billingAccounts/{billingAccountId}", false);
    
    private Scope(string name, string path, bool isSubscriptionBased)
    {
        Name = name;
        ScopePath = path;
        IsSubscriptionBased = isSubscriptionBased;
    }
    
    public string Name { get; init; }
    
    public string ScopePath {
        get;
        init;
    }

    public bool IsSubscriptionBased { get; set; }
}


public enum MetricType
{
    ActualCost,
    AmortizedCost
}