using Deguffer.Core.Execution;
using Deguffer.Core.Execution.Timing;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// A pass that is handed over while the component store's rows still wait for DISM (#1103): what the
/// other rows can do meanwhile, how the late rows land, and what a clean, a scan and a cancel each do to
/// an analysis that is still running.
///
/// <para>DISM is held until a test releases it, so nothing here is decided by how long anything took.</para>
/// </summary>
public sealed class LateRowsTests : IDisposable
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly FakeSystemDirectories _system;
    private readonly FakeWindowsServicing _servicing = FakeWindowsServicing.Settled;
    private readonly FakeProcessInspector _inspector = FakeProcessInspector.NothingRunning;
    private readonly HeldDism _dism;
    private readonly ICleanupProvider[] _store;
    private readonly string _winSxS;
    private readonly Collected<Finding> _found = new();
    private readonly Collected<ProviderPlanTime> _timed = new();

    public LateRowsTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path).AsAdministrator();
        _system = new FakeSystemDirectories(_temp.Path);
        _temp.CreateFile(4096, "Windows", "WinSxS", "Manifests", "component.manifest");
        _winSxS = Path.Combine(_system.WindowsDirectory, "WinSxS");
        _dism = new HeldDism(_servicing);

        var calls = OwnServicingCalls.For(_servicing);
        var analysis = new ComponentStoreAnalysis(_system, _dism, calls);
        _store =
        [
            new ComponentStoreCleanupProvider(_environment, _dism, _inspector, _system, _servicing, analysis, servicingCalls: calls),
            new ComponentStoreResetBaseProvider(_environment, _dism, _inspector, _system, _servicing, analysis, servicingCalls: calls),
        ];
    }

    public void Dispose()
    {
        _dism.Answer();
        _temp.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<ReadyPass> ReadyAsync(CleanupPlanner planner, CancellationToken? ct = null) =>
        planner.PlanUntilReadyAsync(planner.Providers, found: _found, timed: _timed, ct: ct ?? Ct).WaitAsync(Deadline, Ct);

    /// <summary>An ordinary row over one real cache folder.</summary>
    private FakeCleanupProvider Cache(string id = "cache")
    {
        var folder = Path.Combine(_temp.Path, id);
        _temp.CreateFile(16, id, "entry.bin");

        return new FakeCleanupProvider(id) { Steps = [new DeleteDirectoryStep(folder, id) { Estimated = ScanSize.FromLengths(16) }] };
    }

    private Finding Last(ICleanupProvider row) => _found.Items.Last(finding => finding.Provider == row);

    /// <summary>
    /// The pass is handed over with DISM still running. Every other row has its plan, and the store's two
    /// say that Windows is still analysing and offer nothing.
    /// </summary>
    [Fact]
    public async Task ThePageIsHandedOverWhileDismStillAnalyses()
    {
        var cache = Cache();

        var pass = await ReadyAsync(new CleanupPlanner([.. _store, cache]));

        Assert.False(pass.Whole.IsCompleted);
        Assert.Equal(1, _dism.Running);
        Assert.Equal(FindingStatus.ReadyToClean, Last(cache).ToStatus(isElevated: true));
        Assert.All(_store, row =>
        {
            Assert.Equal(FindingStatus.StillAnalysing, Last(row).ToStatus(isElevated: true));
            Assert.Empty(Last(row).Plan!.Steps);
        });
        Assert.Equal([cache], _timed.Items.Select(time => time.Provider));
    }

    /// <summary>The rows then land as they always did, each once, from the one analysis, and the pass is whole.</summary>
    [Fact]
    public async Task TheLateRowsLandWhenDismAnswers()
    {
        var cache = Cache();
        var pass = await ReadyAsync(new CleanupPlanner([.. _store, cache]));

        _dism.Answer();
        var findings = await pass.Whole.WaitAsync(Deadline, Ct);

        Assert.Equal(1, _dism.Analyses);
        Assert.Equal(3, findings.Count);
        Assert.All(_store, row =>
        {
            Assert.Equal(FindingStatus.ReadyToClean, Last(row).ToStatus(isElevated: true));
            Assert.Same(Last(row), Assert.Single(findings, finding => finding.Provider == row));
            Assert.Equal(2, _found.Items.Count(finding => finding.Provider == row));
            Assert.Single(_timed.Items, time => time.Provider == row);
        });
    }

    /// <summary>
    /// Every slot of the pass can be taken by the other rows while the store's wait. Each of them ends only
    /// once all of them plan at once.
    /// </summary>
    [Fact]
    public async Task ARowThatWaitsForDismTakesNoSlot()
    {
        using var together = new CountdownEvent(CleanupPlanner.ProvidersAtOnce);
        FakeCleanupProvider[] others =
        [
            .. Enumerable.Range(0, CleanupPlanner.ProvidersAtOnce).Select(i => new FakeCleanupProvider($"other-{i}")
            {
                WhilePlanning = () =>
                {
                    together.Signal();

                    if (!together.Wait(Deadline))
                    {
                        throw new TimeoutException("The rows waiting for DISM held a slot.");
                    }
                },
            }),
        ];

        await ReadyAsync(new CleanupPlanner([.. _store, .. others]));

        Assert.True(together.IsSet);
    }

    /// <summary>What a landed row kept for the pass is given back as the page is handed over, not when DISM ends.</summary>
    [Fact]
    public async Task ALandedRowKeepsNothingWhileTheLateOnesWait()
    {
        var cache = Cache();

        await ReadyAsync(new CleanupPlanner([.. _store, cache]));

        await EventuallyAsync(() => cache.Holds == 0);
        Assert.Equal(1, _dism.Running);
    }

    /// <summary>
    /// A clean that starts during the analysis ends it, and deletes nothing until DISM has exited. It runs
    /// no component store command, and it proves the store standing (§5.6).
    /// </summary>
    [Fact]
    public async Task ACleanEndsTheAnalysisBeforeItsFirstDeletionAndCleansNoStore()
    {
        var cache = Cache();
        var folder = ((DeleteDirectoryStep)cache.Steps[0]).Path;
        var planner = new CleanupPlanner([.. _store, cache]);
        _dism.HoldExit();
        var pass = await ReadyAsync(planner);
        var runningAtTheDeletion = -1;
        cache.AfterCleaning = () => runningAtTheDeletion = _dism.Running;

        var clean = CleanAsync(planner, cache);
        await _dism.Cancelled.WaitAsync(Deadline, Ct);
        Assert.True(Directory.Exists(folder));
        Assert.Empty(cache.Executed);
        _dism.Exit();
        var results = await clean.WaitAsync(Deadline, Ct);

        Assert.Equal(0, runningAtTheDeletion);
        Assert.False(Directory.Exists(folder));
        Assert.True(pass.Whole.IsCanceled);
        Assert.Equal(1, _dism.Analyses);
        Assert.Equal(0, _dism.Cleanups);
        Assert.True(Directory.Exists(_winSxS));
        Assert.All(_store, row =>
        {
            Assert.Equal(FindingStatus.NotExamined, Last(row).ToStatus(isElevated: true));
            Assert.True(Assert.Single(results, result => result.ProviderId == row.Id).Verification!.Passed);
        });
    }

    /// <summary>The proof bites: a store that has gone by the end of such a clean fails it.</summary>
    [Fact]
    public async Task AStoreThatGoesDuringSuchACleanFailsItsProof()
    {
        var cache = Cache();
        var planner = new CleanupPlanner([.. _store, cache]);
        await ReadyAsync(planner);
        cache.AfterCleaning = () => Directory.Delete(_winSxS, recursive: true);

        var results = await CleanAsync(planner, cache).WaitAsync(Deadline, Ct);

        Assert.All(_store, row => Assert.False(Assert.Single(results, result => result.ProviderId == row.Id).Verification!.Passed));
    }

    /// <summary>
    /// DISM's session key is there for as long as it runs, and it is Deguffer's own. A step the update hold
    /// governs still runs in a clean started then, because the clean ends the analysis first. A restart that
    /// an update owes still holds it.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStepTheUpdateHoldGovernsIsHeldInSuchACleanByAnUpdateAlone(bool updating)
    {
        var folder = Path.Combine(_temp.Path, "leftover");
        _temp.CreateFile(16, "leftover", "entry.bin");
        var held = new HeldStepProvider(_environment, _servicing, _inspector, folder);
        var planner = new CleanupPlanner([.. _store, held]);
        await ReadyAsync(planner);
        Assert.NotNull(_servicing.ServicingSessionWritten);
        _servicing.IsRestartPending = updating;

        await CleanAsync(planner, held).WaitAsync(Deadline, Ct);

        Assert.Equal(updating, Directory.Exists(folder));
    }

    /// <summary>
    /// Windows keeps the servicing stack running for minutes after DISM exits. A step the update hold governs
    /// deletes nothing while that stack runs, in a clean that ended the analysis, and runs once it stops.
    /// </summary>
    [Fact]
    public async Task AStepTheUpdateHoldGovernsWaitsForTheStackTheEndedAnalysisWoke()
    {
        var folder = Path.Combine(_temp.Path, "leftover");
        _temp.CreateFile(16, "leftover", "entry.bin");
        var time = new ManualTimeProvider();
        var held = new HeldStepProvider(_environment, _servicing, _inspector, folder, time);
        var planner = new CleanupPlanner([.. _store, held]);
        await ReadyAsync(planner);
        _inspector.WithRunning("TrustedInstaller", DateTimeOffset.UtcNow).WithRunning("TiWorker", DateTimeOffset.UtcNow);

        var clean = CleanAsync(planner, held);
        await time.WhenWaitingAsync(Deadline);

        Assert.Equal(0, _dism.Running);
        Assert.False(clean.IsCompleted);
        Assert.True(Directory.Exists(folder));

        _inspector.WithoutRunning("TiWorker").WithoutRunning("TrustedInstaller");
        time.Advance(TimeSpan.FromSeconds(2));
        var results = await clean.WaitAsync(Deadline, Ct);

        Assert.False(Directory.Exists(folder));
        Assert.True(Directory.Exists(_winSxS));
        Assert.All(results, result => Assert.True(result.Verification!.Passed));
    }

    /// <summary>
    /// The next pass ends the analysis and waits for DISM to exit before it asks again, so DISM never reads
    /// the store twice at once.
    /// </summary>
    [Fact]
    public async Task TheNextPassNeverRunsDismBesideTheLastOnes()
    {
        var planner = new CleanupPlanner([.. _store, Cache()]);
        _dism.HoldExit();
        var first = await ReadyAsync(planner);

        var second = planner.PlanUntilReadyAsync(planner.Providers, ct: Ct);
        await _dism.Cancelled.WaitAsync(Deadline, Ct);
        Assert.Equal(1, _dism.Analyses);
        _dism.Exit();
        var pass = await second.WaitAsync(Deadline, Ct);
        await _dism.AnalysisAsync(2).WaitAsync(Deadline, Ct);

        Assert.True(first.Whole.IsCanceled);
        Assert.False(pass.Whole.IsCompleted);
        Assert.Equal(1, _dism.MostAtOnce);
    }

    /// <summary>A scan cancelled after the page was handed over still ends DISM, and its rows say that it stopped.</summary>
    [Fact]
    public async Task ACancelledScanStillEndsDism()
    {
        using var cancel = new CancellationTokenSource();
        var pass = await ReadyAsync(new CleanupPlanner([.. _store, Cache()]), cancel.Token);

        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pass.Whole.WaitAsync(Deadline, Ct));

        Assert.Equal(0, _dism.Running);
        Assert.All(_store, row => Assert.Equal(FindingStatus.NotExamined, Last(row).ToStatus(isElevated: true)));
    }

    /// <summary>
    /// A late row that fails says so on the pass, ends the analysis for the rows beside it, and leaves none
    /// of them saying that it waits.
    /// </summary>
    [Fact]
    public async Task ALateRowThatFailsStopsTheOthersAndFailsThePass()
    {
        var fail = new TaskCompletionSource();
        var broken = new FakeCleanupProvider("broken") { AwaitsLongAnswer = true, AwaitWhilePlanning = _ => fail.Task, PlanFailure = new IOException("The device is not ready.") };
        var pass = await ReadyAsync(new CleanupPlanner([.. _store, broken, Cache()]));

        fail.SetResult();
        await Assert.ThrowsAsync<IOException>(() => pass.Whole.WaitAsync(Deadline, Ct));

        Assert.Equal(0, _dism.Running);
        Assert.All((ICleanupProvider[])[.. _store, broken], row => Assert.Equal(FindingStatus.NotExamined, Last(row).ToStatus(isElevated: true)));
    }

    /// <summary>A late row that fails before the page is handed over fails the pass, as any other row does.</summary>
    [Fact]
    public async Task ALateRowThatFailsFirstFailsTheScan()
    {
        var other = new FakeCleanupProvider("other") { AwaitWhilePlanning = token => Task.Delay(Timeout.Infinite, token) };
        var broken = new FakeCleanupProvider("broken") { AwaitsLongAnswer = true, PlanFailure = new IOException("The device is not ready.") };

        await Assert.ThrowsAsync<IOException>(() => ReadyAsync(new CleanupPlanner([other, broken, .. _store])));

        Assert.Equal(0, _dism.Running);
    }

    /// <summary>An account that is not an administrator is refused at once, so its rows never say that they wait.</summary>
    [Fact]
    public void OnlyAnAdministratorsRowWaits()
    {
        var environment = new FakeUserEnvironment(_temp.Path);

        Assert.True(((IAwaitsLongAnswer)_store[0]).AwaitsLongAnswer);
        Assert.False(new ComponentStoreCleanupProvider(environment, _dism, _inspector, _system, _servicing).AwaitsLongAnswer);
    }

    /// <summary>
    /// A re-plan of a few rows ends the pass the late ones wait in, so it plans them again too, and no row
    /// twice.
    /// </summary>
    [Fact]
    public async Task ARePlanTakesInTheRowsWithNoAnswer()
    {
        var cache = Cache();
        await ReadyAsync(new CleanupPlanner([.. _store, cache]));
        Finding[] shown = [Last(cache), .. _store.Select(Last)];

        Assert.Equal([cache, .. _store], UnansweredRows.JoinedTo([cache], shown));
        Assert.Equal([_store[1], _store[0]], UnansweredRows.JoinedTo([_store[1]], shown));
        Assert.Equal([cache], UnansweredRows.JoinedTo([cache], [Last(cache)]));
    }

    /// <summary>
    /// The store's two rows share one analysis. Where one landed and the pass ended before the other did,
    /// both are asked again, so the page never shows two readings of one store. Where both landed, neither is.
    /// </summary>
    [Fact]
    public async Task ARowThatLandedJustBeforeTheOtherStoppedIsAskedAgainWithIt()
    {
        var cache = Cache();
        var pass = await ReadyAsync(new CleanupPlanner([.. _store, cache]));
        var waiting = Last(_store[1]);
        _dism.Answer();
        await pass.Whole.WaitAsync(Deadline, Ct);

        Assert.Equal([cache, .. _store], UnansweredRows.JoinedTo([cache], [Last(cache), Last(_store[0]), waiting]));
        Assert.Equal([cache], UnansweredRows.JoinedTo([cache], [Last(cache), .. _store.Select(Last)]));
    }

    /// <summary>A scan has not measured everything while a row is still to land, and the sentence says so.</summary>
    [Fact]
    public async Task AScanWithRowsStillToLandIsNotWhole()
    {
        var cache = Cache();
        var pass = await ReadyAsync(new CleanupPlanner([.. _store, cache]));
        var all = new ScanCoverage(3, 3);

        Assert.Equal(new ScanCoverage(1, 3), all.Of([Last(cache), .. _store.Select(Last)]));

        _dism.Answer();
        Assert.Equal(all, all.Of(await pass.Whole.WaitAsync(Deadline, Ct)));
    }

    /// <summary>The clean the page starts: the ticked row, and the proof owed by every other row on it.</summary>
    private Task<IReadOnlyList<CleanupResult>> CleanAsync(CleanupPlanner planner, ICleanupProvider ticked)
    {
        Finding[] running = [Last(ticked)];
        var shown = planner.Providers.Select(Last);

        return planner.ExecuteAsync([.. running, .. StandingProof.For(shown, running)], requireTypedPhrase: false, ct: Ct);
    }

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        for (var tries = 0; !condition(); tries++)
        {
            Assert.True(tries < 1000, "It never came to pass.");
            await Task.Delay(10, Ct);
        }
    }

    /// <summary>Reports heard at once, on the thread that made them, so an assertion reads every one so far.</summary>
    private sealed class Collected<T> : IProgress<T>
    {
        private readonly List<T> _items = [];

        public IReadOnlyList<T> Items
        {
            get
            {
                lock (_items)
                {
                    return [.. _items];
                }
            }
        }

        public void Report(T value)
        {
            lock (_items)
            {
                _items.Add(value);
            }
        }
    }

    /// <summary>One folder the update hold governs, removed by the real executor on the test's machine.</summary>
    private sealed class HeldStepProvider(
        IUserEnvironment environment, IWindowsServicing servicing, IProcessInspector inspector, string folder, TimeProvider? time = null)
        : CleanupProviderBase(environment, new FakeProcessRunner(), inspector, scanner: null, servicing: servicing, time: time)
    {
        public override string Id => "held";

        public override string Name => "Held";

        public override SafetyTier Tier => SafetyTier.RegenerableCache;

        public override StepGrain Grain => StepGrain.Parts;

        public override string WhatHappensOnNextUse => "Nothing.";

        public override ProviderDescription Description { get; } = new FakeCleanupProvider("held").Description;

        public override ProviderBasis Basis => ProviderBasis.Observed;

        public override Task<bool> IsPresentAsync(CancellationToken ct = default) => Task.FromResult(true);

        public override Task<IReadOnlyList<CleanedPlace>> CleanedPlacesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CleanedPlace>>([]);

        protected override Task<CleanupPlan> BuildPlanAsync(MinimumAge keep, CancellationToken ct) =>
            Task.FromResult(EmptyPlan("One folder.") with
            {
                Steps = [new DeleteDirectoryStep(folder, "Leftover") { Estimated = ScanSize.FromLengths(16), HeldWhileUpdating = true }],
            });
    }

    /// <summary>
    /// DISM as Windows runs it for an administrator, held until the test lets it answer. Its session key is
    /// there while it runs. Told to stop, it exits at once, or when the test lets it.
    /// </summary>
    private sealed class HeldDism(FakeWindowsServicing servicing) : IProcessRunner
    {
        private readonly Lock _gate = new();
        private readonly List<TaskCompletionSource> _analyses = [];
        private readonly TaskCompletionSource _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task _exit = Task.CompletedTask;
        private TaskCompletionSource? _exiting;
        private int _started;

        public int Running { get; private set; }

        public int MostAtOnce { get; private set; }

        public int Analyses => Volatile.Read(ref _started);

        public int Cleanups { get; private set; }

        /// <summary>Completed once a run was told to stop.</summary>
        public Task Cancelled => _cancelled.Task;

        public void Answer() => _answer.TrySetResult();

        public void HoldExit()
        {
            _exiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _exit = _exiting.Task;
        }

        public void Exit() => _exiting!.TrySetResult();

        /// <summary>Completed once analysis <paramref name="number"/>, counted from 1, has started.</summary>
        public Task AnalysisAsync(int number)
        {
            lock (_gate)
            {
                while (_analyses.Count < number)
                {
                    _analyses.Add(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
                }

                return _analyses[number - 1].Task;
            }
        }

        public async Task<CommandOutcome> RunAsync(string fileName, string arguments, ToolRun run, CancellationToken ct)
        {
            if (arguments != ComponentStoreAnalysis.AnalyzeArguments)
            {
                Cleanups++;
                return new CommandOutcome(0, "The operation completed successfully.", string.Empty);
            }

            var number = Interlocked.Increment(ref _started);
            _ = AnalysisAsync(number);

            lock (_gate)
            {
                Running++;
                MostAtOnce = Math.Max(MostAtOnce, Running);
                servicing.ServicingSessionWritten = DateTimeOffset.UtcNow;
                _analyses[number - 1].TrySetResult();
            }

            try
            {
                await _answer.Task.WaitAsync(ct).ConfigureAwait(false);
                return new CommandOutcome(0, ComponentStoreReportTests.Sample, string.Empty);
            }
            catch (OperationCanceledException)
            {
                _cancelled.TrySetResult();
                await _exit.ConfigureAwait(false);
                throw;
            }
            finally
            {
                lock (_gate)
                {
                    Running--;
                    servicing.ServicingSessionWritten = null;
                }
            }
        }
    }
}
