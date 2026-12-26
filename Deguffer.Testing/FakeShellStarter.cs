using Deguffer.Core.Starting;

namespace Deguffer.Testing;

/// <summary>A shell that opens nothing, and records what it was asked to open.</summary>
public sealed class FakeShellStarter : IShellStarter
{
    /// <summary>Everything it was asked to open, in order.</summary>
    public List<ShellStart> Opened { get; } = [];

    /// <summary>What it says came of each.</summary>
    public ShellStartOutcome Outcome { get; init; } = new ShellStartOutcome.Opened();

    public Task<ShellStartOutcome> RunAsync(ShellStart start, CancellationToken ct)
    {
        Opened.Add(start);
        return Task.FromResult(Outcome);
    }
}
