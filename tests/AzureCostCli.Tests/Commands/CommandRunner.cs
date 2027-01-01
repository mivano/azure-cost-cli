using System.Globalization;
using AzureCostCli.Commands;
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
using AzureCostCli.Infrastructure;
using AzureCostCli.Tests.OutputFormatters;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Spectre.Console.Cli;

namespace AzureCostCli.Tests.Commands;

/// <summary>Runs commands with real command line arguments, and returns what they write.</summary>
internal static class CommandRunner
{
    public static async Task<(int ExitCode, string Output, string Error)> Run(ICostRetriever retriever, string[] args,
        string? standardInput = null, string culture = "")
    {
        var services = new ServiceCollection();
        services.AddSingleton(retriever);
        var prices = new Mock<IPriceRetriever>(MockBehavior.Strict);
        prices.SetupProperty(p => p.PriceApiAddress);
        services.AddSingleton(prices.Object);
        services.AddSingleton(new Mock<IRegionsRetriever>().Object);
        var app = new CommandApp<AccumulatedCostCommand>(new TypeRegistrar(services));
        app.Configure(config =>
        {
            config.PropagateExceptions();
            config.UseStrictParsing();
            config.AddCommand<AccumulatedCostCommand>("accumulatedCost");
            config.AddCommand<DailyCostCommand>("dailyCosts");
            config.AddCommand<CostByResourceCommand>("costByResource");
            config.AddCommand<CostByTagCommand>("costByTag");
            config.AddCommand<AllocationCoverageCommand>("allocationCoverage");
            config.AddCommand<DetectAnomalyCommand>("detectAnomalies");
            config.AddCommand<DiffCommand>("diff");
            config.AddCommand<BudgetsCommand>("budgets");
            config.AddCommand<RegionsCommand>("regions");
            config.AddBranch("what-if", whatIf =>
            {
                whatIf.AddCommand<RegionWhatIfCommand>("region");
                whatIf.AddCommand<DevTestWhatIfCommand>("devtest");
            });
            config.AddBranch("threshold", threshold =>
            {
                threshold.AddCommand<DailyChangeThresholdCommand>("daily-change");
                threshold.AddCommand<ForecastDeviationThresholdCommand>("forecast-deviation");
                threshold.AddCommand<ServiceSpikeThresholdCommand>("service-spike");
                threshold.AddCommand<WeeklyAverageThresholdCommand>("weekly-average");
            });
        });

        var (originalOut, originalError, originalIn) = (Console.Out, Console.Error, Console.In);
        using var output = new StringWriter();
        using var error = new StringWriter();
        Console.SetOut(output);
        Console.SetError(error);
        Console.SetIn(new StringReader(standardInput ?? ""));
        // Normally set by ConfigFileInterceptor.
        WaitNotifier.Quiet = args.Contains("--quiet");
        try
        {
            var exitCode = 0;
            var console = await ConsoleCapture.Run(160, false, async () =>
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                exitCode = await app.RunAsync(OfflineData.PrepareArguments(args));
            });
            return (exitCode, output + console, error.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
            Console.SetIn(originalIn);
            WaitNotifier.Quiet = false;
        }
    }
}
