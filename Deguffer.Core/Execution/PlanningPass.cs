using System.Runtime.ExceptionServices;
using Deguffer.Core.Execution.Timing;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;

namespace Deguffer.Core.Execution;

/// <summary>
/// What every plan of one pass is held to: the storage the registering rows name, the other account's
/// folders, and the age guard.
/// </summary>
/// <param name="Registrars">Every row whose registered storage the pass reads, a row not planned in it included.</param>
internal readonly record struct PassTerms(IReadOnlyList<ICleanupProvider> Registrars, AnotherAccountPlan? AnotherAccount, MinimumAge Keep);

/// <summary>
/// One planning pass's rows, planned several at once, each held to the pass's terms and reported as it
/// lands. <see cref="CleanupPlanner"/> prepares the pass and ends what it started. This plans in it.
///
/// <para><b>A row plans before the registered storage has been read, and is reported only after.</b> The
/// reading can start a tool, and no row needs the set until its own plan has ended, so read first, every
/// row would wait for the slowest registrar. A row whose plan has ended waits for the set out of its slot,
/// so it does not hold up the rows after it. There is one reading for the pass, so every plan in it is
/// held to the same set.</para>
///
/// <para><b>A failure is thrown by whoever owns the loop it happened in.</b> One in a row's slot ends the
/// work the pass started (<see cref="PassStart.CancelAsync"/>), and the slots' loop stops its other slots
/// itself and keeps that failure. Cancelling the loop's own token as well would lose it: a loop stopped by
/// its token says only that it was stopped. A failure outside the slots, in the reading or while a row's
/// plan is held to it, has no loop to keep it, so it stops the slots too, and <see cref="RunAsync"/>
/// throws it.</para>
///
/// <para><b>A row that waits on a long answer takes no slot and holds nobody up.</b> It is planned beside
/// the slots from the start (<see cref="IAwaitsLongAnswer"/>). Once every other row has landed, each one
/// still planning says that it waits, and <see cref="Ready"/> completes. It then lands as any other row
/// does, or says that it was stopped where the pass ends first.</para>
/// </summary>
internal sealed class PlanningPass : IDisposable
{
    private readonly IReadOnlyList<ICleanupProvider> _providers;
    private readonly PassTerms _terms;
    private readonly IVolumeInventory _volumes;
    private readonly TimeProvider _time;
    private readonly PassClock _clock;
    private readonly PassStart _start;

    // Ended by the caller, or by a failure outside the slots. Never by a failure in a slot, for the reason
    // the class gives.
    private readonly CancellationTokenSource _slots;

    // Each row's plan held to the pass's terms and reported. Null for a row that never planned.
    private readonly Task?[] _holding;

    private readonly RowReports _rows;

    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <param name="time">What the status line is paced by (<see cref="PlanningStatus"/>), the clock <paramref name="clock"/> reads.</param>
    /// <param name="rows">Where each row is reported, and its finding kept for the pass's answer.</param>
    /// <param name="ct">The caller's, which ends the slots when it is cancelled.</param>
    public PlanningPass(
        IReadOnlyList<ICleanupProvider> providers,
        PassTerms terms,
        IVolumeInventory volumes,
        TimeProvider time,
        PassClock clock,
        PassStart start,
        RowReports rows,
        CancellationToken ct)
    {
        _providers = providers;
        _terms = terms;
        _volumes = volumes;
        _time = time;
        _clock = clock;
        _start = start;
        _slots = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _rows = rows;
        _holding = new Task?[providers.Count];
    }

    /// <summary>
    /// Completed once every row but the ones waiting on a long answer has landed, and each of those has
    /// said that it waits. Never completed by a pass that no row was waiting in by then, or that failed
    /// before then: <see cref="RunAsync"/> says how each of those ended.
    /// </summary>
    public Task Ready => _ready.Task;

    /// <summary>
    /// Starts the reading of the registered storage, plans every row, up to
    /// <see cref="CleanupPlanner.ProvidersAtOnce"/> at once beside the ones waiting on a long answer, and
    /// returns the findings largest first. Throws the failure that ended the pass, not the stop it caused.
    /// </summary>
    public async Task<IReadOnlyList<Finding>> RunAsync(IProgress<string>? status)
    {
        // Before any slot is handed out, on the planner's thread, as PassStart asks.
        var registered = _start.Begin(ReadRegisteredAsync);

        var late = new List<LateRow>();
        var slotted = new List<int>(_providers.Count);

        for (var index = 0; index < _providers.Count; index++)
        {
            if (_providers[index] is IAwaitsLongAnswer { AwaitsLongAnswer: true } waiting)
            {
                late.Add(Begin(index, waiting, registered));
            }
            else
            {
                slotted.Add(index);
            }
        }

        Task planning;

        // Disposed before the page is handed over, so no line is reported after it.
        using (var checking = new PlanningStatus(status, _time))
        {
            var options = new ParallelOptions { MaxDegreeOfParallelism = CleanupPlanner.ProvidersAtOnce, CancellationToken = _slots.Token };

            planning = Parallel.ForEachAsync(slotted, options, (index, token) => PlanInSlotAsync(index, registered, checking, token));
            await planning.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        // Until every row that planned has been held and reported, however the slots ended, so nothing
        // reports after the pass has returned.
        var held = Task.WhenAll(_holding.OfType<Task>());
        await held.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        // Awaited whether or not any row held a plan to it: a pass of absent rows awaited nothing, and a
        // pass whose set could not be read must still fail.
        await ((Task)registered).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        Task described = Task.WhenAll(late.Select(row => row.Described));
        await described.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        var landing = Task.WhenAll(late.Select(row => row.Landing));

        if (planning.IsCompletedSuccessfully && held.IsCompletedSuccessfully
            && registered.IsCompletedSuccessfully && described.IsCompletedSuccessfully)
        {
            await LandLateRowsAsync(late, landing).ConfigureAwait(false);
        }

        await landing.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        // A failure, not the stop it caused, is what the caller is owed, and a row that failed in its slot
        // may be recorded after a row its failure stopped.
        Task[] parts = [planning, registered, held, described, landing];

        if (parts.SelectMany(part => part.Exception?.InnerExceptions ?? []).FirstOrDefault(e => e is not OperationCanceledException) is { } failure)
        {
            ExceptionDispatchInfo.Throw(failure);
        }

        // A pass stopped with nothing failed throws its cancellation.
        foreach (var part in parts)
        {
            await part.ConfigureAwait(false);
        }

        return _rows.LargestFirst();
    }

    /// <summary>
    /// Has each row still planning say that it waits, hands the page over, and once <paramref name="landing"/>
    /// has ended, has each row that did not land say that it was stopped.
    /// </summary>
    private async Task LandLateRowsAsync(IReadOnlyList<LateRow> late, Task landing)
    {
        List<LateRow> waiting = [.. late.Where(row => _rows.SayUnlessLanded(row.Index, row.Unanswered.Waiting))];

        if (waiting.Count == 0)
        {
            return;
        }

        _ready.TrySetResult();
        await landing.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        foreach (var row in waiting)
        {
            _rows.SayUnlessLanded(row.Index, row.Unanswered.Stopped);
        }
    }

    public void Dispose() => _slots.Dispose();

    /// <summary>
    /// The pass's one reading of the registered storage. One that fails ends the pass at once, as a row
    /// whose plan fails does: no plan may be applied without the set, so the rows still planning would plan
    /// for nothing. One stopped because the pass is ending stops nothing else, so the failure that ended it
    /// is the one reported.
    /// </summary>
    private Task<RegisteredStorage> ReadRegisteredAsync(CancellationToken ct) =>
        EndingThePassOnFailureAsync(() => RegisteredStorage.ReadAsync(_terms.Registrars, _volumes, ct));

    /// <summary>
    /// Starts the row at <paramref name="index"/> beside the slots: what it says without its answer, and
    /// its own plan. Under the token of the work the pass started, because the row may be the first to ask
    /// the question the pass's start also asks, and what is asked first must end when that work is ended.
    /// </summary>
    private LateRow Begin(int index, IAwaitsLongAnswer row, Task<RegisteredStorage> registered)
    {
        var provider = _providers[index];
        var began = _clock.Now;

        var described = Task.Run(
            () => EndingThePassOnFailureAsync(async () =>
            {
                var unanswered = await row.DescribeWaitAsync(_start.Token).ConfigureAwait(false);
                var set = await registered.ConfigureAwait(false);

                return (
                    new Finding(provider, IsPresent: true, HoldToTerms(unanswered.Waiting, set)),
                    new Finding(provider, IsPresent: true, HoldToTerms(unanswered.Stopped, set)));
            }),
            _start.Token);

        var landing = Task.Run(
            () => EndingThePassOnFailureAsync(async () =>
            {
                var own = await PlanOwnAsync(provider, _terms.Keep, counted: null, _start.Token).ConfigureAwait(false);
                var time = new ProviderPlanTime(provider, began, _clock.Now);

                return await HoldAndReportAsync(index, own, registered, time).ConfigureAwait(false);
            }),
            _start.Token);

        return new LateRow(index, described, landing);
    }

    private async ValueTask PlanInSlotAsync(
        int index,
        Task<RegisteredStorage> registered,
        PlanningStatus checking,
        CancellationToken token)
    {
        var provider = _providers[index];

        UnheldPlan own;
        var planned = false;
        var began = _clock.Now;
        checking.Started(provider);

        try
        {
            own = await PlanOwnAsync(provider, _terms.Keep, checking.Counted(provider), token).ConfigureAwait(false);
            planned = true;
        }
        finally
        {
            // A provider that failed or was stopped is no longer being checked, and the line must not go
            // on naming it while the rest of the pass ends.
            checking.Ended(provider);

            // A failure ends the whole pass at once, the work started at its top included. The loop stops
            // only the slots, and a plan waiting on that work would hold the pass open until it answered.
            if (!planned)
            {
                await _start.CancelAsync().ConfigureAwait(false);
            }
        }

        // Read here, so a row's time is its own plan: neither its wait for the registered storage nor its
        // wait for another row's report.
        var time = new ProviderPlanTime(provider, began, _clock.Now);
        _holding[index] = EndingThePassOnFailureAsync(() => HoldAndReportAsync(index, own, registered, time));
    }

    private async Task<Finding> HoldAndReportAsync(int index, UnheldPlan own, Task<RegisteredStorage> registered, ProviderPlanTime time)
    {
        var finding = new Finding(
            time.Provider,
            own.Present,
            own.Plan is null ? null : HoldToTerms(own.Plan, await registered.ConfigureAwait(false)),
            own.AwaitingFolders);

        _rows.Land(index, finding, time);

        return finding;
    }

    /// <summary>
    /// <paramref name="work"/> outside the slots, which ends the pass where it does not finish. Not caught,
    /// so <see cref="RunAsync"/> finds the failure on the task.
    /// </summary>
    private async Task<T> EndingThePassOnFailureAsync<T>(Func<Task<T>> work)
    {
        var finished = false;

        try
        {
            var result = await work().ConfigureAwait(false);
            finished = true;
            return result;
        }
        finally
        {
            if (!finished)
            {
                await EndFromOutsideTheSlotsAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Ends the pass for a failure outside the slots: the work it started, and the slots. Nothing, where
    /// the pass is already ending, because the failure stopped here is one the ending caused.
    /// </summary>
    private async Task EndFromOutsideTheSlotsAsync()
    {
        if (_start.Token.IsCancellationRequested)
        {
            return;
        }

        await _start.CancelAsync().ConfigureAwait(false);
        await _slots.CancelAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// The row's own presence and plan. A provider with nowhere approved to look is still asked for its
    /// plan, because that plan is where it says which folder to add. Short-circuiting on presence alone
    /// left that sentence unreachable: the one provider whose absence the user can do something about was
    /// the one that never got to say so.
    /// </summary>
    private static async Task<UnheldPlan> PlanOwnAsync(
        ICleanupProvider provider, MinimumAge keep, IProgress<ScanSize>? counted, CancellationToken ct)
    {
        var present = await provider.IsPresentAsync(ct).ConfigureAwait(false);
        var awaitingFolders = provider.IsAwaitingSourceFolders;

        return !present && !awaitingFolders
            ? new UnheldPlan(Present: false, Plan: null, AwaitingFolders: false)
            : new UnheldPlan(present, await provider.PlanAsync(keep, counted, ct).ConfigureAwait(false), awaitingFolders);
    }

    /// <summary>
    /// <paramref name="plan"/> held to the terms that are the pass's rather than the row's. The set is
    /// gathered from every row that registers storage, and no row can see another's records (see
    /// <see cref="VirtualMachineStoragePlan"/>). Whose account this process runs as is the run's, and no
    /// row should have to remember to ask (see <see cref="AnotherAccountPlan"/>).
    /// </summary>
    private CleanupPlan HoldToTerms(CleanupPlan plan, RegisteredStorage registered)
    {
        var held = VirtualMachineStoragePlan.Apply(plan, registered, _volumes);

        return _terms.AnotherAccount is { } anotherAccount ? anotherAccount.Apply(held) : held;
    }

    /// <summary>
    /// What a row planned on its own, before the pass's terms are applied to it. A type of its own, so a
    /// plan that has not yet been held to the registered storage can never be reported as a
    /// <see cref="Finding"/> (§5.2).
    /// </summary>
    private readonly record struct UnheldPlan(bool Present, CleanupPlan? Plan, bool AwaitingFolders);

    /// <summary>A row planned beside the slots because it waits on a long answer.</summary>
    /// <param name="Described">What it says without the answer, each held to the pass's terms.</param>
    /// <param name="Landing">Its own plan, reported.</param>
    private sealed record LateRow(int Index, Task<(Finding Waiting, Finding Stopped)> Described, Task Landing)
    {
        /// <summary>Read once <see cref="Described"/> has ended.</summary>
        public (Finding Waiting, Finding Stopped) Unanswered => Described.Result;
    }
}
