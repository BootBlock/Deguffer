using System.Runtime.InteropServices;
using Deguffer.Core.Safety;

namespace Deguffer.Core.Starting;

/// <summary>
/// Shows the Windows properties of an item.
///
/// <para>The shell answers as soon as the sheet is asked for, and runs it on a thread of its own in this
/// process, so the sheet goes when the process does.</para>
/// </summary>
internal static class PropertiesSheet
{
    /// <summary>
    /// Ask for the sheet of <paramref name="start"/> from the calling thread, which is single-threaded:
    /// zero, or Windows' error where it is not shown.
    /// </summary>
    public static int Show(ShellStart start) =>
        ShellCalls.Execute(ShellCalls.InvokeItem, "properties", start.File, null, start.Folder, out _) ? 0
        : Marshal.GetLastPInvokeError() is var error and not 0 ? error
        : Win32Error.InvalidFunction;

    /// <summary>
    /// Show the sheet, and return once the user has closed it, for a process that has nothing else to stay
    /// for. The shell's own threads take the process's reference for as long as they work, and the last one
    /// to let it go wakes this thread with a message.
    /// </summary>
    /// <exception cref="COMException">Windows would not make the reference.</exception>
    public static unsafe int ShowUntilClosed(ShellStart start)
    {
        // Unmanaged, because the shell's threads write to it for as long as the sheet is open.
        var users = (int*)NativeMemory.AllocZeroed(sizeof(int));

        try
        {
            Marshal.ThrowExceptionForHR(ShellCalls.SHCreateThreadRef(users, out var reference));
            ShellCalls.SetProcessReference(reference);

            var error = Show(start);

            // Only the sheet's own reference is left, so the count reaches none when the user closes it.
            ShellCalls.SetProcessReference(0);
            Marshal.Release(reference);

            while (Volatile.Read(ref *users) > 0 && ShellCalls.GetMessage(out var message, 0, 0, 0) > 0)
            {
                ShellCalls.DispatchMessage(message);
            }

            return error;
        }
        finally
        {
            NativeMemory.Free(users);
        }
    }
}
