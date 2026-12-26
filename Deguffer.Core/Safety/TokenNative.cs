using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Deguffer.Core.Safety;

/// <summary>The Win32 calls a process's token is opened, read, reduced and started with.</summary>
internal static partial class TokenNative
{
    internal const uint TokenAssignPrimary = 0x0001;
    internal const uint TokenDuplicate = 0x0002;
    internal const uint TokenQuery = 0x0008;
    internal const uint TokenAdjustPrivileges = 0x0020;
    internal const uint TokenAdjustDefault = 0x0080;

    /// <summary><c>TOKEN_INFORMATION_CLASS</c>.</summary>
    internal const int TokenUser = 1;
    internal const int TokenOwner = 4;
    internal const int TokenDefaultDacl = 6;
    internal const int TokenElevation = 20;
    internal const int TokenIntegrityLevel = 25;

    /// <summary>
    /// <c>LUA_TOKEN</c>: the administrators group may only deny, and every privilege an ordinary
    /// account does not have is gone, which is how Windows makes the token an administrator signs in with.
    /// </summary>
    internal const uint LimitedUserToken = 0x4;

    /// <summary>This process, as the pseudo handle <c>GetCurrentProcess</c> is documented to answer.</summary>
    internal const nint ThisProcess = -1;

    /// <summary>
    /// One token information class, in unmanaged memory the caller frees, or zero where Windows would
    /// not answer. It is unmanaged memory rather than an array because the structures Windows returns
    /// point into their own buffer, and a pointer into a managed array is worth nothing once the call
    /// has returned.
    /// </summary>
    internal static nint Information(SafeAccessTokenHandle token, int informationClass)
    {
        // The documented protocol: the first call fails and reports the length it needed.
        GetTokenInformation(token, informationClass, 0, 0, out var needed);

        if (needed <= 0)
        {
            return 0;
        }

        var buffer = Marshal.AllocHGlobal(needed);

        if (GetTokenInformation(token, informationClass, buffer, needed, out _))
        {
            return buffer;
        }

        Marshal.FreeHGlobal(buffer);
        return 0;
    }

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool OpenProcessToken(nint process, uint access, out SafeAccessTokenHandle token);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(
        SafeAccessTokenHandle token, int informationClass, nint information, int length, out int needed);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetTokenInformation(
        SafeAccessTokenHandle token, int informationClass, nint information, int length);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CreateRestrictedToken(
        SafeAccessTokenHandle token,
        uint flags,
        uint disabledCount,
        nint disabled,
        uint deletedCount,
        nint deleted,
        uint restrictedCount,
        nint restricted,
        out SafeAccessTokenHandle reduced);

    [LibraryImport("advapi32.dll", EntryPoint = "CreateProcessAsUserW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static unsafe partial bool CreateProcessAsUser(
        SafeAccessTokenHandle token,
        string applicationName,
        char* commandLine,
        nint processAttributes,
        nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags,
        nint environment,
        string currentDirectory,
        in ToolProcessNative.StartupInfoEx startupInfo,
        out ToolProcessNative.ProcessInformation processInformation);

    [LibraryImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CreateEnvironmentBlock(
        out nint environment, SafeAccessTokenHandle token, [MarshalAs(UnmanagedType.Bool)] bool inherit);

    [LibraryImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DestroyEnvironmentBlock(nint environment);
}
