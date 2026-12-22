using System.Collections.Concurrent;
using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// How the folders of a plan's steps are followed before the first step starts: each once, several at
/// once, all of them before anything is removed, and each answer given to the step it belongs to. A row
/// of conversations is a plan of two thousand steps, and nothing is removed until this ends.
///
/// <para>The invented paths are on a drive letter of their own, so no walk another test runs shares their
/// volume's slots while one path waits for another.</para>
/// </summary>
public sealed class StepOverlapFollowingTests : IDisposable
{
    private const string Source = @"J:\src";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>
    /// Windows gives a folder with no link on the way back as it was asked, so where that name is
    /// reachable is already known. The volumes are asked no more than for a path Windows would not
    /// open, which is followed once and has no final name.
    /// </summary>
    [Fact]
    public async Task APathWithNoLinkOnTheWayIsFollowedToItsVolumeOnce()
    {
        var unopened = await QueriesAsync(_ => null);
        var itself = await QueriesAsync(path => path);
        var linked = await QueriesAsync(_ => @"\\?\J:\elsewhere");

        Assert.NotEqual(0, unopened);
        Assert.Equal(unopened, itself);

        // The count can see a second following: a link's far side is followed as well.
        Assert.True(linked > itself, $"A link asked the volumes {linked} times, and no link {itself}.");
    }

    /// <summary>
    /// Each step's path waits until the other's is being followed. One at a time, the first would wait
    /// for a second that is never asked about.
    /// </summary>
    [Fact]
    public async Task TwoStepsPathsAreFollowedAtOnce()
    {
        using var both = new Barrier(2);
        var met = new ConcurrentQueue<bool>();

        await OfAsync(Apart(2), path =>
        {
            met.Enqueue(both.SignalAndWait(Patience));
            return path;
        });

        Assert.Equal([true, true], met);
    }

    /// <summary>
    /// Steps that run alone are followed nowhere and a step with an index is followed at two paths, so a
    /// step's answers are not at its own place in the list of paths. The junction, named near the end,
    /// leads into the folder of a step near the start, whose path is the last to be answered.
    /// </summary>
    [Fact]
    public async Task EachAnswerIsGivenToTheStepItBelongsTo()
    {
        using var othersAnswered = new ManualResetEventSlim();
        const string Junction = @"J:\work\obj\Debug";

        CleanupStep[] steps =
        [
            new RunCommandStep("tool", "clean", "Clean") { WhenCancelled = CancelledCommand.Ended },
            new DeleteDirectoryStep($@"{Source}\app\obj", "obj"),
            new DeleteDirectoryStep(@"\\server\share\obj", "obj on a share"),
            new DeleteDirectoryStep($@"{Source}\lib\out", "out") { IndexedBy = [$@"{Source}\lib\.index"] },
            new DeleteDirectoryStep($@"{Source}\web\obj", "web"),
            new DeleteDirectoryStep(Junction, "Debug through a junction"),
            new DeleteDirectoryStep($@"{Source}\lib\.index\shards", "shards"),
        ];

        var asked = new ConcurrentQueue<string>();
        var overlap = await OfAsync(steps, path =>
        {
            asked.Enqueue(path);

            if (path.EndsWith(@"app\obj", StringComparison.Ordinal))
            {
                othersAnswered.Wait(Patience);
            }
            else if (path.EndsWith("shards", StringComparison.Ordinal))
            {
                othersAnswered.Set();
            }

            return path.EndsWith(Junction, StringComparison.Ordinal) ? $@"\\?\{Source}\app\obj\Debug" : path;
        });

        var together = from one in Enumerable.Range(0, steps.Length)
                       from other in Enumerable.Range(one + 1, steps.Length - one - 1)
                       where overlap.MayStartBeside(other, [one])
                       select (one, other);

        Assert.Equal([(1, 3), (1, 4), (1, 6), (3, 4), (3, 5), (4, 5), (4, 6), (5, 6)], together);

        // §6.3: each path is followed in its extended form, and neither the command nor the share is.
        Assert.Equal(6, asked.Count);
        Assert.All(asked, path => Assert.StartsWith(@"\\?\J:\", path));
    }

    /// <summary>
    /// A handle opened on a later step's folder could stand in the way of an earlier removal, so every
    /// path is followed before any step starts. A step's use check is the first thing it does.
    /// </summary>
    [Fact]
    public async Task EveryPathIsFollowedBeforeTheFirstStepStarts()
    {
        const int Count = 40;

        var kept = _temp.CreateFile(16, "src", "keep.txt");
        var followed = 0;
        var check = new CountAtTheCheck(() => Volatile.Read(ref followed));
        var steps = Enumerable.Range(0, Count)
            .Select(i => new DeleteDirectoryStep(_temp.CreateDirectory("src", $"p{i}", "obj"), $"obj {i}") { UseCheck = check })
            .ToList();

        var result = await ExecuteAsync(
            steps,
            path =>
            {
                Interlocked.Increment(ref followed);
                return path;
            },
            kept,
            TestContext.Current.CancellationToken);

        Assert.Equal(Enumerable.Repeat(Count, Count), check.Counts);
        Assert.Equal(Count, followed);
        Assert.All(steps, step => Assert.False(Directory.Exists(step.Path)));

        // §5.6's negative, on the disk and in the verdict.
        Assert.True(File.Exists(kept));
        Assert.True(result.Verification!.Passed);
    }

    /// <summary>
    /// The clean is cancelled while the paths are being followed. It removes nothing, says it was
    /// interrupted rather than throwing, and is still verified.
    /// </summary>
    [Fact]
    public async Task ACleanCancelledWhileThePathsAreFollowedRemovesNothingAndIsStillVerified()
    {
        using var cts = new CancellationTokenSource();
        var kept = _temp.CreateFile(16, "src", "keep.txt");
        var steps = Enumerable.Range(0, 3)
            .Select(i => new DeleteDirectoryStep(_temp.CreateDirectory("src", $"p{i}", "obj"), $"obj {i}"))
            .ToList();

        var result = await ExecuteAsync(
            steps,
            path =>
            {
                cts.Cancel();
                return path;
            },
            kept,
            cts.Token);

        Assert.True(result.Interrupted);
        Assert.Empty(result.Steps);
        Assert.All(steps, step => Assert.True(Directory.Exists(step.Path)));
        Assert.True(File.Exists(kept));
        Assert.True(result.Verification!.Passed);
    }

    private static List<CleanupStep> Apart(int count) =>
        [.. Enumerable.Range(0, count).Select(i => new DeleteDirectoryStep($@"{Source}\p{i}\obj", $"obj {i}"))];

    /// <summary>How often one step's folder has the volumes asked where a path is mounted, where Windows says it leads as <paramref name="finalPath"/> does.</summary>
    private static async Task<int> QueriesAsync(Func<string, string?> finalPath)
    {
        var volumes = new FakeVolumeInventory().With(@"J:\");
        await OfAsync(Apart(1), finalPath, volumes);

        return volumes.MountPointQueries.Count;
    }

    private static Task<StepOverlap> OfAsync(
        IReadOnlyList<CleanupStep> steps, Func<string, string?> finalPath, FakeVolumeInventory? volumes = null) => StepOverlap.OfAsync(
            steps,
            volumes ?? new FakeVolumeInventory(),
            new FinalPathHookFileSystem(EmptyFileSystem.Instance, finalPath),
            ScanTuner.Shipped,
            TestContext.Current.CancellationToken);

    private Task<CleanupResult> ExecuteAsync(
        IReadOnlyList<CleanupStep> steps, Func<string, string?> finalPath, string kept, CancellationToken ct)
    {
        var environment = new FakeUserEnvironment(_temp.Path);
        var executor = new PlanExecutor(
            new FakeProcessRunner(),
            ParallelEnumerationScanner.Default,
            RefusalRecord.For(environment),
            environment: environment,
            fileSystem: new FinalPathHookFileSystem(WindowsFileSystem.Default, finalPath));

        return executor.ExecuteAsync(
            new CleanupPlan
            {
                ProviderId = "test",
                ProviderName = "Test",
                Tier = SafetyTier.RegenerableCache,
                WhatHappensOnNextUse = "Nothing.",
                Steps = steps,
                ProtectedPaths = [new ProtectedPath(kept, "A file beside the targets.", PathPresence.Present)],
            },
            runReach: null,
            residue: null,
            activity: null,
            progress: null,
            underway: null,
            ct);
    }

    /// <summary>Finds nothing in use, and records how many paths had been followed when each step asked.</summary>
    private sealed class CountAtTheCheck(Func<int> followed) : IUseCheck
    {
        private readonly ConcurrentQueue<int> _counts = new();

        public IReadOnlyCollection<int> Counts => _counts;

        public Task<IReadOnlyList<InUseNow>> AskAsync(DeleteStep step, CancellationToken ct)
        {
            _counts.Enqueue(followed());
            return Task.FromResult<IReadOnlyList<InUseNow>>([]);
        }
    }
}
