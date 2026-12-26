using Deguffer.Core.Safety;
using Deguffer.Core.Starting;

namespace Deguffer.Core.InstalledApps;

/// <summary>What starting an uninstaller came to.</summary>
public sealed record LaunchOutcome(bool Started, string Message);

/// <summary>
/// Starts an uninstaller and waits for it, behind a seam so the uninstall flow is proved without
/// running one.
/// </summary>
public interface IUninstallLauncher
{
    /// <summary>
    /// Start <paramref name="launch"/> as Windows would and wait, with no deadline, until it exits.
    /// Cancelling stops the wait, never the uninstaller.
    /// </summary>
    Task<LaunchOutcome> RunAsync(UninstallLaunch launch, CancellationToken ct);
}

/// <inheritdoc />
/// <remarks>
/// Through the shell, so an uninstaller that needs administrator rights asks for them itself:
/// <c>CreateProcess</c> fails such a program with <c>ERROR_ELEVATION_REQUIRED</c>. And with no
/// deadline, because an uninstaller's questions wait for a person (§7.3).
/// </remarks>
/// <param name="shell">Opens it with the rights the user's own programs have.</param>
/// <param name="folder">
/// Where it starts: Windows' system folder, as Windows' own list of programs starts it, so it loads
/// nothing from a folder that only happened to be Deguffer's.
/// </param>
public sealed class ShellUninstallLauncher(IShellStarter shell, string folder) : IUninstallLauncher
{
    public static ShellUninstallLauncher Default { get; } =
        new(ShellStarter.Default, NativeSystemTool.In(SystemDirectories.Current, string.Empty));

    public async Task<LaunchOutcome> RunAsync(UninstallLaunch launch, CancellationToken ct) =>
        await shell.RunAsync(new ShellStart(launch.FileName, launch.Arguments, folder, AfterStart.Watched), ct).ConfigureAwait(false) switch
        {
            ShellStartOutcome.Declined => new LaunchOutcome(false, "The uninstaller did not start, because the administrator prompt was declined."),
            ShellStartOutcome.Refused refused => new LaunchOutcome(false, $"Windows could not start the uninstaller: {refused.Reason}"),
            ShellStartOutcome.Exited { Code: { } code } => new LaunchOutcome(true, $"The uninstaller exited with code {code}."),

            // An elevated uninstaller's exit code is not always readable through the handle the shell returned.
            ShellStartOutcome.Exited => new LaunchOutcome(true, "The uninstaller exited."),
            _ => new LaunchOutcome(true, "The uninstaller was handed to a program that was already running, so Deguffer could not watch it."),
        };
}
