using Deguffer.Core.Safety;

namespace Deguffer.Core.Starting;

/// <summary>The second Deguffer's half of <see cref="DesktopRelay"/>: open one thing, and say what came of it.</summary>
public static class RelayedStart
{
    /// <summary>
    /// Open <paramref name="start"/> on the calling thread, which is single-threaded, and answer the exit
    /// code that says what came of it.
    /// </summary>
    public static int Serve(ShellStart start)
    {
        // Passed on from the Deguffer the user is looking at, which may bring a window to the front.
        // Refused where that one was not in front, and then Windows flashes the new window instead.
        ShellCalls.AllowSetForegroundWindow(ShellCalls.AnyProcess);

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
