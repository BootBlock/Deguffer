namespace Deguffer.Core.Execution;

/// <summary>
/// A step waiting for Windows' servicing stack to stop before it may run. It can last minutes with
/// nothing else to show for it, so the status line says so until it ends. A cancellation ends it at once.
/// See <see cref="UpdateHoldAtClean"/>.
/// </summary>
public sealed record ServicingStackWait : RunWait
{
    public static ServicingStackWait Instance { get; } = new();

    private ServicingStackWait()
    {
    }

    internal override void Began(CleanReporters reporters, string name) =>
        reporters.Status?.Report($"{name} is waiting for Windows' servicing stack to stop. This usually takes a few minutes…");

    internal override void Ended(CleanReporters reporters, string status) => reporters.Status?.Report(status);
}
