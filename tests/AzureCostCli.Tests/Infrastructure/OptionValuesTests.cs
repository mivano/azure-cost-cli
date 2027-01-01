using AzureCostCli.Infrastructure;
using AzureCostCli.Tests.Commands;
using Shouldly;
using Xunit;

namespace AzureCostCli.Tests.Infrastructure;

public class OptionValuesTests
{
    [Theory]
    [InlineData("--dimension", "dailyCosts", "--dimension")]
    [InlineData("--dimension", "dailyCosts", "--dimension", "--demo")]
    [InlineData("--dimension", "dailyCosts", "--dimension=")]
    [InlineData("-s", "accumulatedCost", "-s")]
    [InlineData("--subscription", "what-if", "region", "--subscription", "-o", "json")]
    [InlineData("-o", "-o")]
    [InlineData("-g", "-s", "x", "-g", "--quiet")]
    [InlineData("--from", "accumulatedCost", "--from", "--to", "2026-12-01")]
    [InlineData("--tag", "costByTag", "--tag", "owner", "--tag")]
    [InlineData("--chart", "diff", "--chart")]
    [InlineData("--percentage", "threshold", "daily-change", "--percentage", "--fail-on-threshold")]
    [InlineData("--query", "accumulatedCost", "--query", "-o", "json")]
    [InlineData("--fail-if-over", "accumulatedCost", "--fail-if-over", "--", "5")]
    public void OptionWithoutAValue_IsNamed(string option, params string[] args) =>
        OptionValues.FindError(args).ShouldBe($"{option} needs a value. Use --help after the command to see its options.");

    [Theory]
    [InlineData("accumulatedCost", "--input")]
    [InlineData("dailyCosts", "--input", "-o", "json")]
    public void InputWithoutAValue_IsExplained(params string[] args) =>
        OptionValues.FindError(args).ShouldBe("--input needs the name of a file, or - to read from the standard input.");

    [Theory]
    [InlineData]
    [InlineData("accumulatedCost", "--demo", "--useUSD", "--quiet")]
    [InlineData("dailyCosts", "--dimension", "ServiceName", "-o", "json")]
    [InlineData("dailyCosts", "--dimension=ServiceName", "-o:json")]
    [InlineData("accumulatedCost", "--query", "")]
    [InlineData("accumulatedCost", "--query=a=")]
    [InlineData("accumulatedCost", "--fail-if-over", "-5")]
    [InlineData("accumulatedCost", "--input", "-")]
    [InlineData("costByTag", "--tag", "owner", "--include-untagged", "--demo")]
    [InlineData("dailyCosts", "--dimension", "--help")]
    [InlineData("dailyCosts", "--", "--dimension")]
    public void OtherArguments_AreFine(params string[] args) => OptionValues.FindError(args).ShouldBeNull();

    // --demo, so that Azure is never used. Without the check, these run and exit with 0, or show "__default_command".
    [Theory]
    [InlineData("--tag", "costByTag", "--demo", "--tag")]
    [InlineData("--query", "accumulatedCost", "--query", "--demo", "-o", "json")]
    [InlineData("-o", "--demo", "-o")]
    public async Task Program_StopsBeforeTheCommandRuns(string option, params string[] args)
    {
        var result = await CommandRunner.RunProgram(args);

        result.ExitCode.ShouldBeOneOf(-1, 255);
        result.Error.Trim().ShouldBe($"Error: {option} needs a value. Use --help after the command to see its options.");
        result.Output.ShouldBeEmpty();
    }
}
