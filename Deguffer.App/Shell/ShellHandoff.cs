namespace Deguffer.App.Shell;

/// <summary>
/// The hand-offs to Windows that a page's row menu makes and that change nothing: show a file in File
/// Explorer, open its properties, and copy text. Each returns null on success, or a sentence for the
/// user.
///
/// <para>A record of delegates rather than calls to <see cref="ShellActions"/> and
/// <see cref="ClipboardText"/>, so a view-model's tests can see what it handed over without a File
/// Explorer window or the real clipboard.</para>
/// </summary>
/// <param name="Reveal">Show a file selected in its folder.</param>
/// <param name="Properties">Open a file's Windows properties.</param>
/// <param name="Copy">Put text on the clipboard, which may wait a moment for another program to let go of it.</param>
public sealed record ShellHandoff(
    Func<string, Task<string?>> Reveal,
    Func<string, Task<string?>> Properties,
    Func<string, CancellationToken, Task<string?>> Copy)
{
    public static ShellHandoff Windows { get; } = new(
        path => ShellActions.Default.RevealAsync(path, isDirectory: false),
        ShellActions.Default.PropertiesAsync,
        ClipboardText.PutAsync);
}
