using Deguffer.Core.Safety;
using Deguffer.Core.Starting;

namespace Deguffer.App.Shell;

/// <summary>
/// The three things Explore does with an item that are not a deletion: open it, show it where it
/// lives, and put the Windows properties sheet on it. The pages open their links through it as well. The Startup page's row menu shows a file and
/// opens its properties through the same two (see <see cref="ShellHandoff"/>).
///
/// <para>None of them changes anything on disk, which is why none of them is behind
/// <see cref="Deguffer.Core.Exploring.Acting.ExploreActionPolicy"/>. §7.1 constrains what Explore
/// <em>acts on</em>, and the acting it constrains is the removal — refusing to open a folder that
/// Explorer will open anyway would be theatre rather than safety.</para>
///
/// <para>What is opened gets the rights the user's own programs have, also where Deguffer runs as
/// administrator (<see cref="ShellStarter"/>). Each returns what went wrong rather than
/// throwing: a file whose association has been removed, and a path that vanished between the scan
/// and the click, are both ordinary on a machine Explore is pointed at.</para>
/// </summary>
/// <param name="shell">Opens what it is given.</param>
/// <param name="system">Where Windows is.</param>
public sealed class ShellActions(IShellStarter shell, ISystemDirectories system)
{
    public static ShellActions Default { get; } = new(ShellStarter.Default, SystemDirectories.Current);

    /// <summary>
    /// Open the item with whatever handles it: the default program for a file, an Explorer window
    /// for a folder. Null on success, or a sentence for the user.
    /// </summary>
    public Task<string?> OpenAsync(string path) => StartAsync(path, display =>

        // In the item's own folder, which is where File Explorer starts a program it opens.
        new ShellStart(display, string.Empty, Path.GetDirectoryName(display) ?? display, AfterStart.LeftRunning));

    /// <summary>
    /// Show the item where it lives: Explorer at the parent with a file selected, and at the folder
    /// itself for a folder. Null on success, or a sentence for the user.
    /// </summary>
    public Task<string?> RevealAsync(string path, bool isDirectory) => StartAsync(path, display =>

        // Quoted, because a path with a space in it is the ordinary case and Explorer parses this
        // argument itself. The comma after /select is Explorer's own syntax and is not a typo.
        new ShellStart(
            Path.Combine(system.WindowsDirectory, "explorer.exe"),
            isDirectory ? $"\"{display}\"" : $"/select,\"{display}\"",
            system.WindowsDirectory,
            AfterStart.LeftRunning));

    /// <summary>
    /// The standard Windows properties sheet. Null once the shell has been asked: the sheet stays up until
    /// the user closes it, and Windows reports a failure of its own.
    /// </summary>
    public Task<string?> PropertiesAsync(string path) => StartAsync(path, display =>
        new ShellStart(display, string.Empty, system.WindowsDirectory, AfterStart.LeftRunning) { Verb = ShellVerb.Properties });

    /// <summary>Open a web page or a page of Windows Settings. Null on success, or a sentence for the user.</summary>
    public Task<string?> OpenAsync(Uri address) =>
        StartAsync(new ShellStart(address.AbsoluteUri, string.Empty, system.WindowsDirectory, AfterStart.LeftRunning));

    /// <summary>
    /// The display form, always. Every one of these hands the path to another program's command
    /// line or to the shell namespace, and neither accepts the extended-length prefix §6.3 requires
    /// of a filesystem call — <see cref="Deguffer.Core.Execution.IRecycleBin"/> says the same of the
    /// Recycle Bin. Normalised on the way through for the same reason it is there: a value carrying
    /// a <c>..</c> segment would open a directory nobody pointed at.
    /// </summary>
    private static string Display(string path) => LongPath.Display(LongPath.Extended(path));

    private async Task<string?> StartAsync(string path, Func<string, ShellStart> startFor)
    {
        ShellStart start;

        try
        {
            start = startFor(Display(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            // A path LongPath refused to resolve, which is ordinary on a machine Explore is pointed at.
            return ex.Message;
        }

        return await StartAsync(start);
    }

    private async Task<string?> StartAsync(ShellStart start) =>

        // Nothing to cancel: the item is left running, so this waits only for the shell to take it.
        await shell.RunAsync(start, CancellationToken.None) switch
        {
            ShellStartOutcome.Refused refused => refused.Reason,
            ShellStartOutcome.Declined => "It did not open, because the administrator prompt was declined.",
            _ => null,
        };
}
