using System.Text.Json;
using AzureCostCli.CostApi;
using Shouldly;
using Xunit;

namespace AzureCostCli.Tests.CostApi;

public class ParseTagsTests
{
    private static JsonElement[] Tags(params string[] values) =>
        JsonSerializer.SerializeToElement(values).EnumerateArray().ToArray();

    [Fact]
    public void ParseTags_SimpleTag()
    {
        var tags = AzureCostApiRetriever.ParseTags(Tags("\"CostCenter\":\"IT\""));
        tags["CostCenter"].ShouldBe("IT");
    }

    [Fact]
    public void ParseTags_ValueContainingColons_IsKeptIntact()
    {
        var tags = AzureCostApiRetriever.ParseTags(Tags(
            "\"url\":\"https://example.com:8080/x\"",
            "\"created\":\"2026-12-09T10:30:00Z\""));

        tags["url"].ShouldBe("https://example.com:8080/x");
        tags["created"].ShouldBe("2026-12-09T10:30:00Z");
    }

    [Fact]
    public void ParseTags_EmptyValue_AndMalformedEntries()
    {
        var tags = AzureCostApiRetriever.ParseTags(Tags("\"empty\":\"\"", "nocolon", "", ":novalue", null!));

        tags.Count.ShouldBe(1);
        tags["empty"].ShouldBe("");
    }

    [Fact]
    public void ParseTags_KeyContainingColon_IsKeptIntact()
    {
        var tags = AzureCostApiRetriever.ParseTags(Tags("\"app:tier\":\"web\"", "\"a:b\":\"c:d\""));

        tags["app:tier"].ShouldBe("web");
        tags["a:b"].ShouldBe("c:d");
    }

    [Fact]
    public void ParseTags_UnquotedInput_SplitsOnFirstColon()
    {
        var tags = AzureCostApiRetriever.ParseTags(Tags("env:prod:eu"));
        tags["env"].ShouldBe("prod:eu");
    }

    [Fact]
    public void ParseTags_PreservesWhitespaceInsideQuotes()
    {
        var tags = AzureCostApiRetriever.ParseTags(Tags("\"k\":\"  v  \""));
        tags["k"].ShouldBe("  v  ");
    }
}
