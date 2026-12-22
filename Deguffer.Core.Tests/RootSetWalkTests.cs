using System.Collections.Concurrent;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;

namespace Deguffer.Core.Tests;

/// <summary>
/// Several roots in one walk: every thread busy from the start, each directory listed once however
/// many roots it lies in, and a root the outer walk cannot reach still walked.
///
/// <para>The trees here are listed through the walk's listing seam, so what is listed, and how much
/// at once, is counted rather than inferred from a total.</para>
/// </summary>
public sealed class RootSetWalkTests
{
    private const int Threads = 8;

    /// <summary>
    /// How long a walk that never reaches its count is waited for before the test fails rather than
    /// hangs. A walk that left the roots to the calling thread never reaches it at all, and one that
    /// does reaches it whenever its threads are scheduled, which on a loaded machine is later.
    /// </summary>
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(30);

    /// <summary>
    /// A list of folders with no folder inside them queues nothing as it is read, so the walk has to
    /// start its helpers for the roots themselves, or every root is read on the calling thread, one
    /// after another, which is the cost one walk for every root exists to remove.
    /// </summary>
    [Fact]
    public async Task ManyFoldersHoldingNoFolderAreListedAtTheFullThreadCountAtOnce()
    {
        var tree = new BlockingLeaves(Threads);
        string[] leaves = [.. Enumerable.Range(0, Threads * 2).Select(i => $@"Z:\leaf{i}")];

        var walk = Task.Factory.StartNew(
            () => RootSetWalk.Visit<object>(
                [.. leaves.Select(leaf => new WalkRoot(LongPath.Extended(leaf), LeftOut: null))],
                new WalkTuning(Threads, WalkTuning.MinimumListingBuffer),
                FileNames.All,
                DirectoryHold.None,
                tree.List,
                static (_, _, _, _) => new object(),
                static () => { },
                TimeProvider.System,
                TestContext.Current.CancellationToken),
            TaskCreationOptions.LongRunning);

        var reached = tree.WaitForFullCount(HangGuard);
        var peak = tree.Peak;
        tree.Release();
        await walk.WaitAsync(HangGuard, TestContext.Current.CancellationToken);

        Assert.True(reached, $"{peak} of {Threads} folders were being listed at once.");
        Assert.Equal(leaves.Length, tree.Listed);
    }

    /// <summary>
    /// A root inside another is met by the outer walk and joins it there: each directory is listed
    /// once, and visited once for each root it lies in, the inner root's own folder as that root's top.
    /// Asked inner first, so the outcome does not depend on the order the roots were given in.
    /// </summary>
    [Fact]
    public void ARootInsideAnotherIsListedOnceAndVisitedForBoth()
    {
        var tree = new FakeTree()
            .Folder(@"Z:\a", ("b", FileAttributes.Directory), ("one.bin", FileAttributes.Normal))
            .Folder(@"Z:\a\b", ("c", FileAttributes.Directory), ("two.bin", FileAttributes.Normal))
            .Folder(@"Z:\a\b\c", ("three.bin", FileAttributes.Normal));

        var visits = Walk(tree, @"Z:\a\b", @"Z:\a");

        Assert.Equal(
            [
                (0, @"Z:\a\b", true),
                (0, @"Z:\a\b\c", false),
                (1, @"Z:\a", true),
                (1, @"Z:\a\b", false),
                (1, @"Z:\a\b\c", false),
            ],
            visits);
        Assert.All(tree.Listings, listing => Assert.Equal(1, listing.Value));
        Assert.Equal(3, tree.Listings.Count);
    }

    /// <summary>
    /// The same path asked twice is one place to walk, with both roots starting there.
    /// </summary>
    [Fact]
    public void APathAskedTwiceIsListedOnceAndVisitedForEach()
    {
        var tree = new FakeTree()
            .Folder(@"Z:\a", ("one.bin", FileAttributes.Normal));

        var visits = Walk(tree, @"Z:\a", @"Z:\a\");

        Assert.Equal([(0, @"Z:\a", true), (1, @"Z:\a", true)], visits);
        Assert.Equal(1, tree.Listings[LongPath.Extended(@"Z:\a")]);
    }

    /// <summary>
    /// In a case-sensitive folder, <c>Foo</c> and <c>foo</c> are two folders. A root naming one starts
    /// at that one alone, as it would measured on its own, rather than taking in its neighbour's tree.
    /// </summary>
    [Fact]
    public void ARootInsideACaseSensitiveFolderStartsOnlyAtTheFolderItNames()
    {
        var tree = new FakeTree()
            .Folder(@"Z:\x", ("Foo", FileAttributes.Directory), ("foo", FileAttributes.Directory))
            .Folder(@"Z:\x\Foo", ("one.bin", FileAttributes.Normal))
            .Folder(@"Z:\x\foo", ("two.bin", FileAttributes.Normal));

        var visits = Walk(tree, @"Z:\x", @"Z:\x\foo");

        Assert.Equal(
            [
                (0, @"Z:\x", true),
                (0, @"Z:\x\Foo", false),
                (0, @"Z:\x\foo", false),
                (1, @"Z:\x\foo", true),
            ],
            visits);
    }

    /// <summary>
    /// A root the outer walk cannot enter, because the folder holding it is a link the walk never
    /// follows, is walked on its own afterwards, exactly as it would have been asked about alone. Left
    /// waiting for an outer walk that never meets it, it would measure nothing.
    /// </summary>
    [Fact]
    public void ARootBehindALinkTheOuterWalkDoesNotFollowIsWalkedOnItsOwn()
    {
        var tree = new FakeTree()
            .Folder(@"Z:\a", ("link", FileAttributes.Directory | FileAttributes.ReparsePoint), ("one.bin", FileAttributes.Normal))
            .Folder(@"Z:\a\link", ("inner", FileAttributes.Directory))
            .Folder(@"Z:\a\link\inner", ("two.bin", FileAttributes.Normal));

        var visits = Walk(tree, @"Z:\a", @"Z:\a\link\inner");

        Assert.Equal([(0, @"Z:\a", true), (1, @"Z:\a\link\inner", true)], visits);
        Assert.False(tree.Listings.ContainsKey(LongPath.Extended(@"Z:\a\link")));
    }

    /// <summary>
    /// The children of a folder that lie in exactly the roots it lies in, which in one root with nothing
    /// nested or left out is every child, are handed one array between them rather than one each.
    /// </summary>
    [Fact]
    public void ChildrenLyingInEveryRootTheirFolderDoesShareOneFrameArray()
    {
        var descended = Read([WalkRoot.Of(@"Z:\a", default)], @"Z:\a", "b", "c", "d");

        Assert.Equal(["b", "c", "d"], descended.Select(child => child.Name));
        Assert.All(descended, child => Assert.Same(descended[0].Frames, child.Frames));
        Assert.Equal([new RootSetWalk.Frame<string>(0, @"0:Z:\a")], descended[0].Frames);
    }

    /// <summary>
    /// A child a root starts at lies in one more root than its folder, so it is handed an array of its
    /// own holding both, and its siblings still share theirs.
    /// </summary>
    [Fact]
    public void AChildARootStartsAtHasFramesOfItsOwnAndItsSiblingsShare()
    {
        var descended = Read([WalkRoot.Of(@"Z:\a", default), WalkRoot.Of(@"Z:\a\b", default)], @"Z:\a", "b", "c", "d");
        var (b, c, d) = (descended[0].Frames, descended[1].Frames, descended[2].Frames);

        Assert.Equal([new RootSetWalk.Frame<string>(0, @"0:Z:\a"), new RootSetWalk.Frame<string>(1, null)], b);
        Assert.Same(c, d);
        Assert.Equal([new RootSetWalk.Frame<string>(0, @"0:Z:\a")], c);
    }

    /// <summary>
    /// A child one root leaves out lies in fewer roots than its folder, so it is handed an array of its
    /// own without that root, and its siblings still share theirs with both.
    /// </summary>
    [Fact]
    public void AChildOneRootLeavesOutHasFramesOfItsOwnAndItsSiblingsShare()
    {
        var sparing = WalkRoot.Of(@"Z:\a", new ScanBounds(KeepRoot: false, LeftOut: [@"Z:\a\b"]));
        var descended = Read([sparing, WalkRoot.Of(@"Z:\a", default)], @"Z:\a", "b", "c", "d");
        var (b, c, d) = (descended[0].Frames, descended[1].Frames, descended[2].Frames);

        Assert.Equal([new RootSetWalk.Frame<string>(1, @"1:Z:\a")], b);
        Assert.Same(c, d);
        Assert.Equal([new RootSetWalk.Frame<string>(0, @"0:Z:\a"), new RootSetWalk.Frame<string>(1, @"1:Z:\a")], c);
    }

    /// <summary>
    /// <paramref name="folder"/>, holding the folders <paramref name="children"/>, read as the first
    /// seed of a walk of <paramref name="roots"/>, with each child as it was descended into. The value
    /// each root keeps for a folder is the root's index and the folder's path.
    /// </summary>
    private static List<(string Name, RootSetWalk.Frame<string>[] Frames)> Read(
        WalkRoot[] roots,
        string folder,
        params string[] children)
    {
        var round = RootSetWalk.Round<string>.Of(roots, [.. Enumerable.Range(0, roots.Length)]);
        var directory = LongPath.Extended(folder);
        var contents = new DirectoryContents(
            directory,
            [.. children.Select(child => new WalkEntry(directory, child, FileAttributes.Directory, 0, default, default))],
            [],
            [],
            ListingEnd.Listed);
        var descended = new List<(string, RootSetWalk.Frame<string>[])>();

        RootSetWalk.Read(
            roots,
            round,
            round.Seeds[0].State,
            contents,
            (entry, frames) => descended.Add((entry.Name, frames)),
            (root, _, listed, _) => $"{root}:{LongPath.Display(listed.Directory)}");

        return descended;
    }

    /// <summary>Each visit as the root it was for, the folder, and whether it was that root's top.</summary>
    private static List<(int Root, string Folder, bool IsTop)> Walk(FakeTree tree, params string[] roots)
    {
        var visits = new ConcurrentBag<(int, string, bool)>();

        RootSetWalk.Visit<string>(
            [.. roots.Select(root => WalkRoot.Of(root, default))],
            new WalkTuning(Threads, WalkTuning.MinimumListingBuffer),
            FileNames.All,
            DirectoryHold.None,
            tree.List,
            (root, holder, contents, _) =>
            {
                var folder = LongPath.Display(contents.Directory);
                visits.Add((root, folder, holder is null));
                return folder;
            },
            static () => { },
            TimeProvider.System,
            TestContext.Current.CancellationToken);

        return [.. visits.OrderBy(visit => visit.Item1).ThenBy(visit => visit.Item2, StringComparer.Ordinal)];
    }

    /// <summary>A tree no volume holds, counting how often each folder is listed.</summary>
    private sealed class FakeTree
    {
        private readonly Dictionary<string, (string Name, FileAttributes Attributes)[]> _folders = new(StringComparer.Ordinal);

        public ConcurrentDictionary<string, int> Listings { get; } = new(StringComparer.Ordinal);

        public FakeTree Folder(string path, params (string Name, FileAttributes Attributes)[] children)
        {
            _folders[LongPath.Extended(path)] = children;
            return this;
        }

        public ListingEnd List(string directory, ListingRequest request, List<WalkEntry> into)
        {
            Listings.AddOrUpdate(directory, 1, (_, count) => count + 1);

            if (!_folders.TryGetValue(directory, out var children))
            {
                return new ListingEnd(PathPresence.Absent, ListingRefusal.None, WhileReading: false);
            }

            foreach (var (name, attributes) in children)
            {
                into.Add(new WalkEntry(directory, name, attributes, attributes.HasFlag(FileAttributes.Directory) ? 0 : 10, default, default));
            }

            return ListingEnd.Listed;
        }
    }

    /// <summary>
    /// Folders holding nothing, each of which blocks while it is listed until the walk has its whole
    /// thread count listing at once.
    /// </summary>
    private sealed class BlockingLeaves(int threads)
    {
        private readonly ManualResetEventSlim _full = new();
        private readonly ManualResetEventSlim _released = new();
        private int _inFlight;
        private int _peak;
        private int _listed;

        public int Peak => Volatile.Read(ref _peak);

        public int Listed => Volatile.Read(ref _listed);

        public ListingEnd List(string directory, ListingRequest request, List<WalkEntry> into)
        {
            Interlocked.Increment(ref _listed);

            var now = Interlocked.Increment(ref _inFlight);
            InterlockedMax(ref _peak, now);
            if (now == threads)
            {
                _full.Set();
            }

            _released.Wait();
            Interlocked.Decrement(ref _inFlight);

            return ListingEnd.Listed;
        }

        public bool WaitForFullCount(TimeSpan deadline) => _full.Wait(deadline);

        public void Release() => _released.Set();

        private static void InterlockedMax(ref int location, int value)
        {
            var seen = Volatile.Read(ref location);
            while (value > seen)
            {
                var was = Interlocked.CompareExchange(ref location, value, seen);
                if (was == seen)
                {
                    return;
                }

                seen = was;
            }
        }
    }
}
