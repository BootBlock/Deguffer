namespace Deguffer.Core.Execution;

/// <summary>
/// What a clean is waiting on, reported by a provider's run when the wait starts and cleared, with null,
/// when it ends. Each kind says how the run's caller hears of it. See <see cref="RunWaitReport"/>.
/// </summary>
public abstract record RunWait
{
    /// <param name="reporters">Where the run reports.</param>
    /// <param name="name">The row that waits.</param>
    internal abstract void Began(CleanReporters reporters, string name);

    /// <param name="reporters">Where the run reports.</param>
    /// <param name="status">The sentence the status line shows while the row is not waiting.</param>
    internal abstract void Ended(CleanReporters reporters, string status);
}
