using Deguffer.Core.Execution;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// A plan the user cancels part-way. §5.6 makes acting and proving what survived one step, so a
/// cancelled plan still returns what it did and is still verified: something has already gone, and
/// the user chose where it stopped without knowing what it had reached.
/// </summary>
public sealed class PlanExecutorCancellationTests : IDisposable
{
    private const int FilesPerFolder = 300;

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private RefusalRecord RefusalLog => RefusalRecord.For(new FakeUserEnvironment(_temp.Path));

    /// <summary>
    /// A removal reports by time, so a clock that moves at every look makes it report within a few
    /// dozen entries, which is where <see cref="CancelOnFirstWork"/> stops it.
    /// </summary>
    private static SteppingTimeProvider ReportingClock() => new(ReportCadence.Interval / 50);

    /// <summary>
    /// The removal is stopped with most of its tree still to go, the next step never starts, and the
    /// tool's own folder (§5.2), the file beside the targets and an unrecognised sibling are proved
    /// standing all the same.
    ///
    /// <para>The next step is the tool's command, which runs alone, so it waits for the removal to
    /// end and the cancellation is what it meets. A second removal of a folder beside the first would
    /// start with it: see <see cref="PlanExecutorStepOverlapTests"/>.</para>
    /// </summary>
    [Fact]
    public async Task APlanStoppedPartWayReportsWhatItDidAndIsStillVerified()
    {
        var root = _temp.CreateDirectory("tool");
        var settings = _temp.CreateFile(64, "tool", "settings.json");
        var cache = Tree("tool", "cache");
        var logs = _temp.CreateDirectory("tool", "logs");
        _temp.CreateFile(64, "tool", "logs", "today.log");

        using var cts = new CancellationTokenSource();
        var runner = new FakeProcessRunner();

        var result = await new PlanExecutor(runner, ParallelEnumerationScanner.Default, RefusalLog, time: ReportingClock()).ExecuteAsync(
            Plan(
                [new DeleteDirectoryStep(cache, "The cache"), new RunCommandStep("tool", "prune", "Prune the logs") { WhenCancelled = CancelledCommand.Ended }],
                new ProtectedPath(root, "The tool's own folder.", PathPresence.Present),
                new ProtectedPath(settings, "The tool's settings.", PathPresence.Present)),
            runReach: null,
            residue: null,
            activity: null,
            CancelOnFirstWork(cts),
            underway: null,
            cts.Token);

        Assert.True(result.Interrupted);

        var stopped = Assert.Single(result.Steps);
        Assert.True(stopped.Interrupted);
        Assert.False(stopped.Succeeded);
        Assert.InRange(stopped.BytesReclaimed, 1, (4 * FilesPerFolder * 16) - 1);
        Assert.StartsWith("Stopped part-way when the clean was cancelled", stopped.Message);

        Assert.Empty(runner.Invocations);

        // §5.6's negative, on the disk and in the verdict.
        Assert.True(File.Exists(Path.Combine(logs, "today.log")), "an unrecognised sibling of the stopped removal went");
        Assert.True(Directory.Exists(root));
        Assert.True(File.Exists(settings));

        var verification = Assert.IsType<VerificationResult>(result.Verification);
        Assert.True(verification.Passed);
        Assert.Equal(
            [VerificationOutcome.Survived, VerificationOutcome.Survived],
            verification.Checks.Select(c => c.Outcome));
    }

    /// <summary>
    /// A protected folder inside the tree the removal was stopped in is one it went into, which is
    /// the over-reach §5.6 exists to report. It is still standing, and still holds its folders, so
    /// only the removal's own record of where it went can say so.
    /// </summary>
    [Fact]
    public async Task AProtectedFolderTheStoppedRemovalWentIntoFailsTheRun()
    {
        var cache = Tree("cache");
        var inside = Path.Combine(cache, "d2");
        _temp.CreateDirectory("cache", "d2", "nested");

        using var cts = new CancellationTokenSource();

        var result = await Executor().ExecuteAsync(
            Plan(
                [new DeleteDirectoryStep(cache, "The cache")],
                new ProtectedPath(inside, "Somebody else's folder.", PathPresence.Present)),
            runReach: null,
            residue: null,
            activity: null,
            CancelOnFirstWork(cts),
            underway: null,
            cts.Token);

        Assert.True(result.Interrupted);

        var check = Assert.Single(result.Verification!.Checks);
        Assert.Equal(VerificationOutcome.Entered, check.Outcome);
        Assert.False(result.Verification.Passed);
    }

    /// <summary>
    /// A step that throws when it is cancelled, as a tool's command does, cannot say what it did. It
    /// is reported as stopped, nothing is counted for it, and the plan is verified.
    /// </summary>
    [Fact]
    public async Task AStepThatThrowsWhenCancelledIsReportedAsStoppedAndThePlanVerified()
    {
        var root = _temp.CreateDirectory("tool");
        using var cts = new CancellationTokenSource();

        var runner = new FakeProcessRunner().Replying("tool", _ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });

        var result = await new PlanExecutor(runner, ParallelEnumerationScanner.Default, RefusalLog).ExecuteAsync(
            Plan(
                [
                    new RunCommandStep("tool", "clean", "Clean") { WhenCancelled = CancelledCommand.Ended },
                    new RunCommandStep("tool", "prune", "Prune") { WhenCancelled = CancelledCommand.Ended },
                ],
                new ProtectedPath(root, "The tool's own folder.", PathPresence.Present)),
            runReach: null,
            residue: null,
            activity: null,
            progress: null,
            underway: null,
            cts.Token);

        Assert.True(result.Interrupted);
        Assert.Single(runner.Invocations);

        var stopped = Assert.Single(result.Steps);
        Assert.True(stopped.Interrupted);
        Assert.Equal(0, stopped.BytesReclaimed);
        Assert.StartsWith("Stopped when the clean was cancelled", stopped.Message);

        Assert.True(result.Verification!.Passed);
        Assert.Equal(VerificationOutcome.Survived, Assert.Single(result.Verification.Checks).Outcome);
    }

    /// <summary>
    /// A command that is left to finish has finished by the time the run hears of the cancellation, so
    /// it is reported as run rather than as stopped, and the steps after it are not started. What it
    /// freed is not counted, because measuring it is more work the user asked to stop.
    /// </summary>
    [Fact]
    public async Task ACommandLeftToFinishIsReportedAsRunWhenTheCleanIsCancelledAndThePlanVerified()
    {
        var root = _temp.CreateDirectory("tool");
        using var cts = new CancellationTokenSource();

        var runner = new FakeProcessRunner().Replying("tool", _ =>
        {
            cts.Cancel();
            return new CommandOutcome(0, "Cleaned.", string.Empty);
        });

        var result = await new PlanExecutor(runner, ParallelEnumerationScanner.Default, RefusalLog).ExecuteAsync(
            Plan(
                [
                    new RunCommandStep("tool", "clean", "Clean") { WhenCancelled = CancelledCommand.Finishes },
                    new RunCommandStep("tool", "prune", "Prune") { WhenCancelled = CancelledCommand.Finishes },
                ],
                new ProtectedPath(root, "The tool's own folder.", PathPresence.Present)),
            runReach: null,
            residue: null,
            activity: null,
            progress: null,
            underway: null,
            cts.Token);

        Assert.True(result.Interrupted);
        Assert.Equal(ToolRun.Command(CancelledCommand.Finishes), Assert.Single(runner.Invocations).Run);

        var finished = Assert.Single(result.Steps);
        Assert.False(finished.Interrupted);
        Assert.True(finished.Succeeded);
        Assert.Equal(0, finished.BytesReclaimed);
        Assert.Equal(
            "Cleaned. (the clean was cancelled while this command ran, and it was left to finish because stopping it "
            + "part-way could do harm, so what it freed is not counted)",
            finished.Message);

        Assert.True(result.Verification!.Passed);
        Assert.Equal(VerificationOutcome.Survived, Assert.Single(result.Verification.Checks).Outcome);
    }

    /// <summary>
    /// The tool a command step runs is reported as under way while it runs, by its file name and what a
    /// cancellation does to it, and cleared once it returns: a page told only how far the run had got
    /// could not say that a Cancel pressed now waits for DISM.
    /// </summary>
    [Fact]
    public async Task ACommandsToolIsReportedAsUnderWayWhileItRunsAndClearedOnceItReturns()
    {
        const string dism = @"C:\Windows\System32\Dism.exe";
        var underway = new ProgressRecorder<CommandUnderway?>();
        IReadOnlyList<CommandUnderway?> whileRunning = [];

        var runner = new FakeProcessRunner().Replying(dism, _ =>
        {
            whileRunning = underway.Reports;
            return new CommandOutcome(0, "Done.", string.Empty);
        });

        await new PlanExecutor(runner, ParallelEnumerationScanner.Default, RefusalLog).ExecuteAsync(
            Plan(
            [
                new RunCommandStep(dism, "/Online /Cleanup-Image /StartComponentCleanup /ResetBase", "Reset the store")
                {
                    WhenCancelled = CancelledCommand.Finishes,
                },
            ]),
            runReach: null,
            residue: null,
            activity: null,
            progress: null,
            underway,
            TestContext.Current.CancellationToken);

        var running = new CommandUnderway("Dism.exe", CancelledCommand.Finishes);
        Assert.Equal([running], whileRunning);
        Assert.Equal([running, null], underway.Reports);
    }

    /// <summary>
    /// A tool ended by the cancellation throws rather than returns, and is cleared all the same, so a
    /// page is never left saying the run waits on a tool that has gone.
    /// </summary>
    [Fact]
    public async Task AToolEndedByTheCancellationIsClearedFromUnderWay()
    {
        using var cts = new CancellationTokenSource();
        var underway = new ProgressRecorder<CommandUnderway?>();

        var runner = new FakeProcessRunner().Replying("tool", _ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });

        var result = await new PlanExecutor(runner, ParallelEnumerationScanner.Default, RefusalLog).ExecuteAsync(
            Plan([new RunCommandStep("tool", "clean", "Clean") { WhenCancelled = CancelledCommand.Ended }]),
            runReach: null,
            residue: null,
            activity: null,
            progress: null,
            underway,
            cts.Token);

        Assert.True(result.Interrupted);
        Assert.Equal([new CommandUnderway("tool", CancelledCommand.Ended), null], underway.Reports);
    }

    /// <summary>
    /// Nothing is reported for a step that runs no tool, so a removal is never described as a tool the
    /// run is waiting on.
    /// </summary>
    [Fact]
    public async Task AStepThatRunsNoToolReportsNothingUnderWay()
    {
        var underway = new ProgressRecorder<CommandUnderway?>();

        await Executor().ExecuteAsync(
            Plan([new DeleteDirectoryStep(Tree("cache"), "The cache")]),
            runReach: null,
            residue: null,
            activity: null,
            progress: null,
            underway,
            TestContext.Current.CancellationToken);

        Assert.Empty(underway.Reports);
    }

    /// <summary>
    /// A command that may be ended is asked of the runner as one, so the runner ends it when the clean
    /// is cancelled rather than leave it working after the page says the clean stopped.
    /// </summary>
    [Fact]
    public async Task ACommandThatMayBeEndedIsRunAsOne()
    {
        var runner = new FakeProcessRunner().Replying("tool", _ => new CommandOutcome(0, string.Empty, string.Empty));

        await new PlanExecutor(runner, ParallelEnumerationScanner.Default, RefusalLog).ExecuteAsync(
            Plan([new RunCommandStep("tool", "clean", "Clean") { WhenCancelled = CancelledCommand.Ended }]),
            runReach: null,
            residue: null,
            activity: null,
            progress: null,
            underway: null,
            TestContext.Current.CancellationToken);

        Assert.Equal(ToolRun.Command(CancelledCommand.Ended), Assert.Single(runner.Invocations).Run);
    }

    /// <summary>A plan cancelled before its first step runs none of them, and is verified all the same.</summary>
    [Fact]
    public async Task APlanCancelledBeforeItStartsRunsNothingAndIsVerified()
    {
        var root = _temp.CreateDirectory("tool");
        var cache = Tree("tool", "cache");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = await Executor().ExecuteAsync(
            Plan(
                [new DeleteDirectoryStep(cache, "The cache")],
                new ProtectedPath(root, "The tool's own folder.", PathPresence.Present)),
            runReach: null,
            residue: null,
            activity: null,
            progress: null,
            underway: null,
            cts.Token);

        Assert.True(result.Interrupted);
        Assert.Empty(result.Steps);
        Assert.Equal(4 * FilesPerFolder, Directory.EnumerateFiles(cache, "*", SearchOption.AllDirectories).Count());
        Assert.True(result.Verification!.Passed);
    }

    /// <summary>
    /// An index removal the clean was cancelled in says it was stopped, rather than that the index
    /// could not be removed, and is not complete, which is what keeps the executor away from the
    /// directory it indexes.
    /// </summary>
    [Fact]
    public async Task AnIndexRemovalStoppedByTheCancelSaysItWasStopped()
    {
        var index = _temp.CreateDirectory("project", "index");
        _temp.CreateFile(16, "project", "index", "entries.bin");
        var output = _temp.CreateDirectory("project", "out");
        var step = new DeleteDirectoryStep(output, "Output") { IndexedBy = [index] };

        var gathered = await GatheredRemoval.TakeAsync(step.IndexedBy, MinimumAge.Off, WindowsFileSystem.Default, TimeProvider.System, TestContext.Current.CancellationToken);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var removal = await IndexRemoval.RemoveAsync(step, gathered, RefusalLog, new RunResidue(), WindowsFileSystem.Default, TimeProvider.System, new ThreadAllowance(DirectoryRemover.MostAtOnce), cts.Token);

        Assert.True(removal.Interrupted);
        Assert.False(removal.Complete);

        var outcome = removal.Stopped(step);
        Assert.True(outcome.Interrupted);
        Assert.False(outcome.Succeeded);
        Assert.StartsWith("Stopped when the clean was cancelled", outcome.Message);
    }

    private PlanExecutor Executor() =>
        new(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog, time: ReportingClock());

    /// <summary>
    /// A tree of four folders holding enough files that a removal timed by <see cref="ReportingClock"/>
    /// reports progress well before its end, which is where the tests stop it.
    /// </summary>
    private string Tree(params string[] segments)
    {
        var root = _temp.CreateDirectory(segments);

        for (var folder = 0; folder < 4; folder++)
        {
            for (var i = 0; i < FilesPerFolder; i++)
            {
                _temp.CreateFile(16, [.. segments, $"d{folder}", $"f{i}.bin"]);
            }
        }

        return root;
    }

    /// <summary>
    /// Cancels at the first sign of work inside a step, rather than at a report the executor makes
    /// between steps, so the removal is stopped with files already gone.
    /// </summary>
    private static CallbackProgress<double> CancelOnFirstWork(CancellationTokenSource cts) =>
        new(fraction =>
        {
            if (fraction > 0)
            {
                cts.Cancel();
            }
        });

    private static CleanupPlan Plan(IReadOnlyList<CleanupStep> steps, params ProtectedPath[] protectedPaths) => new()
    {
        ProviderId = "test",
        ProviderName = "Test",
        Tier = SafetyTier.RegenerableCache,
        WhatHappensOnNextUse = "Nothing.",
        Steps = steps,
        ProtectedPaths = protectedPaths,
    };
}
