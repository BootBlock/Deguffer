namespace Deguffer.Core.Execution;

/// <summary>
/// A planning pass whose rows can be used: every one has landed but those that wait on a long answer
/// (<see cref="Providers.IAwaitsLongAnswer"/>), which have said so and land later.
///
/// <para><b>The next pass and the next clean end it</b>, and wait until everything it started has ended
/// (<see cref="CleanupPlanner"/>). A row that has not landed by then reports that it was stopped, so no
/// row goes on saying that it waits for an answer nobody is waiting for.</para>
/// </summary>
public sealed class ReadyPass
{
    // Never linked to another source, so it holds nothing that has to be disposed. The pass links to it.
    private readonly CancellationTokenSource _stop;

    internal ReadyPass(Task<IReadOnlyList<Finding>> whole, CancellationTokenSource stop)
    {
        Whole = whole;
        _stop = stop;
    }

    /// <summary>
    /// The whole pass: its findings, largest first, once the last row has landed. Cancelled where the pass
    /// was ended first, and failed where a row still to land failed.
    /// </summary>
    public Task<IReadOnlyList<Finding>> Whole { get; }

    /// <summary>Tell the pass to end, and do not wait for it: an action that ends Deguffer must not be held up.</summary>
    public void Stop() => _stop.Cancel();

    /// <summary>
    /// End the pass where it is still running, and return once everything it started has ended. How it
    /// ended is <see cref="Whole"/>'s to say, so it is not thrown here.
    /// </summary>
    public async Task StopAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await ((Task)Whole).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
