using Deguffer.Core.Safety;

namespace Deguffer.Core.Starting;

/// <summary>The second Deguffer's half of <see cref="DesktopRelay"/>: open one thing, and say what came of it.</summary>
public static class RelayedStart
{
    /// <summary>
    /// Open <paramref name="start"/> on the calling thread, which is single-threaded, and answer the exit
    /// code that says what came of it.
    /// </summary>
    public static int Serve(ShellStart start) => Serve(start, Environment.IsPrivilegedProcess);

    /// <param name="isElevated">
    /// Whether this process has administrator rights, which <see cref="DesktopRelay"/> never gives it. One
    /// that has them was started by somebody else, and would open their file with them.
    /// </param>
    internal static int Serve(ShellStart start, bool isElevated)
    {
        if (isElevated)
        {
            return RelayReply.ForError(Win32Error.AccessDenied);
        }

        // Passed on from the Deguffer the user is looking at, which may bring a window to the front.
        // Refused where that one was not in front, and then Windows flashes the new window instead.
        ShellCalls.AllowSetForegroundWindow(ShellCalls.AnyProcess);

        if (start.Verb is ShellVerb.Properties)
        {
            return PropertiesSheet.ShowUntilClosed(start) is var refused and not 0 ? RelayReply.ForError(refused) : RelayReply.ForOpened;
        }

        var (error, process) = ShellExecution.Open(start);

        if (error != 0)
        {
            return RelayReply.ForError(error);
        }

        if (process is null)
        {
            return RelayReply.ForOpened;
        }

        using (process)
        {
            ProcessExit.WaitFor(process);
            return RelayReply.ForExit(ShellExecution.ExitCodeOf(process));
        }
    }
}
