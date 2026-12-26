using System.Runtime.InteropServices;

namespace Deguffer.Core.Starting;

/// <summary>The Win32 calls a program or a document is opened through, as File Explorer opens it.</summary>
public static partial class ShellCalls
{
    /// <summary>
    /// <c>SEE_MASK_NOCLOSEPROCESS | SEE_MASK_NOASYNC | SEE_MASK_FLAG_NO_UI</c>: hand back the process,
    /// finish before returning because the calling thread may end, and report a failure to the caller
    /// rather than in a box of the shell's own.
    /// </summary>
    internal const uint OpenAndHandBack = 0x0040 | 0x0100 | 0x0400;

    /// <summary><c>SEE_MASK_INVOKEIDLIST</c>, without which the properties verb does not resolve.</summary>
    private const uint InvokeItem = 0x000C;

    private const int ShowNormal = 1;

    /// <summary><c>ASFW_ANY</c>.</summary>
    internal const uint AnyProcess = uint.MaxValue;

    /// <summary>
    /// Show the Windows properties sheet of <paramref name="path"/>. The sheet runs its message loop on
    /// the calling thread, and the shell reports a failure itself.
    /// </summary>
    public static void ShowProperties(string path) => Execute(InvokeItem, "properties", path, null, null, out _);

    /// <summary>Whether the shell took it. The reason it did not is the last error.</summary>
    /// <param name="process">The started process, which the caller closes, or zero where there is none.</param>
    internal static unsafe bool Execute(
        uint mask, string? verb, string file, string? parameters, string? directory, out nint process)
    {
        fixed (char* verbText = verb)
        fixed (char* fileText = file)
        fixed (char* parametersText = parameters)
        fixed (char* directoryText = directory)
        {
            var info = new ExecuteInfo
            {
                Size = sizeof(ExecuteInfo),
                Mask = mask,
                Verb = (nint)verbText,
                File = (nint)fileText,
                Parameters = (nint)parametersText,
                Directory = (nint)directoryText,
                Show = ShowNormal,
            };

            var taken = ShellExecuteEx(ref info);
            process = info.Process;
            return taken;
        }
    }

    /// <summary>Lets <paramref name="processId"/> bring its window in front of this process's.</summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool AllowSetForegroundWindow(uint processId);

    [LibraryImport("shell32.dll", EntryPoint = "ShellExecuteExW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShellExecuteEx(ref ExecuteInfo info);

    /// <summary><c>SHELLEXECUTEINFOW</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ExecuteInfo
    {
        public int Size;
        public uint Mask;
        public nint Window;
        public nint Verb;
        public nint File;
        public nint Parameters;
        public nint Directory;
        public int Show;
        public nint InstanceApp;
        public nint IdList;
        public nint Class;
        public nint KeyClass;
        public uint HotKey;
        public nint Icon;
        public nint Process;
    }
}
