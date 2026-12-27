using AzureCostCli.OutputFormatters.SpectreConsole;

namespace AzureCostCli.Infrastructure;

/// <summary>
/// Tells the user that the tool is waiting. Uses the status spinner when there is one, and stderr otherwise.
/// Never writes to stdout, as that can be piped to a file or another tool.
/// </summary>
public static class WaitNotifier
{
    private static readonly AsyncLocal<StatusContext?> ActiveStatus = new();

    /// <summary>Set by --quiet to suppress all messages.</summary>
    public static bool Quiet { get; set; }

    /// <summary>Shows the messages in this status spinner, for the rest of the current async method.</summary>
    internal static void UseStatus(StatusContext status) => ActiveStatus.Value = status;

    /// <summary>Shows the message while waiting, and restores the previous status afterwards.</summary>
    public static async Task ShowWhile(string message, Func<Task> wait)
    {
        var status = Quiet ? null : ActiveStatus.Value;
        if (status == null)
        {
            Write(message);
            await wait();
            return;
        }

        var previous = status.Status;
        status.Status = message;
        try
        {
            await wait();
        }
        finally
        {
            status.Status = previous;
        }
    }

    /// <summary>Writes a message to stderr, unless --quiet is set.</summary>
    public static void Write(string message)
    {
        if (!Quiet)
            Console.Error.WriteLine(message);
    }
}
