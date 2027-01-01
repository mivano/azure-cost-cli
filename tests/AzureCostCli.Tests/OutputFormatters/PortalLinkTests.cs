using AzureCostCli.Commands.CostByResource;
using AzureCostCli.Commands.CostByTag;
using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using AzureCostCli.OutputFormatters.SpectreConsole;
using Shouldly;
using Spectre.Console;
using Xunit;

namespace AzureCostCli.Tests.OutputFormatters;

[Collection("ConsoleOutputTests")]
public class PortalLinkTests
{
    private const string PublicCloud = "https://management.azure.com/";
    private const string ResourceId = "/subscriptions/sub/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm1";

    [Theory]
    [InlineData(PublicCloud, "https://portal.azure.com")]
    [InlineData("https://management.usgovcloudapi.net/", "https://portal.azure.us")]
    [InlineData("https://management.chinacloudapi.cn", "https://portal.azure.cn")]
    public void GetUrl_UsesPortalOfTheCloud(string costApiAddress, string portal) =>
        PortalLink.GetUrl(ResourceId, costApiAddress).ShouldBe($"{portal}/#resource{ResourceId}");

    [Theory]
    [InlineData("", PublicCloud)]
    [InlineData("vm1", PublicCloud)]
    [InlineData(ResourceId, "https://localhost:5001/")]
    [InlineData(ResourceId, "not a url")]
    public void GetUrl_ReturnsNull_WhenThereIsNothingToLinkTo(string resourceId, string costApiAddress) =>
        PortalLink.GetUrl(resourceId, costApiAddress).ShouldBeNull();

    [Fact]
    public void GetUrl_ReturnsNull_ForTheDemoData() =>
        PortalLink.GetUrl($"/subscriptions/{DemoCostRetriever.SubscriptionId}/resourceGroups/rg/providers/p/t/vm1", PublicCloud).ShouldBeNull();

    [Fact]
    public void GetUrl_EscapesSpecialCharacters() =>
        PortalLink.GetUrl("/subscriptions/sub/a name [x]", PublicCloud)
            .ShouldBe("https://portal.azure.com/#resource/subscriptions/sub/a%20name%20%5Bx%5D");

    [Theory]
    [InlineData("resource")]
    [InlineData("resource-meters")]
    [InlineData("tag")]
    public async Task ConsoleTables_LinkResourceNames_WhenTerminalSupportsLinks(string report)
    {
        var output = await Render(report, links: true, ResourceId);

        output.ShouldContain($"https://portal.azure.com/#resource{ResourceId}");
        output.ShouldContain("vm1");
    }

    [Theory]
    [InlineData("resource")]
    [InlineData("resource-meters")]
    [InlineData("tag")]
    public async Task ConsoleTables_ShowOnlyTheName_WhenTerminalDoesNotSupportLinks(string report)
    {
        var output = await Render(report, links: false, "/subscriptions/sub/vm [x]");

        output.ShouldNotContain("portal.azure.com");
        output.ShouldContain("vm [x]");
    }

    private static async Task<string> Render(string report, bool links, string resourceId)
    {
        var resource = new CostResourceItem(10, 10, resourceId, "type", "westeurope", "Usage", "rg", "Azure",
            "Virtual Machines", "Standard", "D2s v3", new Dictionary<string, string>(), "EUR");

        var originalConsole = AnsiConsole.Console;
        using var writer = new StringWriter();
        try
        {
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Ansi = links ? AnsiSupport.Yes : AnsiSupport.No,
                ColorSystem = ColorSystemSupport.NoColors,
                Out = new AnsiConsoleOutput(writer)
            });
            AnsiConsole.Console.Profile.Width = 200;
            AnsiConsole.Console.Profile.Capabilities.Links = links;

            var formatter = new ConsoleOutputFormatter();
            if (report == "tag")
                await formatter.WriteCostByTag(new CostByTagSettings { Tags = ["env"] },
                    new() { ["env"] = new() { ["prod"] = [resource] } });
            else
                await formatter.WriteCostByResource(
                    new CostByResourceSettings { ExcludeMeterDetails = report == "resource" }, [resource], 1, 10, "EUR");
        }
        finally
        {
            AnsiConsole.Console = originalConsole;
        }

        return writer.ToString();
    }
}
