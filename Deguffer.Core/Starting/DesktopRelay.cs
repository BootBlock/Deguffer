using System.ComponentModel;
using System.Runtime.InteropServices;
using Deguffer.Core.Safety;
using Microsoft.Win32.SafeHandles;

namespace Deguffer.Core.Starting;

/// <summary>
/// Opens something from the ordinary Windows desktop while this process has administrator rights.
///
/// <para>What the shell opens gets the rights of the process that asked. So a second Deguffer asks,
/// started as a child of the desktop's own process, which is how it gets that process's rights, account
/// and environment. It opens the one thing, says what came of it, and has no window
/// (<see cref="RelayedStart"/>). An uninstaller that needs administrator rights then asks for them with
/// Windows' own prompt, and Deguffer still learns when it exits. The desktop's own scripting interface
/// would open it as well, and say neither whether it started nor when it ended.</para>
/// </summary>
/// <param name="program">Deguffer's own executable.</param>
/// <param name="folder">The folder the second Deguffer runs in.</param>
/// <param name="openDesktop">Finds the desktop. Null where there is none to start from.</param>
internal sealed class DesktopRelay(string program, string folder, Func<DesktopShell?> openDesktop)
{
    /// <summary>Said where there is no ordinary desktop to start from: never started from here instead.</summary>
    internal const string NoDesktop =
        "Deguffer runs as administrator, and could not open this with your ordinary rights. Close Deguffer, open it again "
        + "without administrator rights, and try again there.";

    /// <summary>Open <paramref name="start"/> from the desktop. Cancelling stops the wait, never the program.</summary>
    public async Task<ShellStartOutcome> RunAsync(ShellStart start, CancellationToken ct)
    {
        SafeProcessHandle relay;

        using (var desktop = openDesktop())
        {
            if (desktop is null or { IsElevated: true })
            {
                return new ShellStartOutcome.Refused(NoDesktop);
            }

            try
            {
                relay = StartFrom(desktop, start);
            }
            catch (Win32Exception ex)
            {
                return new ShellStartOutcome.Refused($"{NoDesktop} Windows says: {ex.Message}");
            }
        }

        return await ReplyAsync(relay).WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>It closes the handle itself, because a caller that stops waiting leaves this one waiting on it.</summary>
    private static async Task<ShellStartOutcome> ReplyAsync(SafeProcessHandle relay)
    {
        using (relay)
        {
            await ProcessExit.Of(relay).ConfigureAwait(false);
            return RelayReply.Read(ShellExecution.ExitCodeOf(relay));
        }
    }

    private unsafe SafeProcessHandle StartFrom(DesktopShell desktop, ShellStart start)
    {
        using var attributes = new ProcessStartAttributes(1);
        attributes.Add(ToolProcessNative.ProcThreadAttributeParentProcess, desktop.Process.DangerousGetHandle());

        var startup = new ToolProcessNative.StartupInfoEx
        {
            Cb = Marshal.SizeOf<ToolProcessNative.StartupInfoEx>(),
            AttributeList = attributes.List,
        };

        // The desktop's own variables. A child is otherwise given this process's, whoever its parent is.
        ThrowIfFailed(TokenNative.CreateEnvironmentBlock(out var environment, desktop.Token, inherit: false));

        try
        {
            var line = $"\"{program}\" {RelayRequest.CommandLineFor(start)}\0".ToCharArray();

            fixed (char* writable = line)
            {
                ThrowIfFailed(ToolProcessNative.CreateProcess(
                    program,
                    writable,
                    0,
                    0,
                    inheritHandles: false,
                    ToolProcessNative.ExtendedStartupInfoPresent | ToolProcessNative.CreateUnicodeEnvironment,
                    environment,
                    folder,
                    startup,
                    out var started));

                ToolProcessNative.CloseHandle(started.Thread);
                ShellCalls.AllowSetForegroundWindow((uint)started.ProcessId);
                return new SafeProcessHandle(started.Process, ownsHandle: true);
            }
        }
        finally
        {
            TokenNative.DestroyEnvironmentBlock(environment);
        }
    }

    private static void ThrowIfFailed(bool succeeded)
    {
        if (!succeeded)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }
}
