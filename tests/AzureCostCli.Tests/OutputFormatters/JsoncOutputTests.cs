using System.Text.Json;
using AzureCostCli.Commands;
using AzureCostCli.Commands.CostByResource;
using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using Shouldly;
using Spectre.Console;
using Xunit;

namespace AzureCostCli.Tests.OutputFormatters;

[Collection("ConsoleOutputTests")]
public class JsoncOutputTests
{
    private const string LongResourceId =
        "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-with-a-long-name/providers/Microsoft.Compute/virtualMachines/vm-with-a-long-name";

    [Theory]
    [InlineData(40)]
    [InlineData(80)]
    [InlineData(400)]
    public async Task Jsonc_IsValidJsonWithUnchangedValues_AtAnyConsoleWidth(int width)
    {
        const string tagValue = "a \"quoted\" value, with [brackets], C:\\path and enough words to wrap at a space";

        var output = await RenderJsonc(width, ColorSystemSupport.NoColors, AnsiSupport.No, tagValue);

        // Line breaks inserted inside a string value make the document unparsable.
        using var doc = Should.NotThrow(() => JsonDocument.Parse(output));
        var resource = doc.RootElement[0];
        resource.GetProperty("ResourceId").GetString().ShouldBe(LongResourceId);
        resource.GetProperty("Tags").GetProperty("note").GetString().ShouldBe(tagValue);
    }

    [Fact]
    public async Task Jsonc_UsesTheSameIndentationAsJson()
    {
        var output = await RenderJsonc(400, ColorSystemSupport.NoColors, AnsiSupport.No, "value");

        output.ReplaceLineEndings("\n").ShouldStartWith("[\n  {\n    \"Cost\": 10,");
    }

    [Fact]
    public async Task Jsonc_StillWritesColors_WhenConsoleSupportsThem()
    {
        var output = await RenderJsonc(80, ColorSystemSupport.TrueColor, AnsiSupport.Yes, "value");

        output.ShouldContain("\u001b[");
        output.ShouldContain(LongResourceId);
    }

    private static async Task<string> RenderJsonc(int width, ColorSystemSupport colors, AnsiSupport ansi, string tagValue)
    {
        var resource = new CostResourceItem(10, 10, LongResourceId, "Microsoft.Compute/virtualMachines", "westeurope",
            "Usage", "rg-with-a-long-name", "Azure", "Virtual Machines", "Standard", "D2s v3",
            new Dictionary<string, string> { ["note"] = tagValue }, "EUR");

        var originalConsole = AnsiConsole.Console;
        using var writer = new StringWriter();
        try
        {
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Ansi = ansi,
                ColorSystem = colors,
                Interactive = InteractionSupport.No,
                Out = new AnsiConsoleOutput(writer)
            });
            AnsiConsole.Console.Profile.Width = width;

            await new JsonOutputFormatter().WriteCostByResource(
                new CostByResourceSettings { Output = OutputFormat.Jsonc }, [resource], 1, 10, "EUR");
        }
        finally
        {
            AnsiConsole.Console = originalConsole;
        }

        return writer.ToString();
    }
}
