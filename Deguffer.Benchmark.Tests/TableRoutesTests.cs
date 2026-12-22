using Deguffer.Core.Exploring;
using Deguffer.Core.Scanning;
using Deguffer.Core.Scanning.Mft;
using Deguffer.Testing;

namespace Deguffer.Benchmark.Tests;

/// <summary>
/// A run that gave up early is faster for the wrong reason, so a table route reports a run as
/// complete only where it read the whole table and its own route kept everything it read.
/// </summary>
public sealed class TableRoutesTests
{
    private const char Drive = 'C';

    private const int Records = 18;

    private const int BytesPerRecord = 1024;

    [Theory]
    [InlineData("Table")]
    [InlineData("Index")]
    [InlineData("Explore")]
    public void AWholeTableIsACompleteRun(string route)
    {
        var tally = Run(route, Volume().WithoutBitmap());

        Assert.True(tally.Complete);
        Assert.Equal(Records, tally.Items);
        Assert.Equal(Records * BytesPerRecord, tally.BytesRead);
    }

    /// <summary>
    /// A region that cannot be read stops every route short. The Explore tree is still drawn from
    /// what was read, so it is the reader saying it read part of the table that makes the run short.
    /// </summary>
    [Theory]
    [InlineData("Table")]
    [InlineData("Index")]
    [InlineData("Explore")]
    public void ATableThatStopsShortIsAnIncompleteRun(string route)
    {
        var tally = Run(route, Volume().UnreadableFrom(17).WithoutBitmap());

        Assert.False(tally.Complete);
        Assert.Equal(17, tally.Items);
        Assert.Equal(17 * BytesPerRecord, tally.BytesRead);
    }

    /// <summary>
    /// The index abandons a volume holding a record it cannot place, after reading every record. The
    /// run read the whole table and is still incomplete, because the index it timed was never built.
    /// </summary>
    [Fact]
    public void AnIndexThatAbandonsTheVolumeIsAnIncompleteRun()
    {
        var tally = Run("Index", Volume().CorruptSectorStamp(17).WithoutBitmap());

        Assert.False(tally.Complete);
        Assert.Equal(Records, tally.Items);
    }

    /// <summary>
    /// Following an attribute list is part of the read. A file whose list is kept outside the table
    /// costs the clusters holding the list, read while the run is timed, and a rate that left them
    /// out would credit the run with a speed it did not have. The extension record the list names
    /// was read once, by the first pass, and is counted once.
    /// </summary>
    [Fact]
    public void CountsWhatFollowingAnAttributeListRead()
    {
        var tally = Run("Table", new MftFixture()
            .AddDirectory(16, 5, "folder")
            .AddFileWithANonResidentAttributeList(17, 16, "file.bin", allocated: 8192, logical: 8000, extension: 18, listCluster: 500)
            .WithoutBitmap());

        Assert.True(tally.Complete);
        Assert.Equal(19, tally.Items);
        Assert.Equal((19 * BytesPerRecord) + 4096, tally.BytesRead);
    }

    /// <summary>
    /// The records <c>$MFT</c>'s <c>$BITMAP</c> marks free are never read, so a table read whole is a
    /// complete run with far fewer records read than it holds, and the cluster holding the bitmap is
    /// part of what it read.
    ///
    /// <para>Records 4 to 19 are read as one, from the sector boundary below the root to the one
    /// after the file at 17, and the file at 4,100 alone. The 4,080 free records between are not.</para>
    /// </summary>
    [Fact]
    public void ATableReadThroughItsBitmapIsCompleteHavingReadOnlyWhatIsInUse()
    {
        var tally = Run("Table", Volume().AddFile(4_100, 16, "far.bin", allocated: 4096, logical: 4000));

        Assert.True(tally.Complete);
        Assert.Equal(16 + 1, tally.Items);
        Assert.Equal((17 * BytesPerRecord) + 4096, tally.BytesRead);
        Assert.Equal(2, tally.Reads);
        Assert.Equal(17.0 * BytesPerRecord / 2, tally.MeanReadBytes);
    }

    /// <summary>
    /// Each route times the stages it runs, and only those, so the report can say which one a slow
    /// run spent its time on. Here one file is held back for its extension record and one has a
    /// second name.
    /// </summary>
    [Theory]
    [InlineData("Table", "BitmapRead,FirstPass,ExtensionLists,DeferredRecords", 0)]
    [InlineData("Index", "BitmapRead,FirstPass,ExtensionLists,DeferredRecords,LinkPlacement,ChildLinks", 1)]
    [InlineData("Explore", "BitmapRead,FirstPass,ExtensionLists,DeferredRecords,LinkPlacement,TreeAssembly", 1)]
    public void EachRouteTimesTheStagesItRuns(string route, string stages, int linksPlaced)
    {
        var tally = Run(route, Volume()
            .AddFileWithANonResidentAttributeList(18, 16, "spilt.bin", allocated: 8192, logical: 8000, extension: 19, listCluster: 500)
            .AddHardLinkedFile(20, [(16, "linked.bin"), (MftRecord.RootRecordNumber, "linked.bin")], allocated: 4096, logical: 4000));

        var timed = Assert.IsType<MftStageTimings>(tally.Stages);
        Assert.Equal(stages.Split(',').Select(Enum.Parse<MftBuildStage>), timed.Stages.Select(stage => stage.Stage));
        Assert.Equal(1, timed.DeferredRecords);
        Assert.Equal(linksPlaced, timed.LinksPlaced);
        Assert.True(tally.OpenTime > TimeSpan.Zero);
    }

    /// <summary>
    /// The probe counts the records in use from the bitmap, before any run, so what a run read beyond
    /// them is what it read of free records. Here the root, records 12 to 17 and 4,100 are in use,
    /// and the run reads nine free records with them: 4 and 6 to 11 round the root, 18 and 19 after.
    /// </summary>
    [Fact]
    public void TheProbeCountsTheRecordsTheBitmapMarksInUse()
    {
        var volume = Volume().AddFile(4_100, 16, "far.bin", allocated: 4096, logical: 4000);

        Assert.Equal(FallbackReason.None, TableRoutes.Probe(FakeMftSourceFactory.Serving(Drive, volume), Drive, out var census));
        var counted = Assert.NotNull(census);
        Assert.Equal(new TableCensus(8, BytesPerRecord), counted);
        Assert.Equal(9 * BytesPerRecord, counted.FreeBytesRead(Run("Table", volume)));
    }

    /// <summary>A table read without its bitmap cannot say how many records are in use, so the probe says nothing.</summary>
    [Fact]
    public void TheProbeCountsNothingWithoutABitmap()
    {
        TableRoutes.Probe(FakeMftSourceFactory.Serving(Drive, Volume().WithoutBitmap()), Drive, out var census);

        Assert.Null(census);
    }

    /// <summary>
    /// Each run hands the open timings of its own, and reports the steps the open timed in them, so
    /// the report can say which step a slow open spent its time on.
    /// </summary>
    [Fact]
    public void EachRunReportsTheStepsItsOpenTimed()
    {
        var volumes = new StepTimingSources(FakeMftSourceFactory.Serving(Drive, Volume().WithoutBitmap()));

        var first = TableRoutes.Run(Route.Table, volumes, $@"{Drive}:\", TableTuning.Default, snapshots: null, opened: null, TestContext.Current.CancellationToken);
        var second = TableRoutes.Run(Route.Table, volumes, $@"{Drive}:\", TableTuning.Default, snapshots: null, opened: null, TestContext.Current.CancellationToken);

        Assert.Equal([MftOpenStep.FirstRecord], Assert.IsType<MftOpenTimings>(first.Open).Steps.Select(step => step.Step));
        Assert.NotSame(first.Open, second.Open);
    }

    /// <summary>
    /// The volume opened is handed over once, as a scan's build hands its volume to the priorities it
    /// reads at, so a race can lower the build it times.
    /// </summary>
    [Fact]
    public void TheOpenedVolumeIsHandedOver()
    {
        var volumes = new RememberingSources(FakeMftSourceFactory.Serving(Drive, Volume().WithoutBitmap()));
        var handed = new List<IMftVolume>();

        TableRoutes.Run(Route.Index, volumes, $@"{Drive}:\", TableTuning.Default, snapshots: null, handed.Add, TestContext.Current.CancellationToken);

        Assert.Same(volumes.Opened, Assert.Single(handed));
    }

    [Fact]
    public void AVolumeThatCannotBeOpenedAgainStopsTheBenchmark() =>
        Assert.Throws<IOException>(() => TableRoutes.Run(
            Route.Table,
            FakeMftSourceFactory.Unavailable(FallbackReason.VolumeNotAddressable),
            $@"{Drive}:\",
            TableTuning.Default,
            snapshots: null,
            opened: null,
            TestContext.Current.CancellationToken));

    [Fact]
    public void TheProbeGivesTheReasonAVolumeCannotBeRead() =>
        Assert.Equal(
            FallbackReason.NotElevated,
            TableRoutes.Probe(FakeMftSourceFactory.Unavailable(FallbackReason.NotElevated), Drive, out _));

    /// <summary>The reserved records, a folder under the root, and a file in it: records 0 to 17.</summary>
    private static MftFixture Volume() =>
        new MftFixture()
            .AddDirectory(16, 5, "folder")
            .AddFile(17, 16, "file.bin", allocated: 4096, logical: 4000);

    /// <summary>
    /// A folder read from the table reads the whole table, as a whole volume's does, and hands back
    /// the folder's tree alone for what it keeps to be measured.
    /// </summary>
    [Fact]
    public void AFolderReadFromTheTableReadsItWholeAndKeepsTheFolder()
    {
        var tally = Run("ExploreFolder", Volume().WithoutBitmap(), $@"{Drive}:\folder");

        Assert.True(tally.Complete);
        Assert.Equal(Records, tally.Items);

        var tree = Assert.IsType<ExploreTree>(tally.Kept?.Result);
        Assert.Equal($@"{Drive}:\folder", tree.RootPath);
        Assert.Equal(2, tree.NodeCount);
        Assert.Equal(4000, tree.TotalLength);
    }

    /// <summary>
    /// An Explore read asked for snapshots assembles them as a scan does and reports what they cost,
    /// and reads and builds the same tree as one asked for none, which reports nothing about
    /// snapshots it never took.
    ///
    /// <para>The table is one report long: the read reports once per
    /// <see cref="MftPassProgress.Interval"/> records, and the first snapshot is due at the first
    /// report, so exactly one is started whatever the clock reads. The report that the whole table
    /// has been dealt with starts none.</para>
    /// </summary>
    [Theory]
    [InlineData("Explore", null)]
    [InlineData("ExploreFolder", @"C:\folder")]
    public void AnExploreReadReportsItsSnapshotsOnlyWhereItTookThem(string route, string? target)
    {
        static MftFixture OneReportLong() =>
            Volume().AddFile(MftPassProgress.Interval + 5, 16, "late.bin", allocated: 4096, logical: 10).WithoutBitmap();

        var with = Run(route, OneReportLong(), target, new TimedSnapshots(TimeProvider.System));
        var without = Run(route, OneReportLong(), target);

        Assert.Equal(1, with.Snapshots?.Count);
        Assert.Null(without.Snapshots);
        Assert.True(with.Complete);
        Assert.Equal(without.Items, with.Items);
        Assert.Equal(
            Assert.IsType<ExploreTree>(without.Kept?.Result).NodeCount,
            Assert.IsType<ExploreTree>(with.Kept?.Result).NodeCount);
    }

    /// <summary>The routes that build no Explore tree have no snapshots to take, whatever they are asked.</summary>
    [Theory]
    [InlineData("Table")]
    [InlineData("Index")]
    public void ARouteThatBuildsNoTreeTakesNoSnapshots(string route) =>
        Assert.Null(Run(route, Volume().WithoutBitmap(), snapshots: new TimedSnapshots(TimeProvider.System)).Snapshots);

    /// <summary>A folder the table does not hold is answered by no tree, so the run is not complete.</summary>
    [Fact]
    public void AFolderTheTableDoesNotHoldIsAnIncompleteRun() =>
        Assert.False(Run("ExploreFolder", Volume().WithoutBitmap(), $@"{Drive}:\elsewhere").Complete);

    /// <summary>Opens through <paramref name="inner"/>, timing the open as one step, as a volume's open times its own.</summary>
    private sealed class StepTimingSources(IMftSourceFactory inner) : IMftSourceFactory
    {
        public IMftVolume? TryOpen(char driveLetter, out FallbackReason reason, MftOpenTimings? timings = null)
        {
            timings?.Start();
            var volume = inner.TryOpen(driveLetter, out reason);
            timings?.End(MftOpenStep.FirstRecord);

            return volume;
        }
    }

    /// <summary>Opens through <paramref name="inner"/>, keeping the volume it opened last.</summary>
    private sealed class RememberingSources(IMftSourceFactory inner) : IMftSourceFactory
    {
        public ServedVolume? Opened { get; private set; }

        public IMftVolume? TryOpen(char driveLetter, out FallbackReason reason, MftOpenTimings? timings = null)
        {
            var volume = inner.TryOpen(driveLetter, out reason, timings);
            Opened = volume as ServedVolume;

            return volume;
        }
    }

    private static RunTally Run(string route, MftFixture volume, string? target = null, TimedSnapshots? snapshots = null) =>
        TableRoutes.Run(
            Enum.Parse<Route>(route),
            FakeMftSourceFactory.Serving(Drive, volume),
            target ?? $@"{Drive}:\",
            TableTuning.Default,
            snapshots,
            opened: null,
            TestContext.Current.CancellationToken);
}
