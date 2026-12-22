using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The link-aware measurement, proved against real hard links rather than inferred. G8 makes that
/// distinction the point: a hard link costs nothing to create unelevated, so the exact fixture the
/// claim rests on — one file whose blocks a "project" outside the tree also holds — is built here
/// and observed, on every run, at whatever privilege the test host has.
/// </summary>
public sealed class HardLinkAwareScannerTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static async Task<ScanSize> MeasureAsync(string path)
    {
        var result = await HardLinkAwareScanner.Default.MeasureAsync(path);
        return result.Size;
    }

    /// <summary>The store→node_modules relationship, reduced to one linked file.</summary>
    private string LinkOut(string storeFile, params string[] linkSegments)
    {
        return HardLink.To(storeFile, Path.Combine([_temp.Path, .. linkSegments]));
    }

    [Fact]
    public async Task CountsAFileWhoseOnlyLinkIsInTheTree()
    {
        var store = _temp.CreateDirectory("store");
        _temp.CreateFile(4096, "store", "files", "ab", "sole.bin");

        var size = await MeasureAsync(store);

        Assert.Equal(4096, size.Logical);

        // Allocated is the volume's real, cluster-rounded figure here rather than a copy of
        // the length, so it is asserted as a relationship: a 64 KB-cluster volume would make
        // an exact expectation a claim about the disk the test happens to run on.
        Assert.True(size.Allocated >= size.Logical);
    }

    /// <summary>
    /// The number this scanner exists for. Summing lengths would report the shared file's bytes as
    /// reclaimable, and the disk would give back only the sole file's — the §5.4 over-report the
    /// pnpm and conda survey entries both describe.
    /// </summary>
    [Fact]
    public async Task ExcludesAFileHardLinkedFromOutsideTheTree()
    {
        var store = _temp.CreateDirectory("store");
        _temp.CreateFile(4096, "store", "sole.bin");
        var shared = _temp.CreateFile(65536, "store", "shared.bin");
        LinkOut(shared, "project", "node_modules", "linked.bin");

        var size = await MeasureAsync(store);

        Assert.Equal(4096, size.Logical);
    }

    /// <summary>
    /// Documents the deliberate cheap reading: a file linked twice inside the tree is excluded
    /// too, though deleting the whole tree would free it. Under-reporting the rare case is the
    /// direction §5.4 allows; over-reporting any case is not.
    /// </summary>
    [Fact]
    public async Task AFileLinkedTwiceWithinTheTreeIsAlsoExcluded()
    {
        var store = _temp.CreateDirectory("store");
        var original = _temp.CreateFile(8192, "store", "a", "content.bin");
        LinkOut(original, "store", "b", "content.bin");

        var size = await MeasureAsync(store);

        Assert.Equal(0, size.Logical);
    }

    /// <summary>
    /// A sole-link sum is a prediction — installs and removals move link counts under it — so the
    /// result must never present itself as precise, however exactly its bytes were read.
    /// </summary>
    [Fact]
    public async Task EveryMeasurementIsMarkedApproximate()
    {
        var store = _temp.CreateDirectory("store");
        _temp.CreateFile(4096, "store", "sole.bin");

        Assert.True((await MeasureAsync(store)).IsApproximate);
        Assert.True((await MeasureAsync(Path.Combine(_temp.Path, "absent"))).IsApproximate);
    }

    /// <summary>
    /// §6.3: a MAX_PATH truncation is a silent under-count here — the deep file would simply not
    /// be reached, and nothing downstream could tell.
    ///
    /// <para><b>What this establishes, and what it cannot.</b> It proves the walk reaches past
    /// MAX_PATH. It does not prove this scanner applied the prefix itself, and the reason is not
    /// the host or the machine: .NET prepends <c>\\?\</c> to any path of 260 characters or more
    /// before calling Win32, whatever <c>LongPathsEnabled</c> says, and even in a process where
    /// <c>RtlAreLongPathsEnabled</c> reports 0 — which is what an ordinary test host is.
    /// <see cref="LongPathTests.TheRuntimeStillReachesPastMaxPathWithoutOurPrefix"/> holds that
    /// assumption up. Deleting the prefixing from this scanner was tried, and this test stayed
    /// green. The exposure is real but is not observable from an outcome: the per-file query goes
    /// through <c>CreateFileW</c> directly, which does no normalising of its own, so a bare path
    /// reaching it would skip the deep file and under-count. Making that assertable means asserting
    /// on the <em>form</em> of each path handed to Win32, which is the seam
    /// <see cref="Safety.IFileSystem"/> exists to provide for deletion and which scanning does not
    /// have.</para>
    /// </summary>
    [Fact]
    public async Task MeasuresAStoreDeeperThanMaxPath()
    {
        var deep = _temp.CreateDirectory("store");
        while (deep.Length <= 260)
        {
            deep = Path.Combine(deep, new string('p', 40));
        }

        Directory.CreateDirectory(LongPath.Extended(deep));
        File.WriteAllBytes(LongPath.Extended(Path.Combine(deep, "payload.bin")), new byte[4096]);

        var size = await MeasureAsync(Path.Combine(_temp.Path, "store"));

        Assert.Equal(4096, size.Logical);
    }

    /// <summary>
    /// A directory link's target keeps its own links and was never classified as this tree's, so the
    /// walk must not follow it — the same rule every other scanner applies.
    /// </summary>
    [Theory]
    [MemberData(nameof(DirectoryLink.Kinds), MemberType = typeof(DirectoryLink))]
    public async Task DoesNotFollowALinkInsideTheTree(DirectoryLinkKind kind)
    {
        var store = _temp.CreateDirectory("store");
        _temp.CreateFile(4096, "store", "sole.bin");
        _temp.CreateFile(65536, "outside", "big.bin");
        DirectoryLink.Create(kind, Path.Combine(store, "linked"), Path.Combine(_temp.Path, "outside"));

        var size = await MeasureAsync(store);

        Assert.Equal(4096, size.Logical);
    }

    /// <summary>
    /// A scan cancelled once its walk is under way stops at the next level rather than finishing it.
    /// Cancelled from the first level's report for the reason
    /// <see cref="ParallelEnumerationScannerTests.StopsWhenCancelledPartWay"/> gives: a token
    /// cancelled before the call never lets the walk start, so it proves nothing about the walk.
    /// </summary>
    [Fact]
    public async Task StopsWhenCancelledPartWay()
    {
        _temp.CreateFile(64, "store", "l1", "l2", "l3", "l4", "l5", "l6", "file.bin");

        using var cancel = new CancellationTokenSource();
        var levels = 0;
        var progress = new CallbackProgress<ScanSize>(_ =>
        {
            levels++;
            cancel.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await HardLinkAwareScanner.Default.MeasureAsync(Path.Combine(_temp.Path, "store"), MinimumAge.Off, progress: progress, ct: cancel.Token));

        Assert.Equal(1, levels);
    }

    /// <summary>
    /// A list measured in one walk reports what it has counted of every path, not of the first alone,
    /// as <see cref="ParallelEnumerationScannerTests.AListReportsTheSumOfEveryPath"/> asks of the plain
    /// walk.
    /// </summary>
    [Fact]
    public async Task AListReportsTheSumOfEveryPath()
    {
        _temp.CreateFile(1000, "a", "one.bin");
        _temp.CreateFile(2000, "b", "two.bin");
        _temp.CreateFile(4000, "c", "deep", "three.bin");

        var progress = new ProgressRecorder<ScanSize>();

        await HardLinkAwareScanner.Default.MeasureManyAsync(
            [.. new[] { "a", "b", "c" }.Select(name => new ScanRequest(Path.Combine(_temp.Path, name)))],
            MinimumAge.Off,
            progress, TestContext.Current.CancellationToken);

        Assert.Equal(7000, progress.Reports[^1].Logical);
    }

    /// <summary>
    /// Files are read whole before any walk starts, and go on as one figure rather than one for each
    /// file, as <see cref="ParallelEnumerationScannerTests.FilesAnsweredBeforeTheWalkAreReportedOnce"/>
    /// asks of the plain walk.
    /// </summary>
    [Fact]
    public async Task FilesReadBeforeTheWalkAreReportedOnce()
    {
        var files = Enumerable.Range(0, 40).Select(i => _temp.CreateFile(100 + i, $"{i}.bin")).ToList();

        var progress = new ProgressRecorder<ScanSize>();

        await HardLinkAwareScanner.Default.MeasureManyAsync(
            [.. files.Select(file => new ScanRequest(file)), new ScanRequest(Path.Combine(_temp.Path, "never-created"))],
            MinimumAge.Off,
            progress, TestContext.Current.CancellationToken);

        Assert.Equal(Enumerable.Range(0, 40).Sum(i => 100L + i), Assert.Single(progress.Reports).Logical);
    }

    [Fact]
    public async Task AnAbsentPathMeasuresZero()
    {
        var size = await MeasureAsync(Path.Combine(_temp.Path, "never-created"));

        Assert.Equal(0, size.Logical);
        Assert.Equal(0, size.Allocated);
    }

    /// <summary>
    /// A single named file is a legitimate subject, mirroring the fallback walk — and the same
    /// link rule applies to it: multi-linked, its bytes are not this path's to promise.
    /// </summary>
    [Fact]
    public async Task ASingleFileIsMeasuredByTheSameLinkRule()
    {
        var sole = _temp.CreateFile(4096, "loose", "sole.bin");
        var shared = _temp.CreateFile(65536, "loose", "shared.bin");
        LinkOut(shared, "elsewhere", "link.bin");

        Assert.Equal(4096, (await MeasureAsync(sole)).Logical);
        Assert.Equal(0, (await MeasureAsync(shared)).Logical);
    }

    /// <summary>
    /// Elevating changes nothing about this number — one route serves both privilege levels — so
    /// the result must never carry a fallback reason that would make the UI offer elevation.
    /// </summary>
    [Fact]
    public async Task NeverOffersElevationBecauseTheAnswerWouldNotChange()
    {
        var store = _temp.CreateDirectory("store");
        _temp.CreateFile(4096, "store", "sole.bin");

        var result = await HardLinkAwareScanner.Default.MeasureAsync(store, ct: TestContext.Current.CancellationToken);

        Assert.Equal(FallbackReason.None, result.Fallback);
    }

    /// <summary>
    /// The third measurement route, and the pnpm store's only one. It has to exclude a recent file
    /// exactly as the other two do: a figure that disagreed with them would make the number a user
    /// sees depend on which provider they were looking at.
    /// </summary>
    [Fact]
    public async Task ExcludesFilesInsideTheGuardWindowFromTheTotal()
    {
        using var temp = new TempDirectory();
        var stale = TempDirectory.Age(temp.CreateFile(4096, "store", "stale.bin"), TimeSpan.FromDays(30));
        temp.CreateFile(1_000_000, "store", "v3", "written-just-now.bin");

        var store = Path.Combine(temp.Path, "store");

        var unguarded = await HardLinkAwareScanner.Default.MeasureAsync(store, ct: TestContext.Current.CancellationToken);
        var guarded = await HardLinkAwareScanner.Default
            .MeasureAsync(store, MinimumAge.WithinHours(8, DateTime.UtcNow), ct: TestContext.Current.CancellationToken);

        Assert.Equal(1_004_096, unguarded.Size.Reclaimable);
        Assert.Equal(new FileInfo(stale).Length, guarded.Size.Reclaimable);
    }

    /// <summary>
    /// The same for a single named file, which this scanner answers on its own path rather than by
    /// walking — the branch <see cref="ParallelEnumerationScannerTests"/> covers for the other route.
    /// </summary>
    [Fact]
    public async Task MeasuresAGuardedSingleFileAsNothing()
    {
        using var temp = new TempDirectory();
        var file = temp.CreateFile(8192, "store", "blob.bin");

        var guarded = await HardLinkAwareScanner.Default
            .MeasureAsync(file, MinimumAge.WithinHours(8, DateTime.UtcNow), ct: TestContext.Current.CancellationToken);

        Assert.Equal(0, guarded.Size.Reclaimable);
        Assert.Equal(8192, (await HardLinkAwareScanner.Default.MeasureAsync(file, ct: TestContext.Current.CancellationToken)).Size.Reclaimable);
    }

    /// <summary>
    /// §9 on the third route. Its figure forecasts a tool's own eviction, and a store inside that
    /// tool's folder is what withholds the command, so the store has to be named here as the other
    /// two routes name it — and left out of the forecast either way.
    /// </summary>
    [Fact]
    public async Task LeavesAnOutlookDataFileOutOfTheTotalAndNamesIt()
    {
        using var temp = new TempDirectory();
        var archive = temp.CreateFile(1_000_000, "store", "saved", "archive.pst");
        var blob = temp.CreateFile(4096, "store", "v3", "blob.bin");

        var result = await HardLinkAwareScanner.Default.MeasureAsync(Path.Combine(temp.Path, "store"), ct: TestContext.Current.CancellationToken);

        Assert.Equal(new FileInfo(blob).Length, result.Size.Reclaimable);
        Assert.Equal([archive], result.MailStores);
    }

    [Fact]
    public async Task MeasuresASingleOutlookDataFileAsNothingAndNamesIt()
    {
        using var temp = new TempDirectory();
        var archive = temp.CreateFile(8192, "store", "someone@example.com.ost");

        var result = await HardLinkAwareScanner.Default.MeasureAsync(archive, ct: TestContext.Current.CancellationToken);

        Assert.Equal(0, result.Size.Reclaimable);
        Assert.Equal([archive], result.MailStores);
    }

    /// <summary>The same for a file carrying a link's mark, which this route's walk otherwise never hands on.</summary>
    [Fact]
    public async Task NamesAFileNamedLikeAStoreThatCarriesTheMarkOfALink()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(4096, "store", "v3", "blob.bin");
        var target = temp.CreateFile(8192, "elsewhere", "archive.pst");
        var link = Path.Combine(temp.CreateDirectory("store", "saved"), "shortcut.pst");

        SymbolicLink.ToFile(link, target);

        var result = await HardLinkAwareScanner.Default.MeasureAsync(Path.Combine(temp.Path, "store"), ct: TestContext.Current.CancellationToken);

        Assert.Equal([link], result.MailStores);
    }
    /// <summary>
    /// A list measured in one walk answers each path as measuring it alone does, here for the link-aware
    /// figure: a path inside another, a path whose entries are left out, a linked-out file, a single
    /// file and an absent path. A file's links read for the wrong root, or a left-out entry read for
    /// a root that does not leave it out, moves a figure.
    /// </summary>
    [Fact]
    public async Task MeasuresEachOfManyPathsAsItMeasuresThatPathAlone()
    {
        var store = _temp.CreateDirectory("store");
        _temp.CreateFile(4096, "store", "sole.bin");
        _temp.CreateFile(8192, "store", "files", "ab", "deep.bin");
        var shared = _temp.CreateFile(65536, "store", "files", "shared.bin");
        LinkOut(shared, "project", "node_modules", "linked.bin");
        var single = _temp.CreateFile(2048, "single.bin");

        var files = Path.Combine(store, "files");

        ScanRequest[] asked =
        [
            new(files),
            new(store),
            new(store, new ScanBounds(KeepRoot: false, LeftOut: [Path.Combine(files, "ab")])),
            new(single),
            new(Path.Combine(_temp.Path, "never-created")),
        ];

        var many = await HardLinkAwareScanner.Default.MeasureManyAsync(asked, ct: TestContext.Current.CancellationToken);

        Assert.Equal(asked.Length, many.Count);

        for (var i = 0; i < asked.Length; i++)
        {
            var alone = await HardLinkAwareScanner.Default.MeasureAsync(asked[i].Path, bounds: asked[i].Bounds, ct: TestContext.Current.CancellationToken);

            Assert.Equal(alone.Size, many[i].Size);
            Assert.Equal(alone.Root, many[i].Root);
            Assert.Equal(alone.Strategy, many[i].Strategy);
            Assert.Equal(alone.Fallback, many[i].Fallback);
        }

        // The fixture holds what it says it does: the shared file counts nowhere, the inner tree counts
        // towards both, and the left-out folder is out.
        Assert.Equal(8192, many[0].Size.Logical);
        Assert.Equal(4096 + 8192, many[1].Size.Logical);
        Assert.Equal(4096, many[2].Size.Logical);
    }
}
