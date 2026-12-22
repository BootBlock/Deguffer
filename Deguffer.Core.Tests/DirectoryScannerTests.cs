using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The route choice itself: which of §5.5's two strategies runs, and whether the caller can tell.
///
/// The point of these is that no provider contains this branch. If the selection is wrong here it
/// is wrong everywhere at once, which is the trade G1 makes by putting it in one place.
/// </summary>
public class DirectoryScannerTests
{
    private const uint Users = 6;
    private const uint Profile = 7;
    private const uint Cache = 8;

    private static MftFixture Volume() => new MftFixture()
        .AddDirectory(Users, Deguffer.Core.Scanning.Mft.MftRecord.RootRecordNumber, "Users")
        .AddDirectory(Profile, Users, "testuser")
        .AddDirectory(Cache, Profile, ".npm-cache")
        .AddFile(20, Cache, "a.tgz", allocated: 8192, logical: 8000);

    [Fact]
    public async Task ReadsTheTableWhereItCan()
    {
        var scanner = new DirectoryScanner(FakeMftSourceFactory.Serving('C', Volume()), tuning: RouteTuners.Table);

        var result = await scanner.MeasureAsync(@"C:\Users\testuser\.npm-cache", ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.MasterFileTable, result.Strategy);
        Assert.Equal(FallbackReason.None, result.Fallback);
        Assert.Equal(8192, result.Size.Allocated);
        Assert.Equal(8000, result.Size.Logical);
        Assert.False(result.Size.IsApproximate);
        Assert.Null(result.FallbackNote);
    }

    /// <summary>
    /// The table answers each path in a lookup of its own, and a list's running figure adds every
    /// answer up rather than reporting each path's figure in turn, which would read as a count that
    /// went down. The answers one volume's table gives go on as one figure, rather than one for each
    /// path.
    /// </summary>
    [Fact]
    public async Task AListAnsweredByTheTableReportsTheSumOfEveryPath()
    {
        const uint pip = 9;
        const uint uv = 10;
        var volume = Volume()
            .AddDirectory(pip, Profile, "pip")
            .AddFile(21, pip, "wheel.whl", allocated: 4096, logical: 3000)
            .AddDirectory(uv, Profile, "uv")
            .AddFile(22, uv, "archive.tar", allocated: 4096, logical: 1000);

        var scanner = new DirectoryScanner(FakeMftSourceFactory.Serving('C', volume), tuning: RouteTuners.Table);
        var progress = new ProgressRecorder<ScanSize>();

        await scanner.MeasureManyAsync(
            [
                new ScanRequest(@"C:\Users\testuser\.npm-cache"),
                new ScanRequest(@"C:\Users\testuser\pip"),
                new ScanRequest(@"C:\Users\testuser\uv"),
            ],
            progress: progress, ct: TestContext.Current.CancellationToken);

        Assert.Equal([12000L], progress.Reports.Select(size => size.Logical));
    }

    /// <summary>
    /// §6.3 says the app runs unelevated by default, so this is the ordinary path rather than an
    /// edge case — and §5.5 says it must be observable. A silent slow scan looks exactly like a
    /// large directory, and the user is never told that elevating would make it quick.
    /// </summary>
    [Fact]
    public async Task FallsBackObservablyWhenNotElevated()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(4096, "cache", "a.bin");

        var scanner = new DirectoryScanner(FakeMftSourceFactory.Unavailable(FallbackReason.NotElevated));

        var result = await scanner.MeasureAsync(Path.Combine(temp.Path, "cache"), ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.ParallelEnumeration, result.Strategy);
        Assert.Equal(FallbackReason.NotElevated, result.Fallback);
        Assert.Equal(4096, result.Size.Logical);
        Assert.Contains("administrator", result.FallbackNote!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FallsBackWhenTheVolumeIsNotNtfs()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(2048, "cache", "a.bin");

        var scanner = new DirectoryScanner(FakeMftSourceFactory.Unavailable(FallbackReason.NotNtfsVolume));

        var result = await scanner.MeasureAsync(Path.Combine(temp.Path, "cache"), ct: TestContext.Current.CancellationToken);

        Assert.Equal(FallbackReason.NotNtfsVolume, result.Fallback);
        Assert.Contains("not NTFS", result.FallbackNote!, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A path the table cannot resolve is not an empty one. Reporting zero would render as "this
    /// cache is already clear" and hide whatever is actually there, so the walk has to answer.
    /// </summary>
    [Fact]
    public async Task FallsBackWhenTheTableCannotResolveThePath()
    {
        using var temp = new TempDirectory();
        var cache = temp.CreateDirectory("cache");
        File.WriteAllBytes(Path.Combine(cache, "a.bin"), new byte[7000]);

        // The fixture serves the volume the temp directory is on, but knows nothing of this path.
        var drive = Path.GetFullPath(temp.Path)[0];
        var scanner = new DirectoryScanner(FakeMftSourceFactory.Serving(drive, Volume()), tuning: RouteTuners.Table);

        var result = await scanner.MeasureAsync(cache, ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.ParallelEnumeration, result.Strategy);
        Assert.Equal(FallbackReason.MasterFileTableIncomplete, result.Fallback);
        Assert.Equal(7000, result.Size.Logical);
    }

    /// <summary>
    /// G5: the index is the entire cost of the fast path. Rebuilding it per query would make the
    /// MFT route slower than the walk it replaces.
    /// </summary>
    [Fact]
    public async Task BuildsTheVolumeIndexOnlyOnceAcrossManyPaths()
    {
        var factory = FakeMftSourceFactory.Serving('C', Volume());
        var scanner = new DirectoryScanner(factory);

        await scanner.MeasureAsync(@"C:\Users\testuser\.npm-cache", ct: TestContext.Current.CancellationToken);
        await scanner.MeasureAsync(@"C:\Users\testuser", ct: TestContext.Current.CancellationToken);
        await scanner.MeasureAsync(@"C:\Users", ct: TestContext.Current.CancellationToken);

        Assert.Equal(1, factory.OpenCount);
    }

    [Fact]
    public async Task RebuildsTheIndexAfterInvalidation()
    {
        var factory = FakeMftSourceFactory.Serving('C', Volume());
        var scanner = new DirectoryScanner(factory);

        await scanner.MeasureAsync(@"C:\Users\testuser\.npm-cache", ct: TestContext.Current.CancellationToken);
        scanner.Invalidate();
        await scanner.MeasureAsync(@"C:\Users\testuser\.npm-cache", ct: TestContext.Current.CancellationToken);

        Assert.Equal(2, factory.OpenCount);
    }

    /// <summary>
    /// A failed open is remembered too. Without that, an unelevated run — the common case — loses
    /// a volume open for every path it measures.
    /// </summary>
    [Fact]
    public async Task DoesNotRetryAVolumeThatAlreadyRefused()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(16, "cache", "a.bin");
        temp.CreateFile(16, "other", "b.bin");

        var factory = FakeMftSourceFactory.Unavailable(FallbackReason.NotElevated);
        var scanner = new DirectoryScanner(factory);

        await scanner.MeasureAsync(Path.Combine(temp.Path, "cache"), ct: TestContext.Current.CancellationToken);
        await scanner.MeasureAsync(Path.Combine(temp.Path, "other"), ct: TestContext.Current.CancellationToken);

        Assert.Equal(1, factory.OpenCount);
    }

    /// <summary>
    /// A table that could not be read in full is refused outright, so the walk answers instead. The
    /// alternative — a partial index — would report short sizes with nothing to show for it.
    /// </summary>
    [Fact]
    public async Task FallsBackWhenTheTableCouldNotBeReadInFull()
    {
        using var temp = new TempDirectory();
        var cache = temp.CreateDirectory("cache");
        File.WriteAllBytes(Path.Combine(cache, "a.bin"), new byte[3000]);

        var drive = Path.GetFullPath(temp.Path)[0];
        var scanner = new DirectoryScanner(FakeMftSourceFactory.Serving(drive, Volume().UnreadableFrom(9)), tuning: RouteTuners.Table);

        var result = await scanner.MeasureAsync(cache, ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.ParallelEnumeration, result.Strategy);
        Assert.Equal(FallbackReason.MasterFileTableIncomplete, result.Fallback);
        Assert.Equal(3000, result.Size.Logical);
    }

    /// <summary>
    /// The table resolved the path and then could not say how big it was. That is not an empty
    /// cache, so the walk answers — the same fail-closed choice as a path the table cannot
    /// resolve at all.
    ///
    /// <para>The table names the scratch folder the test builds, so the walk reads that tree and
    /// nothing the machine running the suite has.</para>
    /// </summary>
    [Fact]
    public async Task FallsBackWhenTheTableCannotEstablishASizeInTheSubtree()
    {
        using var temp = new TempDirectory();
        var cache = temp.CreateDirectory("cache");
        File.WriteAllBytes(Path.Combine(cache, "fragmented.tgz"), new byte[3000]);

        Assert.True(VolumePath.TryParse(cache, out var path));
        var (volume, folder, next) = MftFolders.Through(path.Components);
        volume.AddFileWithDataInAnExtensionRecord(
            next, folder, "fragmented.tgz", allocated: 4096, logical: 4096, extension: next + 1, ListMismatch.ItsOwnSequence);
        var scanner = new DirectoryScanner(FakeMftSourceFactory.Serving(path.DriveLetter, volume), tuning: RouteTuners.Table);

        var result = await scanner.MeasureAsync(cache, ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.ParallelEnumeration, result.Strategy);
        Assert.Equal(FallbackReason.MasterFileTableIncomplete, result.Fallback);

        // The file the test wrote, not the 4096 the table records: the walk read the scratch tree.
        Assert.Equal(3000, result.Size.Logical);
    }

    /// <summary>
    /// A cache holding a fragmented file is answered by the table, not the walk. On a real volume
    /// this shape sent every large package cache to the walk.
    /// </summary>
    [Fact]
    public async Task ReadsTheTableForATreeHoldingAFileWhoseSizeIsInAnExtensionRecord()
    {
        var volume = Volume().AddFileWithDataInAnExtensionRecord(
            21, Cache, "fragmented.tgz", allocated: 8_388_608, logical: 8_000_000, extension: 22);
        var scanner = new DirectoryScanner(FakeMftSourceFactory.Serving('C', volume), tuning: RouteTuners.Table);

        var result = await scanner.MeasureAsync(@"C:\Users\testuser\.npm-cache", ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.MasterFileTable, result.Strategy);
        Assert.Equal(FallbackReason.None, result.Fallback);
        Assert.Equal(8192 + 8_388_608, result.Size.Allocated);
    }

    [Fact]
    public async Task AcceptsAnExtendedLengthPath()
    {
        var scanner = new DirectoryScanner(FakeMftSourceFactory.Serving('C', Volume()), tuning: RouteTuners.Table);

        var result = await scanner.MeasureAsync(@"\\?\C:\Users\testuser\.npm-cache", ct: TestContext.Current.CancellationToken);

        Assert.Equal(ScanStrategy.MasterFileTable, result.Strategy);
        Assert.Equal(8192, result.Size.Allocated);
    }
    /// <summary>
    /// A list is answered path by path: from the table where it knows the path, and by the walk, with
    /// the table's reason, where it does not, in the order the paths were asked.
    /// </summary>
    [Fact]
    public async Task AnswersEachPathOfAListByTheRouteThatCanAnswerIt()
    {
        using var temp = new TempDirectory();
        var first = temp.CreateDirectory("first");
        File.WriteAllBytes(Path.Combine(first, "a.bin"), new byte[7000]);
        var second = temp.CreateDirectory("second");
        File.WriteAllBytes(Path.Combine(second, "b.bin"), new byte[3000]);

        // The fixture serves the volume the temp directory is on, and knows only its own cache.
        var drive = Path.GetFullPath(temp.Path)[0];
        var scanner = new DirectoryScanner(FakeMftSourceFactory.Serving(drive, Volume()), tuning: RouteTuners.Table);

        var results = await scanner.MeasureManyAsync(
            [new ScanRequest(first), new ScanRequest($@"{drive}:\Users\testuser\.npm-cache"), new ScanRequest(second)], ct: TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                (ScanStrategy.ParallelEnumeration, FallbackReason.MasterFileTableIncomplete, 7000L),
                (ScanStrategy.MasterFileTable, FallbackReason.None, 8000L),
                (ScanStrategy.ParallelEnumeration, FallbackReason.MasterFileTableIncomplete, 3000L),
            ],
            results.Select(result => (result.Strategy, result.Fallback, result.Size.Logical)));
    }
}
