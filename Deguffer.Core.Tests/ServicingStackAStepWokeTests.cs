using Deguffer.Core.Execution;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// A servicing stack that starts while a Disk Cleanup handler works, which is the handler's own or an
/// update's and cannot be told apart. Every later step waits for it to stop, a DISM command included, and
/// then asks the machine again. Nothing is excused on the strength of it.
///
/// <para>The machine's servicing, its processes and the clock are all fakes, so nothing waits in real time
/// and nothing reaches the real servicing stack.</para>
/// </summary>
public sealed class ServicingStackAStepWokeTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(2);

    private readonly TempDirectory _temp = new();
    private readonly FakeWindowsServicing _servicing = FakeWindowsServicing.Settled;
    private readonly FakeProcessInspector _inspector = FakeProcessInspector.NothingRunning;
    private readonly ManualTimeProvider _time = new();
    private readonly FakeProcessRunner _runner = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>The DISM command runs once the handler's stack stops, rather than being refused by it.</summary>
    [Fact]
    public async Task ADismCommandWaitsForAStackAHandlerStarted()
    {
        await RunHandlerAsync(StartTheStack);

        var run = ExecuteAsync(Dism());
        await _time.WhenWaitingAsync(Patience);

        Assert.False(run.IsCompleted);
        Assert.Empty(_runner.Invocations);

        StopTheStack();
        _time.Advance(Poll);
        await run.WaitAsync(Patience);

        Assert.Single(_runner.Invocations);
    }

    /// <summary>The next handler waits for the first one's stack, where it was refused at once before.</summary>
    [Fact]
    public async Task ASecondHandlerWaitsForAStackTheFirstStarted()
    {
        await RunHandlerAsync(StartTheStack);
        var second = FakeDiskCleanupHandlers.DoingNothing();

        var run = ExecuteAsync(Handler(), second);
        await _time.WhenWaitingAsync(Patience);
        Assert.Empty(second.Calls);

        StopTheStack();
        _time.Advance(Poll);
        await run.WaitAsync(Patience);

        Assert.Single(second.Calls);
    }

    /// <summary>
    /// The session key the stack writes is waited for with the stack, and a key that outlives the stack is
    /// a restart owed: the command never runs.
    /// </summary>
    [Fact]
    public async Task ARestartStillOwedOnceTheStackStoppedHoldsTheDismCommand()
    {
        await RunHandlerAsync(() =>
        {
            StartTheStack();
            _servicing.ServicingSessionWritten = DateTimeOffset.UtcNow;
        });

        var run = ExecuteAsync(Dism());
        await _time.WhenWaitingAsync(Patience);

        StopTheStack();
        _time.Advance(Poll);

        var outcome = Assert.Single((await run.WaitAsync(Patience)).Steps);

        Assert.False(outcome.Succeeded);
        Assert.Contains("waiting for a restart", outcome.Message, StringComparison.Ordinal);
        Assert.Empty(_runner.Invocations);
    }

    /// <summary>The same key gone with the stack was the session's own, and the command runs.</summary>
    [Fact]
    public async Task ASessionKeyThatGoesWithTheStackHoldsNothing()
    {
        await RunHandlerAsync(() =>
        {
            StartTheStack();
            _servicing.ServicingSessionWritten = DateTimeOffset.UtcNow;
        });

        var run = ExecuteAsync(Dism());
        await _time.WhenWaitingAsync(Patience);

        StopTheStack();
        _servicing.ServicingSessionWritten = null;
        _time.Advance(Poll);
        await run.WaitAsync(Patience);

        Assert.Single(_runner.Invocations);
    }

    /// <summary>A stack that started when no step of the run worked is an update's, and holds at once.</summary>
    [Fact]
    public async Task AStackThatStartedAfterTheHandlerHoldsTheDismCommandWithoutWaiting()
    {
        await RunHandlerAsync(() => { });
        _inspector.WithRunning("TiWorker", DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5));

        var outcome = Assert.Single((await ExecuteAsync(Dism()).WaitAsync(Patience)).Steps);

        Assert.Contains("installing an update now", outcome.Message, StringComparison.Ordinal);
        Assert.Equal(0, _time.Waiting);
        Assert.Empty(_runner.Invocations);
    }

    /// <summary>Windows Setup is never a stack a handler woke, whenever it started.</summary>
    [Fact]
    public async Task SetupThatStartedWhileTheHandlerWorkedHoldsWithoutWaiting()
    {
        await RunHandlerAsync(() => _inspector.WithRunning("SetupHost", DateTimeOffset.UtcNow));

        var outcome = Assert.Single((await ExecuteAsync(Dism()).WaitAsync(Patience)).Steps);

        Assert.Contains("SetupHost", outcome.Message, StringComparison.Ordinal);
        Assert.Equal(0, _time.Waiting);
        Assert.Empty(_runner.Invocations);
    }

    /// <summary>A DISM command still runs beside the stack another DISM command of Deguffer's woke.</summary>
    [Fact]
    public async Task ADismCommandDoesNotWaitForAStackDismWoke()
    {
        await OwnServicingCalls.For(_servicing).MakeAsync(() =>
        {
            StartTheStack();
            return Task.FromResult(0);
        });

        await ExecuteAsync(Dism()).WaitAsync(Patience);

        Assert.Single(_runner.Invocations);
        Assert.Equal(0, _time.Waiting);
    }

    /// <summary>
    /// The preview does not excuse a stack a handler may have started: only the clean waits for it, so the
    /// record of Deguffer's own calls never names it.
    /// </summary>
    [Fact]
    public async Task AStackAHandlerMayHaveStartedIsNeverDeguffersOwn()
    {
        await RunHandlerAsync(StartTheStack);

        var state = ServicingState.Read(_servicing, _inspector);
        var calls = OwnServicingCalls.For(_servicing);

        Assert.False(UnfinishedUpdate.OnlyOwnServicing(state, calls));
        Assert.NotNull(UnfinishedUpdate.HoldsEverything(state, calls));
        Assert.True(UnfinishedUpdate.MayStopByItself(state, calls));
    }

    private void StartTheStack() =>
        _inspector.WithRunning("TrustedInstaller", DateTimeOffset.UtcNow).WithRunning("TiWorker", DateTimeOffset.UtcNow);

    private void StopTheStack() => _inspector.WithoutRunning("TiWorker").WithoutRunning("TrustedInstaller");

    /// <summary>Runs one handler through an executor of its own, with <paramref name="during"/> happening as it works.</summary>
    private async Task RunHandlerAsync(Action during)
    {
        var handlers = new FakeDiskCleanupHandlers((_, _) =>
        {
            during();
            return new DiskCleanupOutcome(Ran: true);
        });

        await ExecuteAsync(Handler(), handlers).WaitAsync(Patience);
        Assert.Single(handlers.Calls);
    }

    private Task<CleanupResult> ExecuteAsync(CleanupStep step, FakeDiskCleanupHandlers? handlers = null)
    {
        var plan = new CleanupPlan
        {
            ProviderId = "test",
            ProviderName = "Test",
            Tier = SafetyTier.RegenerableWithCost,
            WhatHappensOnNextUse = "Nothing.",
            Steps = [step],
        };

        return new PlanExecutor(
                _runner,
                ParallelEnumerationScanner.Default,
                RefusalRecord.For(new FakeUserEnvironment(_temp.Path)),
                routes: [new DiskCleanupRun(handlers ?? FakeDiskCleanupHandlers.DoingNothing())],
                servicing: _servicing,
                inspector: _inspector,
                time: _time)
            .ExecuteAsync(plan, runReach: null, residue: null, activity: null, progress: null, underway: null, CancellationToken.None);
    }

    private DiskCleanupStep Handler()
    {
        var folder = _temp.CreateDirectory("$Windows.~WS");
        File.WriteAllBytes(Path.Combine(folder, "install.esd"), new byte[4096]);

        return new DiskCleanupStep(folder, "Installation files")
        {
            Handler = "Windows ESD installation files",
            Volume = _temp.Path,
            Estimated = new ScanSize(4096, 4096),
            HeldWhileUpdating = true,
        };
    }

    private RunCommandStep Dism() => new("dism.exe", "/Online /Cleanup-Image /StartComponentCleanup", "Clean the store")
    {
        WhenCancelled = CancelledCommand.Finishes,
        Estimated = new ScanSize(1, 1),
        HeldWhileUpdating = true,
        ServicingCalls = OwnServicingCalls.For(_servicing),
    };
}
