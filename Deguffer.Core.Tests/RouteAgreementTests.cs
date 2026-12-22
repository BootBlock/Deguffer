using Deguffer.Core.Configuration;
using Deguffer.Core.Execution;
using Deguffer.Core.Exploring;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Core.Scanning.Mft;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// §5.5's two routes, asked the same question about the same tree.
///
/// Everywhere else in the suite the fast path is tested against a synthesised table and the walk
/// against a real directory, so the two are never compared — and a disagreement between them is
/// invisible from either side. It is also the disagreement that matters most: which route runs
/// depends on the process token, so a divergence here means the same machine is described two
/// different ways depending on how the user happened to start the app.
/// </summary>
public class RouteAgreementTests
{
    private static DirectoryScanner Walking() =>
        new(FakeMftSourceFactory.Unavailable(FallbackReason.NotElevated));

    // The table waited for, because under Auto a walk of these small trees can answer first, and
    // the comparison would then be the walk with itself.
    private static DirectoryScanner Indexing(string path, MftFixture fixture) =>
        new(FakeMftSourceFactory.Serving(Path.GetFullPath(path)[0], fixture), tuning: RouteTuners.Table);

    [Fact]
    public async Task TheTwoRoutesTotalOneTreeToTheSameNumber()
    {
        using var temp = new TempDirectory();

        var (path, fixture) = MirroredTree.Realise(temp, new TreeDirectory(
            "cache",
            new TreeFile("a.tgz", 4096),
            new TreeFile("empty.tmp", 0),
            new TreeDirectory(
                "content-v2",
                new TreeFile("b.tgz", 8000),
                new TreeDirectory("no-entries")),
            new TreeDirectory("sha512", new TreeFile("c.tgz", 1234))));

        var walked = await Walking().MeasureAsync(path, ct: TestContext.Current.CancellationToken);
        var indexed = await Indexing(path, fixture).MeasureAsync(path, ct: TestContext.Current.CancellationToken);

        // The routes have to have been different ones, or this compares a number with itself.
        Assert.Equal(ScanStrategy.ParallelEnumeration, walked.Strategy);
        Assert.Equal(ScanStrategy.MasterFileTable, indexed.Strategy);

        Assert.Equal(4096 + 8000 + 1234, walked.Size.Logical);
        Assert.Equal(walked.Size.Logical, indexed.Size.Logical);
        Assert.Equal(walked.Size.Reclaimable, indexed.Size.Reclaimable);
    }

    /// <summary>
    /// #171: a file with names in two folders, as uv links a cache into a virtual environment, and
    /// a second name beside the first. Both routes count it once for each name a folder holds, so
    /// each folder, and the tree above both, measures alike whichever route runs. Before, the table
    /// placed the file under one name, and every one of these figures depended on elevation.
    /// </summary>
    [Fact]
    public async Task TheTwoRoutesCountAHardLinkedFileOnceForEachName()
    {
        using var temp = new TempDirectory();

        var (path, fixture) = MirroredTree.Realise(temp, new TreeDirectory(
            "uv",
            new TreeDirectory(
                "cache",
                new TreeFile("numpy.pyd", 4096),
                new TreeLink("numpy-copy.pyd", "cache", "numpy.pyd")),
            new TreeDirectory(
                "venv",
                new TreeFile("pyvenv.cfg", 100),
                new TreeLink("numpy.pyd", "cache", "numpy.pyd"))));

        foreach (var (measured, logical, entries) in new[]
        {
            (path, (3 * 4096) + 100, 7),
            (Path.Combine(path, "cache"), 2 * 4096, 3),
            (Path.Combine(path, "venv"), 4096 + 100, 3),
        })
        {
            var walked = await Walking().MeasureAsync(measured, ct: TestContext.Current.CancellationToken);
            var indexed = await Indexing(path, fixture).MeasureAsync(measured, ct: TestContext.Current.CancellationToken);

            Assert.Equal(ScanStrategy.ParallelEnumeration, walked.Strategy);
            Assert.Equal(ScanStrategy.MasterFileTable, indexed.Strategy);

            Assert.Equal(logical, walked.Size.Logical);
            Assert.Equal(walked.Size.Logical, indexed.Size.Logical);
            Assert.Equal(entries, walked.Size.Entries);
            Assert.Equal(walked.Size.Entries, indexed.Size.Entries);
        }
    }

    /// <summary>
    /// The same tree drawn by both of Explore's routes: the file is drawn under each of its names,
    /// at its size and length, on either route.
    /// </summary>
    [Fact]
    public void TheTwoRoutesDrawAHardLinkedFileUnderEachName()
    {
        using var temp = new TempDirectory();

        var (path, fixture) = MirroredTree.Realise(temp, new TreeDirectory(
            "uv",
            new TreeDirectory(
                "cache",
                new TreeFile("numpy.pyd", 4096),
                new TreeLink("numpy-copy.pyd", "cache", "numpy.pyd")),
            new TreeDirectory(
                "venv",
                new TreeFile("pyvenv.cfg", 100),
                new TreeLink("numpy.pyd", "cache", "numpy.pyd"))));

        using var source = fixture.Build();

        var walked = WalkExploreReader.Read(path, ScanTuner.Shipped, OccupancyProbe.Default, progress: null, TimeProvider.System, TestContext.Current.CancellationToken);
        var indexed = MftExploreReader.Read(source, path[..3], [], TableTuning.Default, progress: null, TestContext.Current.CancellationToken).Tree!;

        var walkedSizes = SizesByPath(walked, walked.RootNode);
        var indexedSizes = SizesByPath(indexed, TreeNodes.At(indexed, path));

        Assert.Equal(7, walkedSizes.Count);
        Assert.Equal(walkedSizes, indexedSizes);

        Assert.Equal(4096, walkedSizes[@".\venv\numpy.pyd"].Length);
        Assert.Equal(4096, walkedSizes[@".\cache\numpy-copy.pyd"].Length);
        Assert.Equal((3 * 4096) + 100, walkedSizes["."].Length);
    }

    /// <summary>
    /// Every node at or below <paramref name="from"/>, by its path relative to it, with its space on
    /// disk and its length. Relative and descended for the reasons <see cref="DatesByPath"/> gives.
    /// </summary>
    private static Dictionary<string, (long Size, long Length)> SizesByPath(ExploreTree tree, int from)
    {
        var sizes = new Dictionary<string, (long Size, long Length)>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<(int Node, string Path)>();

        pending.Push((from, "."));

        while (pending.TryPop(out var current))
        {
            sizes.Add(current.Path, (tree.SizeOf(current.Node), tree.LengthOf(current.Node)));

            foreach (var child in tree.ChildrenOf(current.Node))
            {
                pending.Push((child, Path.Combine(current.Path, tree.NameOf(child))));
            }
        }

        return sizes;
    }

    /// <summary>
    /// A measurement told to leave entries out, on both routes. The table places a folder by its name
    /// and leaves it out, keeps the root out of the count, and agrees with the walk on both numbers.
    /// </summary>
    [Fact]
    public async Task TheTwoRoutesAgreeAboutWhatABoundLeavesOut()
    {
        using var temp = new TempDirectory();

        var (path, fixture) = MirroredTree.Realise(temp, new TreeDirectory(
            "scratch",
            new TreeFile("abandoned.tmp", 4096),
            new TreeDirectory("live-session", new TreeFile("working.txt", 8000)),
            new TreeDirectory("Adobe", new TreeFile("beside.tmp", 1234), new TreeDirectory("Disk Cache", new TreeFile("frame.bin", 5000)))));

        var bounds = new ScanBounds(
            KeepRoot: true,
            [Path.Combine(path, "live-session"), Path.Combine(path, "Adobe", "Disk Cache")]);

        var walked = await Walking().MeasureAsync(path, MinimumAge.Off, bounds, ct: TestContext.Current.CancellationToken);
        var indexed = await Indexing(path, fixture).MeasureAsync(path, MinimumAge.Off, bounds, ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.ParallelEnumeration, walked.Strategy);
        Assert.Equal(ScanStrategy.MasterFileTable, indexed.Strategy);

        Assert.Equal(4096 + 1234, walked.Size.Logical);
        Assert.Equal(walked.Size.Logical, indexed.Size.Logical);

        // abandoned.tmp and beside.tmp: scratch is kept, and Adobe holds what stays.
        Assert.Equal(2, walked.Size.Entries);
        Assert.Equal(walked.Size.Entries, indexed.Size.Entries);
    }

    /// <summary>
    /// A folder emptied in place is kept out of its own count on both routes, with nothing inside it
    /// held back: the one case where it would otherwise be counted.
    /// </summary>
    [Fact]
    public async Task TheTwoRoutesAgreeAboutAFolderEmptiedInPlace()
    {
        using var temp = new TempDirectory();

        var (path, fixture) = MirroredTree.Realise(temp, new TreeDirectory(
            "bin",
            new TreeFile("a.tmp", 4096),
            new TreeDirectory("folder", new TreeFile("b.tmp", 1234))));

        var walked = await Walking().MeasureAsync(path, MinimumAge.Off, ScanBounds.Contents, ct: TestContext.Current.CancellationToken);
        var indexed = await Indexing(path, fixture).MeasureAsync(path, MinimumAge.Off, ScanBounds.Contents, ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.MasterFileTable, indexed.Strategy);

        // a.tmp, b.tmp and folder, and not bin.
        Assert.Equal(3, walked.Size.Entries);
        Assert.Equal(walked.Size.Entries, indexed.Size.Entries);
    }

    /// <summary>
    /// A file left out is placed by its number, which a table that was not read from this disk does
    /// not hold. The table cannot say which record to leave out, so the walk answers, and the file is
    /// still left out of the figure.
    /// </summary>
    [Fact]
    public async Task AFileTheTableCannotPlaceSendsTheMeasurementToTheWalk()
    {
        using var temp = new TempDirectory();

        var (path, fixture) = MirroredTree.Realise(temp, new TreeDirectory(
            "scratch",
            new TreeFile("abandoned.tmp", 4096),
            new TreeFile("installer.msi", 8000)));

        var indexed = await Indexing(path, fixture).MeasureAsync(
            path,
            MinimumAge.Off,
            new ScanBounds(KeepRoot: true, [Path.Combine(path, "installer.msi")]), ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.ParallelEnumeration, indexed.Strategy);
        Assert.Equal(4096, indexed.Size.Logical);
    }

    /// <summary>
    /// §9 on both routes at once. An elevated run and an unelevated one have to leave the same store
    /// out of the same total and name it by the same path, or a row's figure and the protection
    /// proven after its clean would depend on how the app was started.
    /// </summary>
    [Fact]
    public async Task TheTwoRoutesAgreeAboutAnOutlookDataFile()
    {
        using var temp = new TempDirectory();

        var (path, fixture) = MirroredTree.Realise(temp, new TreeDirectory(
            "scratch",
            new TreeFile("abandoned.tmp", 4096),
            new TreeDirectory(
                "Temp1_mail.zip",
                new TreeFile("archive.pst", 65536),
                new TreeFile("readme.txt", 100))));

        var walked = await Walking().MeasureAsync(path, ct: TestContext.Current.CancellationToken);
        var indexed = await Indexing(path, fixture).MeasureAsync(path, ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.ParallelEnumeration, walked.Strategy);
        Assert.Equal(ScanStrategy.MasterFileTable, indexed.Strategy);

        Assert.Equal(4096 + 100, walked.Size.Logical);
        Assert.Equal(walked.Size.Logical, indexed.Size.Logical);
        Assert.Equal(walked.Size.Entries, indexed.Size.Entries);

        Assert.Equal([Path.Combine(path, "Temp1_mail.zip", "archive.pst")], walked.MailStores);
        Assert.Equal(walked.MailStores, indexed.MailStores, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A single file, which is what <c>C:\Windows\MEMORY.DMP</c> is, and where the two routes turn
    /// out to be one.
    ///
    /// The index cannot resolve a file path — only directories carry names in it, deliberately —
    /// so an elevated run reaches the same code an unelevated one does. What made that worth pinning
    /// is that the code answered <em>zero</em> for anything that was not a directory, on both routes,
    /// which for the largest reclaim Deguffer knows about produces a step nobody can select.
    ///
    /// It is also why a file is reported as <see cref="ScanStrategy.DirectRead"/> rather than as the
    /// walk. A fallback reason explains a slow scan, one <c>stat</c> is not slow, and the elevated
    /// run would otherwise carry a sentence apologising for a walk that never happened.
    /// </summary>
    [Fact]
    public async Task TheTwoRoutesAgreeOnASingleFileAndNeitherApologisesForIt()
    {
        using var temp = new TempDirectory();

        var (directory, fixture) = MirroredTree.Realise(temp, new TreeDirectory(
            "dumps", new TreeFile("MEMORY.DMP", 65536)));

        var file = Path.Combine(directory, "MEMORY.DMP");

        var walked = await Walking().MeasureAsync(file, ct: TestContext.Current.CancellationToken);
        var indexed = await Indexing(file, fixture).MeasureAsync(file, ct: TestContext.Current.CancellationToken);

        Assert.Equal(65536, walked.Size.Reclaimable);
        Assert.Equal(walked.Size.Reclaimable, indexed.Size.Reclaimable);
        Assert.Equal(walked.Size.Logical, indexed.Size.Logical);

        foreach (var result in new[] { walked, indexed })
        {
            Assert.Equal(ScanStrategy.DirectRead, result.Strategy);
            Assert.Equal(FallbackReason.None, result.Fallback);
            Assert.Null(result.FallbackNote);
        }

        // The containing directory still goes the two separate ways, so the fixture really does
        // serve the index and the comparison above is not two identical code paths by accident.
        Assert.Equal(ScanStrategy.ParallelEnumeration, (await Walking().MeasureAsync(directory, ct: TestContext.Current.CancellationToken)).Strategy);
        Assert.Equal(ScanStrategy.MasterFileTable, (await Indexing(directory, fixture).MeasureAsync(directory, ct: TestContext.Current.CancellationToken)).Strategy);
    }

    /// <summary>
    /// The disagreement that used to reach the user, and no longer does.
    ///
    /// <para>A file small enough to live inside its own MFT record occupies no clusters, so the
    /// table reports zero allocated where the walk reports the file's length. That difference is
    /// real and is still asserted below. What changed is which number is shown: while the reported
    /// figure was allocated, an elevated run measured a populated directory at zero — and a step
    /// with nothing to reclaim cannot be selected, so elevating took the location away rather than
    /// describing it more precisely. Measured on a real machine, that is every per-volume Recycle
    /// Bin: seven of them, 0 allocated against 903 logical.</para>
    ///
    /// <para>The routes now agree on what they report and still differ on what they know, which is
    /// the right way round. <see cref="ScanSize.Reclaimable"/> carries why.</para>
    /// </summary>
    [Fact]
    public async Task TheRoutesAgreeOnAResidentFileAndStillDifferOnWhatItOccupies()
    {
        using var temp = new TempDirectory();

        var (path, fixture) = MirroredTree.Realise(temp, new TreeDirectory(
            "cache",
            new TreeFile("index.json", 300, Resident: true)));

        var walked = await Walking().MeasureAsync(path, ct: TestContext.Current.CancellationToken);
        var indexed = await Indexing(path, fixture).MeasureAsync(path, ct: TestContext.Current.CancellationToken);

        // The routes really were different ones, or this compares a number with itself.
        Assert.Equal(ScanStrategy.ParallelEnumeration, walked.Strategy);
        Assert.Equal(ScanStrategy.MasterFileTable, indexed.Strategy);

        Assert.Equal(300, walked.Size.Reclaimable);
        Assert.Equal(300, indexed.Size.Reclaimable);

        // The table still knows the thing the walk cannot: those 300 bytes occupy no clusters.
        Assert.Equal(300, walked.Size.Allocated);
        Assert.Equal(0, indexed.Size.Allocated);
    }

    /// <summary>
    /// The consequence of the above, at the seam that decides it. A step's
    /// <see cref="CleanupStep.RemovesSomething"/> is what both <c>Finding.HasSomethingToRemove</c> and
    /// the shell's per-step checkbox read, and for a cache rather than a leftover it answers from the
    /// bytes alone, so a directory measured at zero is one the user is shown and cannot act on.
    ///
    /// <para>Asserted through a step rather than through a <see cref="ScanSize"/> alone, because the
    /// size was never the defect: the defect was a populated directory arriving at the shell as
    /// nothing to do. A fixture where the two axes agreed could not have caught it.</para>
    /// </summary>
    [Fact]
    public async Task AnElevatedRunStillOffersADirectoryWhoseFilesOccupyNoClusters()
    {
        using var temp = new TempDirectory();

        var (path, fixture) = MirroredTree.Realise(temp, new TreeDirectory(
            "cache",
            new TreeFile("index.json", 300, Resident: true)));

        var indexed = await Indexing(path, fixture).MeasureAsync(path, ct: TestContext.Current.CancellationToken);

        var step = new DeleteDirectoryStep(path, "A cache of resident files.")
        {
            Estimated = indexed.Size,
        };

        Assert.Equal(ScanStrategy.MasterFileTable, indexed.Strategy);
        Assert.Equal(300, step.EstimatedBytes);
        Assert.True(step.RemovesSomething);
    }

    /// <summary>
    /// Discovery has two routes for the same reason measurement does, and the same obligation. The
    /// index descends the table rather than the disk, so it has to stop where the walk stops by its
    /// own hand — otherwise an elevated run offers to delete directories an unelevated one would
    /// never have found.
    /// </summary>
    [Fact]
    public async Task TheTwoRoutesFindTheSameDirectoriesInASourceRoot()
    {
        using var temp = new TempDirectory();

        var (root, fixture) = MirroredTree.Realise(temp, new TreeDirectory(
            "src",
            new TreeDirectory(
                "Example",
                new TreeDirectory("obj", new TreeDirectory("Debug", new TreeDirectory("obj"))),
                new TreeDirectory("bin")),
            new TreeDirectory(".git", new TreeDirectory("obj")),
            new TreeDirectory("node_modules", new TreeDirectory("left-pad", new TreeDirectory("obj")))));

        var walked = await Discovery(Walking()).FindAsync([new SourceRoot(root)], TestContext.Current.CancellationToken);
        var indexed = await Discovery(Indexing(root, fixture)).FindAsync([new SourceRoot(root)], TestContext.Current.CancellationToken);

        Assert.True(walked.FellBack);
        Assert.False(indexed.FellBack);

        Assert.Equal([Path.Combine(root, "Example", "obj")], walked.Candidates);
        Assert.Equal(walked.Candidates, indexed.Candidates);
    }

    /// <summary>
    /// The same agreement with several names sought at once, which is how a real pass searches. Each
    /// route has to stop at every name: at a <c>target</c> inside an <c>obj</c>, at an <c>obj</c>
    /// inside a sought <c>node_modules</c>, and at <c>.git</c>, which is never entered.
    /// </summary>
    [Fact]
    public async Task TheTwoRoutesFindTheSameDirectoriesForSeveralNames()
    {
        using var temp = new TempDirectory();

        var (root, fixture) = MirroredTree.Realise(temp, new TreeDirectory(
            "src",
            new TreeDirectory(
                "app",
                new TreeDirectory("node_modules", new TreeDirectory("left-pad", new TreeDirectory("obj"))),
                new TreeDirectory("obj", new TreeDirectory("target"))),
            new TreeDirectory("crate", new TreeDirectory("target", new TreeDirectory("obj"))),
            new TreeDirectory(".git", new TreeDirectory("target")),
            new TreeDirectory("deep", new TreeDirectory("a", new TreeDirectory("b", new TreeDirectory("obj"))))));

        string[] names = ["obj", "target", "node_modules"];

        var walked = await Discovery(Walking(), names).FindAsync([new SourceRoot(root)], TestContext.Current.CancellationToken);
        var indexed = await Discovery(Indexing(root, fixture), names).FindAsync([new SourceRoot(root)], TestContext.Current.CancellationToken);

        Assert.True(walked.FellBack);
        Assert.False(indexed.FellBack);

        Assert.Equal(
            [
                Path.Combine(root, "app", "node_modules"),
                Path.Combine(root, "app", "obj"),
                Path.Combine(root, "crate", "target"),
                Path.Combine(root, "deep", "a", "b", "obj"),
            ],
            walked.Candidates);
        Assert.Equal(walked.Candidates, indexed.Candidates);
    }

    /// <summary>
    /// Both routes stop at every name the search refuses, on a real tree: the <c>obj</c> Mercurial
    /// mirrors from a project is offered by neither, and the project's own is offered by both.
    /// </summary>
    [Theory]
    [MemberData(nameof(NeverEnteredNames.All), MemberType = typeof(NeverEnteredNames))]
    public async Task TheTwoRoutesStopAtEveryNameTheSearchRefuses(string name)
    {
        using var temp = new TempDirectory();

        var (root, fixture) = MirroredTree.Realise(temp, new TreeDirectory(
            "src",
            new TreeDirectory("Example", new TreeDirectory("obj")),
            new TreeDirectory(
                name,
                new TreeDirectory("store", new TreeDirectory("data", new TreeDirectory("Example", new TreeDirectory("obj")))))));

        var walked = await Discovery(Walking()).FindAsync([new SourceRoot(root)], TestContext.Current.CancellationToken);
        var indexed = await Discovery(Indexing(root, fixture)).FindAsync([new SourceRoot(root)], TestContext.Current.CancellationToken);

        Assert.True(walked.FellBack);
        Assert.False(indexed.FellBack);

        Assert.Equal([Path.Combine(root, "Example", "obj")], walked.Candidates);
        Assert.Equal(walked.Candidates, indexed.Candidates);
    }

    /// <summary>
    /// The agreement has to survive long names as well, because the index route decides what to keep
    /// by taking a path apart rather than by walking it. A disagreement there is not a crash: it is a
    /// candidate list quietly differing from the walk's, which is the one thing these tests exist to
    /// rule out.
    ///
    /// <para>The depth is not itself a §6.3 assertion. Both routes reach the deep <c>obj</c> whether
    /// or not Core prefixes anything, because .NET prefixes at 260 characters on its own — see
    /// <see cref="LongPathTests.TheRuntimeStillReachesPastMaxPathWithoutOurPrefix"/>. What is
    /// established here is the agreement, not the prefix.</para>
    /// </summary>
    [Fact]
    public async Task TheTwoRoutesAgreeOnDirectoriesPastMaxPath()
    {
        const string Deep = "a-source-directory-with-a-name-long-enough-to-push-past-max-path";

        using var temp = new TempDirectory();

        var (root, fixture) = MirroredTree.Realise(temp, new TreeDirectory(
            "src",
            new TreeDirectory(
                Deep,
                new TreeDirectory(
                    Deep,
                    new TreeDirectory(Deep, new TreeDirectory("obj", new TreeFile("Example.dll", 64))),
                    new TreeDirectory("node_modules", new TreeDirectory("obj"))))));

        Assert.True(Path.Combine(root, Deep, Deep, Deep, "obj").Length > 260, "the tree is not long enough to test anything");

        var walked = await Discovery(Walking()).FindAsync([new SourceRoot(root)], TestContext.Current.CancellationToken);
        var indexed = await Discovery(Indexing(root, fixture)).FindAsync([new SourceRoot(root)], TestContext.Current.CancellationToken);

        Assert.Equal([Path.Combine(root, Deep, Deep, Deep, "obj")], walked.Candidates);
        Assert.Equal(walked.Candidates, indexed.Candidates);
    }

    /// <summary>
    /// An approved root that is itself called <c>obj</c> is not a candidate. The walk cannot return
    /// it — it starts inside it — and the index must not either: the user approved that folder as a
    /// place to search, which is not the same as offering it up for deletion.
    /// </summary>
    [Fact]
    public async Task NeitherRouteOffersTheApprovedRootItself()
    {
        using var temp = new TempDirectory();

        var (root, fixture) = MirroredTree.Realise(temp, new TreeDirectory("obj", new TreeFile("Example.dll", 512)));

        var walked = await Discovery(Walking()).FindAsync([new SourceRoot(root)], TestContext.Current.CancellationToken);
        var indexed = await Discovery(Indexing(root, fixture)).FindAsync([new SourceRoot(root)], TestContext.Current.CancellationToken);

        Assert.Empty(walked.Candidates);
        Assert.Empty(indexed.Candidates);
    }

    /// <summary>
    /// The disagreement discovery is <em>meant</em> to have, and the one this class exists to keep
    /// visible: below a directory the account may not list, the walk finds nothing and the index
    /// finds everything.
    ///
    /// <para>The walk has to enumerate, and an enumeration that is refused yields nothing rather
    /// than a partial view, so the whole subtree is out of its reach. The MFT reads file records and
    /// no ACL guards those. Reach is therefore a property of the token, not of the rules, and
    /// <see cref="SourceTreeBoundary"/> cannot equalise it — it judges a candidate by name, and a
    /// name says nothing about who may read it.</para>
    ///
    /// <para>Three things are asserted in the one denied tree, because the argument for accepting
    /// the disagreement needs all three and each is worthless alone. The walk finds nothing. The
    /// index still refuses everything the boundary refuses — a nested candidate, a directory under
    /// <c>.git</c>, one under <c>node_modules</c> — so the extra reach carries no extra licence. And
    /// what the index does offer is a whole candidate rather than a broken one: denying the right to
    /// <em>list</em> a directory leaves the right to traverse it, so the project around the
    /// candidate is readable and the candidate itself measures. That last one is the claim the whole
    /// argument rests on, and it is the one that would be invisible if it stopped being true.</para>
    /// </summary>
    [Fact]
    public async Task OnlyTheIndexReachesBelowADirectoryTheAccountMayNotList()
    {
        using var temp = new TempDirectory();

        var (root, fixture) = MirroredTree.Realise(temp, new TreeDirectory(
            "src",
            new TreeDirectory(
                "restricted",
                new TreeDirectory(
                    "Example",
                    new TreeFile("Example.csproj", 64),
                    new TreeDirectory("obj", new TreeFile("Example.dll", 128), new TreeDirectory("obj"))),
                new TreeDirectory(".git", new TreeDirectory("obj")),
                new TreeDirectory("node_modules", new TreeDirectory("left-pad", new TreeDirectory("obj"))))));

        var candidate = Path.Combine(root, "restricted", "Example", "obj");

        using var denied = new DeniedDirectory(Path.Combine(root, "restricted"));

        var walked = await Discovery(Walking()).FindAsync([new SourceRoot(root)], TestContext.Current.CancellationToken);
        var indexed = await Discovery(Indexing(root, fixture)).FindAsync([new SourceRoot(root)], TestContext.Current.CancellationToken);

        Assert.Empty(walked.Candidates);
        Assert.Equal([candidate], indexed.Candidates);

        // The candidate is a real one, which is what makes this reach rather than licence. A path
        // through the denied directory still resolves, so everything §5.2 recognises a build
        // directory by is readable, and the size the user is shown is measured rather than guessed.
        Assert.True(File.Exists(Path.Combine(root, "restricted", "Example", "Example.csproj")));
        Assert.Equal(128, (await Walking().MeasureAsync(candidate, ct: TestContext.Current.CancellationToken)).Size.Logical);
    }

    /// <summary>
    /// The dates, which are the newest thing the two routes both have to answer for.
    ///
    /// <para>They arrive by genuinely different means — the table decodes
    /// <c>$STANDARD_INFORMATION</c>, and the walk reads the directory entry the enumeration
    /// cached — so nothing but a comparison like this can show they agree. A disagreement would be
    /// silent: both routes would show a plausible date, and which one the user saw would depend on
    /// whether they had started the app as administrator.</para>
    ///
    /// <para>The described tree is stamped, so both sides are asked about one instant rather than
    /// two that resemble each other. Every entry is compared, not a sample, and the folder's own
    /// rolled-up date is compared with it — that one is computed from the children on both routes
    /// rather than read, so it is where an off-by-one in either would show.</para>
    /// </summary>
    [Fact]
    public void TheTwoRoutesDateOneTreeIdentically()
    {
        using var temp = new TempDirectory();

        var made = new DateTime(2021, 4, 5, 9, 15, 0, DateTimeKind.Utc);
        var written = new DateTime(2024, 11, 30, 17, 45, 0, DateTimeKind.Utc);

        var (path, fixture) = MirroredTree.Realise(temp, new TreeDirectory(
            "cache",
            new TreeFile("a.tgz", 4096) { Created = made, Modified = written },
            new TreeDirectory("content-v2", new TreeFile("b.tgz", 8000)
            {
                Created = made.AddDays(1),
                Modified = written.AddDays(1),
            })
            {
                Created = made.AddYears(-1),
                Modified = made.AddYears(-1),
            })
        {
            Created = made.AddYears(-2),
            Modified = made.AddYears(-2),
        });

        using var source = fixture.Build();

        var walked = WalkExploreReader.Read(path, ScanTuner.Shipped, OccupancyProbe.Default, progress: null, TimeProvider.System, TestContext.Current.CancellationToken);
        // The whole volume, then descended to the tree — rather than a scoped read, which would
        // root the table at the same folder the walk was handed and hide any disagreement about
        // where that folder sits.
        var indexed = MftExploreReader.Read(source, path[..3], [], TableTuning.Default, progress: null, TestContext.Current.CancellationToken).Tree!;

        var walkedDates = DatesByPath(walked, walked.RootNode);
        var indexedDates = DatesByPath(indexed, TreeNodes.At(indexed, path));

        // Both routes found the same tree, or the comparison below is over an empty intersection.
        Assert.Equal(4, walkedDates.Count);
        Assert.Equal(walkedDates.Keys.Order(), indexedDates.Keys.Order());

        Assert.Equal(walkedDates, indexedDates);

        // And the dates are the ones the description asked for, so this is not two routes agreeing
        // about nothing.
        Assert.Equal((made, written), walkedDates[@".\a.tgz"]);
        Assert.Equal((made.AddYears(-2), written.AddDays(1)), walkedDates["."]);
    }

    /// <summary>
    /// Every node at or below <paramref name="from"/>, by its path relative to it, with the two
    /// dates the tree carries.
    ///
    /// <para>Relative, because the two trees are rooted differently: the walk is handed the tree's
    /// own path and the table is addressed from the volume root. Descended through
    /// <see cref="ExploreTree.ChildrenOf"/> rather than looped over every node, because the table
    /// route sizes its arrays to the whole record count and asking an unfilled slot for a path
    /// throws.</para>
    /// </summary>
    private static Dictionary<string, (DateTime? Created, DateTime? Modified)> DatesByPath(
        ExploreTree tree, int from)
    {
        var dates = new Dictionary<string, (DateTime? Created, DateTime? Modified)>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<(int Node, string Path)>();

        // A fixed label rather than the node's own name. The two routes disagree about what the
        // starting node is called and are meant to: the walk names its root by the path it was
        // handed, and the table names the same directory by its entry. Neither is wrong, and
        // neither is what this compares.
        pending.Push((from, "."));

        while (pending.TryPop(out var current))
        {
            dates[current.Path] = (tree.CreatedOf(current.Node).Utc, tree.ModifiedOf(current.Node).Utc);

            foreach (var child in tree.ChildrenOf(current.Node))
            {
                pending.Push((child, Path.Combine(current.Path, tree.NameOf(child))));
            }
        }

        return dates;
    }

    /// <summary>
    /// #257: one folder of cloud, compressed, sparse and plain files, drawn by both routes, comes to
    /// the same space on disk and the same length, and explains itself the same way. Before, the
    /// table drew every one at its length and the walk drew the placeholders' lengths too, so an
    /// elevated run and an unelevated one disagreed with the drive rather than with each other.
    ///
    /// <para>Each side is given what it really meets. The table gets records laid out as NTFS lays
    /// them out. The walk gets the listing Windows hands a process that is not the sync app, in
    /// which a placeholder shows only its recall attribute, and a file system that answers what each
    /// marked file occupies. <see cref="WalkExploreReaderTests.DrawsAFileHeldOnlyOnlineAtWhatItOccupies"/>
    /// shows that listing against a real sync root.</para>
    /// </summary>
    [Fact]
    public void TheTwoRoutesDrawOneFolderOfStoredFilesAlike()
    {
        const uint Cache = 20;

        using var source = new MftFixture()
            .AddDirectory(Cache, MftRecord.RootRecordNumber, "cache")
            .AddCloudFile(21, Cache, "film.mkv", logical: 5_000_000)
            .AddCloudFile(22, Cache, "partly.zip", logical: 900_000, onDisk: 65_536)
            .AddCompressedFile(23, Cache, "log.txt", logical: 2_097_152, onDisk: 131_072)
            .AddSparseFile(24, Cache, "disk.vhdx", logical: 2_097_152, onDisk: 8192)
            .AddFile(25, Cache, "plain.tgz", allocated: 4096, logical: 4096)
            .Build();

        var indexed = MftExploreReader.Read(
            source, @"C:\cache", ["cache"], TableTuning.Default, progress: null, TestContext.Current.CancellationToken).Tree!;

        const FileAttributes Recall = (FileAttributes)0x0040_0000;
        const string Listed = @"\\?\C:\cache";
        var when = new DateTime(2026, 1, 2, 3, 4, 0, DateTimeKind.Utc).ToFileTimeUtc();

        var listing = new DirectoryContents(
            Listed,
            [
                new WalkEntry(Listed, "film.mkv", FileAttributes.Archive | Recall, 5_000_000, when, when),
                new WalkEntry(Listed, "partly.zip", FileAttributes.Archive | Recall, 900_000, when, when),
                new WalkEntry(Listed, "log.txt", FileAttributes.Archive | FileAttributes.Compressed, 2_097_152, when, when),
                new WalkEntry(Listed, "disk.vhdx", FileAttributes.Archive | FileAttributes.SparseFile, 2_097_152, when, when),
                new WalkEntry(Listed, "plain.tgz", FileAttributes.Archive, 4096, when, when),
            ],
            [],
            [],
            ListingEnd.Listed);

        var probe = new FakeOccupancyProbe()
            .Occupying("film.mkv", 0)
            .Occupying("partly.zip", 65_536)
            .Occupying("log.txt", 131_072)
            .Occupying("disk.vhdx", 8192);

        var builder = new ExploreTreeBuilder(@"C:\cache");
        var children = new ExploreChild[listing.Count];
        WalkExploreReader.Describe(listing, probe, children);
        builder.AddChildren(ExploreTreeBuilder.RootNode, children);
        var walked = builder.Build(ExploreChildOrder.BySize);

        Assert.Equal(65_536 + 131_072 + 8192 + 4096, indexed.TotalBytes);
        Assert.Equal(indexed.TotalBytes, walked.TotalBytes);
        Assert.Equal(indexed.TotalLength, walked.TotalLength);
        Assert.Equal(indexed.StorageOf(indexed.RootNode), walked.StorageOf(walked.RootNode));

        Assert.Equal(StoredByName(indexed), StoredByName(walked));
        Assert.False(indexed.HasUnknownSizes);
        Assert.False(walked.HasUnknownSizes);
    }

    /// <summary>Each file directly under the root, with its space on disk, its length and its storage.</summary>
    private static Dictionary<string, (long Size, long Length, FileStorage Storage)> StoredByName(ExploreTree tree)
    {
        var stored = new Dictionary<string, (long, long, FileStorage)>(StringComparer.Ordinal);

        foreach (var child in tree.ChildrenOf(tree.RootNode))
        {
            stored.Add(tree.NameOf(child), (tree.SizeOf(child), tree.LengthOf(child), tree.StorageOf(child)));
        }

        return stored;
    }

    /// <summary>
    /// A discovery looking for <paramref name="names"/>, or for <c>obj</c> alone where none are
    /// given, which is what most of these tests compare the two routes over. The names a discovery is given are part of what defines its answer, so both routes get
    /// the same ones.
    /// </summary>
    private static SourceDirectoryDiscovery Discovery(IDirectoryScanner scanner, params string[] names)
    {
        var discovery = new SourceDirectoryDiscovery(scanner, new FakeVolumeInventory());
        discovery.Include(names is [] ? ["obj"] : names);
        return discovery;
    }
}
