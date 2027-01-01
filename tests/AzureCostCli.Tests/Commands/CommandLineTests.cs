using System.Diagnostics;
using AzureCostCli.Commands;
using AzureCostCli.Commands.CostByTag;
using AzureCostCli.CostApi;
using AzureCostCli.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Shouldly;
using Spectre.Console.Cli;
using Xunit;

namespace AzureCostCli.Tests.Commands;

[Collection("ConsoleOutputTests")]
public class CommandLineTests
{
    [Theory]
    [InlineData("--version")]
    [InlineData("-v")]
    public async Task Version_PrintsOnlyTheToolVersion(string option)
    {
        // Run the real tool in its own process, as the version is configured in Program.cs.
        var assembly = typeof(CommandHelpers).Assembly;
        var startInfo = new ProcessStartInfo("dotnet", [assembly.Location, option])
        {
            RedirectStandardOutput = true
        };

        using var process = Process.Start(startInfo)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);

            process.ExitCode.ShouldBe(0);
            output.Trim().ShouldBe(assembly.GetName().Version!.ToString(3));
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
    }

    [Fact]
    public async Task CostByTag_WithoutTag_FailsBeforeFetchingCosts()
    {
        var retriever = new Mock<ICostRetriever>();

        var exception = await Should.ThrowAsync<CommandRuntimeException>(
            () => RunCostByTag(retriever, "-s", Guid.NewGuid().ToString()));

        exception.Message.ShouldContain("missing required option 'tag'");
        retriever.Invocations.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("costByTag", "--tag", "")]
    [InlineData("costByTag", "--tag", "owner", "--tag", " ")]
    [InlineData("allocationCoverage", "--tag", "")]
    public async Task EmptyTag_FailsBeforeFetchingCosts(params string[] args)
    {
        var retriever = new Mock<ICostRetriever>(MockBehavior.Strict);

        var exception = await Should.ThrowAsync<CommandRuntimeException>(
            () => CommandRunner.Run(retriever.Object, [.. args, "-s", Guid.NewGuid().ToString()]));

        exception.Message.ShouldContain("empty");
    }

    [Fact]
    public async Task CostByTag_WithMultipleTags_FetchesCosts()
    {
        var retriever = new Mock<ICostRetriever>();

        var subscription = Guid.NewGuid();
        var exitCode = await RunCostByTag(retriever,
            "-s", subscription.ToString(), "--tag", "env", "--tag", "owner", "-o", "json", "--quiet");

        exitCode.ShouldBe(0);
        retriever.Verify(r => r.RetrieveCostRowsForTags(false,
            It.Is<Scope>(s => s.ScopePath == $"/subscriptions/{subscription}"), It.Is<string[]>(f => f.Length == 0),
            MetricType.ActualCost, TimeframeType.BillingMonthToDate, It.IsAny<DateOnly>(), It.IsAny<DateOnly>()), Times.Once);
    }

    [Fact]
    public async Task AllocationCoverage_WithoutTag_FailsBeforeFetchingCosts()
    {
        var retriever = new Mock<ICostRetriever>();

        var exception = await Should.ThrowAsync<CommandRuntimeException>(
            () => CommandRunner.Run(retriever.Object,
                ["allocationCoverage", "-s", Guid.NewGuid().ToString()]));

        exception.Message.ShouldContain("missing required option 'tag'");
        retriever.Invocations.ShouldBeEmpty();
    }

    private static async Task<int> RunCostByTag(Mock<ICostRetriever> retriever, params string[] args)
    {
        var services = new ServiceCollection();
        services.AddSingleton(retriever.Object);
        var app = new CommandApp(new TypeRegistrar(services));
        app.Configure(config =>
        {
            config.PropagateExceptions();
            config.AddCommand<CostByTagCommand>("costByTag");
        });

        var originalOut = Console.Out;
        using var output = new StringWriter();
        Console.SetOut(output);
        try
        {
            return await app.RunAsync(["costByTag", .. args]);
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }
}
