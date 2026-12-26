using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Deguffer.Core.Safety;

/// <summary>
/// The Win32 error codes Core names, each declared once. A code a native call answers is compared
/// against these rather than against a number, or a constant of its own.
/// </summary>
internal static class Win32Error
{
    /// <summary>Turns a call that failed into the exception that carries Windows' reason, read before any other call.</summary>
    /// <exception cref="Win32Exception"><paramref name="succeeded"/> is false.</exception>
    public static void ThrowIfFailed(bool succeeded)
    {
        if (!succeeded)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    /// <summary><c>ERROR_INVALID_FUNCTION</c>: what a file system answers for a call it does not implement.</summary>
    public const int InvalidFunction = 1;

    /// <summary><c>ERROR_FILE_NOT_FOUND</c>.</summary>
    public const int FileNotFound = 2;

    /// <summary><c>ERROR_PATH_NOT_FOUND</c>: a folder on the way to the name is not there.</summary>
    public const int PathNotFound = 3;

    /// <summary><c>ERROR_ACCESS_DENIED</c>.</summary>
    public const int AccessDenied = 5;

    /// <summary><c>ERROR_NOT_SUPPORTED</c>.</summary>
    public const int NotSupported = 50;

    /// <summary><c>ERROR_INVALID_PARAMETER</c>.</summary>
    public const int InvalidParameter = 87;

    /// <summary><c>ERROR_INSUFFICIENT_BUFFER</c>: the answer is longer than the buffer it was asked into.</summary>
    public const int InsufficientBuffer = 122;

    /// <summary><c>ERROR_DIR_NOT_EMPTY</c>: a folder held up by what is still inside it.</summary>
    public const int DirectoryNotEmpty = 145;

    /// <summary><c>ERROR_FILENAME_EXCED_RANGE</c>.</summary>
    public const int NameTooLong = 206;

    /// <summary><c>ERROR_MORE_DATA</c>: as <see cref="InsufficientBuffer"/>, from a call that says how long the answer is.</summary>
    public const int MoreData = 234;

    /// <summary><c>ERROR_CANCELLED</c>: the user declined the prompt for administrator rights.</summary>
    public const int Cancelled = 1223;

    /// <summary><c>ERROR_DIRECTORY</c>: a folder was asked for, and something else is at the name.</summary>
    public const int NotADirectory = 267;
}
