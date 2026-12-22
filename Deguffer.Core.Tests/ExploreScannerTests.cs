using Deguffer.Core.Configuration;
using Deguffer.Core.Exploring;
using Deguffer.Core.Scanning;
using Deguffer.Core.Scanning.Mft;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The route choice for a whole volume, or for one folder on it: which of §5.5's two strategies
/// runs, and what the user is told about it.
///
/// <para>The distinction this exists to pin is that the walk is reached two ways. Usually something
/// was unavailable and the user can be offered a remedy; sometimes the walk is simply the right
/// route, and offering administrator rights that would change nothing is an apology for a choice
/// nobody made. Both arrive as <see cref="ScanStrategy.ParallelEnumeration"/>, so only the reason
/// and the note separate them.</para>
/// </summary>
public class ExploreScannerTests
{
    // A synthetic profile tree. Paths are invented rather than copied from a real machine.
    private const uint Users = 6;
    private const uint Profile = 7;
    private const uint Cache = 8;

    private const uint Sibling = 9;

    // Assembles a snapshot in the report that starts it, so the report after it hands it over.
    private static readonly Func<Action, Task> OnTheSpot = assemble =>
    {
        assemble();
        return Task.CompletedTask;
    };

    /// <summary>
    /// A scanner whose walk reads nothing, for a scan of <see cref="DriveLetters.Faked"/> or of a
    /// share. See <see cref="WalkRecorder"/>.
    /// </summary>
    private static ExploreScanner OnTheFakes(IMftSourceFactory sources, WalkRecorder? walks = null, ScanTuner? tuning = null) =>
        new(sources, tuning: tuning) { Walker = (walks ?? new WalkRecorder()).Walk };

    /// <summary>
    /// <see cref="OnTheFakes"/> under <see cref="ScanRoute.Table"/>, for a test of what the table says
    /// about a folder. Under Auto the recorded walk would race the table and could answer first.
    /// Raced scans are in <see cref="ExploreFolderRaceTests"/>.
    /// </summary>
    private static ExploreScanner WaitingForTheTable(IMftSourceFactory sources, WalkRecorder? walks = null) =>
        OnTheFakes(sources, walks, ExploreFolderRaceTests.Tuner(ScanRoute.Table));

    internal static MftFixture Volume() => new MftFixture()
        .AddDirectory(Users, MftRecord.RootRecordNumber, "Users")
        .AddDirectory(Profile, Users, "testuser")
        .AddDirectory(Cache, Profile, ".npm-cache")
        .AddDirectory(Sibling, Profile, ".config")
        .AddFile(20, Cache, "a.tgz", allocated: 8192, logical: 8000)

        // Outside the folder the scoped tests point at, so their totals say which subtree was read
        // rather than agreeing with the whole volume's by accident.
        .AddFile(21, Sibling, "settings.json", allocated: 1024, logical: 1000);

    [Fact]
    public async Task ReadsTheTableForAWholeVolumeWhereItCan()
    {
        const char letter = DriveLetters.Faked;
        var scanner = OnTheFakes(FakeMftSourceFactory.Serving(letter, Volume()));

        var scan = await scanner.ScanAsync($@"{letter}:\", ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.MasterFileTable, scan.Strategy);
        Assert.Equal(FallbackReason.None, scan.Fallback);
        Assert.Null(scan.RouteNote);
        Assert.Equal(9000, scan.Tree.TotalLength);
        Assert.NotNull(ExploreTreePaths.TryNodeAt(scan.Tree, $@"{letter}:\Users\testuser\.npm-cache\a.tgz"));
        Assert.False(scan.FromIncompleteTable);
    }

    /// <summary>
    /// A table that holds a record the read could not place still draws a picture, and the scan says
    /// the picture may lack anything, so nothing that decides a deletion reads it in place of the disk.
    /// </summary>
    [Fact]
    public async Task AScanOfATableWithARecordItCouldNotReadSaysItIsIncomplete()
    {
        const char letter = DriveLetters.Faked;
        var scanner = OnTheFakes(FakeMftSourceFactory.Serving(letter, Volume().CorruptSectorStamp(21)));

        var scan = await scanner.ScanAsync($@"{letter}:\", ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.MasterFileTable, scan.Strategy);
        Assert.True(scan.FromIncompleteTable);
    }

    /// <summary>
    /// §6.3 says the app runs unelevated by default, so this is the ordinary path rather than an
    /// edge case — and §5.5 says the fallback must be observable. A silent slow scan looks exactly
    /// like a large disk, and the user is never told that elevating would make it quick.
    /// </summary>
    [Fact]
    public async Task FallsBackToTheWalkAndOffersElevationWhenTheTableCannotBeOpened()
    {
        const char letter = DriveLetters.Faked;
        var walks = new WalkRecorder();
        var scanner = OnTheFakes(FakeMftSourceFactory.Unavailable(FallbackReason.NotElevated), walks);

        var scan = await scanner.ScanAsync($@"{letter}:\", ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.ParallelEnumeration, scan.Strategy);
        Assert.Equal(FallbackReason.NotElevated, scan.Fallback);
        Assert.Contains("administrator", scan.RouteNote!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([$@"{letter}:\"], walks.Walked);
    }

    /// <summary>
    /// A scan scoped to a folder, where it reads the table, roots the tree at the record that holds
    /// the folder. The one pass the route costs answers for a folder exactly as it answers for a
    /// drive. Under Auto the folder is raced against a walk instead (<see cref="ExploreFolderRaceTests"/>).
    /// </summary>
    [Fact]
    public async Task ReadsTheTableForAFolderBelowTheVolumeRoot()
    {
        const char letter = DriveLetters.Faked;
        var scanner = WaitingForTheTable(FakeMftSourceFactory.Serving(letter, Volume()));

        var scan = await scanner.ScanAsync($@"{letter}:\Users\testuser\.npm-cache", ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.MasterFileTable, scan.Strategy);
        Assert.Equal(FallbackReason.None, scan.Fallback);
        Assert.Null(scan.RouteNote);
        // 8000, not the volume's 9000: the sibling above the scope is outside what was read.
        Assert.Equal(8000, scan.Tree.TotalLength);
        Assert.Equal($@"{letter}:\Users\testuser\.npm-cache", scan.Tree.RootPath);
        Assert.NotNull(ExploreTreePaths.TryNodeAt(scan.Tree, $@"{letter}:\Users\testuser\.npm-cache\a.tgz"));
    }

    /// <summary>
    /// §6.3: every path in Core goes through <c>LongPath</c>, so a root can arrive
    /// here in extended-length form — and the tree has to name itself in the form a person reads and
    /// a shell opens.
    ///
    /// <para>The form is what is asserted rather than the depth, because a deep tree cannot fail:
    /// .NET prepends the prefix itself past 260 characters. What discriminates is that the root the
    /// tree reports, and every path it rebuilds below it, is the one the user would recognise —
    /// which is also the invariant the file-table route now depends on, since it locates the folder
    /// by the components of the same parse that produced this string.</para>
    /// </summary>
    [Fact]
    public async Task NamesAFolderInTheFormAPersonReadsWhateverFormItWasGiven()
    {
        const char letter = DriveLetters.Faked;
        var scanner = WaitingForTheTable(FakeMftSourceFactory.Serving(letter, Volume()));

        var scan = await scanner.ScanAsync($@"\\?\{letter}:\Users\testuser\.npm-cache", ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.MasterFileTable, scan.Strategy);
        Assert.Equal($@"{letter}:\Users\testuser\.npm-cache", scan.Tree.RootPath);
        Assert.NotNull(ExploreTreePaths.TryNodeAt(scan.Tree, $@"{letter}:\Users\testuser\.npm-cache\a.tgz"));
    }

    /// <summary>
    /// A folder scan that could have used the table and did not is a fallback like any other, so it
    /// says so and offers the rights that would change the answer.
    ///
    /// <para>The open is asserted because it is what separates this answer from the one below,
    /// where nothing was lost: a volume that was never opened cannot have had a route taken from
    /// it.</para>
    /// </summary>
    [Fact]
    public async Task OffersElevationForAFolderScanThatCouldHaveReadTheTable()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(4096, "cache", "a.bin");

        var sources = FakeMftSourceFactory.Unavailable(FallbackReason.NotElevated);
        var scan = await new ExploreScanner(sources).ScanAsync(Path.Combine(temp.Path, "cache"), ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.ParallelEnumeration, scan.Strategy);
        Assert.Equal(FallbackReason.NotElevated, scan.Fallback);
        Assert.Contains("administrator", scan.RouteNote!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, sources.OpenCount);
        Assert.Equal(4096, scan.Tree.TotalBytes);
    }

    /// <summary>
    /// The walked scan that still carries <see cref="FallbackReason.None"/> and no note at all: a
    /// folder reached through a junction, which the table can never root at because whatever the
    /// link stands for keeps its own place under its real parent.
    ///
    /// <para>Nothing was lost here, so nothing is offered. Administrator rights would not change the
    /// answer, and saying a route was unavailable would be an apology for a choice nobody made. The
    /// table is served and opened, which is what makes this the deliberate answer rather than the
    /// one a missing volume produces.</para>
    /// </summary>
    [Fact]
    public async Task WalksAFolderReachedThroughALinkWithoutOfferingARouteThatWasNeverLost()
    {
        const char letter = DriveLetters.Faked;
        var sources = FakeMftSourceFactory.Serving(
            letter, Volume().AddDirectoryLink(30, Profile, "linked-cache"));

        var walks = new WalkRecorder();

        var scan = await WaitingForTheTable(sources, walks).ScanAsync($@"{letter}:\Users\testuser\linked-cache", ct: TestContext.Current.CancellationToken);

        Assert.Equal(1, sources.OpenCount);
        Assert.Equal(ScanStrategy.ParallelEnumeration, scan.Strategy);
        Assert.Equal(FallbackReason.None, scan.Fallback);
        Assert.Null(scan.RouteNote);
        Assert.Equal([$@"{letter}:\Users\testuser\linked-cache"], walks.Walked);
    }

    /// <summary>
    /// A folder the table read and does not describe is a route that was lost, so the walk answers
    /// and the note says which. Distinct from the junction above, where there was never a route to
    /// lose.
    /// </summary>
    [Fact]
    public async Task ReportsAFolderTheTableDoesNotDescribe()
    {
        const char letter = DriveLetters.Faked;
        var sources = FakeMftSourceFactory.Serving(letter, Volume());

        var walks = new WalkRecorder();

        var scan = await WaitingForTheTable(sources, walks).ScanAsync($@"{letter}:\Users\testuser\.pnpm-store", ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.ParallelEnumeration, scan.Strategy);
        Assert.Equal(FallbackReason.MasterFileTableIncomplete, scan.Fallback);
        Assert.Contains("file table", scan.RouteNote!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([$@"{letter}:\Users\testuser\.pnpm-store"], walks.Walked);
    }

    /// <summary>
    /// A UNC path has no volume this process can open, so there is no table to read and nothing the
    /// user can do about it. It still has to be scanned rather than refused, so the share is walked.
    ///
    /// <para>The walk is recorded rather than made. A real one would ask the network for the server
    /// by name, and how long that takes depends on the machine running the suite.</para>
    /// </summary>
    [Fact]
    public async Task ReportsAPathThatIsOnNoLocalVolumeItCanAddress()
    {
        const string share = @"\\deguffer.test\share\cache";
        var sources = FakeMftSourceFactory.Serving('C', Volume());
        var walks = new WalkRecorder();

        var scan = await OnTheFakes(sources, walks).ScanAsync(share, ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.ParallelEnumeration, scan.Strategy);
        Assert.Equal(FallbackReason.VolumeNotAddressable, scan.Fallback);
        Assert.Contains("local volume", scan.RouteNote!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, sources.OpenCount);
        Assert.Equal([share], walks.Walked);
    }

    /// <summary>
    /// A letter mapped to a share parses as a drive and is not one. Opening it raw asks the
    /// redirector, which may answer access denied, and the page would then offer to read as
    /// administrator a file table no share has. So the table is never opened, and the walk answers
    /// for the reason a share gets.
    /// </summary>
    [Fact]
    public async Task WalksAMappedNetworkDriveWithoutOpeningItsLetter()
    {
        var sources = FakeMftSourceFactory.Unavailable(FallbackReason.NotElevated);
        var walks = new WalkRecorder();
        var volumes = new FakeVolumeInventory()
            .With(@"C:\")
            .With(@"Z:\", DriveType.Network, readiness: Core.Safety.VolumeReadiness.NotAsked);
        var tuning = new ScanTuner(DefaultPreferences.Instance, new Core.Scanning.Media.VolumeMediaCache(new FakeStorageQueries()), volumes);

        var scan = await OnTheFakes(sources, walks, tuning).ScanAsync(@"Z:\", ct: TestContext.Current.CancellationToken);

        Assert.Equal(FallbackReason.VolumeNotAddressable, scan.Fallback);
        Assert.Equal(0, sources.OpenCount);
        Assert.Equal([@"Z:\"], walks.Walked);
    }

    /// <summary>
    /// §5.5: never block on a complete scan. The walk cannot say how many directories it has yet to
    /// open, so its reports are indeterminate by design — but they have to arrive, and the counts
    /// have to rise, or the window shows a scan that is running and never getting anywhere.
    /// </summary>
    [Fact]
    public async Task ReportsRisingIndeterminateProgressWhileItWalks()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(1000, "cache", "a.bin");
        temp.CreateFile(2000, "cache", "one", "b.bin");
        temp.CreateFile(4000, "cache", "one", "two", "c.bin");

        var progress = new ProgressRecorder<ExploreProgress>();
        var scanner = new ExploreScanner(FakeMftSourceFactory.Unavailable(FallbackReason.NotElevated));

        await scanner.ScanAsync(Path.Combine(temp.Path, "cache"), progress, ct: TestContext.Current.CancellationToken);

        Assert.NotEmpty(progress.Reports);
        Assert.All(progress.Reports, report =>
        {
            Assert.Null(report.Total);
            Assert.Null(report.Fraction);
        });

        Assert.Equal(5, progress.Reports[^1].Done);
        Assert.Equal(7000, progress.Reports[^1].BytesSeen);
    }

    /// <summary>
    /// The table route drives a real progress bar, because the table states its own record count up
    /// front. That is the whole difference from the walk, and a fraction that never resolves to a
    /// number is a bar that cannot be drawn.
    /// </summary>
    [Fact]
    public async Task ReportsAMeasuredFractionWhileItReadsTheTable()
    {
        const char letter = DriveLetters.Faked;
        var progress = new ProgressRecorder<ExploreProgress>();
        var scanner = OnTheFakes(FakeMftSourceFactory.Serving(letter, Volume().AddUnused(70_000)));

        await scanner.ScanAsync($@"{letter}:\", progress, ct: TestContext.Current.CancellationToken);

        Assert.NotEmpty(progress.Reports);
        Assert.All(progress.Reports, report => Assert.Equal(70_001, report.Total));
        Assert.Contains(progress.Reports, report => report.Fraction > 0);
    }

    /// <summary>
    /// A tree to draw, handed over while the walk is still running. §5.5 asks for streamed partial
    /// results, and a snapshot is what "partial" means for a picture — a running total says a scan is
    /// progressing, but gives the view nothing to put on screen.
    ///
    /// <para>The first is started by the walk's first report, with no time passed: it holds what the
    /// first folder held, so it costs next to nothing, and waiting a whole interval for it only left
    /// the page without a map. The cadence after it is a wall-clock interval, deliberately: a
    /// snapshot is a pass over every node found so far, and a scan of a full drive is long enough
    /// that an unchanging window reads as a hung one. So what the test has to produce is elapsed
    /// time, and it moves the scanner's clock
    /// from the reporting thread rather than spending real time, which would race the walk and every
    /// test running beside it. The walk reports on the same clock, so each step is at least the
    /// walk's own interval, or the walk would make no report for the snapshot to ride on.</para>
    ///
    /// <para>A snapshot is assembled away from the walk and handed over by the report after the one
    /// that started it. Assembled on the spot here, so that is always the very next report.</para>
    /// </summary>
    [Fact]
    public async Task PublishesTheFirstTreeToDrawAtOnceAndTheNextOnlyOnceTheIntervalHasPassed()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(1000, "cache", "a.bin");
        temp.CreateFile(2000, "cache", "one", "b.bin");
        temp.CreateFile(4000, "cache", "one", "two", "c.bin");
        temp.CreateFile(8000, "cache", "one", "two", "three", "d.bin");

        var clock = new ManualTimeProvider();
        var reports = new List<ExploreProgress>();
        var startedAtReport = new List<int>();
        var scanner = new ExploreScanner(FakeMftSourceFactory.Unavailable(FallbackReason.NotElevated), clock)
        {
            AssembleSnapshot = assemble =>
            {
                startedAtReport.Add(reports.Count);
                return OnTheSpot(assemble);
            },
        };

        // The first report starts a snapshot that the second hands over. From its end, the interval
        // is not yet over at the third report and is exactly over at the fourth, which starts the
        // next. The last report is the walk's own, once at the end, and carries none.
        var walkStep = BoundedFileWalk.ProgressInterval;
        var steps = new Queue<TimeSpan>(
            [walkStep, ScanSnapshots.Interval - (2 * walkStep), walkStep]);

        var progress = new CallbackProgress<ExploreProgress>(report =>
        {
            reports.Add(report);

            if (steps.TryDequeue(out var step))
            {
                clock.Advance(step);
            }
        });

        var scan = await scanner.ScanAsync(Path.Combine(temp.Path, "cache"), progress, ct: TestContext.Current.CancellationToken);

        Assert.True(reports.Count == 5, $"The walk made {reports.Count} reports, not one for each of its four folders and one at the end.");
        Assert.Equal([0, 3], startedAtReport);
        Assert.Null(reports[0].Snapshot);
        Assert.NotNull(reports[1].Snapshot);
        Assert.Null(reports[2].Snapshot);
        Assert.Null(reports[3].Snapshot);
        Assert.Null(reports[4].Snapshot);

        var published = reports[1].Snapshot!;

        Assert.True(
            published.NodeCount < scan.Tree.NodeCount,
            "The snapshot already held the whole tree, so nothing was published early.");
        Assert.True(published.NodeCount > 1, "The snapshot held nothing but the root.");
    }

    /// <summary>
    /// A snapshot is ordered by name and the finished tree by size, which is the whole of how the
    /// map is kept still while a scan runs. The sizes in a partial tree are still growing, so
    /// ordering siblings by one of them makes every snapshot a different arrangement of the same
    /// disk; a name does not grow.
    ///
    /// <para>Driven by moving the scanner's clock a whole interval on every report, so every report
    /// from the second carries a snapshot.</para>
    /// </summary>
    [Fact]
    public async Task OrdersASnapshotByNameAndTheFinishedTreeBySize()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(1000, "cache", "a.bin");
        temp.CreateFile(2000, "cache", "one", "b.bin");
        temp.CreateFile(4000, "cache", "one", "two", "c.bin");

        var clock = new ManualTimeProvider();
        var reports = new List<ExploreProgress>();
        var progress = new CallbackProgress<ExploreProgress>(report =>
        {
            reports.Add(report);
            clock.Advance(ScanSnapshots.Interval);
        });

        var scanner = new ExploreScanner(FakeMftSourceFactory.Unavailable(FallbackReason.NotElevated), clock)
        {
            AssembleSnapshot = OnTheSpot,
        };

        var scan = await scanner.ScanAsync(Path.Combine(temp.Path, "cache"), progress, ct: TestContext.Current.CancellationToken);

        var published = reports.Select(report => report.Snapshot).OfType<ExploreTree>().ToList();

        Assert.NotEmpty(published);
        Assert.All(published, tree => Assert.Equal(ExploreChildOrder.ByName, tree.ChildOrder));
        Assert.Equal(ExploreChildOrder.BySize, scan.Tree.ChildOrder);
    }

    /// <summary>
    /// A search across several folders is told counts and never a snapshot. Nothing draws its
    /// folders until all of them are read, so a snapshot would be a pass over the tree, repeated
    /// for as long as the walk runs, that nobody looks at.
    ///
    /// <para>Driven as the ordering test above is, where every report from the second carries a
    /// snapshot from a single-folder scan.</para>
    /// </summary>
    [Fact]
    public async Task ASearchAcrossFoldersIsToldCountsAndNoSnapshot()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(1000, "cache", "a.bin");
        temp.CreateFile(2000, "cache", "one", "b.bin");
        temp.CreateFile(4000, "cache", "one", "two", "c.bin");

        var clock = new ManualTimeProvider();
        var reports = new List<ExploreProgress>();
        var progress = new CallbackProgress<ExploreProgress>(report =>
        {
            reports.Add(report);
            clock.Advance(ScanSnapshots.Interval);
        });

        var scanner = new ExploreScanner(FakeMftSourceFactory.Unavailable(FallbackReason.NotElevated), clock)
        {
            AssembleSnapshot = OnTheSpot,
        };

        await scanner.ScanFoldersAsync([Path.Combine(temp.Path, "cache")], progress, TestContext.Current.CancellationToken);

        Assert.True(reports.Count >= 4, $"The walk made {reports.Count} reports, not one for each of its three folders and one at the end.");
        Assert.All(reports, report => Assert.Null(report.Snapshot));
    }

    /// <summary>
    /// The file table's read hands over snapshots as the walk does (#492): each ordered by name and
    /// saying its totals are lower bounds, and replaced by the finished tree, which is ordered by
    /// size and exact.
    ///
    /// <para>The table is long enough for the read to report three times before it ends, however the
    /// shipped tuning reads it, and the
    /// clock moves a whole snapshot interval on every report, as for the walk above.</para>
    /// </summary>
    [Fact]
    public async Task PublishesSnapshotsWhileTheTableIsRead()
    {
        const char letter = DriveLetters.Faked;
        var (scanner, progress, reports) = Timed(FakeMftSourceFactory.Serving(letter, LongVolume()));

        var scan = await scanner.ScanAsync($@"{letter}:\", progress, ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.MasterFileTable, scan.Strategy);

        var published = reports.Select(report => report.Snapshot).OfType<ExploreTree>().ToList();

        Assert.NotEmpty(published);
        Assert.All(published, tree =>
        {
            Assert.Equal(ExploreChildOrder.ByName, tree.ChildOrder);
            Assert.True(tree.HasUnknownSizes, "A snapshot gave its totals as exact.");
        });
        Assert.Equal(ExploreChildOrder.BySize, scan.Tree.ChildOrder);
        Assert.False(scan.Tree.HasUnknownSizes);
    }

    /// <summary>
    /// A search across folders on the file table takes no snapshot, for the reason the walk's
    /// takes none: nothing draws its folders until every one is read. Counted where a snapshot would
    /// be assembled, because the search's own progress reports carry none whatever is assembled.
    /// </summary>
    [Fact]
    public async Task ASearchAcrossFoldersOnTheTableIsToldCountsAndNoSnapshot()
    {
        const char letter = DriveLetters.Faked;
        var assembled = 0;
        var (scanner, progress, reports) = Timed(
            FakeMftSourceFactory.Serving(letter, LongVolume()),
            assemble =>
            {
                assembled++;
                return OnTheSpot(assemble);
            });

        var scans = await scanner.ScanFoldersAsync([$@"{letter}:\Users"], progress, TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.MasterFileTable, Assert.Single(scans).Strategy);
        Assert.True(reports.Count >= 3, $"The read made {reports.Count} reports, not one at nought, one at each interval and one at the end.");
        Assert.Equal(0, assembled);
    }

    /// <summary>
    /// <see cref="Volume"/>, with free records after it that the read counts through, so it reports
    /// at nought, at each <see cref="MftPassProgress.Interval"/> records and at the end. Three intervals
    /// rather than two: a read of larger blocks makes its last report at the end of the table rather
    /// than at the second interval, and that report carries no snapshot.
    /// </summary>
    internal static MftFixture LongVolume() => Volume().AddUnused((3 * MftPassProgress.Interval) + 10).WithoutBitmap();

    /// <summary>
    /// A scanner that assembles each snapshot by <paramref name="assemble"/>, on the spot where it is
    /// null, and a progress that moves its clock a whole snapshot interval on every report it records.
    /// </summary>
    private static (ExploreScanner Scanner, IProgress<ExploreProgress> Progress, List<ExploreProgress> Reports) Timed(
        IMftSourceFactory sources, Func<Action, Task>? assemble = null)
    {
        var clock = new ManualTimeProvider();
        var reports = new List<ExploreProgress>();
        var progress = new CallbackProgress<ExploreProgress>(report =>
        {
            reports.Add(report);
            clock.Advance(ScanSnapshots.Interval);
        });

        var scanner = new ExploreScanner(sources, clock)
        {
            AssembleSnapshot = assemble ?? OnTheSpot,
            Walker = new WalkRecorder().Walk,
        };

        return (scanner, progress, reports);
    }

    /// <summary>
    /// G4: a scan the user cannot abandon is a bug, and it is a bug on both routes. Neither is
    /// interruptible in itself — one is a pass over millions of records, the other a walk of every
    /// folder — so the token has to reach the loop that drives each of them.
    ///
    /// <para>Cancelled from inside a progress report, so what is under test is a scan already under
    /// way. A token cancelled beforehand proves only that <see cref="Task.Run(Action,
    /// CancellationToken)"/> checks it before starting, which says nothing about either route.</para>
    /// </summary>
    [Fact]
    public async Task StopsTheTableReadWhenTheScanIsCancelled()
    {
        const char letter = DriveLetters.Faked;
        var scanner = OnTheFakes(FakeMftSourceFactory.Serving(letter, Volume().AddUnused(70_000)));

        using var cancel = new CancellationTokenSource();
        var progress = new CallbackProgress<ExploreProgress>(_ => cancel.Cancel());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => scanner.ScanAsync($@"{letter}:\", progress, ct: cancel.Token).AsTask());
    }

    [Fact]
    public async Task StopsTheWalkWhenTheScanIsCancelled()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(64, "cache", "one", "two", "a.bin");

        var scanner = new ExploreScanner(FakeMftSourceFactory.Unavailable(FallbackReason.NotElevated));

        using var cancel = new CancellationTokenSource();
        var progress = new CallbackProgress<ExploreProgress>(_ => cancel.Cancel());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => scanner.ScanAsync(Path.Combine(temp.Path, "cache"), progress, ct: cancel.Token).AsTask());
    }
}
