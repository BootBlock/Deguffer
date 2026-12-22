using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// §5.5's fallback, tested on its own against a real tree.
///
/// Deliberately independent of the MFT path: this is what runs on an unelevated machine, which
/// §6.3 says is the default, so it is the route most users will actually get. A suite that only
/// exercised the fast path would leave the common case unverified.
/// </summary>
public class ParallelEnumerationScannerTests
{
    private static readonly ParallelEnumerationScanner Scanner = ParallelEnumerationScanner.Default;

    [Fact]
    public async Task TotalsANestedTree()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(1000, "cache", "a.bin");
        temp.CreateFile(2000, "cache", "nested", "b.bin");
        temp.CreateFile(3000, "cache", "nested", "deeper", "c.bin");

        var result = await Scanner.MeasureAsync(Path.Combine(temp.Path, "cache"), ct: TestContext.Current.CancellationToken);

        Assert.Equal(6000, result.Size.Logical);
    }

    /// <summary>§5.6's shape: what was excluded matters as much as what was counted.</summary>
    [Fact]
    public async Task ExcludesSiblingDirectories()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(1000, "cache", "counted.bin");
        temp.CreateFile(9_000_000, "config", "untouched.bin");

        var result = await Scanner.MeasureAsync(Path.Combine(temp.Path, "cache"), ct: TestContext.Current.CancellationToken);

        Assert.Equal(1000, result.Size.Logical);
    }

    /// <summary>
    /// An absent cache is a normal answer, not an error — providers ask about locations that may
    /// never have been created.
    /// </summary>
    [Fact]
    public async Task MeasuresAMissingDirectoryAsZero()
    {
        using var temp = new TempDirectory();

        var result = await Scanner.MeasureAsync(Path.Combine(temp.Path, "never-created"), ct: TestContext.Current.CancellationToken);

        Assert.Equal(0, result.Size.Logical);
    }

    /// <summary>
    /// This route does not hedge its sizes, and that reverses what it used to do.
    ///
    /// <para>The flag meant "this could not see allocated bytes", which was true and, once
    /// <see cref="ScanSize.Reclaimable"/> became the logical figure, no longer relevant to the
    /// number anybody reads: the walk sums file lengths and file lengths are what gets reported, to
    /// the byte. §6.3 makes this the ordinary route, so leaving the flag on would have printed
    /// "~" in front of every size on an unelevated machine — a qualification with nothing
    /// behind it, which is the opposite of what the flag exists for.</para>
    ///
    /// <para>What still carries it is a figure that is a forecast: conda's dry run, and
    /// <see cref="HardLinkAwareScanner"/>'s sole-link sum.</para>
    /// </summary>
    [Fact]
    public async Task DoesNotHedgeSizesItMeasuredExactly()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(1024, "cache", "a.bin");

        var result = await Scanner.MeasureAsync(Path.Combine(temp.Path, "cache"), ct: TestContext.Current.CancellationToken);

        Assert.False(result.Size.IsApproximate);
        Assert.Equal(1024, result.Size.Reclaimable);
        Assert.Equal(ScanStrategy.ParallelEnumeration, result.Strategy);
    }

    /// <summary>
    /// A file only a deep walk reaches is still counted, which is the failure worth guarding
    /// against: a truncation would stop counting partway down a <c>node_modules</c> tree rather than
    /// failing, and the total would simply be too small.
    ///
    /// Whether <c>LongPath</c> is what got the walk there is not observable from a total. .NET
    /// prefixes past 260 characters itself, so this stays green with the prefixing deleted; the
    /// property that does discriminate for this walk is asserted in
    /// <see cref="BoundedFileWalkTests.HandsBackEveryFileInTheExtendedLengthFormWhicheverFormTheRootHad"/>.
    /// </summary>
    [Fact]
    public async Task CountsFilesBeyondMaxPath()
    {
        using var temp = new TempDirectory();

        var deep = Path.Combine(temp.Path, "cache");
        while (deep.Length < 400)
        {
            deep = Path.Combine(deep, new string('d', 40));
        }

        Directory.CreateDirectory(LongPath.Extended(deep));
        File.WriteAllBytes(LongPath.Extended(Path.Combine(deep, "payload.bin")), new byte[4096]);

        Assert.True(deep.Length > 260);

        var result = await Scanner.MeasureAsync(Path.Combine(temp.Path, "cache"), ct: TestContext.Current.CancellationToken);

        Assert.Equal(4096, result.Size.Logical);
    }

    /// <summary>§5.5: the reason for taking the slow route travels with the number.</summary>
    [Fact]
    public async Task CarriesTheReasonItWasUsed()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(10, "cache", "a.bin");

        var result = await Scanner
            .Because(FallbackReason.NotElevated)
            .MeasureAsync(Path.Combine(temp.Path, "cache"), ct: TestContext.Current.CancellationToken);

        Assert.Equal(FallbackReason.NotElevated, result.Fallback);
        Assert.Contains("administrator", result.FallbackNote!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ReportsPartialTotalsWhileItWorks()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(1000, "cache", "a.bin");
        temp.CreateFile(2000, "cache", "nested", "b.bin");
        temp.CreateFile(3000, "cache", "nested", "deeper", "c.bin");

        var progress = new ProgressRecorder<ScanSize>();

        var result = await Scanner.MeasureAsync(Path.Combine(temp.Path, "cache"), MinimumAge.Off, progress: progress, ct: TestContext.Current.CancellationToken);

        // §5.5: partial totals reach the caller as the walk descends, as well as one number at the
        // end. The first is reported once the first folder has been read.
        Assert.Equal(6000, result.Size.Logical);
        Assert.NotEmpty(progress.Reports);
        Assert.All(progress.Reports, size => Assert.InRange(size.Logical, 0, 6000));
        Assert.Equal(6000, progress.Reports[^1].Logical);
    }

    /// <summary>
    /// A list measured in one walk reports what it has counted of every path, not of the first alone, so
    /// a provider measuring many paths has a running figure that moves for all of them. A file asked
    /// about beside the directories counts too, and a path inside another is not counted twice.
    /// </summary>
    [Fact]
    public async Task AListReportsTheSumOfEveryPath()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(1000, "a", "one.bin");
        temp.CreateFile(2000, "b", "nested", "two.bin");
        temp.CreateFile(4000, "c", "three.bin");
        var dump = temp.CreateFile(8000, "loose.dmp");

        var progress = new ProgressRecorder<ScanSize>();

        var results = await Scanner.MeasureManyAsync(
            [
                new ScanRequest(Path.Combine(temp.Path, "a")),
                new ScanRequest(Path.Combine(temp.Path, "b")),
                new ScanRequest(Path.Combine(temp.Path, "b", "nested")),
                new ScanRequest(Path.Combine(temp.Path, "c")),
                new ScanRequest(dump),
            ],
            MinimumAge.Off,
            progress, TestContext.Current.CancellationToken);

        Assert.Equal([1000L, 2000L, 2000L, 4000L, 8000L], results.Select(result => result.Size.Reclaimable));
        Assert.Equal(15000, progress.Reports[^1].Reclaimable);
        Assert.All(progress.Reports.Zip(progress.Reports.Skip(1)), pair => Assert.True(pair.Second.Reclaimable > pair.First.Reclaimable));
    }

    /// <summary>
    /// Files and absent paths are answered whole before any walk starts, and go on as one figure
    /// rather than one for each file, so a row offering thousands of files sends one report for them.
    /// </summary>
    [Fact]
    public async Task FilesAnsweredBeforeTheWalkAreReportedOnce()
    {
        using var temp = new TempDirectory();
        var files = Enumerable.Range(0, 40).Select(i => temp.CreateFile(100 + i, $"{i}.jsonl")).ToList();

        var progress = new ProgressRecorder<ScanSize>();

        await Scanner.MeasureManyAsync(
            [.. files.Select(file => new ScanRequest(file)), new ScanRequest(Path.Combine(temp.Path, "never-created"))],
            MinimumAge.Off,
            progress, TestContext.Current.CancellationToken);

        Assert.Equal(Enumerable.Range(0, 40).Sum(i => 100L + i), Assert.Single(progress.Reports).Reclaimable);
    }

    /// <summary>
    /// A scan cancelled once its walk is under way stops rather than finishing it.
    ///
    /// <para>Cancelled from the first report, which follows the first folder read, not before the
    /// call: <c>Task.Run</c> given a token that is already cancelled never runs the walk at all, so a
    /// test cancelling up front stays green with every check inside the walk deleted. The tree is a
    /// chain seven folders deep, so a walk that ignored the cancel would go on to report its total.
    /// </para>
    /// </summary>
    [Fact]
    public async Task StopsWhenCancelledPartWay()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(64, "cache", "l1", "l2", "l3", "l4", "l5", "l6", "file.bin");

        using var cancel = new CancellationTokenSource();
        var reports = 0;
        var progress = new CallbackProgress<ScanSize>(_ =>
        {
            reports++;
            cancel.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await Scanner.MeasureAsync(Path.Combine(temp.Path, "cache"), MinimumAge.Off, progress: progress, ct: cancel.Token));

        Assert.Equal(1, reports);
    }

    /// <summary>
    /// §5.5's walk, with the guard applied. The figure and the deletion have to describe the same
    /// set of files: a preview naming bytes the clean will not take is §5.4's broken promise
    /// arriving from the other direction.
    /// </summary>
    [Fact]
    public async Task ExcludesFilesInsideTheGuardWindowFromTheTotal()
    {
        using var temp = new TempDirectory();
        TempDirectory.Age(temp.CreateFile(4096, "cache", "stale.bin"), TimeSpan.FromDays(30));
        temp.CreateFile(1_000_000, "cache", "deep", "written-just-now.bin");

        var cache = Path.Combine(temp.Path, "cache");

        var unguarded = await Scanner.MeasureAsync(cache, ct: TestContext.Current.CancellationToken);
        var guarded = await Scanner.MeasureAsync(cache, MinimumAge.WithinHours(8, DateTime.UtcNow), ct: TestContext.Current.CancellationToken);

        Assert.Equal(1_004_096, unguarded.Size.Reclaimable);
        Assert.Equal(4096, guarded.Size.Reclaimable);
    }

    /// <summary>
    /// A file last written past the year 9999 is as new as its number says: the guard keeps it out of
    /// the figure, and a walk with no guard counts it. The listing once made a <see cref="DateTime"/> of
    /// the time, which threw and failed the whole walk. Created long ago, so only the write protects it.
    /// </summary>
    [Fact]
    public async Task KeepsAFileWrittenPastTheYear9999AsNewerThanAnyWindow()
    {
        using var temp = new TempDirectory();
        TempDirectory.Age(temp.CreateFile(4096, "cache", "stale.bin"), TimeSpan.FromDays(30));
        EntryTime.SetFileTimes(
            temp.CreateFile(1000, "cache", "deep", "dated.bin"),
            (DateTime.UtcNow - TimeSpan.FromDays(30)).ToFileTimeUtc(),
            EntryTime.PastTheLastDateTime);

        var cache = Path.Combine(temp.Path, "cache");

        var unguarded = await Scanner.MeasureAsync(cache, ct: TestContext.Current.CancellationToken);
        var guarded = await Scanner.MeasureAsync(cache, MinimumAge.WithinHours(8, DateTime.UtcNow), ct: TestContext.Current.CancellationToken);

        Assert.Equal(5096, unguarded.Size.Reclaimable);
        Assert.Equal(4096, guarded.Size.Reclaimable);
        Assert.True(guarded.WithheldRecent);
    }

    /// <summary>
    /// A single named file is measured on its own path (<see cref="ScanStrategy.DirectRead"/>), so
    /// the guard has to be applied there too. Without it a protected <c>MEMORY.DMP</c> would preview
    /// as gigabytes the run is not going to take.
    /// </summary>
    [Fact]
    public async Task MeasuresAGuardedSingleFileAsNothing()
    {
        using var temp = new TempDirectory();
        var file = temp.CreateFile(8192, "dumps", "MEMORY.DMP");

        var guarded = await Scanner.MeasureAsync(file, MinimumAge.WithinHours(8, DateTime.UtcNow), ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.DirectRead, guarded.Strategy);
        Assert.Equal(0, guarded.Size.Reclaimable);
        Assert.Equal(8192, (await Scanner.MeasureAsync(file, ct: TestContext.Current.CancellationToken)).Size.Reclaimable);
    }

    /// <summary>
    /// A zero is ambiguous once a guard is in force, and the shell makes a claim out of a zero. So
    /// the measurement says which zero it is: an empty location and one whose every file is inside
    /// the window are the two cases, and only the walk can tell them apart.
    /// </summary>
    [Fact]
    public async Task SaysWhetherItWithheldAnythingRatherThanLeavingAZeroToBeGuessedAt()
    {
        using var temp = new TempDirectory();
        var empty = temp.CreateDirectory("empty");
        var recent = temp.CreateDirectory("recent");
        temp.CreateFile(4096, "recent", "written-just-now.bin");

        var guard = MinimumAge.WithinHours(8, DateTime.UtcNow);

        var wholesaleRecent = await Scanner.MeasureAsync(recent, guard, ct: TestContext.Current.CancellationToken);
        var genuinelyEmpty = await Scanner.MeasureAsync(empty, guard, ct: TestContext.Current.CancellationToken);

        Assert.Equal(0, wholesaleRecent.Size.Reclaimable);
        Assert.Equal(0, genuinelyEmpty.Size.Reclaimable);

        Assert.True(wholesaleRecent.WithheldRecent, "a full location was reported as holding nothing back");
        Assert.False(genuinelyEmpty.WithheldRecent, "an empty location claimed the guard held something");

        // And nothing is claimed where no guard was asked for.
        Assert.False((await Scanner.MeasureAsync(recent, ct: TestContext.Current.CancellationToken)).WithheldRecent);
    }

    /// <summary>
    /// §9 on the walk. The figure is the removal's, and the removal never takes an Outlook mail store,
    /// so the store is out of the total, out of the entries, and named — and so is every folder it
    /// keeps standing. A name that only resembles one is counted like any other file.
    /// </summary>
    [Fact]
    public async Task LeavesAnOutlookDataFileOutOfTheTotalAndNamesIt()
    {
        using var temp = new TempDirectory();
        var archive = temp.CreateFile(1_000_000, "cache", "saved", "archive.pst");
        temp.CreateFile(4096, "cache", "blob.bin");
        temp.CreateFile(512, "cache", "saved", "archive.pst.txt");

        var result = await ParallelEnumerationScanner.Default.MeasureAsync(Path.Combine(temp.Path, "cache"), ct: TestContext.Current.CancellationToken);

        Assert.Equal(4096 + 512, result.Size.Reclaimable);
        Assert.Equal([archive], result.MailStores);

        // blob.bin and archive.pst.txt go; saved and cache stay because the store keeps them standing.
        Assert.Equal(2, result.Size.Entries);
        Assert.False(result.WithheldRecent);
    }

    /// <summary>The same for a store named on its own, which the walk answers without walking.</summary>
    [Fact]
    public async Task MeasuresASingleOutlookDataFileAsNothingAndNamesIt()
    {
        using var temp = new TempDirectory();
        var archive = temp.CreateFile(8192, "Downloads", "archive.PST");

        var result = await ParallelEnumerationScanner.Default.MeasureAsync(archive, ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.DirectRead, result.Strategy);
        Assert.Equal(0, result.Size.Reclaimable);
        Assert.Equal(0, result.Size.Entries);
        Assert.Equal([archive], result.MailStores);
    }

    /// <summary>
    /// A file named like a store is named even where it carries a link's mark, because the removal
    /// leaves it whatever the mark means — so it is out of the entries, and the folders holding it
    /// stay, exactly as for any other store.
    /// </summary>
    [Fact]
    public async Task NamesAFileNamedLikeAStoreThatCarriesTheMarkOfALink()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(4096, "cache", "blob.bin");
        var target = temp.CreateFile(1_000_000, "elsewhere", "archive.pst");
        var link = Path.Combine(temp.CreateDirectory("cache", "saved"), "shortcut.pst");

        SymbolicLink.ToFile(link, target);

        var result = await ParallelEnumerationScanner.Default.MeasureAsync(Path.Combine(temp.Path, "cache"), ct: TestContext.Current.CancellationToken);

        Assert.Equal([link], result.MailStores);
        Assert.Equal(4096, result.Size.Reclaimable);

        // blob.bin goes; saved and cache stay because the store keeps them standing.
        Assert.Equal(1, result.Size.Entries);
    }

    /// <summary>The same for a single named file, which this scanner answers without walking.</summary>
    [Fact]
    public async Task MeasuresASingleFileNamedLikeAStoreThatCarriesTheMarkOfALinkAsNothingAndNamesIt()
    {
        using var temp = new TempDirectory();
        var target = temp.CreateFile(8192, "elsewhere", "archive.pst");
        var link = Path.Combine(temp.CreateDirectory("Downloads"), "shortcut.pst");

        SymbolicLink.ToFile(link, target);

        var result = await ParallelEnumerationScanner.Default.MeasureAsync(link, ct: TestContext.Current.CancellationToken);

        Assert.Equal(0, result.Size.Reclaimable);
        Assert.Equal([link], result.MailStores);
    }

    /// <summary>
    /// A list measured in one walk answers each path exactly as measuring it alone does: its figure,
    /// its entries, its stores, its guard and its route. The list holds a path inside another, the same
    /// path on different terms, an emptied-in-place root, entries left out, a file and an absent path,
    /// so a figure attributed to the wrong root, or a rule applied to one root's tree but not another's,
    /// moves at least one of them.
    /// </summary>
    [Fact]
    public async Task MeasuresEachOfManyPathsAsItMeasuresThatPathAlone()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(1000, "cache", "a.bin");
        temp.CreateFile(2000, "cache", "inner", "b.bin");
        temp.CreateFile(3000, "cache", "inner", "deep", "c.bin");
        temp.CreateFile(500, "cache", "mail.pst");
        TempDirectory.Age(temp.CreateFile(4000, "cache", "inner", "old.bin"), TimeSpan.FromDays(30));
        temp.CreateFile(6000, "other", "d.bin");
        var single = temp.CreateFile(700, "single.bin");

        var cache = Path.Combine(temp.Path, "cache");
        var inner = Path.Combine(cache, "inner");
        var guard = MinimumAge.WithinHours(8, DateTime.UtcNow);

        ScanRequest[] asked =
        [
            new(inner, ScanBounds.Contents),
            new(cache),
            new(Path.Combine(temp.Path, "other")),
            new(single),
            new(Path.Combine(temp.Path, "never-created")),
            new(inner),
            new(cache, new ScanBounds(KeepRoot: false, LeftOut: [Path.Combine(inner, "deep")])),
            new(Path.Combine(inner, "deep") + Path.DirectorySeparatorChar),
        ];

        foreach (var (keep, guarded) in new[] { (MinimumAge.Off, false), (guard, true) })
        {
            var many = await Scanner.MeasureManyAsync(asked, keep, ct: TestContext.Current.CancellationToken);

            Assert.Equal(asked.Length, many.Count);

            for (var i = 0; i < asked.Length; i++)
            {
                var alone = await Scanner.MeasureAsync(asked[i].Path, keep, asked[i].Bounds, ct: TestContext.Current.CancellationToken);

                Assert.Equal(alone.Size, many[i].Size);
                Assert.Equal(alone.Root, many[i].Root);
                Assert.Equal(alone.MailStores, many[i].MailStores);
                Assert.Equal(alone.WithheldRecent, many[i].WithheldRecent);
                Assert.Equal(alone.Strategy, many[i].Strategy);
                Assert.Equal(alone.Fallback, many[i].Fallback);
            }

            // The fixture holds what it says it does: the inner tree counts towards both, the kept root
            // is the only difference between two readings of one folder, the left-out folder is out,
            // the store is named, and the guard holds back the files written just now.
            Assert.Equal(ScanStrategy.DirectRead, many[3].Strategy);
            Assert.Single(many[1].MailStores);
            Assert.Equal(guarded, many[5].WithheldRecent);

            if (!guarded)
            {
                Assert.Equal(1000 + many[5].Size.Logical, many[1].Size.Logical);
                Assert.Equal(many[5].Size.Entries - 1, many[0].Size.Entries);
                Assert.Equal(many[1].Size.Logical - many[7].Size.Logical, many[6].Size.Logical);
            }
        }
    }

    /// <summary>
    /// A path inside an entry the outer path leaves out is never met by the outer walk, which does not
    /// enter that entry. It is still measured, whole, on its own.
    /// </summary>
    [Fact]
    public async Task MeasuresAPathInsideAnEntryAnotherPathLeavesOut()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(1000, "cache", "a.bin");
        temp.CreateFile(2000, "cache", "spared", "inner", "b.bin");

        var cache = Path.Combine(temp.Path, "cache");
        var inner = Path.Combine(cache, "spared", "inner");

        var many = await Scanner.MeasureManyAsync(
        [
            new ScanRequest(cache, new ScanBounds(KeepRoot: false, LeftOut: [Path.Combine(cache, "spared")])),
            new ScanRequest(inner),
        ], ct: TestContext.Current.CancellationToken);

        Assert.Equal(1000, many[0].Size.Logical);
        Assert.Equal(2000, many[1].Size.Logical);
        Assert.True(many[1].WasReached);
    }
}
