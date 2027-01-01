using System.Globalization;
using System.Runtime.CompilerServices;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace AzureCostCli.Tests.OutputFormatters;

/// <summary>Captures console output, independent of the culture and the terminal in which the tests run.</summary>
internal static class ConsoleCapture
{
    /// <summary>
    /// Creates the default console before a test redirects Console.Out. AnsiConsole creates it on first use and keeps the
    /// writer, so otherwise it can stay bound to the disposed writer of the first test.
    /// </summary>
    [ModuleInitializer]
    internal static void CreateDefaultConsole() => _ = AnsiConsole.Console;

    public static string Render(IRenderable renderable, int width, bool color = false, bool unicode = true, bool ansi = true) =>
        Run(width, color, () =>
        {
            AnsiConsole.Write(renderable);
            return Task.CompletedTask;
        }, unicode, ansi).GetAwaiter().GetResult();

    public static async Task<string> Run(int width, bool color, Func<Task> write, bool unicode = true, bool ansi = true)
    {
        var originalConsole = AnsiConsole.Console;
        var originalCulture = CultureInfo.CurrentCulture;
        using var writer = new StringWriter();
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Ansi = color && ansi ? AnsiSupport.Yes : AnsiSupport.No,
                ColorSystem = color ? ColorSystemSupport.TrueColor : ColorSystemSupport.NoColors,
                Out = new AnsiConsoleOutput(writer),
                // Otherwise Spectre.Console turns ANSI codes on when the tests run in GitHub Actions.
                Enrichment = new ProfileEnrichment { UseDefaultEnrichers = false }
            });
            AnsiConsole.Console.Profile.Width = width;
            AnsiConsole.Console.Profile.Capabilities.Unicode = unicode;
            await write();
        }
        finally
        {
            AnsiConsole.Console = originalConsole;
            CultureInfo.CurrentCulture = originalCulture;
        }

        return writer.ToString();
    }
}
