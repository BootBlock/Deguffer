using Deguffer.Core.Safety;

namespace Deguffer.Core.Starting;

/// <summary>
/// Opens programs, documents and folders for the user, behind a seam so that what is opened can be
/// proved without opening it.
/// </summary>
public interface IShellStarter
{
    /// <summary>
    /// Open <paramref name="start"/> with the rights the user's own programs have, whatever Deguffer has.
    /// Never throws for a refusal. Cancelling stops the wait for a watched program, never the program.
    /// </summary>
    Task<ShellStartOutcome> RunAsync(ShellStart start, CancellationToken ct);
}

/// <inheritdoc />
public sealed class ShellStarter : IShellStarter
{
    public static ShellStarter Default { get; } = new(
        OrdinaryRights.Current,
        ShellExecution.RunAsync,
        new DesktopRelay(
            Environment.ProcessPath ?? string.Empty, NativeSystemTool.In(SystemDirectories.Current, string.Empty), DesktopShell.Open).RunAsync);

    private readonly OrdinaryRights _ordinary;
    private readonly Func<ShellStart, CancellationToken, Task<ShellStartOutcome>> _fromHere;
    private readonly Func<ShellStart, CancellationToken, Task<ShellStartOutcome>> _fromDesktop;

    /// <param name="fromHere">Opens with this process's rights.</param>
    /// <param name="fromDesktop">Opens with those of the user's desktop.</param>
    internal ShellStarter(
        OrdinaryRights ordinary,
        Func<ShellStart, CancellationToken, Task<ShellStartOutcome>> fromHere,
        Func<ShellStart, CancellationToken, Task<ShellStartOutcome>> fromDesktop)
    {
        _ordinary = ordinary;
        _fromHere = fromHere;
        _fromDesktop = fromDesktop;
    }

    public Task<ShellStartOutcome> RunAsync(ShellStart start, CancellationToken ct) =>
        _ordinary.AreLess ? _fromDesktop(start, ct) : _fromHere(start, ct);
}
