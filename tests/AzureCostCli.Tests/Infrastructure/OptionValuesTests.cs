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
    // An empty value, such as of a variable that is not set.
    [InlineData("--fail-if-over", "accumulatedCost", "--fail-if-over", "")]
    [InlineData("--fixed-amount", "threshold", "daily-change", "--percentage", "5", "--fixed-amount", " ")]
    [InlineData("--percentage", "threshold", "daily-change", "--percentage", "")]
    [InlineData("--min-coverage", "allocationCoverage", "--tag", "a", "--min-coverage", "")]
    [InlineData("-s", "accumulatedCost", "-s", "")]
    [InlineData("-g", "accumulatedCost", "-g", "")]
    [InlineData("--billing-account", "accumulatedCost", "--billing-account", "")]
    [InlineData("-e", "what-if", "region", "-b", "1", "-e", "")]
    [InlineData("--from", "what-if", "region", "--from", "")]
    [InlineData("--source-to", "diff", "--source-to", "")]
    [InlineData("--compare-to", "diff", "--compare-to", "", "--compare-from", "")]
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
    [InlineData("accumulatedCost", "--filter", "", "--csv-culture", "", "-o", "")] // These have a meaning or their own message.
    [InlineData("costByTag", "--tag", "")]
    [InlineData("accumulatedCost", "--query=a=")]
    [InlineData("costByTag", "--tag==")]
    [InlineData("costByTag", "--tag=:")]
    [InlineData("costByTag", "--tag:=")]
    [InlineData("costByTag", "--tag", "a,b", "--query", "[a,b]", "--filter=owner=a,b")]
    [InlineData("dailyCosts", "-o", "json", "--chart=Calendar", "-t:1")]
    [InlineData("accumulatedCost", "--fail-if-over", "-5")]
    [InlineData("accumulatedCost", "--input", "-")]
    [InlineData("costByTag", "--tag", "owner", "--include-untagged", "--demo")]
    [InlineData("dailyCosts", "--dimension", "--help")]
    [InlineData("dailyCosts", "--", "--dimension")]
    public void OtherArguments_AreFine(params string[] args) => OptionValues.FindError(args).ShouldBeNull();

    // The parser combines the numbers of the names, so Json,Markdown would become Text.
    [Theory]
    [InlineData("--output", "Json,Markdown", "accumulatedCost", "--output", "Json,Markdown")]
    [InlineData("-o", "json,markdown", "accumulatedCost", "-o=json,markdown")]
    [InlineData("--chart", "Breakdown,Treemap", "accumulatedCost", "--demo", "--chart:Breakdown,Treemap")]
    [InlineData("--metric", "0, 1", "dailyCosts", "--metric", "0, 1")]
    [InlineData("-t", "BillingMonthToDate,Custom", "what-if", "region", "-t", "BillingMonthToDate,Custom")]
    public void ListForAnOptionWithOneValue_IsRefused(string option, string value, params string[] args) =>
        OptionValues.FindError(args).ShouldBe($"'{value}' is not a valid value for {option}, as it takes one value. Use --help after the command to see its options.");

    [Fact]
    public async Task Program_RefusesAListOfFormats()
    {
        var result = await CommandRunner.RunProgram("accumulatedCost", "--demo", "--output", "Json,Markdown");

        result.ExitCode.ShouldBeOneOf(-1, 255);
        result.Error.ShouldContain("'Json,Markdown' is not a valid value for --output");
        result.Output.ShouldBeEmpty();
    }

    [Fact]
    public async Task Program_AcceptsASeparatorAsTheValue()
    {
        var inline = await CommandRunner.RunProgram("costByTag", "--demo", "--quiet", "--tag==", "-o", "json");

        inline.ExitCode.ShouldBe(0, inline.Error);
        inline.Output.ShouldStartWith("{");
        inline.Output.ShouldContain("\"=\": {");
    }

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
