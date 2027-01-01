using System.ComponentModel;
using AzureCostCli.Commands;
using AzureCostCli.Infrastructure;
using Spectre.Console;
using AzureCostCli.Commands.AccumulatedCost;
using AzureCostCli.Commands.AllocationCoverage;
using AzureCostCli.Commands.Budgets;
using AzureCostCli.Commands.CostByResource;
using AzureCostCli.Commands.CostByTag;
using AzureCostCli.Commands.DailyCost;
using AzureCostCli.Commands.DetectAnomaly;
using AzureCostCli.Commands.Diff;
using AzureCostCli.Commands.Regions;
using AzureCostCli.Commands.Threshold;
using AzureCostCli.Commands.WhatIf;
using AzureCostCli.CostApi;
using AzureCostCli.Infrastructure.TypeConvertors;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console.Cli;

// Apply --no-color early from CLI args, before any Spectre output is rendered.
// The ConfigFileInterceptor also applies NoColor after command settings are parsed,
// covering the case where --no-color comes from the config file or settings.NoColor is set.
if (args.Contains("--no-color"))
{
    AnsiConsole.Profile.Capabilities.ColorSystem = ColorSystem.NoColors;
    AnsiConsole.Profile.Capabilities.Ansi = false;
}

// Spectre.Console.Cli ignores everything after --, so the options there would have no effect and no message.
if (args.SkipWhile(a => a != "--").Skip(1).FirstOrDefault() is { } ignored)
{
  Console.Error.WriteLine($"Error: '{ignored}' has no effect after --. Put all options before it, or leave out the --.");
  return -1;
}

if (OptionValues.FindError(args) is { } missingValue)
{
  Console.Error.WriteLine($"Error: {missingValue}");
  return -1;
}

// Setup the DI
var registrations = new ServiceCollection();

// Register a http client so we can make requests to the Azure Cost API
registrations.AddHttpClient("CostApi", client =>
{
  client.BaseAddress = new Uri("https://management.azure.com/");
  client.DefaultRequestHeaders.Add("Accept", "application/json");
}).AddRetryAfterPolicy();

// And one for the price API
registrations.AddHttpClient("PriceApi", client =>
{
  client.BaseAddress = new Uri("https://prices.azure.com/");
  client.DefaultRequestHeaders.Add("Accept", "application/json");
}).AddRetryAfterPolicy();

registrations.AddHttpClient("RegionsApi", client =>
{
  client.BaseAddress = new Uri("https://datacenters.microsoft.com/");
  client.DefaultRequestHeaders.Add("Accept", "application/json");
  client.DefaultRequestHeaders.Add("User-Agent", "azure-cost-cli");
}).AddRetryAfterPolicy();


registrations.AddTransient<ICostRetriever, AzureCostApiRetriever>();
registrations.AddTransient<IPriceRetriever, AzurePriceRetriever>();
registrations.AddTransient<IRegionsRetriever, AzureRegionsRetriever>();

var registrar = new TypeRegistrar(registrations);

#if NET6_0
TypeDescriptor.AddAttributes(typeof(DateOnly), new TypeConverterAttribute(typeof(DateOnlyTypeConverter)));
#endif

// Setup the application itself
var app = new CommandApp(registrar);

// We default to the ShowCommand
app.SetDefaultCommand<AccumulatedCostCommand>();

app.Configure(config =>
{
  config.SetApplicationName("azure-cost");
  config.SetApplicationVersion(typeof(CommandHelpers).Assembly.GetName().Version!.ToString(3));
  // Without this, a mistyped option has no effect and no message.
  config.UseStrictParsing();
  config.SetInterceptor(new ConfigFileInterceptor());

  config.AddExample(new[] { "accumulatedCost", "-s", "00000000-0000-0000-0000-000000000000" });
  config.AddExample(new[] { "accumulatedCost", "-o", "json" });
  config.AddExample(new[] { "accumulatedCost", "--chart", "treemap" });
  config.AddExample(new[] { "costByResource", "-s", "00000000-0000-0000-0000-000000000000", "-o", "text" });
  config.AddExample(new[] { "dailyCosts", "--dimension", "MeterCategory" });
  config.AddExample(new[] { "budgets", "-s", "00000000-0000-0000-0000-000000000000" });
  config.AddExample(new[] { "detectAnomalies", "--dimension", "ResourceId", "--recent-activity-days", "4" });
  config.AddExample(new[] { "costByTag", "--tag", "cost-center" });
  config.AddExample(new[] { "allocationCoverage", "--tag", "cost-center", "--tag", "owner", "--min-coverage", "85" });
  config.AddExample(new[] { "accumulatedCost", "--input", "costs.json", "--chart", "treemap" });
  config.AddExample(new[] { "accumulatedCost", "--demo" });
  
  config.SetExceptionHandler((ex, resolver) =>
  {
    ErrorMessages.Write(ex, debug: args.Contains("--debug"));
    return -1;
  });

  config.AddCommand<AccumulatedCostCommand>("accumulatedCost")
      .WithDescription("Show the accumulated cost details.");
  
  config.AddCommand<DailyCostCommand>("dailyCosts")
    .WithDescription("Show the daily cost by a given dimension.");
  
  config.AddCommand<CostByResourceCommand>("costByResource")
    .WithDescription("Show the cost details by resource.");

  config.AddCommand<CostByTagCommand>("costByTag")
    .WithDescription("Show the cost details by the provided tag key(s).");

  config.AddCommand<AllocationCoverageCommand>("allocationCoverage")
    .WithDescription("Evaluate dollar-weighted required tag allocation coverage.");
  
  config.AddCommand<DetectAnomalyCommand>("detectAnomalies")
    .WithDescription("Detect anomalies and trends.");
  
  config.AddCommand<DiffCommand>("diff")
    .WithDescription("Show the cost difference between two timeframes.");
  
  config.AddCommand<BudgetsCommand>("budgets")
    .WithDescription("Get the available budgets.");
  
  config.AddBranch<WhatIfSettings>("what-if", add =>
  {
    add.AddCommand<DevTestWhatIfCommand>("devtest").WithDescription("Run what-if scenarios to check price differences if the resources were on a DevTest subscription. Only applies to VMs.");
    add.AddCommand<RegionWhatIfCommand>("region").WithDescription("Run what-if scenarios to check price differences if the resources would have run in a different region. Only applies to VMs.");
    add.SetDescription("Run what-if scenarios");
  });
  
  config.AddCommand<RegionsCommand>("regions")
    .WithDescription("Get the available Azure regions.");

  config.AddBranch("threshold", add =>
  {
    add.AddCommand<DailyChangeThresholdCommand>("daily-change")
      .WithDescription("Trigger if today's cost change vs yesterday exceeds the threshold.");
    add.AddCommand<ForecastDeviationThresholdCommand>("forecast-deviation")
      .WithDescription("Trigger if actual spend deviates from forecast by more than the threshold.");
    add.AddCommand<ServiceSpikeThresholdCommand>("service-spike")
      .WithDescription("Trigger if any single service cost spikes beyond the threshold vs the previous period.");
    add.AddCommand<WeeklyAverageThresholdCommand>("weekly-average")
      .WithDescription("Trigger if the 7-day average daily cost exceeds the threshold.");
    add.SetDescription("Cost threshold checks for CI/CD gating.");
  });

  config.ValidateExamples();
});

// Run the application
return await app.RunAsync(OfflineData.PrepareArguments(args));