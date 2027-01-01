using System.Reflection;
using Spectre.Console.Cli;

namespace AzureCostCli.Infrastructure;

/// <summary>
/// Finds options that need a value, but do not have one. Spectre.Console.Cli continues with the text "__default_command"
/// as the value, so the query would run with, say, that text as the dimension.
/// </summary>
public static class OptionValues
{
    /// <summary>All options of all commands that need a value, such as -o and --output.</summary>
    private static readonly HashSet<string> Options = typeof(OptionValues).Assembly.GetTypes()
        .Where(type => type.IsSubclassOf(typeof(CommandSettings)))
        .SelectMany(type => type.GetProperties())
        .Where(property => property.PropertyType != typeof(bool))
        .Select(property => property.GetCustomAttribute<CommandOptionAttribute>())
        .OfType<CommandOptionAttribute>()
        .SelectMany(option => option.LongNames.Select(name => "--" + name).Concat(option.ShortNames.Select(name => "-" + name)))
        .ToHashSet();

    /// <summary>Returns the message for the first option without a value, or null when there is none.</summary>
    public static string? FindError(IReadOnlyList<string> args)
    {
        if (args.Any(a => a is "-h" or "--help"))
            return null;

        for (var i = 0; i < args.Count && args[i] != "--"; i++)
        {
            var name = args[i].TrimEnd('=', ':');
            if (!Options.Contains(name))
                continue;

            // --option= has no value, and in --option --other the next one is not the value. A negative number is.
            var hasValue = name == args[i] && i + 1 < args.Count &&
                           !(args[i + 1] is ['-', var next, ..] && !char.IsDigit(next));
            if (!hasValue)
                return name == "--input"
                    ? "--input needs the name of a file, or - to read from the standard input."
                    : $"{name} needs a value. Use --help after the command to see its options.";

            i++;
        }

        return null;
    }
}
