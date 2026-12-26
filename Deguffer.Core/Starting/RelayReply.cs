using Deguffer.Core.Safety;

namespace Deguffer.Core.Starting;

/// <summary>
/// What the second Deguffer says came of its request, which it can only say through its exit code: a
/// child of the desktop shares no output with the Deguffer that asked for it.
///
/// <para>A watched program's own exit code is passed on as it is. Deguffer's own answers are in the
/// range Windows leaves to applications, which no error or status of Windows' uses.</para>
/// </summary>
internal static class RelayReply
{
    private const uint Mark = 0xEDE6_0000;
    private const uint RefusedMark = 0xEDE7_0000;
    private const uint MarkMask = 0xFFFF_0000;

    private const uint Opened = Mark;
    private const uint ExitedUnread = Mark | 1;

    /// <summary>What .NET exits with when nothing caught an exception, so the request was never finished.</summary>
    private const uint UnhandledException = 0xE043_4352;

    public static int ForOpened => unchecked((int)Opened);

    /// <summary>Windows' error, which is never more than sixteen bits for a refused start.</summary>
    public static int ForError(int error) =>
        unchecked((int)(RefusedMark | (error is > 0 and <= 0xFFFF ? (uint)error : Win32Error.InvalidFunction)));

    public static int ForExit(int? code) => code ?? unchecked((int)ExitedUnread);

    /// <param name="after">What was asked. A program that was not to be watched has no exit code to pass on.</param>
    public static ShellStartOutcome Read(int? reply, AfterStart after)
    {
        // Nobody could read it, which says nothing of the program either way.
        if (reply is not { } answered)
        {
            return after is AfterStart.Watched ? new ShellStartOutcome.Exited(null) : new ShellStartOutcome.Opened();
        }

        var code = unchecked((uint)answered);

        return code switch
        {
            Opened => new ShellStartOutcome.Opened(),
            ExitedUnread => new ShellStartOutcome.Exited(null),
            _ when (code & MarkMask) == RefusedMark => ShellStartOutcome.Of((int)(code & ~MarkMask)),
            _ when code == UnhandledException || after is AfterStart.LeftRunning => new ShellStartOutcome.Refused("Deguffer could not open it from the Windows desktop."),
            _ => new ShellStartOutcome.Exited(answered),
        };
    }
}
