using Deguffer.Core.Execution.Timing;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;

namespace Deguffer.Core.Execution;

/// <summary>What one pass is asked to plan, and where it reports.</summary>
/// <param name="Registrars">Every row whose registered storage the pass reads. See <see cref="PassTerms"/>.</param>
/// <param name="Follows">The clean the pass directly follows, or null. See <see cref="PassStart.Follows"/>.</param>
internal sealed record PassRequest(
    IReadOnlyList<ICleanupProvider> Providers,
    IReadOnlyList<ICleanupProvider> Registrars,
    MinimumAge Keep,
    IProgress<string>? Status,
    RowReports Rows,
    RunActivity? Follows);

/// <summary>
/// Starts a planner's passes, one at a time: prepares each, runs it (<see cref="PlanningPass"/>), hands it
/// over once the page can be used, and ends everything it started when it is over.
///
/// <para><b>One at a time includes the rows still to land.</b> The rows share what they remember of the
/// machine, and the long answer they wait on must never be asked twice at once, so the next pass ends the
/// one before it. So does a clean, through <see cref="CleanupPlanner.ExecuteAsync"/>. A caller runs a
/// planner's passes and cleans in turn, never two calls at once.</para>
/// </summary>
internal sealed class PlanningPasses(
    RowDeclarations? declarations, IVolumeInventory volumes, RunningAccount account, TimeProvider time, ILiveTreeInspector? liveTrees)
{
    /// <summary>The last pass handed over with rows still to land, or null. See <see cref="EndLandingAsync"/>.</summary>
    private ReadyPass? _landing;

    /// <summary>
    /// Plans <paramref name="request"/>'s rows and returns once the page can be used. See
    /// <see cref="CleanupPlanner.PlanUntilReadyAsync"/>.
    /// </summary>
    public async Task<ReadyPass> StartAsync(PassRequest request, CancellationToken ct)
    {
        // Before anything the last pass's rows read is dropped, and before this pass asks the same long
        // question: DISM must never analyse the store twice at once.
        await EndLandingAsync().ConfigureAwait(false);

        var stop = new CancellationTokenSource();
        var usable = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var whole = PlanWholeAsync(request, usable, stop.Token, ct);

        if (await Task.WhenAny(whole, usable.Task).ConfigureAwait(false) == whole)
        {
            await whole.ConfigureAwait(false);
        }

        var pass = new ReadyPass(whole, stop);

        // One that is over has nothing to end, and would keep its findings alive until the next pass.
        _landing = whole.IsCompleted ? null : pass;

        return pass;
    }

    /// <summary>
    /// End what is left of the last pass that was handed over with rows still to land, and wait until every
    /// tool it started has ended. Nothing where the pass is over.
    /// </summary>
    public async Task EndLandingAsync()
    {
        if (Interlocked.Exchange(ref _landing, null) is { } landing)
        {
            await landing.StopAsync().ConfigureAwait(false);
        }
    }

    /// <param name="usable">Completed once the page can be used, where rows are still to land by then.</param>
    /// <param name="stop">Ends the pass as <paramref name="ct"/> does, for the pass or the clean that follows it.</param>
    private async Task<IReadOnlyList<Finding>> PlanWholeAsync(
        PassRequest request, TaskCompletionSource usable, CancellationToken stop, CancellationToken ct)
    {
        var providers = request.Providers;

        // Every offset is from here, so what the pass does before the first slot is part of what the first
        // provider's start says it waited for.
        var clock = new PassClock(time);

        // Every provider drops its cached view of the machine before any of them plans. Doing
        // this up front rather than per-provider matters: the providers share collaborators by
        // default, so invalidating inside the loop would throw away the snapshot the previous
        // provider just paid for.
        foreach (var provider in providers.Union(request.Registrars))
        {
            provider.InvalidateCaches();
        }

        declarations?.Invalidate();

        // What the providers build for the pass is kept for exactly its length. A volume index is
        // over a hundred megabytes on a system volume, nothing reads it once the pass is over, and
        // the next pass drops it before it plans, so keeping it while the app sits idle buys nothing.
        var holds = new List<(ICleanupProvider Provider, PassHold Hold)>(providers.Count);
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(ct, stop);

        // What a provider starts at the top of the pass, and the reading of the registered storage, end
        // with it, however it ends: a pass that fails or is cancelled must not leave a tool running beside
        // the next pass's own.
        using var start = new PassStart(PassStart.ToolsAtOnce, ending.Token) { Follows = request.Follows };

        try
        {
            foreach (var provider in providers)
            {
                holds.Add((provider, provider.HoldCaches()));
            }

            // After the rows dropped the reading they share, so this one is of the machine as the pass
            // finds it. Without a place, because it waits on the kernel rather than an interpreter. Not
            // awaited here: the rows ask the inspector for it, and the pass's end waits for it.
            if (liveTrees is not null)
            {
                _ = start.Begin(liveTrees.ReadingAsync);
            }

            // Before any slot is handed out, so a slow answer a row near the end of the list waits on
            // runs while the rows ahead of it plan, rather than starting only when its turn comes.
            foreach (var provider in providers)
            {
                start.Begin(provider);
            }

            // The account's folders are followed to their mounts once for the pass.
            var terms = new PassTerms(request.Registrars, AnotherAccountPlan.For(account, volumes), request.Keep);

            using var pass = new PlanningPass(providers, terms, volumes, time, clock, start, request.Rows, ending.Token);
            var run = pass.RunAsync(request.Status);

            if (await Task.WhenAny(run, pass.Ready).ConfigureAwait(false) != run)
            {
                usable.TrySetResult();

                // Nothing a landed row built is read again, and a volume index is large. A row still to
                // land keeps its own until it does.
                foreach (var (_, hold) in holds.Where(held => held.Provider is not IAwaitsLongAnswer { AwaitsLongAnswer: true }))
                {
                    hold.Dispose();
                }
            }

            return await run.ConfigureAwait(false);
        }
        finally
        {
            // Before the holds end, because what was started may still be reading what they keep.
            await start.EndAsync().ConfigureAwait(false);

            foreach (var (_, hold) in holds)
            {
                hold.Dispose();
            }
        }
    }
}
