using System.Runtime.InteropServices;
using Deguffer.Core.Safety;
using Microsoft.Win32.SafeHandles;

namespace Deguffer.Core.Starting;

/// <summary>
/// Opens something through the shell from this process, which gives it this process's rights.
/// </summary>
internal static class ShellExecution
{
    /// <summary>
    /// Open <paramref name="start"/>, on a thread of its own: the shell needs a single-threaded
    /// apartment, and can take as long as a prompt for administrator rights stays unanswered.
    /// Cancelling stops the wait, never the program.
    /// </summary>
    public static async Task<ShellStartOutcome> RunAsync(ShellStart start, CancellationToken ct)
    {
        if (start.Verb is ShellVerb.Properties)
        {
            // The sheet stays until the user closes it or Deguffer, so there is nothing to wait for.
            RunApart(() => PropertiesSheet.Show(start));
            return new ShellStartOutcome.Opened();
        }

        var opened = new TaskCompletionSource<(int Error, SafeProcessHandle? Process)>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunApart(() => opened.SetResult(Open(start)));

        return await FinishAsync(opened.Task).WaitAsync(ct).ConfigureAwait(false);
    }

    private static void RunApart(ThreadStart work)
    {
        var thread = new Thread(work) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>
    /// Open <paramref name="start"/> from the calling thread, which is single-threaded, and answer
    /// Windows' error, or zero with the process to watch, or none where there is nothing to watch: the
    /// start is not watched, or the shell handed it to a program that was already running.
    /// </summary>
    public static (int Error, SafeProcessHandle? Process) Open(ShellStart start)
    {
        if (!ShellCalls.Execute(ShellCalls.OpenAndHandBack, verb: null, start.File, start.Arguments, start.Folder, out var handle))
        {
            // Never zero for a refusal, so one Windows gave no reason for is not read as success.
            return (Marshal.GetLastPInvokeError() is var error and not 0 ? error : Win32Error.InvalidFunction, null);
        }

        if (handle == 0)
        {
            return (0, null);
        }

        var process = new SafeProcessHandle(handle, ownsHandle: true);

        if (start.After is AfterStart.Watched)
        {
            return (0, process);
        }

        process.Dispose();
        return (0, null);
    }

    /// <summary>
    /// What came of the start once the shell has answered and a watched process has exited. It closes the
    /// process's handle itself, because a caller that stops waiting leaves this one to finish.
    /// </summary>
    private static async Task<ShellStartOutcome> FinishAsync(Task<(int Error, SafeProcessHandle? Process)> opened)
    {
        var (error, process) = await opened.ConfigureAwait(false);

        if (error != 0)
        {
            return ShellStartOutcome.Of(error);
        }

        if (process is null)
        {
            return new ShellStartOutcome.Opened();
        }

        using (process)
        {
            await ProcessExit.Of(process).ConfigureAwait(false);
            return new ShellStartOutcome.Exited(ExitCodeOf(process));
        }
    }

    /// <summary>The code an exited process left, or null where Windows would not say.</summary>
    public static int? ExitCodeOf(SafeProcessHandle process) =>
        ToolProcessNative.GetExitCodeProcess(process, out var code) ? unchecked((int)code) : null;
}
