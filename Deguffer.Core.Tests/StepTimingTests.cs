using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// How long each step of a clean took, and where a removal spent it. A slow clean reported from a
/// user's machine has to name the step and the pass that were slow: a use check, a look at a whole
/// tree, one large tree, or many small ones.
/// </summary>
public sealed class StepTimingTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>
    /// The use check is timed apart from the rest, and the step's time covers it. The clock moves only
    /// inside the check, so every figure is exact.
    /// </summary>
    [Fact]
    public async Task AStepsTimeCoversItsUseCheck()
    {
        var clock = new ManualTimeProvider();
        var obj = _temp.CreateDirectory("App", "obj");
        _temp.CreateFile(4096, "App", "obj", "project.assets.json");
        var sibling = _temp.CreateFile(10, "App", "App.csproj");

        var check = new AdvancingUseCheck(clock, TimeSpan.FromSeconds(3));
        var result = await Execute(new DeleteDirectoryStep(obj, "Build output") { UseCheck = check }, clock);
        var outcome = Assert.Single(result.Steps);
        var timing = outcome.Timing;

        // Zero, because the removal is timed on the executor's clock, which stood still through it.
        Assert.Equal(TimeSpan.Zero, Elapsed(Assert.IsType<RemovalPasses>(outcome.Passes)));
        Assert.Equal(TimeSpan.FromSeconds(3), timing.UseCheck);
        Assert.Equal(TimeSpan.FromSeconds(3), timing.Elapsed);
        Assert.Equal(TimeSpan.Zero, timing.Look);
        Assert.Equal(TimeSpan.Zero, timing.Acting);
        Assert.Equal(TimeSpan.FromSeconds(3), result.Duration);

        Assert.False(Directory.Exists(obj), "the directory the step named was left");
        Assert.True(File.Exists(sibling), "a file beside the directory was removed");
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>A step the use check holds back still says how long the check took.</summary>
    [Fact]
    public async Task AStepAUseCheckHeldBackSaysHowLongTheCheckTook()
    {
        var clock = new ManualTimeProvider();
        var obj = _temp.CreateDirectory("App", "obj");
        _temp.CreateFile(4096, "App", "obj", "project.assets.json");

        var check = new AdvancingUseCheck(clock, TimeSpan.FromSeconds(2), inUse: "devenv is working in App");
        var result = await Execute(new DeleteDirectoryStep(obj, "Build output") { UseCheck = check }, clock);
        var outcome = Assert.Single(result.Steps);

        Assert.True(Directory.Exists(obj), "a directory something is using was removed");
        Assert.Equal(TimeSpan.FromSeconds(2), outcome.Timing.UseCheck);
        Assert.Equal(TimeSpan.FromSeconds(2), outcome.Timing.Elapsed);
        Assert.Null(outcome.Passes);
    }

    /// <summary>
    /// A look at the whole tree is timed apart from the removal, and only where one is taken: before a
    /// tool's command, which cannot be told to leave anything. A directory that goes whole or not at
    /// all takes none, because it is judged on its removal's own walk, which is timed as that removal's
    /// walk pass. The look walks the real disk, so this is measured on the real clock.
    /// </summary>
    [Fact]
    public async Task ALookIsTimedApartAndOnlyWhereOneIsTaken()
    {
        var cleared = _temp.CreateDirectory("cleared");
        var store = _temp.CreateFile(10, "cleared", "saved", "archive.pst");
        var whole = _temp.CreateDirectory("whole");
        _temp.CreateFile(10, "whole", "a.bin");
        var plain = _temp.CreateDirectory("plain");
        _temp.CreateFile(10, "plain", "a.bin");

        // The store stops the command at the look, so no tool is run.
        var command = new RunCommandStep("tool.exe", "clean", "Clear the cache")
        {
            WhenCancelled = CancelledCommand.Ended,
            Estimated = new ScanSize(10, 10),
            MeasuredPaths = [cleared],
        };

        var looked = await Execute(command, TimeProvider.System);
        var indivisible = await Execute(new DeleteDirectoryStep(whole, "Whole") { IsIndivisible = true }, TimeProvider.System);
        var walked = await Execute(new DeleteDirectoryStep(plain, "Plain"), TimeProvider.System);

        var lookTiming = Assert.Single(looked.Steps).Timing;
        Assert.True(lookTiming.Look > TimeSpan.Zero, "the look before a command was not timed");
        Assert.True(lookTiming.Look <= lookTiming.Elapsed, "the look took longer than its step");
        Assert.True(File.Exists(store), "a store under a command's paths was removed");

        var indivisibleOutcome = Assert.Single(indivisible.Steps);
        Assert.True(indivisibleOutcome.Succeeded);
        Assert.Equal(TimeSpan.Zero, indivisibleOutcome.Timing.Look);
        Assert.Equal(2, Assert.IsType<RemovalPasses>(indivisibleOutcome.Passes).Walk.Entries);

        Assert.Equal(TimeSpan.Zero, Assert.Single(walked.Steps).Timing.Look);
    }

    /// <summary>
    /// A removal's passes are inside its step, so none takes longer than what the step spent apart from
    /// its checks, and each counts the entries it handled. They run beside each other, so it is each
    /// pass and not their sum that the step bounds.
    /// </summary>
    [Fact]
    public async Task NoPassOfARemovalTakesLongerThanItsStep()
    {
        var cache = _temp.CreateDirectory("cache");
        _temp.CreateFile(10, "cache", "a", "1.bin");
        _temp.CreateFile(10, "cache", "a", "2.bin");
        _temp.CreateFile(10, "cache", "b", "3.bin");

        var result = await Execute(new DeleteDirectoryStep(cache, "A cache"), TimeProvider.System);
        var outcome = Assert.Single(result.Steps);
        var passes = Assert.IsType<RemovalPasses>(outcome.Passes);

        Assert.All(
            new[] { passes.Walk, passes.Files, passes.Folders },
            pass => Assert.True(
                pass.Elapsed <= outcome.Timing.Acting,
                $"a pass took {pass.Elapsed}, longer than the {outcome.Timing.Acting} its step spent removing"));
        Assert.Equal(6, passes.Walk.Entries);
        Assert.Equal(3, passes.Files.Entries);
        Assert.Equal(3, passes.Folders.Entries);
        Assert.True(result.Duration >= outcome.Timing.Elapsed, "the plan took less time than its one step");
    }

    /// <summary>
    /// A directory that goes with its index reports the passes of both removals, because both are the
    /// step's work, and both are timed on the executor's clock.
    /// </summary>
    [Fact]
    public async Task ADirectoryRemovedWithItsIndexReportsTheIndexsPassesToo()
    {
        var clock = new ManualTimeProvider();
        var output = _temp.CreateDirectory("output");
        _temp.CreateFile(10, "output", "a.bin");
        _temp.CreateFile(10, "output", "b.bin");
        var index = _temp.CreateDirectory("index");
        _temp.CreateFile(10, "index", "entries", "1.idx");
        var sibling = _temp.CreateFile(10, "keep.txt");

        var result = await Execute(new DeleteDirectoryStep(output, "Output") { IndexedBy = [index] }, clock);
        var outcome = Assert.Single(result.Steps);
        var passes = Assert.IsType<RemovalPasses>(outcome.Passes);

        Assert.False(Directory.Exists(output), "the indexed directory was left");
        Assert.False(Directory.Exists(index), "its index was left");
        Assert.True(File.Exists(sibling), "a file beside them was removed");

        // The output's two files and one folder, and the index's one file and two folders.
        Assert.Equal(3, passes.Files.Entries);
        Assert.Equal(3, passes.Folders.Entries);
        Assert.Equal(6, passes.Walk.Entries);

        // Zero, because both removals are timed on the executor's clock, which stood still through them.
        Assert.Equal(TimeSpan.Zero, Elapsed(passes));
    }

    /// <summary>
    /// A clean cancelled while the use check waits for a program to let go still reports that wait as the
    /// use check: it is the time a cancelled step most needs to account for.
    /// </summary>
    [Fact]
    public async Task AReleaseCancelledWhileItWaitsIsTimedAsTheUseCheck()
    {
        var clock = new ManualTimeProvider();
        var obj = _temp.CreateDirectory("App", "obj");
        _temp.CreateFile(10, "App", "obj", "project.assets.json");
        var inspector = new FakeProcessInspector("server");
        var check = new ReleasingProcessCheck("server.exe", "stop", ["server"], new FakeProcessRunner().Responding("server.exe", "stop", string.Empty), inspector, clock);
        using var cts = new CancellationTokenSource();

        var running = new PlanExecutor(
                new FakeProcessRunner(),
                ParallelEnumerationScanner.Default,
                RefusalRecord.For(new FakeUserEnvironment(_temp.Path)),
                time: clock)
            .ExecuteAsync(Plan(new DeleteDirectoryStep(obj, "Build output") { UseCheck = check }), null, null, null, null, null, cts.Token);

        await clock.WhenWaitingAsync(TimeSpan.FromSeconds(10));
        clock.Advance(TimeSpan.FromMilliseconds(250));
        await clock.WhenWaitingAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();

        var result = await running;
        var outcome = Assert.Single(result.Steps);

        Assert.True(outcome.Interrupted);
        Assert.True(Directory.Exists(obj), "a directory a cancelled clean had not reached was removed");
        Assert.Equal(TimeSpan.FromMilliseconds(250), outcome.Timing.UseCheck);
        Assert.Equal(TimeSpan.FromMilliseconds(250), outcome.Timing.Elapsed);
    }

    private static TimeSpan Elapsed(RemovalPasses passes) => passes.Walk.Elapsed + passes.Files.Elapsed + passes.Folders.Elapsed;

    /// <summary>
    /// Each pass is timed from its first piece of work to its last, so it spans all of its own work, and
    /// no pass spans more than the removal moved the clock. The clock moves a millisecond for each
    /// listing, a second for each file and a minute for each folder. The passes run beside each other,
    /// so a pass may span some of its neighbours' work, and only these bounds hold however the threads
    /// interleave.
    /// </summary>
    [Fact]
    public async Task EachPassSpansItsOwnWork()
    {
        var clock = new ManualTimeProvider();
        var root = _temp.CreateDirectory("tree");
        _temp.CreateFile(10, "tree", "a", "1.bin");
        _temp.CreateFile(10, "tree", "a", "2.bin");
        _temp.CreateFile(10, "tree", "b", "3.bin");
        _temp.CreateFile(10, "tree", "4.bin");
        var fs = new ClockedFileSystem(WindowsFileSystem.Default, clock);

        var outcome = await DirectoryRemover.RemoveAsync(root, MinimumAge.Off, progress: null, TestContext.Current.CancellationToken, fs, time: clock);
        var passes = Assert.IsType<RemovalPasses>(outcome.Passes);

        var listings = TimeSpan.FromMilliseconds(fs.Listings);
        var everything = listings + TimeSpan.FromSeconds(4) + TimeSpan.FromMinutes(3);

        Assert.True(outcome.RootRemoved);
        Assert.Equal(7, passes.Walk.Entries);
        Assert.Equal(4, passes.Files.Entries);
        Assert.Equal(3, passes.Folders.Entries);
        Assert.InRange(passes.Walk.Elapsed, listings, everything);
        Assert.InRange(passes.Files.Elapsed, TimeSpan.FromSeconds(4), everything);
        Assert.InRange(passes.Folders.Elapsed, TimeSpan.FromMinutes(3), everything);
    }

    /// <summary>
    /// A removal cancelled in its file pass reports the time that pass ran and the files it handled,
    /// and a folder pass that never began. The walk may still have been listing while the files went,
    /// so the file pass spans no more than its own deletions and those listings.
    /// </summary>
    [Fact]
    public async Task ARemovalCancelledInItsFilePassTimesWhatRan()
    {
        var clock = new ManualTimeProvider();
        var root = _temp.CreateDirectory("tree");

        // Far more files than a removal deletes at once, so the pass is cancelled with files untried.
        const int Files = 400;
        for (var i = 0; i < Files; i++)
        {
            _temp.CreateFile(1, "tree", $"d{i % 4}", $"{i}.bin");
        }

        using var cts = new CancellationTokenSource();
        var fs = new ClockedFileSystem(new CancellingFileSystem(WindowsFileSystem.Default, cts), clock);

        var outcome = await DirectoryRemover.RemoveAsync(root, MinimumAge.Off, progress: null, cts.Token, fs, time: clock);
        var passes = Assert.IsType<RemovalPasses>(outcome.Passes);

        Assert.True(outcome.Interrupted);
        Assert.Equal(fs.FileDeletions, passes.Files.Entries);
        Assert.InRange(
            passes.Files.Elapsed,
            TimeSpan.FromSeconds(fs.FileDeletions),
            TimeSpan.FromSeconds(fs.FileDeletions) + TimeSpan.FromMilliseconds(fs.Listings));
        Assert.InRange(passes.Files.Entries, 1, Files - 1);
        Assert.Equal(default, passes.Folders);
    }

    private Task<CleanupResult> Execute(CleanupStep step, TimeProvider time) =>
        new PlanExecutor(
                new FakeProcessRunner(),
                ParallelEnumerationScanner.Default,
                RefusalRecord.For(new FakeUserEnvironment(_temp.Path)),
                time: time)
            .ExecuteAsync(Plan(step), runReach: null, residue: null, activity: null, progress: null, underway: null, ct: TestContext.Current.CancellationToken);

    private static CleanupPlan Plan(CleanupStep step) => new()
    {
        ProviderId = "test",
        ProviderName = "Test",
        Tier = SafetyTier.RegenerableCache,
        WhatHappensOnNextUse = "Nothing.",
        Steps = [step],
    };

    /// <summary>A use check that takes <paramref name="takes"/> on the clock, and finds the step's own path in use where told to.</summary>
    private sealed class AdvancingUseCheck(ManualTimeProvider clock, TimeSpan takes, string? inUse = null) : IUseCheck
    {
        public Task<IReadOnlyList<InUseNow>> AskAsync(DeleteStep step, CancellationToken ct)
        {
            clock.Advance(takes);
            return Task.FromResult<IReadOnlyList<InUseNow>>(inUse is null ? [] : [new InUseNow(step.Path, inUse)]);
        }
    }

    /// <summary>
    /// The real filesystem, moving the clock a millisecond for each listing, a second for each file
    /// deleted and a minute for each folder.
    /// </summary>
    private sealed class ClockedFileSystem(IFileSystem inner, ManualTimeProvider clock) : IFileSystem
    {
        private int _listings;
        private int _fileDeletions;

        public int Listings => Volatile.Read(ref _listings);

        public int FileDeletions => Volatile.Read(ref _fileDeletions);

        public PathPresence ProbeDirectory(string path) => inner.ProbeDirectory(path);

        public PathPresence ProbeEntry(string path) => inner.ProbeEntry(path);

        public PathPresence ProbeEntry(string path, out bool? isDirectory, out bool? isLink) =>
            inner.ProbeEntry(path, out isDirectory, out isLink);

        public ListingEnd ListEntries(string directory, ListingRequest request, List<WalkEntry> into)
        {
            Interlocked.Increment(ref _listings);
            clock.Advance(TimeSpan.FromMilliseconds(1));
            return inner.ListEntries(directory, request, into);
        }

        public long? TryGetFileLength(string path) => inner.TryGetFileLength(path);

        public long? TryGetNewestFileTime(string path) => inner.TryGetNewestFileTime(path);

        public void DeleteFile(string path)
        {
            Interlocked.Increment(ref _fileDeletions);
            clock.Advance(TimeSpan.FromSeconds(1));
            inner.DeleteFile(path);
        }

        public RefusalReason? ProbeRemoval(string path) => inner.ProbeRemoval(path);

        public void DeleteDirectory(string path)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            inner.DeleteDirectory(path);
        }

        public FileAttributes? TryGetAttributes(string path) => inner.TryGetAttributes(path);

        public bool MayExist(string path) => inner.MayExist(path);

        public string? FinalPath(string path) => inner.FinalPath(path);
    }
}
