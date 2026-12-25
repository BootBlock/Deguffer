using Deguffer.Core.Execution;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;

namespace Deguffer.Core.Providers;

/// <summary>
/// The Windows component store, <c>C:\Windows\WinSxS</c>, reclaimed by DISM's own cleanup and never by
/// deleting a path. The two rows over it differ only in the command and what it costs:
/// <see cref="ComponentStoreCleanupProvider"/> and <see cref="ComponentStoreResetBaseProvider"/>.
///
/// <para><b>§5.1, because nothing else is safe.</b> Microsoft's own warning is that deleting from the
/// store "may severely damage your system so that your PC might not boot and make it impossible to
/// update". Every provider that acts under <c>C:\Windows</c> asserts it as a survivor, from
/// <see cref="WindowsSystemRoot.Exclusions"/>, and here it is never a target either: the plan is one
/// DISM command, and DISM decides what goes.</para>
///
/// <para><b>Windows' figures, not a measurement.</b> Most of the store is hard-linked into Windows
/// itself, so a walk of it overstates what any cleanup frees many times over. DISM's analysis counts
/// the shared files once and says what is overhead, and the run asks it again before and after the
/// command, so the reclaim is Windows' own before-and-after pair.</para>
///
/// <para><b>Not offered again where it has nothing left to do.</b> DISM's analysis goes on
/// recommending a cleanup that keeps every byte, on a Windows whose checkpoint update it counts as
/// reclaimable. A row whose command Deguffer ran to its end on the store as it is now is clear, from
/// <see cref="ComponentStoreSettlement"/>, rather than offering the same gigabytes at every scan.</para>
///
/// <para><b>Held while Windows is updating</b>, at planning and again when the run reaches it: DISM
/// servicing the store while the servicing stack is busy, or while a restart is owed, is the one time
/// it can leave the store inconsistent.</para>
/// </summary>
public abstract class ComponentStoreProviderBase : CleanupProviderBase, IAwaitsLongAnswer
{
    private readonly ComponentStoreAnalysis _analysis;
    private readonly ComponentStoreSettlement _settlement;
    private readonly OwnServicingCalls _servicingCalls;
    private readonly string _store;
    private readonly string _packages;
    private readonly string _windows;

    protected ComponentStoreProviderBase(
        IUserEnvironment? environment,
        IProcessRunner? runner,
        IProcessInspector? inspector,
        ISystemDirectories? system,
        IWindowsServicing? servicing,
        ComponentStoreAnalysis? analysis,
        IDirectoryScanner? scanner,
        OwnServicingCalls? servicingCalls,
        ComponentStoreSettlement? settlement)
        : base(
            environment ?? UserEnvironment.Current,
            runner ?? ProcessRunner.Default,
            inspector ?? ProcessInspector.Default,
            scanner,
            servicing: servicing)
    {
        system ??= SystemDirectories.Current;
        _servicingCalls = servicingCalls ?? OwnServicingCalls.For(Servicing);
        _analysis = analysis ?? new ComponentStoreAnalysis(system, Runner, _servicingCalls);
        _settlement = settlement ?? new ComponentStoreSettlement(Environment);
        _windows = system.WindowsDirectory;
        _store = Path.Combine(_windows, "WinSxS");
        _packages = Path.Combine(_windows, "servicing", "Packages");
    }

    /// <summary>
    /// The store's overhead, which both rows offer and either command frees from, so a preview totals
    /// it once however many of the rows are chosen.
    /// </summary>
    public static readonly ReclaimPool Overhead = new("windows-component-store");

    public override StepGrain Grain => StepGrain.Parts;

    /// <summary>Which of Windows' cleanups the row runs.</summary>
    protected abstract ComponentStoreCommand Command { get; }

    /// <summary>What DISM is told to do, after <c>/Online /English</c>.</summary>
    protected abstract string CleanupArguments { get; }

    /// <summary>What the step says it does.</summary>
    protected abstract string What { get; }

    public override void InvalidateCaches()
    {
        _analysis.Invalidate();
        base.InvalidateCaches();
    }

    /// <summary>
    /// The analysis, started when an administrator's pass starts rather than when this row's turn
    /// comes. It takes a minute or more, and these rows stand near the end of the planner's list, so
    /// started at their turn it began only once most of the pass had finished.
    ///
    /// <para>On the terms <see cref="BuildPlanAsync"/> asks: not where there is no store, and not while
    /// an update holds it, because the analysis waits on the servicing stack. Not for any other account,
    /// which DISM refuses at once, so the row's own turn costs nothing there.</para>
    ///
    /// <para><b>The hold is asked before DISM starts, and that also serves the rows that remove an
    /// update's leftovers by path.</b> Their clean waits for Deguffer's own servicing stack to stop
    /// (see <see cref="UpdateHoldAtClean"/>), and for as long as the analysis runs Windows runs the stack and keeps
    /// <see cref="RestartKey.ServicingRebootPending"/> present. Asking reads the pass's one reading of
    /// both, <see cref="PlanningServicing"/>, so it is read before DISM starts, and every row the hold
    /// governs is planned against the machine as it was before the analysis began.</para>
    ///
    /// <para><b>It takes no place under the pass's bound on tool queries.</b> DISM is one native process,
    /// whose minutes are spent waiting on the servicing stack rather than loading, and it is an elevated
    /// pass's longest chain, so queued behind every package manager's query it would lengthen the pass
    /// by however long they took.</para>
    ///
    /// <para><b>The pass directly after a clean starts from the clean's own last analysis</b> where that
    /// still describes the store, so DISM is not asked a third time for one clean
    /// (<see cref="ComponentStoreAnalysis.ReadingAsync"/>).</para>
    /// </summary>
    public override Task BeginPass(PassStart start)
    {
        // Here rather than in the question below, which runs off this thread and can be overtaken by a plan.
        _analysis.Follow(start.Follows);

        return start.AskAtOnce(ct =>
            !Environment.IsAdministrator
            || !LongPath.DirectoryMayExist(_store)
            || UnfinishedUpdate.HoldsEverything(ServicingThisPass.State, _servicingCalls) is not null
                ? Task.CompletedTask
                : _analysis.ReadingAsync(ct));
    }

    /// <summary>Only for an administrator, because DISM refuses every other account at once.</summary>
    public bool AwaitsLongAnswer => Environment.IsAdministrator;

    /// <inheritdoc/>
    public async Task<UnansweredPlan> DescribeWaitAsync(CancellationToken ct = default)
    {
        var standing = await ProtectAsync(
            [(_store, "The component store. Deguffer offers nothing from it until Windows says what a cleanup can free.")],
            ct).ConfigureAwait(false);

        IReadOnlyList<ProtectedPath> held = [.. standing.Select(path => path with { Withheld = Withholding.NoAnswerYet })];

        return new UnansweredPlan(
            EmptyPlan(
                "Windows is still analysing its component store, which can take a minute or more. This row shows "
                + "the result when the analysis ends. You can clean the other rows now. A clean stops the analysis, "
                + "and Deguffer asks Windows again after the clean.") with { ProtectedPaths = held },
            UnexaminedPlan(
                "The analysis of the component store stopped before it ended, so Deguffer offers nothing here. "
                + "Scan again to ask Windows again.") with { ProtectedPaths = held });
    }

    /// <summary>Nothing, because DISM measures the store and this row reads no volume index a hold would keep.</summary>
    public override PassHold HoldCaches() => PassHold.Nothing;

    /// <summary>The store's folder. DISM is part of every Windows that has one.</summary>
    public override Task<bool> IsPresentAsync(CancellationToken ct = default) =>
        Task.FromResult(LongPath.DirectoryMayExist(_store));

    /// <summary>
    /// The store, and Windows' record of installed updates that the cleanup prunes alongside it. DISM's
    /// command names no path, so these are where its cleanup removes files rather than anything the
    /// plan lists: both rows run the same cleanup over the same two folders, whatever DISM decides
    /// to take inside them.
    /// </summary>
    public override Task<IReadOnlyList<CleanedPlace>> CleanedPlacesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<CleanedPlace>>([CleanedPlace.Whole(_store), CleanedPlace.Whole(_packages)]);

    protected override async Task<CleanupPlan> BuildPlanAsync(MinimumAge keep, CancellationToken ct)
    {
        if (NothingToPlanFor(_store, "This Windows keeps no component store.") is { } nothing)
        {
            return nothing;
        }

        // Asked before DISM is, because the analysis waits on the servicing stack while it works.
        if (UnfinishedUpdate.HoldsEverything(ServicingThisPass.State, _servicingCalls) is { } updating)
        {
            return EmptyPlan(updating) with { ProtectedPaths = [UnfinishedUpdate.Held(_store)] };
        }

        var reading = await _analysis.ReadingAsync(ct).ConfigureAwait(false);

        if (reading.NeedsElevation)
        {
            return UnexaminedPlan(
                "Windows analyses its component store only for an administrator, and only an administrator "
                + "can clean it. Scanning as administrator lets Deguffer ask.");
        }

        if (reading.Report is not { } report)
        {
            return UnexaminedPlan(
                $"Windows did not analyse its component store: {reading.Failure} Nothing is offered rather "
                + "than guessed at.");
        }

        var analysed = new PlanNote(PlanNoteSeverity.Information, Arithmetic(report));

        if (!report.CleanupRecommended || report.Overhead == 0)
        {
            var clear = EmptyPlan("Windows reports that its component store does not need cleaning.");
            return clear with { Notes = [.. clear.Notes, analysed] };
        }

        if (_settlement.HasSettled(Command, report.State))
        {
            var settled = EmptyPlan(Settled(report));
            return settled with { Notes = [.. settled.Notes, analysed] };
        }

        return new CleanupPlan
        {
            ProviderId = Id,
            ProviderName = Name,
            Tier = Tier,
            WhatHappensOnNextUse = WhatHappensOnNextUse,
            Steps =
            [
                new RunCommandStep(_analysis.Dism, $"/Online /English /Cleanup-Image {CleanupArguments}", What)
                {
                    // DISM ended mid-servicing risks the component store, so a started cleanup is left to finish.
                    WhenCancelled = CancelledCommand.Finishes,
                    // The most a cleanup could free, which Windows does not narrow down further, and which
                    // counts switched-off features no cleanup removes. The reclaim is measured, not taken
                    // from this.
                    Estimated = ScanSize.Ceiling(report.Overhead),
                    MeasuredBy = new ComponentStoreMeasurement(_analysis, _settlement, Command),
                    SharesReclaim = Overhead,
                    RequiresElevation = true,
                    HeldWhileUpdating = true,
                    ServicingCalls = _servicingCalls,
                },
            ],
            ProtectedPaths = await ProtectAsync(
                [
                    (_store, "The component store itself. Windows' cleanup removes superseded components inside it, and never the store."),
                    (_packages,
                        "Windows' record of the updates installed on this machine. The cleanup removes superseded entries from it, and never the record."),
                    (Path.Combine(_windows, "System32"),
                        "Windows itself, which shares most of the component store's files through hard links."),
                    .. WindowsSystemRoot.ExclusionsUnder(_windows),
                ],
                ct).ConfigureAwait(false),
            Notes =
            [
                analysed,
                new PlanNote(
                    PlanNoteSeverity.Information,
                    "The figure is the most a cleanup could free, as Windows counts it. Windows removes superseded "
                    + "components and temporary data, never the payload of a feature that is switched off, so the "
                    + "clean usually frees less. It reports what Windows measures afterwards."),
                new PlanNote(
                    PlanNoteSeverity.Information,
                    "Windows gives this cleanup no time limit, and it can take many minutes. Once it starts, it "
                    + "finishes even if Deguffer stops waiting for it."),
            ],
        };
    }

    /// <summary>
    /// Why a store Windows still calls worth cleaning is clear: Deguffer ran this command to its end, and
    /// DISM's figures have not moved since.
    /// </summary>
    private static string Settled(ComponentStoreReport report) =>
        "Windows' cleanup already ran to its end on this component store, and the store is exactly as it "
        + "left it, so running it again would free nothing. What is left is what Windows keeps: the "
        + "components its later updates are built on, and the features it can switch on without a download."
        + (report.ReclaimablePackages > 0
            ? $" Windows still counts {report.ReclaimablePackages:N0} superseded "
              + $"{Counted.Form(report.ReclaimablePackages, "package", "packages")} it could remove, and its cleanup keeps "
              + Counted.Form(report.ReclaimablePackages, "it.", "them.")
            : string.Empty)
        + " It is offered again once the store changes, as it does when Windows installs an update.";

    /// <summary>
    /// Microsoft's own arithmetic, which is the answer to the question the store's size in Explorer
    /// raises: most of that size is Windows itself, counted twice.
    /// </summary>
    private static string Arithmetic(ComponentStoreReport report) =>
        $"Explorer counts the component store as {FreeSpace.Format(report.ExplorerSize)}, but "
        + $"{FreeSpace.Format(report.SharedWithWindows)} of it is shared with Windows itself, so Windows reports "
        + $"the store's actual size as {FreeSpace.Format(report.ActualSize)}. Of that, "
        + $"{FreeSpace.Format(report.BackupsAndDisabledFeatures)} is superseded components and switched-off "
        + $"features, and {FreeSpace.Format(report.CacheAndTemporaryData)} is cache and temporary data. Windows "
        + $"counts {report.ReclaimablePackages:N0} superseded {Counted.Form(report.ReclaimablePackages, "package", "packages")} "
        + "it can remove"
        + (report.LastCleanup is { } last ? $", and last cleaned the store on {last}." : ".");
}
