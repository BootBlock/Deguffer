using System.ComponentModel;
using Deguffer.Core.Safety;

namespace Deguffer.Core.Starting;

/// <summary>What becomes of a program once it has started.</summary>
public enum AfterStart
{
    /// <summary>It is the user's, and nobody waits for it.</summary>
    LeftRunning,

    /// <summary>It is waited for until it exits, with no deadline.</summary>
    Watched,
}

/// <summary>What the Windows shell is asked to do with an item.</summary>
public enum ShellVerb
{
    /// <summary>Open it as a double-click does.</summary>
    Open,

    /// <summary>
    /// Show its Windows properties. The shell runs the sheet on the thread that asked and returns when the
    /// user closes it, and reports a failure itself.
    /// </summary>
    Properties,
}

/// <summary>
/// A program, document, folder or address to open for the user, as the Windows shell opens it.
/// </summary>
/// <param name="File">
/// What to open, by full path, or a whole address with its scheme. The shell looks for a bare name in the current folder first, which can
/// be one any program may write to.
/// </param>
/// <param name="Arguments">What the program is given, or empty.</param>
/// <param name="Folder">The folder it starts in, by full path, never left to be Deguffer's own.</param>
/// <param name="After">Whether it is watched.</param>
public sealed record ShellStart(string File, string Arguments, string Folder, AfterStart After)
{
    public ShellVerb Verb { get; init; }
}

/// <summary>What came of a <see cref="ShellStart"/>.</summary>
public abstract record ShellStartOutcome
{
    private ShellStartOutcome()
    {
    }

    /// <summary>What a refusal with Windows' error <paramref name="error"/> comes to.</summary>
    internal static ShellStartOutcome Of(int error) =>
        error == Win32Error.Cancelled ? new Declined() : new Refused(new Win32Exception(error).Message);

    /// <summary>It was opened, and nothing more is known of it: nobody was to watch it, or the shell had no process to watch.</summary>
    public sealed record Opened : ShellStartOutcome;

    /// <summary>It was watched until it exited.</summary>
    /// <param name="Code">The exit code, or null where Windows would not say.</param>
    public sealed record Exited(int? Code) : ShellStartOutcome;

    /// <summary>The user declined the prompt for administrator rights, so it did not start.</summary>
    public sealed record Declined : ShellStartOutcome;

    /// <summary>It did not start.</summary>
    /// <param name="Reason">Why, in Windows' own words where they are Windows'.</param>
    public sealed record Refused(string Reason) : ShellStartOutcome;
}
