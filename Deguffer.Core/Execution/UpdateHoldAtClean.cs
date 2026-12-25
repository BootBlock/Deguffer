using System.Runtime.CompilerServices;
using Deguffer.Core.Safety;

namespace Deguffer.Core.Execution;

/// <summary>
/// The update hold a clean asks immediately before a step that is
/// <see cref="CleanupStep.HeldWhileUpdating"/>: whether Windows is now in the middle of an update, read
/// from the machine itself and never from the preview's <see cref="PlanningServicing"/>.
///
/// <para><b>Deguffer's own servicing session is waited out, not counted.</b> Windows keeps the
/// servicing stack a DISM call woke running for minutes after the call returns, and a preview runs the
/// component store's analysis seconds before the clean. A step held by that stack could not run
/// straight after a preview, and it cannot be told from a stack an update reuses, so a step that is not
/// itself a DISM command waits for it to stop and is then asked like any other. A DISM command is
/// serialised against an update by Windows, so the stack never held it (see
/// <see cref="RunCommandStep.ServicingCalls"/>).</para>
///
/// <para><b>A stack that started while a step of the run worked is waited out by every step, a DISM
/// command included.</b> A Disk Cleanup handler may start the stack itself, and Windows documents
/// neither that it does nor that it does not. So a stack created meanwhile is that step's or an
/// update's. Refusing the next step would lose it to Deguffer's own work, and letting it run would
/// trust a stack that may be an update's. Waiting is right for both: once the stack has stopped, the
/// restart keys say whether anything is still owed.</para>
/// </summary>
/// <param name="servicing">The machine's servicing, whose restart keys are read afresh each time.</param>
/// <param name="inspector">
/// The process table, read afresh each time the hold is asked. See <see cref="Read"/>.
/// </param>
/// <param name="time">What the wait for Deguffer's own servicing session is timed and paced on.</param>
internal sealed class UpdateHoldAtClean(IWindowsServicing servicing, IProcessInspector inspector, TimeProvider time)
{
    /// <summary>
    /// How long the steps held only by a servicing session Deguffer woke, or may have woken, wait, together, for it to stop.
    /// A session that outlasts it holds every step still to come without a wait of its own. The stack a
    /// component store analysis woke stopped about two minutes after the analysis on Windows 11 24H2.
    /// Well past that, the stack is more likely doing something else, and the step is held as for an
    /// update.
    /// </summary>
    internal static readonly TimeSpan OwnServicingWait = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan OwnServicingPoll = TimeSpan.FromSeconds(2);

    /// <summary>
    /// When each clean's wait for the servicing session began, shared by every executor the clean runs
    /// through: each provider runs its plan through an executor of its own, and a session that outlasted
    /// the wait for one row is not waited out again for the next. Never shared by two cleans, because a
    /// wait that was cancelled or ran out in one says nothing about the session the next one meets.
    /// </summary>
    private static readonly ConditionalWeakTable<RunActivity, WaitStart> Waits = new();

    /// <summary>The record every provider built on <paramref name="servicing"/> shares.</summary>
    private readonly OwnServicingCalls _ownServicing = OwnServicingCalls.For(servicing);

    /// <summary>
    /// Why <paramref name="step"/> must not run because Windows is now in the middle of an update, or
    /// null where nothing says it is.
    /// </summary>
    /// <param name="run">
    /// The run the step belongs to: its clean's one wait, and what is told while the step waits.
    /// </param>
    /// <param name="ct">Ends the wait at once.</param>
    public async Task<string?> WhyHeldAsync(CleanupStep step, PlanRun run, CancellationToken ct)
    {
        var ownCalls = step.ServicingRecord;
        var state = await WaitForTheStackAsync(ownCalls, run, ct).ConfigureAwait(false);

        if (state is null)
        {
            return UnfinishedUpdate.OwnServicingOutlasted(OwnServicingWait);
        }

        if (UnfinishedUpdate.HoldsEverything(state, ownCalls) is { } everything)
        {
            return $"Nothing was removed: {everything}";
        }

        // What the step is about, which for a removal is every folder it destroys: a restart due to
        // change something inside one means the update that wrote it has not finished.
        return step.Subjects.FirstOrDefault(servicing.HasPendingOperationsIn) is { } pending
            ? UnfinishedUpdate.PendingNow(pending)
            : null;
    }

    /// <summary>
    /// The machine's servicing once no session a clean waits out holds the step any longer, or null where
    /// one outlasted the wait.
    /// </summary>
    private async Task<ServicingState?> WaitForTheStackAsync(
        OwnServicingCalls? ownCalls, PlanRun run, CancellationToken ct)
    {
        var waitStart = Waits.GetOrCreateValue(run.Activity);
        var state = Read();
        var told = false;

        // Only where the step is held at all: a DISM command is not held by the stack another DISM
        // command woke.
        try
        {
            while (UnfinishedUpdate.HoldsEverything(state, ownCalls) is not null
                   && UnfinishedUpdate.MayStopByItself(state, _ownServicing))
            {
                if (time.GetElapsedTime(waitStart.Since(time.GetTimestamp())) >= OwnServicingWait)
                {
                    return null;
                }

                if (!told)
                {
                    told = true;
                    run.Underway?.Report(ServicingStackWait.Instance);
                }

                await Task.Delay(OwnServicingPoll, time, ct).ConfigureAwait(false);
                state = Read();
            }
        }
        finally
        {
            if (told)
            {
                run.Underway?.Report(null);
            }
        }

        // The session stopped, or something else holds now, so a later session of Deguffer's own is
        // given a wait of its own. A DISM command that ran beside the session leaves its wait counting.
        if (!UnfinishedUpdate.MayStopByItself(state, _ownServicing))
        {
            waitStart.End();
        }

        return state;
    }

    /// <summary>
    /// Carries out <paramref name="step"/> through <paramref name="carryOut"/>, and remembers when it ran
    /// where it <see cref="CleanupStep.MayWakeServicing"/>, for the steps after it.
    /// </summary>
    public Task<StepOutcome> RememberAsync(CleanupStep step, Func<Task<StepOutcome>> carryOut) =>
        step.MayWakeServicing ? _ownServicing.WorkBesideAsync(carryOut) : carryOut();

    /// <summary>
    /// The machine's servicing as it is now. Never from a snapshot as recent as
    /// <see cref="IUseCheck.ReadingLimit"/> allows, because Deguffer's own work can wake the stack inside it:
    /// a scan is handed over while its analysis still runs, and a step before this one may start the stack.
    /// </summary>
    private ServicingState Read()
    {
        inspector.Invalidate();

        return ServicingState.Read(servicing, inspector);
    }

    /// <summary>When one clean's wait for the servicing session began, as a timestamp, or none.</summary>
    private sealed class WaitStart
    {
        private const long None = 0;

        private long _since = None;

        /// <summary>When the wait began, starting it at <paramref name="now"/> where none is under way.</summary>
        public long Since(long now)
        {
            var since = Interlocked.CompareExchange(ref _since, now, None);

            return since == None ? now : since;
        }

        public void End() => Interlocked.Exchange(ref _since, None);
    }
}
