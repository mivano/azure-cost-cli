using System.Reflection;
using Spectre.Console.Cli;

namespace AzureCostCli.Infrastructure;

/// <summary>
/// Finds options that need a value, but do not have one, or have a list where only one value is possible.
/// Without a value, Spectre.Console.Cli continues with the text "__default_command", so the query would run with, say, that
/// text as the dimension. It adds up the numbers of the names in a list, so Json,Markdown would become Text.
/// </summary>
public static class OptionValues
{
    /// <summary>All options of all commands that need a value, such as -o and --output.</summary>
    private static readonly HashSet<string> Options = FindOptions(type => type != typeof(bool));

    /// <summary>The options of which the value is one of a few names.</summary>
    private static readonly HashSet<string> EnumOptions = FindOptions(type => type.IsEnum);

    /// <summary>
    /// The options for which an empty value, such as of a variable that is not set, would silently be the same as leaving
    /// the option out: a limit that is not checked, or the costs of another period, subscription or resource group.
    /// </summary>
    private static readonly HashSet<string> NonEmptyOptions =
    [
        .. FindOptions(type => Nullable.GetUnderlyingType(type) != null), // Dates, numbers and the subscription
        "-g", "--resource-group", "-b", "--billing-account", "-e", "--enrollment-account", "--input", "--compare-from", "--compare-to"
    ];

    private static HashSet<string> FindOptions(Func<Type, bool> hasType) => typeof(OptionValues).Assembly.GetTypes()
        .Where(type => type.IsSubclassOf(typeof(CommandSettings)))
        .SelectMany(type => type.GetProperties())
        .Where(property => hasType(property.PropertyType))
        .Select(property => property.GetCustomAttribute<CommandOptionAttribute>())
        .OfType<CommandOptionAttribute>()
        .SelectMany(option => option.LongNames.Select(name => "--" + name).Concat(option.ShortNames.Select(name => "-" + name)))
        .ToHashSet();

    /// <summary>Returns the message for the first option without a value or with a list, or null when there is none.</summary>
    public static string? FindError(IReadOnlyList<string> args)
    {
        if (args.Any(a => a is "-h" or "--help"))
            return null;

        for (var i = 0; i < args.Count && args[i] != "--"; i++)
        {
            // The value can also be in the same argument, as in --option=value. It can be a separator itself, as in --tag==.
            var separator = args[i].IndexOfAny(['=', ':']);
            var name = separator < 0 ? args[i] : args[i][..separator];
            if (!Options.Contains(name))
                continue;

            string? value;
            if (separator >= 0)
                value = separator + 1 < args[i].Length ? args[i][(separator + 1)..] : null;
            else // In --option --other, the next one is not the value. A negative number is.
                value = ++i < args.Count && !(args[i] is ['-', var next, ..] && !char.IsDigit(next)) ? args[i] : null;

            if (value == null || (NonEmptyOptions.Contains(name) && string.IsNullOrWhiteSpace(value)))
                return name == "--input"
                    ? "--input needs the name of a file, or - to read from the standard input."
                    : $"{name} needs a value. Use --help after the command to see its options.";

            if (EnumOptions.Contains(name) && value.Contains(','))
                return $"'{value}' is not a valid value for {name}, as it takes one value. Use --help after the command to see its options.";
        }

        return null;
    }
}
