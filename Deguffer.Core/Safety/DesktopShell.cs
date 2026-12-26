using System.Runtime.InteropServices;
using Deguffer.Core.Memory;
using Microsoft.Win32.SafeHandles;

namespace Deguffer.Core.Safety;

/// <summary>
/// The process that owns this session's Windows desktop, which is File Explorer unless the user chose
/// another shell. It runs with the rights the signed-in user's own programs have, so it answers what
/// those rights are, and a program started as its child gets them.
///
/// <para>Everything is asked of one open handle. The window is only how the process is found, so a
/// process identifier Windows gave to something else in the meantime is judged as what it now is.</para>
/// </summary>
internal sealed class DesktopShell : IDisposable
{
    private DesktopShell(SafeProcessHandle process, SafeAccessTokenHandle token)
    {
        Process = process;
        Token = token;
        IsElevated = IsElevatedToken(token);
    }

    /// <summary>Open for a process to be started as its child, and for nothing that changes it.</summary>
    public SafeProcessHandle Process { get; }

    public SafeAccessTokenHandle Token { get; }

    /// <summary>
    /// Whether the desktop itself has administrator rights, which it has where User Account Control is
    /// off and for the built-in Administrator account.
    /// </summary>
    public bool IsElevated { get; }

    /// <summary>
    /// The desktop's process, or null where the session has no desktop or Windows would not open it, as
    /// it will not for the desktop of another account.
    /// </summary>
    public static DesktopShell? Open()
    {
        if (WindowCalls.Instance.ShellWindow() is not { } window || WindowCalls.Instance.ProcessOf(window) is not { } id)
        {
            return null;
        }

        var process = ToolProcessNative.OpenProcess(
            ToolProcessNative.ProcessCreateProcess | ToolProcessNative.ProcessQueryLimitedInformation, inheritHandle: false, (uint)id);

        if (!process.IsInvalid)
        {
            if (TokenNative.OpenProcessToken(
                    process.DangerousGetHandle(), TokenNative.TokenQuery | TokenNative.TokenDuplicate, out var token))
            {
                return new DesktopShell(process, token);
            }

            token.Dispose();
        }

        process.Dispose();
        return null;
    }

    public void Dispose()
    {
        Token.Dispose();
        Process.Dispose();
    }

    /// <summary>
    /// Whether <paramref name="token"/> has administrator rights. One Windows will not describe is taken
    /// to have them, so nothing is started from a process nobody could judge.
    /// </summary>
    private static bool IsElevatedToken(SafeAccessTokenHandle token)
    {
        var elevation = TokenNative.Information(token, TokenNative.TokenElevation);

        if (elevation == 0)
        {
            return true;
        }

        try
        {
            return Marshal.ReadInt32(elevation) != 0;
        }
        finally
        {
            Marshal.FreeHGlobal(elevation);
        }
    }
}
