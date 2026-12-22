using Deguffer.Core.Exploring;
using Deguffer.Core.Scanning;
using Deguffer.Core.Scanning.Mft;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// §5.5's fast path, applied to a whole volume, or to one folder on it, rather than to a handful
/// of named locations.
///
/// <para>The reader shares its byte-level half with <see cref="MftVolumeIndexBuilder"/> and answers
/// to the opposite policy, so most of these tests are contrasts rather than measurements: the same
/// synthetic table is fed to both, and what separates them is asserted directly. Anything less would
/// let the picture's tolerance for a record it could not read migrate into the index whose numbers
/// decide deletions.</para>
/// </summary>
public class MftExploreReaderTests
{
    // A synthetic profile tree. Paths are invented rather than copied from a real machine.
    private const uint Users = 6;
    private const uint Profile = 7;
    private const uint Cache = 8;
    private const uint Nested = 9;
    private const uint Sibling = 10;

    private const string Root = @"C:\";

    // The folder the scoped reads below are pointed at, and the components that locate it under
    // the volume's own root — the two halves of what the scanner hands over.
    private const string ProfilePath = @"C:\Users\testuser";
    private const string CachePath = ProfilePath + @"\.npm-cache";
    private const string NestedPath = CachePath + @"\content-v2";
    private const string SiblingPath = ProfilePath + @"\.config";

    private static readonly string[] CacheComponents = ["Users", "testuser", ".npm-cache"];

    private static MftFixture Tree() => new MftFixture()
        .AddDirectory(Users, MftRecord.RootRecordNumber, "Users")
        .AddDirectory(Profile, Users, "testuser")
        .AddDirectory(Cache, Profile, ".npm-cache")
        .AddDirectory(Nested, Cache, "content-v2")
        .AddDirectory(Sibling, Profile, ".config");

    /// <summary>
    /// #171: a file with a name in two folders is drawn under each, at its size, and the folders
    /// above both count it once for each name, as the walk draws it. A name whose folder is outside
    /// the table draws nothing, and the file still draws under its others.
    /// </summary>
    [Fact]
    public void DrawsAHardLinkedFileUnderEachOfItsNames()
    {
        using var source = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 1024, logical: 1000)
            .AddHardLinkedFile(21, [(Cache, "linked.dll"), (Sibling, "linked.dll"), (9000, "gone.dll")], allocated: 4096, logical: 4000)
            .AddHardLinkedFile(22, [(9000, "gone.bin"), (Sibling, "kept.bin")], allocated: 2048, logical: 2000)
            .Build();

        var tree = WholeVolume(source);

        Assert.Equal(4096, tree.SizeOf(At(tree, CachePath + @"\linked.dll")));
        Assert.Equal(4096, tree.SizeOf(At(tree, SiblingPath + @"\linked.dll")));
        Assert.Equal(2048, tree.SizeOf(At(tree, SiblingPath + @"\kept.bin")));
        Assert.Equal(1024 + 4096, tree.SizeOf(At(tree, CachePath)));
        Assert.Equal(4096 + 2048, tree.SizeOf(At(tree, SiblingPath)));
        Assert.Equal(1024 + 4096 + 4096 + 2048, tree.SizeOf(At(tree, ProfilePath)));
        Assert.Equal(tree.NodeCount, TreeNodes.Reachable(tree).Count);
    }

    /// <summary>
    /// The tree keeps only what its root reaches, so every node it has answers with a path.
    ///
    /// <para>This route sizes its arrays to the whole record count before it reads one, and most of
    /// those slots are never filled: a free record leaves a default parent of zero. Kept, those slots
    /// cost memory for as long as the tree is shown, and walking from one to the root never arrives.
    /// Both <c>PathOf</c> and <c>NodeCount</c> are public, so the obvious loop over every node is
    /// what this asserts terminates.</para>
    /// </summary>
    [Fact]
    public void KeepsOnlyTheRecordsTheRootReaches()
    {
        using var source = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddFile(21, parent: 9000, "orphan.tgz", allocated: 8192, logical: 8000)
            .AddUnused(70_000)
            .Build();

        var tree = WholeVolume(source);

        // The root, the five folders and the file: none of the free records, the blank metadata
        // slots or the orphan.
        Assert.Equal(7, tree.NodeCount);
        Assert.Equal(tree.NodeCount, TreeNodes.Reachable(tree).Count);
        Assert.All(Enumerable.Range(0, tree.NodeCount), node => Assert.NotNull(tree.TryPathOf(node)));
        Assert.Equal(4096, tree.SizeOf(At(tree, CachePath + @"\a.tgz")));
    }

    /// <summary>
    /// The plausible wrong answer the tree must never give, on the shape a real volume leaves, where
    /// following the parent links produces a path rather than running out of them.
    ///
    /// <para>An undescribed record keeps the array default for its parent, which is record zero.
    /// On a real volume record zero is <c>$MFT</c>: it parses, it carries a name, and its own
    /// parent is the volume's root. So the chain from an undescribed record does arrive at the
    /// root, through a file that has nothing to do with it, and the answer is <c>C:\$MFT</c>: a
    /// path that is entirely well formed and belongs to something else. A tree that kept such a
    /// record would name two nodes <c>C:\$MFT</c>, and <see cref="ExplorePlace"/>, which finds a
    /// place again by its path, could not tell the real one from the other.</para>
    /// </summary>
    [Fact]
    public void KeepsNoUndescribedRecordWhoseParentChainRunsThroughMetadata()
    {
        using var source = Tree()
            .AddFile(0, MftRecord.RootRecordNumber, "$MFT", allocated: 4096, logical: 4096)
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .Build();

        var tree = WholeVolume(source);

        // First, and bounded: every node is one the root reaches, so the walk to the root below
        // ends for each of them.
        Assert.Equal(TreeNodes.Reachable(tree).Count, tree.NodeCount);

        var paths = Enumerable.Range(0, tree.NodeCount).Select(tree.PathOf).ToList();

        Assert.Single(paths, path => path == @"C:\$MFT");
        Assert.Equal(paths.Count, paths.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(CachePath + @"\a.tgz", paths);
    }

    /// <summary>
    /// #364: a scan of one folder keeps that folder and what is under it, and none of the rest of the
    /// volume: no slot for a record outside it, and no name only such a record uses.
    ///
    /// <para>The table's reader names every record in use wherever it is, so a tree that kept its
    /// pool as read would hold the name of every file on the disk to show a few under one folder.
    /// The names counted are the folder's path, which the root carries, and the three below it, with
    /// the empty name every pool begins with.</para>
    ///
    /// <para>The files beside the folder are the rest of the volume, whose names on any disk hold
    /// far more text than one folder's do. A tree keeps the reader's pool whole where they would not
    /// (#552), so without them this would test that rule rather than this one.</para>
    /// </summary>
    [Fact]
    public void AFolderRootedTreeKeepsNoRecordOrNameFromOutsideTheFolder()
    {
        var fixture = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4000)
            .AddFile(21, Nested, "sha512.tgz", allocated: 2048, logical: 1500)
            .AddFile(22, Sibling, "settings.json", allocated: 1024, logical: 1000);

        for (uint record = 30; record < 40; record++)
        {
            fixture.AddFile(record, Sibling, $"outside-{record}.json", allocated: 1024, logical: 1000);
        }

        using var source = fixture.AddUnused(70_000).Build();

        var tree = MftExploreReader.Read(source, CachePath, CacheComponents, TableTuning.Default, progress: null, TestContext.Current.CancellationToken).Tree!;

        Assert.Equal(4, tree.NodeCount);
        Assert.Equal(5, tree.NamesHeld);
        Assert.Equal(1500, tree.LengthOf(At(tree, NestedPath + @"\sha512.tgz")));
    }

    /// <summary>
    /// The four records NTFS holds back on every volume must not raise the "some of this could not
    /// be read" caveat.
    ///
    /// <para>Records 12 to 15 are marked in use and given neither a <c>$FILE_NAME</c> nor an
    /// <c>$ATTRIBUTE_LIST</c>, which is exactly the shape the parser calls unreadable — so without
    /// a carve-out the tree reports every drive as incompletely read, always, and the caveat
    /// carries no information at all. This is the same fact that stopped
    /// <see cref="MftVolumeIndexBuilder"/>'s fast path engaging on any real machine for six weeks;
    /// see <c>MftVolumeIndexTests.BuildsAnIndexOverTheReservedRecordsEveryNtfsVolumeCarries</c>.</para>
    ///
    /// <para>Both ends of the bound are pinned. Record 11 is <c>$Extend</c>, the last of the
    /// <em>named</em> metadata files, and a torn one of those is real damage — so the caveat must
    /// still be raised there, or the carve-out has been widened into a blanket.</para>
    /// </summary>
    [Fact]
    public void TheReservedRecordsEveryNtfsVolumeCarriesRaiseNoCaveat()
    {
        using var ordinary = Tree()
            .AddRecordWithNoIdentityAtAll(12)
            .AddRecordWithNoIdentityAtAll(13)
            .AddRecordWithNoIdentityAtAll(14)
            .AddRecordWithNoIdentityAtAll(15)
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .Build();

        var tree = WholeVolume(ordinary);

        Assert.False(
            tree.HasUnknownSizes,
            "A volume with nothing wrong with it was reported as incompletely read.");

        Assert.Equal(4096, tree.TotalBytes);

        using var damaged = Tree()
            .AddRecordWithNoIdentityAtAll(11)
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .Build();

        Assert.True(WholeVolume(damaged).HasUnknownSizes);
    }

    /// <summary>
    /// A file whose <c>$FILE_NAME</c> lives in an extension record is drawn under that name, and the
    /// total is exact. NTFS moves the name out once a file has enough hard links to overflow its own
    /// record, which a system volume is full of.
    ///
    /// <para>The caveat is asserted absent as well as the file present. The reserved records every
    /// table carries raise none — see <see cref="TheReservedRecordsEveryNtfsVolumeCarriesRaiseNoCaveat"/>
    /// — so a reader that drew the file and still said the drive was short would be wrong in a way
    /// the total alone does not show. The index, read from the same table, agrees.</para>
    /// </summary>
    [Fact]
    public void DrawsAFileWhoseNameLivesInAnExtensionRecord()
    {
        var fixture = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4000)
            .AddFileWithItsNameInAnExtensionRecord(21, Cache, "linked.dll", allocated: 4096, logical: 3000, extension: 22);

        using var source = fixture.Build();
        var tree = WholeVolume(source);

        Assert.Equal(7000, tree.TotalLength);
        Assert.Equal(3000, tree.LengthOf(At(tree, CachePath + @"\linked.dll")));
        Assert.False(tree.HasUnknownSizes, "every record was placed and the total was still called a lower bound");

        using var strict = fixture.Build();
        Assert.True(MftVolumeIndexBuilder.TryBuild(strict, TableTuning.Default, out var index, TestContext.Current.CancellationToken));
        Assert.Equal(7000, index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value.Logical);
    }

    /// <summary>
    /// Where the extension record holding the name was caught mid-change, the file cannot be placed,
    /// and the picture keeps going and says its total is a lower bound. The index, whose numbers
    /// decide deletions, refuses the same table.
    /// </summary>
    [Fact]
    public void SaysItIsShortWhenAFilesNameIsInAnExtensionRecordThatChangedMidRead()
    {
        var fixture = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4000)
            .AddFileWithItsNameInAnExtensionRecord(
                21, Cache, "linked.dll", allocated: 4096, logical: 3000, extension: 22, ListMismatch.ItsOwnSequence);

        using var source = fixture.Build();
        var tree = WholeVolume(source);

        Assert.Equal(4000, tree.TotalLength);
        Assert.True(tree.HasUnknownSizes, "a real file was skipped and the total was called exact");

        using var strict = fixture.Build();
        Assert.False(MftVolumeIndexBuilder.TryBuild(strict, TableTuning.Default, out _, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Progress is the count of records the first pass has dealt with, which every parse thread adds
    /// to at once, and which never counts a record by its number. A record whose attributes continue
    /// elsewhere is handed on after the pass, under a number the pass has gone past, and moves
    /// nothing. The count on screen only goes forward, and reaches past the second interval of a
    /// table that holds two.
    ///
    /// <para>Several reads in flight and several parse threads, so the counts arrive out of order
    /// and from several threads, which is what the reporting lock is for.</para>
    /// </summary>
    [Fact]
    public void ReportsProgressThatOnlyMovesForward()
    {
        const uint Interval = MftPassProgress.Interval;

        using var source = Tree()
            .AddFileWithItsNameInAnExtensionRecord(Interval, Cache, "linked.dll", allocated: 4096, logical: 3000, extension: Interval + 1)
            .AddFile((2 * Interval) + 1, Cache, "late.tgz", allocated: 4096, logical: 4000)
            .Build();
        var reported = new List<long>();

        var tree = MftExploreReader.Read(source, Root, [], new TableTuning(64 * 1024, 8, 4, 8), Counting(reported), TestContext.Current.CancellationToken).Tree!;

        Assert.Equal(7000, tree.TotalLength);
        Assert.Contains(reported, done => done >= 2 * Interval);
        Assert.Equal(reported.Order(), reported);
    }

    /// <summary>
    /// The difference from <see cref="MftVolumeIndex"/>, stated as an assertion rather than as a
    /// comment. That index keeps a name for a directory only, because naming every file on a volume
    /// costs a string per record and it never needs one; a picture of the disk is mostly files, so
    /// this reader keeps them all.
    ///
    /// <para>The contrast runs both ways on one fixture, so neither half can pass vacuously: the
    /// index finds the directory by name and does not find the file, while the tree names the file
    /// and rebuilds its whole path.</para>
    /// </summary>
    [Fact]
    public void NamesFilesAsWellAsDirectories()
    {
        var fixture = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4000)
            .AddFile(21, Nested, "sha512.tgz", allocated: 2048, logical: 1500);

        using var source = fixture.Build();
        var tree = WholeVolume(source);

        Assert.Equal(4000, tree.LengthOf(At(tree, CachePath + @"\a.tgz")));
        Assert.Equal(1500, tree.LengthOf(At(tree, NestedPath + @"\sha512.tgz")));
        Assert.Equal(5500, tree.TotalLength);
        Assert.Equal(1500, tree.LengthOf(At(tree, NestedPath)));

        using var again = fixture.Build();
        Assert.True(MftVolumeIndexBuilder.TryBuild(again, TableTuning.Default, out var index, TestContext.Current.CancellationToken));

        Assert.NotEmpty(index.TryFindDirectories([], DirectorySearches.For("content-v2"), TestContext.Current.CancellationToken)!);
        Assert.Empty(index.TryFindDirectories([], DirectorySearches.For("a.tgz"), TestContext.Current.CancellationToken)!);
    }

    /// <summary>
    /// Best effort, against the strictness of the index built from the same table. A record neither
    /// can read costs the index the whole volume — its numbers decide deletions, so a total that is
    /// short is worse than no total — and costs the picture one record and an honest caveat.
    ///
    /// <para>Both halves are asserted on one fixture, because the value of the contrast is that it
    /// is the <em>same</em> table. Asserting the tolerant half alone would stay green if the strict
    /// policy quietly relaxed to match it, which is the direction that matters.</para>
    ///
    /// <para>The caveat is asserted alongside the tree. The reserved records every table carries do
    /// <em>not</em> raise it — see
    /// <see cref="TheReservedRecordsEveryNtfsVolumeCarriesRaiseNoCaveat"/> — so the flag says
    /// something here, and what it says is that the picture knows it is short.</para>
    /// </summary>
    [Fact]
    public void KeepsGoingPastARecordTheIndexWouldAbandonTheVolumeOver()
    {
        var fixture = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4000)
            .AddRecordWithNoIdentityAtAll(21);

        using var strict = fixture.Build();
        Assert.False(MftVolumeIndexBuilder.TryBuild(strict, TableTuning.Default, out _, TestContext.Current.CancellationToken));

        using var source = fixture.Build();
        var tree = WholeVolume(source);

        Assert.Equal(4000, tree.TotalLength);
        Assert.Equal(4000, tree.LengthOf(At(tree, CachePath + @"\a.tgz")));

        Assert.True(tree.HasUnknownSizes, "the picture kept going and did not say it was short");
    }

    /// <summary>
    /// A region of the table that cannot be read ends the pass and keeps what was gathered — again
    /// where the index refuses outright rather than answer short.
    ///
    /// <para>What survived is asserted, and so is the caveat: a total missing four gigabytes is
    /// only tolerable because the tree says it is a lower bound.</para>
    /// </summary>
    [Fact]
    public void KeepsWhatItGatheredWhenTheTableStopsAnsweringPartWayThrough()
    {
        var fixture = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4000)
            .AddFile(21, Cache, "unreachable.tgz", allocated: 4_000_000_000, logical: 4_000_000_000)
            .UnreadableFrom(21);

        using var strict = fixture.Build();
        Assert.False(MftVolumeIndexBuilder.TryBuild(strict, TableTuning.Default, out _, TestContext.Current.CancellationToken));

        using var source = fixture.Build();
        var tree = WholeVolume(source);

        Assert.Equal(4000, tree.TotalLength);
        Assert.Equal(4000, tree.LengthOf(At(tree, CachePath + @"\a.tgz")));
        Assert.DoesNotContain("unreachable.tgz", TreeNodes.Reachable(tree).Select(tree.NameOf));

        Assert.True(tree.HasUnknownSizes, "four gigabytes went missing and the total was called exact");
    }

    /// <summary>
    /// A file whose attributes continue elsewhere is completed after the rest of the table has been
    /// read. Where the table stops short of its end, what was read before the stop is still drawn,
    /// that file included, and its size is the one its extension record states.
    /// </summary>
    [Fact]
    public void CompletesAFileReadBeforeARegionThatCannotBeRead()
    {
        using var source = Tree()
            .AddFileWithDataInAnExtensionRecord(20, Cache, "fragmented.tgz", allocated: 8192, logical: 8000, extension: 21)
            .AddFile(23, Cache, "unreachable.tgz", allocated: 4096, logical: 4000)
            .UnreadableFrom(22)
            .Build();

        var tree = WholeVolume(source);

        var fragmented = At(tree, CachePath + @"\fragmented.tgz");
        Assert.Equal(8000, tree.LengthOf(fragmented));
        Assert.Equal(8000, tree.TotalLength);
        Assert.False(tree.HasUnknownSizeBelow(fragmented));
        Assert.True(tree.HasUnknownSizes, "the table stopped short and the total was called exact");
    }

    /// <summary>
    /// A file whose <c>$DATA</c> is in an extension record caught mid-change carries no size at all,
    /// which is not a size of zero. The answer has to be a total that says it is a lower bound, and
    /// not the absence of a total.
    ///
    /// <para>The unknown has to reach every level above it, and stop at the branch that does not
    /// contain it: a sibling directory fully described is still fully described. The chain is what
    /// is asserted rather than the root's own flag, which says only that something below it is
    /// unknown.</para>
    /// </summary>
    [Fact]
    public void CarriesARecordWithNoEstablishedSizeUpItsWholeParentChain()
    {
        using var source = Tree()
            .AddFile(20, Nested, "known.tgz", allocated: 4096, logical: 4000)
            .AddFileWithDataInAnExtensionRecord(21, Nested, "fragmented.tgz", allocated: 4096, logical: 4096, extension: 22, ListMismatch.ItsOwnSequence)
            .AddFile(23, Sibling, "settings.json", allocated: 1024, logical: 1000)
            .Build();

        var tree = WholeVolume(source);

        Assert.True(tree.HasUnknownSizeBelow(At(tree, NestedPath + @"\fragmented.tgz")));
        Assert.True(tree.HasUnknownSizeBelow(At(tree, NestedPath)));
        Assert.True(tree.HasUnknownSizeBelow(At(tree, CachePath)));
        Assert.True(tree.HasUnknownSizeBelow(At(tree, ProfilePath)));

        Assert.False(tree.HasUnknownSizeBelow(At(tree, SiblingPath)));

        Assert.Equal(4000, tree.LengthOf(At(tree, NestedPath)));
        Assert.Equal(5000, tree.TotalLength);
    }

    /// <summary>
    /// A parent outside the table is ordinary on a live volume: a directory removed mid-read, or a
    /// table that grew after its size was measured. Such a record cannot be reached from the root,
    /// so it draws nothing — and keeping it would index an array by a number that is not in it.
    /// </summary>
    [Fact]
    public void DropsARecordWhoseParentIsNotInTheTable()
    {
        using var source = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4000)
            .AddFile(21, parent: 9000, "orphan.tgz", allocated: 8192, logical: 8000)
            .Build();

        var tree = WholeVolume(source);

        Assert.Equal(4000, tree.TotalLength);
        Assert.DoesNotContain("orphan.tgz", TreeNodes.Reachable(tree).Select(tree.NameOf));
    }

    /// <summary>
    /// The root is record 5 by the format, carries the volume's own path rather than the "." NTFS
    /// gives it, and is its own parent.
    ///
    /// <para>Forced rather than trusted, which is why the fixture blanks record 5: a table whose
    /// root did not parse would otherwise leave the root absent and every directory on the volume
    /// unreachable with it — a whole volume drawn as empty, from one record.</para>
    /// </summary>
    [Fact]
    public void RootsTheTreeAtRecordFiveEvenWhenThatRecordDidNotParse()
    {
        using var source = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4000)
            .AddUnused(MftRecord.RootRecordNumber)
            .Build();

        var tree = WholeVolume(source);

        Assert.Equal(Root, tree.NameOf(tree.RootNode));
        Assert.Equal(Root, tree.PathOf(tree.RootNode));
        Assert.Equal(tree.RootNode, tree.ParentOf(tree.RootNode));
        Assert.True(tree.IsDirectory(tree.RootNode));

        Assert.Equal(4000, tree.TotalLength);
        Assert.Equal(4000, tree.LengthOf(At(tree, CachePath + @"\a.tgz")));
    }

    /// <summary>
    /// A junction has no children in the table however much its path appears to hold, so a reader
    /// that did not mark it would draw a subtree with nothing in it and no explanation.
    /// </summary>
    [Fact]
    public void MarksAReparsePointAsALink()
    {
        using var source = Tree()
            .AddDirectoryLink(30, Profile, "linked-cache")
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4000)
            .Build();

        var tree = WholeVolume(source);

        var link = At(tree, ProfilePath + @"\linked-cache");
        Assert.True(tree.IsLink(link));
        Assert.True(tree.IsDirectory(link));
        Assert.False(tree.IsLink(At(tree, CachePath)));
        Assert.False(tree.IsLink(At(tree, CachePath + @"\a.tgz")));
    }

    /// <summary>
    /// The table states its own record count up front, which is what lets this route drive a real
    /// progress bar where the walk can only be indeterminate. The reports have to arrive while the
    /// pass runs and rise, or the bar is decoration.
    ///
    /// <para>A report counts the records dealt with, read or known from the bitmap to be free, so
    /// the 69,980 free records after the file count as soon as the pass knows to skip them.</para>
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReportsHowFarThroughTheTableItHasRead(bool withBitmap)
    {
        var fixture = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4000)
            .AddUnused(70_000);

        using var source = (withBitmap ? fixture : fixture.WithoutBitmap()).Build();

        var reports = new List<long>();

        MftExploreReader.Read(source, Root, [], TableTuning.Default, Counting(reports), TestContext.Current.CancellationToken);

        // One read at a time, so the count is exact. Without the bitmap, the report comes as the
        // 64th read of 1,024 records lands. With it, the free records after the file are counted
        // all at once as the plan runs out.
        Assert.Equal([0, withBitmap ? source.RecordCount : 65_536], reports);
    }

    /// <summary>
    /// A scan cancelled once the table has been read stops before the tree is built from it. Building
    /// a whole volume's tree takes a fraction of a second on millions of records, and a scan that has
    /// been cancelled has nobody waiting for it.
    ///
    /// <para>Cancelled by the last progress report, which the stream makes as the plan runs out, so
    /// every check the read itself makes has already passed and only the build is left to see it. The
    /// free records are there to reach a report at all: the stream reports once per 65,536 records.</para>
    /// </summary>
    [Fact]
    public void StopsBeforeBuildingTheTreeWhenCancelledOnceTheTableIsRead()
    {
        using var source = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4000)
            .AddUnused(70_000)
            .Build();

        using var cancel = new CancellationTokenSource();

        var cancelOnceRead = new CallbackProgress<ExploreProgress>(report =>
        {
            if (report.Done == source.RecordCount)
            {
                cancel.Cancel();
            }
        });

        Assert.ThrowsAny<OperationCanceledException>(
            () => MftExploreReader.Read(source, Root, [], TableTuning.Default, cancelOnceRead, cancel.Token));
        Assert.True(cancel.IsCancellationRequested);
    }

    /// <summary>
    /// The dates come out of <c>$STANDARD_INFORMATION</c>, which is the pass already being made —
    /// <c>docs/todo/after-the-scanner.md</c> item 4's whole argument for taking them from here
    /// rather than from a directory walk.
    ///
    /// <para>Two distinct instants, and the created one is the older, so a reader that took one
    /// field for the other would have to swap two different answers rather than agree with itself.
    /// The record also carries the two times NTFS keeps that must <em>not</em> be read — when the
    /// record last changed, and when the file was last read — at values nothing here asks for.</para>
    /// </summary>
    [Fact]
    public void ReadsBothTimestampsOutOfTheRecordItAlreadyParsed()
    {
        var made = new DateTime(2021, 4, 5, 9, 15, 0, DateTimeKind.Utc);
        var written = new DateTime(2024, 11, 30, 17, 45, 0, DateTimeKind.Utc);

        using var source = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096, made, written)
            .Build();

        var tree = WholeVolume(source);

        var file = At(tree, CachePath + @"\a.tgz");
        Assert.Equal(made, tree.CreatedOf(file).Utc);
        Assert.Equal(written, tree.ModifiedOf(file).Utc);
    }

    /// <summary>
    /// A record with no <c>$STANDARD_INFORMATION</c> is undated and otherwise entirely fine.
    ///
    /// <para>This is the trade the parser makes deliberately, and the opposite of what it does with
    /// a size it cannot read. A missing size makes a subtree's total wrong, so it travels upward as
    /// unknown; a missing date costs the record nothing else, so refusing it would take §5.5's fast
    /// path off a whole volume over a column. The name, the parent and the size are asserted here
    /// precisely because they are what would be lost by refusing.</para>
    /// </summary>
    [Fact]
    public void ARecordWithNoTimestampsIsUndatedRatherThanUnreadable()
    {
        using var source = Tree()
            .AddFileWithNoTimestamps(20, Cache, "undated.tgz", logical: 4096)
            .Build();

        var tree = WholeVolume(source);

        var file = At(tree, CachePath + @"\undated.tgz");
        Assert.False(tree.CreatedOf(file).IsKnown);
        Assert.False(tree.ModifiedOf(file).IsKnown);

        Assert.Equal(4096, tree.SizeOf(file));

        // And the volume is not reported as partly unreadable because of it, which is the failure
        // that would take the whole fast path off a real disk.
        Assert.False(tree.HasUnknownSizes);
    }

    /// A scan scoped to a folder is rooted at the record holding that folder, so the table answers
    /// for it in the one pass it already costs rather than the folder being walked.
    ///
    /// <para>Everything the tree says is then said about the folder: its total, the paths it
    /// rebuilds, and whether those totals are measurements. The clean table is asserted to leave
    /// <see cref="ExploreTree.HasUnknownSizes"/> false, so the lower-bound test below says something
    /// rather than repeating a flag every table raises.</para>
    /// </summary>
    [Fact]
    public void RootsTheTreeAtTheRecordHoldingTheFolderItWasPointedAt()
    {
        using var source = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4000)
            .AddFile(21, Nested, "sha512.tgz", allocated: 2048, logical: 1500)
            .AddFile(22, Sibling, "settings.json", allocated: 1024, logical: 1000)
            .Build();

        var read = MftExploreReader.Read(source, CachePath, CacheComponents, TableTuning.Default, progress: null, TestContext.Current.CancellationToken);
        var tree = read.Tree!;

        Assert.Equal(FallbackReason.None, read.Reason);
        Assert.Equal(CachePath, tree.RootPath);
        Assert.Equal(CachePath, tree.PathOf(tree.RootNode));
        Assert.Equal(1500, tree.LengthOf(At(tree, NestedPath + @"\sha512.tgz")));

        Assert.Equal(5500, tree.TotalLength);
        Assert.False(tree.HasUnknownSizes);
    }

    /// <summary>
    /// The negative half, and the half that matters. A scoped scan states a total for one folder, so
    /// anything above or beside that folder reaching the tree makes the number it reports wrong —
    /// silently, and in the direction that looks like a plausible measurement.
    ///
    /// <para>Asserted on every node the tree keeps, by its path: each is the folder or below it.
    /// </para>
    /// </summary>
    [Fact]
    public void KeepsAFolderRootedScanInsideThatFolder()
    {
        using var source = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4000)
            .AddFile(22, Sibling, "settings.json", allocated: 1024, logical: 1000)
            .Build();

        var tree = MftExploreReader.Read(source, CachePath, CacheComponents, TableTuning.Default, progress: null, TestContext.Current.CancellationToken).Tree!;

        // First, and bounded, for the reason the test above gives.
        Assert.Equal(TreeNodes.Reachable(tree).Count, tree.NodeCount);

        Assert.All(
            Enumerable.Range(0, tree.NodeCount),
            node => Assert.StartsWith(CachePath, tree.PathOf(node), StringComparison.Ordinal));
        Assert.DoesNotContain("settings.json", TreeNodes.Reachable(tree).Select(tree.NameOf));

        Assert.Equal(4000, tree.TotalLength);
        Assert.Equal(tree.RootNode, tree.ParentOf(tree.RootNode));
        Assert.DoesNotContain(tree.RootNode, tree.ChildrenOf(tree.RootNode).ToArray());
    }

    /// <summary>
    /// A folder reached through a junction has no record in the table whose subtree is its content:
    /// whatever the link stands for keeps its own place under its real parent. So the table can
    /// never root here, however the process is running, and the reader says so with
    /// <see cref="FallbackReason.None"/> — the caller must walk, and must not offer administrator
    /// rights that would change nothing.
    ///
    /// <para>Both positions are asserted. The link as the folder itself is the case a picker
    /// produces; the link part way down the path is the one that would slip through a check made
    /// only on the last component, and it is the same rule <see cref="MftVolumeIndex"/> applies at
    /// every level for the same reason.</para>
    /// </summary>
    [Fact]
    public void DeclinesToRootAtAFolderReachedThroughALink()
    {
        using var source = Tree()
            .AddDirectoryLink(30, Profile, "linked-cache")
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4000)
            .Build();

        var itself = MftExploreReader.Read(
            source, @"C:\Users\testuser\linked-cache", ["Users", "testuser", "linked-cache"],
            TableTuning.Default, progress: null, TestContext.Current.CancellationToken);

        Assert.Null(itself.Tree);
        Assert.Equal(FallbackReason.None, itself.Reason);

        var below = MftExploreReader.Read(
            source, @"C:\Users\testuser\linked-cache\_cacache",
            ["Users", "testuser", "linked-cache", "_cacache"],
            TableTuning.Default, progress: null, TestContext.Current.CancellationToken);

        Assert.Null(below.Tree);
        Assert.Equal(FallbackReason.None, below.Reason);
    }

    /// <summary>
    /// A folder the table read and does not describe is a route that was lost rather than one that
    /// never existed, so it is reported as such and the walk answers instead.
    ///
    /// <para>Two ways in: a component no record holds, and a component that turns out to be a file.
    /// Neither can be answered with a subtree, and neither may be answered with the nearest record
    /// that did resolve — a tree rooted one level up would draw a folder the user did not ask for
    /// and state its size as though they had.</para>
    /// </summary>
    [Fact]
    public void DeclinesToRootAtAFolderTheTableDoesNotDescribe()
    {
        using var source = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4000)
            .Build();

        var missing = MftExploreReader.Read(
            source, @"C:\Users\testuser\.pnpm-store", ["Users", "testuser", ".pnpm-store"],
            TableTuning.Default, progress: null, TestContext.Current.CancellationToken);

        Assert.Null(missing.Tree);
        Assert.Equal(FallbackReason.MasterFileTableIncomplete, missing.Reason);

        var file = MftExploreReader.Read(
            source, CachePath + @"\a.tgz", ["Users", "testuser", ".npm-cache", "a.tgz"],
            TableTuning.Default, progress: null, TestContext.Current.CancellationToken);

        Assert.Null(file.Tree);
        Assert.Equal(FallbackReason.MasterFileTableIncomplete, file.Reason);
    }

    /// <summary>
    /// Two siblings differing only in case are a real shape, and the folder the user picked is the
    /// one whose name matches exactly.
    ///
    /// <para>NTFS has held per-directory case sensitivity since Windows 10 1803 and WSL sets it on
    /// the trees it creates, so <c>Cache</c> and <c>cache</c> can sit side by side — the same shape
    /// <see cref="ExploreTree.ChildrenOf"/>'s comparer already breaks ties for. Taking the first
    /// case-insensitive match instead draws the wrong folder's contents, totals them, and labels
    /// the lot with the path the user chose. Nothing on screen would say otherwise.</para>
    ///
    /// <para>Asserted in both directions on one fixture, so neither half can pass vacuously: the
    /// exact match is preferred where one exists, and where none does the case-insensitive match
    /// still answers — which is what keeps a path typed in the wrong case working.</para>
    /// </summary>
    [Fact]
    public void PrefersTheChildWhoseNameMatchesExactly()
    {
        const uint UpperCache = 40;
        const uint LowerCache = 41;

        // The upper-case one is the lower record number, so a scan that takes the first match
        // ignoring case reaches it whichever name was asked for.
        using var source = Tree()
            .AddDirectory(UpperCache, Profile, "Cache")
            .AddDirectory(LowerCache, Profile, "cache")
            .AddFile(42, UpperCache, "upper.bin", allocated: 8192, logical: 8000)
            .AddFile(43, LowerCache, "lower.bin", allocated: 1024, logical: 1000)
            .Build();

        var lower = MftExploreReader.Read(
            source, @"C:\Users\testuser\cache", ["Users", "testuser", "cache"],
            TableTuning.Default, progress: null, TestContext.Current.CancellationToken).Tree!;

        Assert.Equal(1000, lower.TotalLength);

        var upper = MftExploreReader.Read(
            source, @"C:\Users\testuser\Cache", ["Users", "testuser", "Cache"],
            TableTuning.Default, progress: null, TestContext.Current.CancellationToken).Tree!;

        Assert.Equal(8000, upper.TotalLength);

        // No exact match, so the case-insensitive one still answers rather than the path failing.
        var neither = MftExploreReader.Read(
            source, @"C:\Users\testuser\CACHE", ["Users", "testuser", "CACHE"],
            TableTuning.Default, progress: null, TestContext.Current.CancellationToken).Tree!;

        Assert.Equal(8000, neither.TotalLength);
    }

    /// <summary>
    /// A record the pass could not place has no parent to attribute it to, so a scoped scan cannot
    /// rule out that it belonged to the folder being drawn — and its total has to say so.
    ///
    /// <para>The alternative is to declare the caveat only on the volume's own root, where a scoped
    /// scan never looks. That reports a folder's total as an exact measurement on the strength of a
    /// record the reader never read, which is the one thing a size picture must not do.</para>
    /// </summary>
    [Fact]
    public void SaysAFolderRootedTotalIsALowerBoundWhenARecordCouldNotBePlaced()
    {
        using var source = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4000)
            .AddFileWithItsNameInAnExtensionRecord(
                21, Cache, "linked.dll", allocated: 4096, logical: 3000, extension: 22, ListMismatch.OwnerNumber)
            .Build();

        var tree = MftExploreReader.Read(source, CachePath, CacheComponents, TableTuning.Default, progress: null, TestContext.Current.CancellationToken).Tree!;

        Assert.Equal(4000, tree.TotalLength);
        Assert.True(tree.HasUnknownSizes, "a folder's total was called exact after a record went unplaced");
    }

    /// <summary>
    /// #257: a cloud file held only online is its full length and occupies nothing here, so it adds
    /// what it occupies to its folder and keeps its length beside it. Drawn by length, a cloud
    /// library is the largest block on a drive it takes none of.
    /// </summary>
    [Fact]
    public void DrawsAFileHeldOnlyInTheCloudAtWhatItOccupiesHere()
    {
        using var source = Tree()
            .AddCloudFile(20, Cache, "film.mkv", logical: 200_000_000_000)
            .AddCloudFile(21, Cache, "partly.zip", logical: 9_000_000, onDisk: 65_536)
            .AddFile(22, Cache, "kept.tgz", allocated: 8192, logical: 8000)
            .Build();

        var tree = WholeVolume(source);
        var cache = At(tree, CachePath);
        var film = At(tree, CachePath + @"\film.mkv");

        Assert.Equal(0, tree.SizeOf(film));
        Assert.Equal(200_000_000_000, tree.LengthOf(film));
        Assert.Equal(65_536 + 8192, tree.SizeOf(cache));
        Assert.Equal(200_000_000_000 + 9_000_000 + 8000, tree.LengthOf(cache));
        Assert.Equal(65_536 + 8192, tree.TotalBytes);

        // One cause, the cloud, though the placeholder is sparse too: the walk sees only the one.
        Assert.Equal(FileStorage.CloudOnly, tree.StorageOf(film));
        Assert.Equal(FileStorage.Plain, tree.StorageOf(At(tree, CachePath + @"\kept.tgz")));
        Assert.Equal(FileStorage.CloudOnly, tree.StorageOf(cache));

        // A placeholder is content, never a link, whatever its reparse point.
        Assert.False(tree.IsLink(film));

        // Ordered by what it occupies, so the empty film is last rather than first.
        Assert.Equal(film, tree.ChildrenOf(cache)[^1]);
    }

    /// <summary>
    /// A compressed or sparse file states its length rounded up as allocated, and what it holds in a
    /// field of its own. That field is the one drawn.
    /// </summary>
    [Fact]
    public void DrawsACompressedOrSparseFileAtTheClustersItHolds()
    {
        using var source = Tree()
            .AddCompressedFile(20, Cache, "log.txt", logical: 2_097_152, onDisk: 131_072)
            .AddSparseFile(21, Cache, "disk.vhdx", logical: 2_097_152, onDisk: 0)
            .Build();

        var tree = WholeVolume(source);
        var log = At(tree, CachePath + @"\log.txt");
        var disk = At(tree, CachePath + @"\disk.vhdx");
        var cache = At(tree, CachePath);

        Assert.Equal(131_072, tree.SizeOf(log));
        Assert.Equal(FileStorage.Compressed, tree.StorageOf(log));
        Assert.Equal(0, tree.SizeOf(disk));
        Assert.Equal(FileStorage.Sparse, tree.StorageOf(disk));
        Assert.Equal(2 * 2_097_152, tree.LengthOf(cache));
        Assert.Equal(FileStorage.Compressed | FileStorage.Sparse, tree.StorageOf(cache));
    }

    /// <summary>
    /// CompactOS empties a file's own stream and keeps its content in a stream it hides from every
    /// listing. That stream is what the file occupies, so without it a compressed Windows folder is
    /// drawn as almost empty.
    /// </summary>
    [Fact]
    public void DrawsAFileCompactOsCompressedAtItsCompressedStream()
    {
        using var source = Tree()
            .AddOverlayCompressedFile(20, Cache, "setup.exe", allocated: 139_264, logical: 2_097_152)
            .Build();

        var tree = WholeVolume(source);
        var setup = At(tree, CachePath + @"\setup.exe");

        Assert.Equal(139_264, tree.SizeOf(setup));
        Assert.Equal(2_097_152, tree.LengthOf(setup));
        Assert.Equal(FileStorage.Compressed, tree.StorageOf(setup));
        Assert.False(tree.IsLink(setup));
        Assert.False(tree.HasUnknownSizes);
    }

    /// <summary>
    /// NTFS moves CompactOS's stream to an extension record once its runs outgrow the base record,
    /// and the attribute list names it there. Followed, it sizes the file. Caught mid-change, it
    /// leaves the size unknown, because the file's own stream holds nothing and drawing that would
    /// draw the file as empty.
    /// </summary>
    [Fact]
    public void FollowsCompactOsStreamIntoAnExtensionRecord()
    {
        using var followed = Tree()
            .AddOverlayCompressedFileWithItsStreamInAnExtensionRecord(
                20, Cache, "setup.exe", logical: 2_097_152, compressed: 139_264, extension: 21)
            .Build();

        var tree = WholeVolume(followed);
        var setup = At(tree, CachePath + @"\setup.exe");

        Assert.Equal(139_264, tree.SizeOf(setup));
        Assert.Equal(FileStorage.Compressed, tree.StorageOf(setup));
        Assert.False(tree.HasUnknownSizes);

        using var changing = Tree()
            .AddOverlayCompressedFileWithItsStreamInAnExtensionRecord(
                20, Cache, "setup.exe", logical: 2_097_152, compressed: 139_264, extension: 21,
                ListMismatch.ItsOwnSequence)
            .Build();

        var changed = WholeVolume(changing);
        Assert.True(changed.HasUnknownSizeBelow(At(changed, CachePath + @"\setup.exe")));
    }

    /// <summary>
    /// A list that cannot be read could have hidden another of a file's names in any folder, so the
    /// file cannot be placed, whatever its own record holds: its stream and reparse point, as the
    /// cloud file's does, or CompactOS's, as the other's does. Neither is drawn, and the tree says
    /// its totals are lower bounds.
    /// </summary>
    [Fact]
    public void DrawsNoFileWhoseListCannotBeReadAndSaysTheTreeIsShort()
    {
        using var source = Tree()
            .AddFile(22, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddReparsePointFileWithAMalformedAttributeList(20, Cache, "synced.docx", 8192, MftRecordBytes.CloudFilesTag)
            .AddReparsePointFileWithAMalformedAttributeList(21, Cache, "setup.exe", 0, MftRecordBytes.WindowsOverlayFilterTag)
            .Build();

        var tree = WholeVolume(source);
        var cache = At(tree, CachePath);

        Assert.Equal(["a.tgz", "content-v2"], tree.ChildrenOf(cache).ToArray().Select(child => tree.NameOf(child)).Order(StringComparer.Ordinal));
        Assert.True(tree.HasUnknownSizeBelow(tree.RootNode));
    }

    /// <summary>
    /// #486: the parse threads share one pool of names with no lock around it, so a table read on
    /// four threads draws exactly the tree one thread draws. Every folder holds names every other
    /// folder holds too, so the threads meet the same names at once, and each read keeps every
    /// distinct name once: a name numbered twice would show here as a name kept twice.
    /// </summary>
    [Fact]
    public void DrawsTheSameTreeOnFourParseThreadsAsOnOne()
    {
        const int Folders = 40;
        const int FilesPerFolder = 50;

        var fixture = new MftFixture();
        var record = MftRecord.ReservedRecordCount;

        for (var folder = 0; folder < Folders; folder++)
        {
            var folderRecord = record++;
            fixture.AddDirectory(folderRecord, MftRecord.RootRecordNumber, $"package-{folder}");

            for (var file = 0; file < FilesPerFolder; file++)
            {
                // Half the names repeat in every folder, as index.js and package.json do on a disk,
                // and half are met once.
                var name = file % 2 == 0 ? $"shared-{file}.js" : $"only-{folder}-{file}.js";
                fixture.AddFile(record++, folderRecord, name, allocated: 4096 * (file + 1), logical: 4000 * (file + 1));
            }
        }

        using var source = fixture.Build();

        // Four records a read and eight reads in flight, so the four threads parse side by side.
        var oneThread = MftExploreReader.Read(source, Root, [], new TableTuning(4 * 1024, 8, 1, 1), progress: null, TestContext.Current.CancellationToken).Tree!;
        var fourThreads = MftExploreReader.Read(source, Root, [], new TableTuning(4 * 1024, 8, 4, 1), progress: null, TestContext.Current.CancellationToken).Tree!;

        Assert.Equal(TreeNodes.Drawn(oneThread), TreeNodes.Drawn(fourThreads));
        Assert.Equal(oneThread.NamesHeld, fourThreads.NamesHeld);

        // The empty name, the root's, each folder's, the shared names once, and the rest once each.
        // The root record's own name, which its node does not use because it carries the root's
        // path instead, is one more: a tree of the whole volume keeps the reader's pool (#552).
        Assert.Equal(3 + Folders + FilesPerFolder / 2 + Folders * FilesPerFolder / 2, fourThreads.NamesHeld);
    }

    /// <summary>
    /// The whole volume: no components below the root, so there is nothing to resolve and a tree
    /// always comes back. The folder-rooted reads above ask for their own outcome, because what
    /// they can produce instead is the point of them.
    /// </summary>
    private static ExploreTree WholeVolume(IMftSource source) =>
        MftExploreReader.Read(source, Root, [], TableTuning.Default, progress: null, default).Tree!;

    private static int At(ExploreTree tree, string path) => TreeNodes.At(tree, path);

    private static CallbackProgress<ExploreProgress> Counting(List<long> done) => new(report => done.Add(report.Done));

}
