using Deguffer.Core.Safety;
using Deguffer.Core.Scanning.Mft;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// §5.5's fast path, measured against a tree whose sizes are known by construction.
///
/// The failure mode this guards is not a crash. An MFT reader that misparses reports a plausible
/// number, and a plausible wrong number in a disk cleaner is how a user is told a 4 GB cache is
/// empty — or that an empty one is worth clearing.
/// </summary>
public class MftVolumeIndexTests
{
    // A synthetic profile tree. Paths are invented rather than copied from a real machine.
    private const uint Users = 6;
    private const uint Profile = 7;
    private const uint Cache = 8;
    private const uint Nested = 9;
    private const uint Sibling = 10;

    private static MftFixture Tree(int bytesPerRecord = MftRecordBytes.BytesPerRecord) => new MftFixture(bytesPerRecord)
        .AddDirectory(Users, MftRecord.RootRecordNumber, "Users")
        .AddDirectory(Profile, Users, "testuser")
        .AddDirectory(Cache, Profile, ".npm-cache")
        .AddDirectory(Nested, Cache, "content-v2")
        .AddDirectory(Sibling, Profile, ".config");

    private static MftVolumeIndex Build(MftFixture fixture)
    {
        using var source = fixture.Build();

        Assert.True(MftVolumeIndexBuilder.TryBuild(source, TableTuning.Default, out var index));
        return index;
    }

    /// <summary>
    /// A partial index is worse than none. It still answers every query, and answers some of them
    /// short — a 4 GB cache reported as 200 MB, with nothing to distinguish that from the truth.
    /// Refusing costs a slow scan; accepting costs a wrong number that decides a deletion.
    /// </summary>
    [Fact]
    public void RefusesToBuildAnIndexFromATableItCouldNotFullyRead()
    {
        using var source = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddFile(21, Cache, "unreachable.tgz", allocated: 4_000_000_000, logical: 4_000_000_000)
            .UnreadableFrom(21)
            .Build();

        Assert.False(MftVolumeIndexBuilder.TryBuild(source, TableTuning.Default, out _, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// NTFS reserves the first sixteen records for the volume's own metadata, and 12 to 15 are
    /// marked in use while carrying no <c>$FILE_NAME</c> and no <c>$ATTRIBUTE_LIST</c> — the exact
    /// shape the parser calls unreadable, on the stated grounds that no healthy volume produces it.
    /// Every NTFS volume produces four of them.
    ///
    /// <para>Measured on a real volume before this test was written: reading C: elevated logged
    /// "UNREADABLE record 12", then 13, 14 and 15, and nothing else in 3,038,208 records. The
    /// builder abandoned the volume at the first, so §5.5's fast path never once engaged — every
    /// path, on an elevated run, fell back to the walk elevation exists to avoid. With those four
    /// skipped the index built and measured correctly.</para>
    ///
    /// <para>The fixture had records 0 to 4 zero-filled, which the parser reads as "not in use" and
    /// skips. That is why a suite full of MFT tests stayed green over a fast path that could not
    /// work: the fake modelled an idealised volume rather than the one NTFS writes.</para>
    /// </summary>
    [Fact]
    public void BuildsAnIndexOverTheReservedRecordsEveryNtfsVolumeCarries()
    {
        using var source = Tree()
            .AddRecordWithNoIdentityAtAll(12)
            .AddRecordWithNoIdentityAtAll(13)
            .AddRecordWithNoIdentityAtAll(14)
            .AddRecordWithNoIdentityAtAll(15)
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .Build();

        Assert.True(
            MftVolumeIndexBuilder.TryBuild(source, TableTuning.Default, out var index, TestContext.Current.CancellationToken),
            "The reserved records NTFS writes on every volume took the whole index with them.");

        Assert.Equal(4096, index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value.Allocated);
    }

    /// <summary>
    /// The same shape outside records 12 to 15 is still corruption, and still takes the volume. A
    /// record in use claiming no identity and pointing nowhere else for one is what a torn write
    /// looks like, and totalling around it would report a directory short with nothing to show it.
    ///
    /// <para>Both ends of the bound are pinned, and each pins a different mistake. Record 16 is the
    /// first record outside the reserved range, so it discriminates <c>&lt;</c> from <c>&lt;=</c>;
    /// without it an off-by-one would leak one real record through and nothing would notice. Record
    /// 11 is the last of the <em>named</em> metadata files — <c>$Extend</c> — and it discriminates
    /// the both-ended bound from a bare "anything below 16", which would silently skip a torn
    /// <c>$MFT</c> or <c>$LogFile</c> and answer short for the volume root.</para>
    /// </summary>
    [Theory]
    [InlineData(11)]
    [InlineData(16)]
    [InlineData(20)]
    public void StillRefusesANamelessRecordOutsideTheUnnamedReservedRange(uint record)
    {
        using var source = Tree()
            .AddRecordWithNoIdentityAtAll(record)
            .Build();

        Assert.False(MftVolumeIndexBuilder.TryBuild(source, TableTuning.Default, out _, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void TotalsAFileTreeItHasNotWalked()
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4000)
            .AddFile(21, Cache, "b.tgz", allocated: 8192, logical: 8100)
            .AddFile(22, Nested, "deep.tgz", allocated: 2048, logical: 1500));

        var size = index.TryMeasure(["Users", "testuser", ".npm-cache"]);

        Assert.NotNull(size);
        Assert.Equal(4096 + 8192 + 2048, size!.Value.Allocated);
        Assert.Equal(4000 + 8100 + 1500, size.Value.Logical);
        Assert.False(size.Value.IsApproximate);
    }

    /// <summary>
    /// §5.6 in the scanner: asserting the target totalled correctly is half a test. A subtree walk
    /// that escapes upward through the parent links would still produce the right number for the
    /// target and quietly include everything beside it.
    /// </summary>
    [Fact]
    public void ExcludesSiblingsOfTheMeasuredDirectory()
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "counted.tgz", allocated: 4096, logical: 4096)
            .AddFile(21, Sibling, "untouched.json", allocated: 999_999, logical: 999_999));

        var cache = index.TryMeasure(["Users", "testuser", ".npm-cache"]);
        var sibling = index.TryMeasure(["Users", "testuser", ".config"]);

        Assert.Equal(4096, cache!.Value.Allocated);
        Assert.Equal(999_999, sibling!.Value.Allocated);
    }

    /// <summary>
    /// The compressed and sparse case — the reason <see cref="Deguffer.Core.Scanning.ScanSize"/>
    /// carries two numbers rather than one. Only the table can tell them apart: a walk over
    /// <c>FileInfo.Length</c> sees the logical figure alone.
    ///
    /// <para>The reported figure is the logical one, and this test says so deliberately rather than
    /// leaving it to be inferred. Allocated is the better answer to "what does the volume give
    /// back" and is not the one shown, because nothing that deletes can produce it and the table
    /// cannot produce it often enough — see <see cref="Deguffer.Core.Scanning.ScanSize.Reclaimable"/>
    /// for the three measurements behind that. The two numbers still have to arrive separately, or
    /// nothing downstream could ever tell them apart again.</para>
    /// </summary>
    [Fact]
    public void ReportsAllocatedAndLogicalSeparatelyForCompressedFiles()
    {
        var index = Build(Tree().AddFile(20, Cache, "compressed.bin", allocated: 2_000_000, logical: 10_000_000));

        var size = index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value;

        Assert.Equal(2_000_000, size.Allocated);
        Assert.Equal(10_000_000, size.Logical);
        Assert.Equal(10_000_000, size.Reclaimable);
    }

    /// <summary>
    /// A file small enough to live in its own MFT record occupies no clusters, so deleting it frees
    /// none. The table is the only thing that can see that, which is why it is asserted here.
    ///
    /// <para>The reported figure is the length regardless — see
    /// <see cref="Deguffer.Core.Scanning.ScanSize.Reclaimable"/>. Showing the zero instead was
    /// measured to make seven real Recycle Bins unselectable on an elevated run, which is a worse
    /// error than overstating a compressed tree.</para>
    /// </summary>
    [Fact]
    public void CountsResidentFilesAsOccupyingNoClusters()
    {
        var index = Build(Tree().AddResidentFile(20, Cache, "tiny.json", length: 300));

        var size = index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value;

        Assert.Equal(0, size.Allocated);
        Assert.Equal(300, size.Logical);
    }

    /// <summary>
    /// The file's size is not in its base record, so the table follows the record's
    /// <c>$ATTRIBUTE_LIST</c> to the extension record that holds it. On a real volume this was the
    /// whole of why the fast path declined: every one of 400 sampled records the index refused was
    /// this shape, and the subtrees they sat in held about half the bytes measured.
    /// </summary>
    [Fact]
    public void TotalsASubtreeHoldingAFileWhoseDataMovedToAnExtensionRecord()
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddFileWithDataInAnExtensionRecord(21, Cache, "fragmented.tgz", allocated: 8_388_608, logical: 8_000_000, extension: 22));

        var size = index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value;

        Assert.Equal(4096 + 8_388_608, size.Allocated);
        Assert.Equal(4096 + 8_000_000, size.Logical);
    }

    /// <summary>
    /// A list grown too large for its record is kept in clusters outside the table, which no record
    /// read can reach. The size it leads to must arrive all the same.
    /// </summary>
    [Fact]
    public void FollowsAnAttributeListKeptOutsideTheTable()
    {
        var index = Build(Tree()
            .AddFileWithANonResidentAttributeList(
                21, Cache, "fragmented.tgz", allocated: 8_388_608, logical: 8_000_000, extension: 22, listCluster: 70_000));

        Assert.Equal(8_000_000, index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value.Logical);
    }

    /// <summary>
    /// A sparse run in a list has no place on the disk, so the entries it should hold are not there
    /// to be read, and a list missing them cannot say where the size went, or whether the file has
    /// another name in some other folder. A file with a name that may be lost cannot be placed, so
    /// the index is refused.
    /// </summary>
    [Fact]
    public void RefusesToBuildAnIndexWhenAFilesAttributeListIsSparse()
    {
        using var source = Tree()
            .AddFileWithASparseAttributeList(21, Cache, "fragmented.tgz", allocated: 8_388_608, logical: 8_000_000, extension: 22)
            .Build();

        Assert.False(MftVolumeIndexBuilder.TryBuild(source, TableTuning.Default, out _, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// A stream fragmented across several extension records states its sizes only in the piece
    /// starting at cluster 0. Here that piece is in the later record, and the earlier one holds a
    /// continuation whose size fields are zero, so a reader that took sizes from the first piece it
    /// met would report a large file as empty.
    /// </summary>
    [Fact]
    public void TakesTheSizesFromThePieceStartingAtClusterZero()
    {
        var index = Build(Tree()
            .AddFileWithDataSplitAcrossExtensionRecords(
                21, Cache, "fragmented.tgz", allocated: 8_388_608, logical: 8_000_000, continuation: 22, start: 23));

        var size = index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value;

        Assert.Equal(8_388_608, size.Allocated);
        Assert.Equal(8_000_000, size.Logical);
    }

    /// <summary>
    /// An extension record that no longer matches its owner's list is a file caught mid-change on a
    /// live volume. Its sizes may belong to something else entirely, so the subtree is not totalled.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryExtensionRecordMismatch))]
    public void RefusesToTotalASubtreeWhoseExtensionRecordChangedMidRead(ListMismatch mismatch)
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddFileWithDataInAnExtensionRecord(21, Cache, "fragmented.tgz", allocated: 4096, logical: 4096, extension: 22, mismatch));

        Assert.Null(index.TryMeasure(["Users", "testuser", ".npm-cache"]));
    }

    /// <summary>
    /// A long-named file keeps its Win32 name and its 8.3 alias in its own record, and only its size
    /// in an extension record. When that record is caught mid-change, the size is what was lost: the
    /// file still has its place, its subtree declines, and the rest of the volume is still indexed.
    /// Treating the lost size as a lost name would give the whole volume up over one growing file.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryExtensionRecordMismatch))]
    public void LosesOnlyTheSizeOfALongNamedFileWhoseExtensionRecordChangedMidRead(ListMismatch mismatch)
    {
        var index = Build(Tree()
            .AddFileWithDataInAnExtensionRecord(
                21, Cache, "fragmented-archive.tgz", allocated: 4096, logical: 4096, extension: 22, mismatch, alias: "FRAGME~1.TGZ")
            .AddFile(23, Sibling, "settings.json", allocated: 1024, logical: 1000));

        Assert.Null(index.TryMeasure(["Users", "testuser", ".npm-cache"]));
        Assert.Equal(1000, index.TryMeasure(["Users", "testuser", ".config"])!.Value.Logical);
    }

    /// <summary>
    /// The same file whose list names its own record as it was is a list from another moment, and
    /// what it says about the names cannot be trusted either. Its Win32 name could have been
    /// displaced, so the file cannot be placed and the index is refused.
    /// </summary>
    [Fact]
    public void RefusesToPlaceALongNamedFileWhoseListIsFromAnotherMoment()
    {
        using var source = Tree()
            .AddFileWithDataInAnExtensionRecord(
                21, Cache, "fragmented-archive.tgz", allocated: 4096, logical: 4096, extension: 22,
                ListMismatch.ListNamesItsOwnRecordAsItWas, alias: "FRAGME~1.TGZ")
            .Build();

        Assert.False(MftVolumeIndexBuilder.TryBuild(source, TableTuning.Default, out _, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// A list that cannot be read in full may have lost the very entry naming where the size went,
    /// or one naming another of the file's links, so it is not read as a shorter list. The file
    /// cannot be placed, and the index is refused.
    /// </summary>
    [Fact]
    public void RefusesToBuildAnIndexWhenAFilesAttributeListIsMalformed()
    {
        using var source = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddFileWithAMalformedAttributeList(21, Cache, "fragmented.tgz")
            .Build();

        Assert.False(MftVolumeIndexBuilder.TryBuild(source, TableTuning.Default, out _, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Only the first extent of a split <c>$DATA</c> carries the sizes. A base record holding a
    /// later one has zeroes in those fields, and reading them as a size turns a large file into an
    /// empty one.
    /// </summary>
    [Fact]
    public void RefusesToTotalASubtreeHoldingAFileDescribingOnlyALaterExtent()
    {
        var index = Build(Tree().AddFileDescribingOnlyALaterExtent(20, Cache, "split.tgz"));

        Assert.Null(index.TryMeasure(["Users", "testuser", ".npm-cache"]));
    }

    [Fact]
    public void RefusesToTotalASubtreeHoldingAFileWithATruncatedDataHeader()
    {
        var index = Build(Tree().AddFileWithATruncatedDataHeader(20, Cache, "corrupt.tgz"));

        Assert.Null(index.TryMeasure(["Users", "testuser", ".npm-cache"]));
    }

    /// <summary>
    /// The refusal has to be local, or one unreadable record anywhere on the volume would send
    /// every path to the walk and the fast path would exist in name only.
    /// </summary>
    [Fact]
    public void StillTotalsSubtreesThatDoNotHoldTheUnestablishedFile()
    {
        var index = Build(Tree()
            .AddFileWithDataInAnExtensionRecord(20, Cache, "fragmented.tgz", allocated: 4096, logical: 4096, extension: 22, ListMismatch.ItsOwnSequence)
            .AddFile(21, Sibling, "settings.json", allocated: 1024, logical: 1000));

        Assert.Null(index.TryMeasure(["Users", "testuser", ".npm-cache"]));
        Assert.Equal(1024, index.TryMeasure(["Users", "testuser", ".config"])!.Value.Allocated);
    }

    /// <summary>
    /// The other direction, and the one that decides whether the fast path is usable at all: a file
    /// that genuinely occupies nothing must total as zero. A symbolic link carries no unnamed
    /// <c>$DATA</c>, and treating "none" as "unknown" would refuse a total for every tree holding
    /// one.
    /// </summary>
    [Fact]
    public void CountsAFileWithNoDataStreamAsOccupyingNothing()
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddFileWithNoDataStream(21, Cache, "link"));

        Assert.Equal(4096, index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value.Allocated);
    }

    /// <summary>
    /// A directory's own <c>$DATA</c> is never counted, so a directory keeping its attributes
    /// elsewhere costs nothing to skip. Refusing there would take out every large directory on the
    /// volume, which is exactly where NTFS puts an attribute list.
    /// </summary>
    [Fact]
    public void StillTotalsADirectoryWhoseOwnAttributesMovedToAnExtensionRecord()
    {
        var index = Build(Tree()
            .AddDirectoryWithAttributesInAnExtensionRecord(30, Cache, "many-entries", extension: 31)
            .AddFile(20, 30, "a.tgz", allocated: 4096, logical: 4096));

        Assert.Equal(4096, index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value.Allocated);
    }

    /// <summary>
    /// A base record whose name moved into an extension record is placed by that name, and counted.
    /// NTFS does this once a file has enough hard links to overflow its own record, and a system
    /// volume is full of them. Skipping one left the directory holding it short, with nothing to
    /// say so.
    /// </summary>
    [Fact]
    public void CountsAFileWhoseNameLivesInAnExtensionRecord()
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddFileWithItsNameInAnExtensionRecord(21, Cache, "linked.dll", allocated: 8192, logical: 8000, extension: 22));

        Assert.Equal(4096 + 8192, index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value.Allocated);
    }

    /// <summary>
    /// A name found in an extension record is ranked exactly as one in the base record. Here the
    /// base record keeps only the 8.3 alias, under another directory, and the Win32 name in the
    /// extension record outranks it, so the file is counted where its Win32 name puts it and only
    /// there.
    /// </summary>
    [Fact]
    public void PlacesAFileByItsBestNameWhereverThatNameIsKept()
    {
        var index = Build(Tree()
            .AddFileWithItsBetterNameInAnExtensionRecord(
                21, aliasParent: Sibling, "LINKED~1.DLL", parent: Cache, "linked.dll", logical: 5000, extension: 22));

        Assert.Equal(5000, index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value.Logical);
        Assert.Equal(0, index.TryMeasure(["Users", "testuser", ".config"])!.Value.Logical);
    }

    /// <summary>
    /// A file whose name is in an extension record caught mid-change cannot be placed, and it could
    /// belong to any directory on the volume. Skipping it would let every one of them total short
    /// with nothing to say so, so the index is refused rather than built around it.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryMismatch))]
    public void RefusesToBuildAnIndexWhenAFilesNameIsInAnExtensionRecordThatChangedMidRead(ListMismatch mismatch)
    {
        using var source = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddFileWithItsNameInAnExtensionRecord(21, Cache, "linked.dll", allocated: 8192, logical: 8000, extension: 22, mismatch)
            .Build();

        Assert.False(MftVolumeIndexBuilder.TryBuild(source, TableTuning.Default, out _, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The base record still holds a name here, its 8.3 alias. The Win32 name the list points to
    /// could not be established, and it would have put the file in another directory, so placing
    /// the file by its alias is a guess at where it belongs. The index is refused as for a file
    /// with no name at all.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryMismatch))]
    public void RefusesToPlaceAFileByItsAliasWhenItsBetterNameCannotBeEstablished(ListMismatch mismatch)
    {
        using var source = Tree()
            .AddFileWithItsBetterNameInAnExtensionRecord(
                21, aliasParent: Sibling, "LINKED~1.DLL", parent: Cache, "linked.dll", logical: 5000, extension: 22, mismatch)
            .Build();

        Assert.False(MftVolumeIndexBuilder.TryBuild(source, TableTuning.Default, out _, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// #171: a file's other name, kept in an extension record, is another link, so the file is
    /// counted in each folder that names it, as the walk lists it in each.
    /// </summary>
    [Fact]
    public void CountsAFileUnderAnotherNameKeptInAnExtensionRecord()
    {
        var index = Build(Tree()
            .AddHardLinkedFileWithItsOtherNameInAnExtensionRecord(
                21, Cache, "linked.dll", otherParent: Sibling, "linked.dll", logical: 5000, extension: 22));

        Assert.Equal(5000, index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value.Logical);
        Assert.Equal(5000, index.TryMeasure(["Users", "testuser", ".config"])!.Value.Logical);
        Assert.Equal(10_000, index.TryMeasure(["Users", "testuser"])!.Value.Logical);
    }

    /// <summary>
    /// A file whose names fill its own record and an extension record keeps every link of each,
    /// not only the best: both records outlive the buffers they were read into before the file is
    /// finished, so each link is copied out of its record while that record is still in hand.
    /// </summary>
    [Fact]
    public void CountsAFileUnderEveryNameOfEachRecordItsNamesFill()
    {
        var index = Build(Tree()
            .AddHardLinkedFileWithTwoNamesInEachRecord(
                21,
                ownNames: ((Cache, "a.dll"), (Sibling, "a.dll")),
                otherNames: ((Cache, "b.dll"), (Sibling, "b.dll")),
                logical: 5000,
                extension: 22));

        Assert.Equal(10_000, index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value.Logical);
        Assert.Equal(10_000, index.TryMeasure(["Users", "testuser", ".config"])!.Value.Logical);
        Assert.Equal(20_000, index.TryMeasure(["Users", "testuser"])!.Value.Logical);
    }

    /// <summary>
    /// Where the name a file is placed by is in a folder outside the table, the name that stands in
    /// for it is judged a store by itself, as the walk judges each name it lists. Judged by the lost
    /// name instead, a store would be counted, and its path would not be protected.
    /// </summary>
    [Fact]
    public void JudgesTheNameStandingInForOneOutsideTheTableAsAStoreByItself()
    {
        var index = Build(Tree()
            .AddHardLinkedFile(21, [(5_000, "data.bin"), (Sibling, "outlook.pst")], allocated: 4096, logical: 4000));

        var config = index.TryMeasure(["Users", "testuser", ".config"], MinimumAge.Off, out _, out var stores);

        Assert.Equal(0, config!.Value.Logical);
        Assert.Equal(["Users", "testuser", ".config", "outlook.pst"], Assert.Single(stores));
    }

    /// <summary>
    /// Where that extension record, or the list naming it, cannot be established, one of the file's
    /// names is lost, and the folder it would count in could be any on the volume. The index is
    /// refused, as for a file whose only name is lost.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryMismatch))]
    public void RefusesToBuildAnIndexWhenAFilesOtherNameCannotBeEstablished(ListMismatch mismatch)
    {
        using var source = Tree()
            .AddHardLinkedFileWithItsOtherNameInAnExtensionRecord(
                21, Cache, "linked.dll", otherParent: Sibling, "linked.dll", logical: 5000, extension: 22, mismatch)
            .Build();

        Assert.False(MftVolumeIndexBuilder.TryBuild(source, TableTuning.Default, out _, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// A list that names the file's own record as it was before that record was reused is a list
    /// from another moment, and any record it named could have held another of the file's links. So
    /// a file whose own record holds a name in the best namespace still cannot be placed by it alone.
    /// </summary>
    [Fact]
    public void RefusesToBuildAnIndexWhenAFilesListIsFromAnotherMoment()
    {
        using var source = Tree()
            .AddFileWithDataInAnExtensionRecord(
                21, Cache, "fragmented.tgz", allocated: 4096, logical: 4096, extension: 22, ListMismatch.ListNamesItsOwnRecordAsItWas)
            .Build();

        Assert.False(MftVolumeIndexBuilder.TryBuild(source, TableTuning.Default, out _, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// #171: a file with names in two folders, and a second name in one of them, is counted once for
    /// each name: twice in the folder holding two, once in the other, and three times above both.
    /// That is what the walk lists, and what the removal takes and counts.
    /// </summary>
    [Fact]
    public void CountsAFileOnceForEachOfItsNames()
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 1024, logical: 1000)
            .AddHardLinkedFile(21, [(Cache, "a.dll"), (Sibling, "a.dll"), (Cache, "b.dll")], allocated: 4096, logical: 4000));

        var cache = index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value;

        Assert.Equal(1000 + 4000 + 4000, cache.Logical);
        Assert.Equal(1024 + 4096 + 4096, cache.Allocated);

        // a.tgz, both names of the linked file, content-v2 and the folder itself.
        Assert.Equal(5, cache.Entries);

        Assert.Equal(4000, index.TryMeasure(["Users", "testuser", ".config"])!.Value.Logical);
        Assert.Equal(1000 + (3 * 4000), index.TryMeasure(["Users", "testuser"])!.Value.Logical);
    }

    /// <summary>
    /// A file whose first name is in a folder outside the table, removed while the table was read,
    /// is still counted under the name that is in it.
    /// </summary>
    [Fact]
    public void CountsAFileUnderItsOtherNameWhereItsFirstIsOutsideTheTable()
    {
        var index = Build(Tree()
            .AddHardLinkedFile(21, [(5_000, "a.dll"), (Sibling, "a.dll")], allocated: 4096, logical: 4000));

        Assert.Equal(4000, index.TryMeasure(["Users", "testuser", ".config"])!.Value.Logical);
        Assert.Equal(4000, index.TryMeasure(["Users", "testuser"])!.Value.Logical);
    }

    /// <summary>
    /// A mail store with a name in two folders is named by the path of its name inside the folder
    /// measured, because the plan protects it by that path. Each name of a file is judged a store by
    /// itself, as the walk judges each name it lists, so a store's other name that is not a store's
    /// is counted.
    /// </summary>
    [Fact]
    public void NamesAMailStoreByItsNameInsideTheFolderMeasured()
    {
        var index = Build(Tree()
            .AddHardLinkedFile(21, [(Cache, "archive.pst"), (Sibling, "archive.pst")], allocated: 4096, logical: 4000)
            .AddHardLinkedFile(22, [(Cache, "data.bin"), (Sibling, "outlook.ost")], allocated: 2048, logical: 2000));

        var cache = index.TryMeasure(["Users", "testuser", ".npm-cache"], MinimumAge.Off, out _, out var cacheStores);
        var config = index.TryMeasure(["Users", "testuser", ".config"], MinimumAge.Off, out _, out var configStores);

        Assert.Equal(2000, cache!.Value.Logical);
        Assert.Equal(["Users", "testuser", ".npm-cache", "archive.pst"], Assert.Single(cacheStores));

        Assert.Equal(0, config!.Value.Logical);
        Assert.Equal(
            [["Users", "testuser", ".config", "archive.pst"], ["Users", "testuser", ".config", "outlook.ost"]],
            configStores.OrderBy(store => store[^1], StringComparer.Ordinal));
    }

    /// <summary>
    /// A junction's reparse point found in its extension record makes it a link: it holds nothing
    /// here, its folder still totals, and a question about the link itself goes to the walk.
    /// </summary>
    [Fact]
    public void TreatsADirectoryAsALinkWhenItsReparsePointIsInAnExtensionRecord()
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddDirectoryLinkWithItsReparsePointInAnExtensionRecord(30, Cache, "moved", extension: 31));

        Assert.Equal(4096, index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value.Logical);
        Assert.Null(index.TryMeasure(["Users", "testuser", ".npm-cache", "moved"]));
    }

    /// <summary>
    /// Where that extension record cannot be established, nothing says whether the directory is a
    /// link. Read as an ordinary directory it would have no children and total nothing, and a
    /// cache moved to another drive behind a junction would be reported empty — so the answer is
    /// unknown, for it and for the folder holding it.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryMismatch))]
    public void RefusesToTotalADirectoryWhoseReparsePointCannotBeEstablished(ListMismatch mismatch)
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddDirectoryLinkWithItsReparsePointInAnExtensionRecord(30, Cache, "moved", extension: 31, mismatch)
            .AddFile(23, Sibling, "settings.json", allocated: 1024, logical: 1000));

        Assert.Null(index.TryMeasure(["Users", "testuser", ".npm-cache", "moved"]));
        Assert.Null(index.TryMeasure(["Users", "testuser", ".npm-cache"]));
        Assert.Equal(1000, index.TryMeasure(["Users", "testuser", ".config"])!.Value.Logical);
    }

    /// <summary>
    /// An extension record refused for lacking what it was read for counts for nothing, whatever
    /// else it holds. Here it holds a better-ranked name in the volume root and a link's reparse
    /// point: believed, they would move the file out of its cache and make it a link that occupies
    /// nothing, and the cache would total short with nothing to say so.
    /// </summary>
    [Fact]
    public void BelievesNothingFromAnExtensionRecordItRefused()
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddLongNamedFileWhoseSizeRecordHoldsSomethingElse(21, Cache, "fragmented-archive.tgz", "FRAGME~1.TGZ", extension: 22));

        Assert.Null(index.TryMeasure(["Users", "testuser", ".npm-cache"]));
    }

    /// <summary>
    /// A junction whose own record holds its reparse point is a link however unreadable its list
    /// is, so its folder still totals and only a question about the link itself goes to the walk.
    /// </summary>
    [Fact]
    public void KeepsALinkItsOwnRecordProvesWhenItsListCannotBeRead()
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddDirectoryLinkWithAMalformedAttributeList(30, Cache, "moved"));

        Assert.Equal(4096, index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value.Logical);
        Assert.Null(index.TryMeasure(["Users", "testuser", ".npm-cache", "moved"]));
    }

    public static TheoryData<ListMismatch> EveryMismatch() => [.. Enum.GetValues<ListMismatch>()];

    /// <summary>Every way the extension record itself can be stale, as opposed to the list naming it.</summary>
    public static TheoryData<ListMismatch> EveryExtensionRecordMismatch() =>
        [.. Enum.GetValues<ListMismatch>().Where(m => m != ListMismatch.ListNamesItsOwnRecordAsItWas)];

    /// <summary>
    /// The same record without an attribute list is a different thing: in use, holding data,
    /// claiming no identity and pointing nowhere else for one. Nothing can place it, so the index
    /// is refused rather than built around it.
    /// </summary>
    [Fact]
    public void RefusesToBuildAnIndexFromARecordThatClaimsNoIdentityAtAll()
    {
        using var source = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddRecordWithNoIdentityAtAll(21)
            .Build();

        Assert.False(MftVolumeIndexBuilder.TryBuild(source, TableTuning.Default, out _, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// A link inside a measured tree contributes nothing, because the walk does not enter one
    /// either. Its declared size belongs to whatever it points at, which keeps its own place in
    /// the table and is counted there if it is counted at all.
    /// </summary>
    [Fact]
    public void CountsNothingForALinkInsideAMeasuredTree()
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddFileLink(21, Cache, "elsewhere.tgz", logical: 9_999_999));

        var size = index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value;

        Assert.Equal(4096, size.Allocated);
        Assert.Equal(4096, size.Logical);
    }

    /// <summary>
    /// Not every reparse point is a link. A file compressed in place by CompactOS carries one, and
    /// its bytes are genuinely on the volume — the filter driver hides the attribute from an
    /// ordinary enumeration, so the walk counts the file. An index that read "reparse point" as
    /// "link" would report those bytes as nothing, which is the under-reporting direction.
    /// </summary>
    [Fact]
    public void CountsAFileThatCarriesAReparsePointButIsNotALink()
    {
        var index = Build(Tree()
            .AddOverlayCompressedFile(20, Cache, "packed.tgz", allocated: 2048, logical: 8192));

        var size = index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value;

        Assert.Equal(2048, size.Allocated);
        Assert.Equal(8192, size.Logical);
    }

    /// <summary>
    /// The truncation the enumerator lets through: an attribute is admitted at 0x10 bytes, and the
    /// resident branch reads a length field at 0x10. Reading it unguarded throws out of the index
    /// build, where <see cref="MftVolumeIndexCache"/> catches only <see cref="IOException"/> and
    /// the failure escapes into the scan rather than turning into a slow one.
    /// </summary>
    [Fact]
    public void RefusesToTotalASubtreeHoldingAFileWithATruncatedResidentDataHeader()
    {
        var index = Build(Tree().AddFileWithATruncatedResidentDataHeader(20, Cache, "corrupt.json"));

        Assert.Null(index.TryMeasure(["Users", "testuser", ".npm-cache"]));
    }

    /// <summary>
    /// A fragmented file still knows its own size: the extent at VCN 0 carries it and the
    /// continuation extents do not. Letting a later extent overwrite what the first one established
    /// would drop a whole tree to the walk for a file that was never in doubt.
    /// </summary>
    [Fact]
    public void TotalsAFileSplitAcrossExtentsFromTheExtentThatCarriesTheSizes()
    {
        var index = Build(Tree()
            .AddFileSplitAcrossExtents(20, Cache, "big.tgz", allocated: 40_960, logical: 40_000));

        var size = index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value;

        Assert.Equal(40_960, size.Allocated);
        Assert.Equal(40_000, size.Logical);
    }

    /// <summary>
    /// A junction's target keeps its own place in the table, so the link itself has no children
    /// however much its path appears to hold. Totalling it would report a populated cache as empty,
    /// which is the one answer §5.5 will not tolerate — the walk follows the link and is right.
    /// </summary>
    [Fact]
    public void RefusesToMeasureAPathReachedThroughALink()
    {
        var index = Build(Tree()
            .AddDirectoryLink(30, Profile, "linked-cache")
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096));

        Assert.Null(index.TryMeasure(["Users", "testuser", "linked-cache"]));

        // And the refusal is confined to the path that runs through the link.
        Assert.Equal(4096, index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value.Allocated);
    }

    /// <summary>
    /// The same refusal for a path that merely passes through a link on its way down. Nothing in a
    /// healthy table hangs entries below a junction — whatever it stands for keeps its own place —
    /// so this holds the rule at every level rather than trusting that shape never arrives.
    /// </summary>
    [Fact]
    public void RefusesToMeasureAPathWithALinkPartWayDownIt()
    {
        var index = Build(Tree()
            .AddDirectoryLink(30, Profile, "linked")
            .AddDirectory(31, 30, "inner")
            .AddFile(32, 31, "a.tgz", allocated: 4096, logical: 4096));

        Assert.Null(index.TryMeasure(["Users", "testuser", "linked", "inner"]));
    }

    [Fact]
    public void FindsDirectoriesRegardlessOfPathCasing()
    {
        var index = Build(Tree().AddFile(20, Cache, "a.tgz", allocated: 1024, logical: 1024));

        Assert.Equal(1024, index.TryMeasure(["USERS", "TestUser", ".NPM-Cache"])!.Value.Allocated);
    }

    /// <summary>
    /// Returning zero for an unknown path would render as "this cache is already clear". Null is
    /// the signal to fall back to the walk instead, so the distinction has to survive.
    /// </summary>
    [Fact]
    public void ReturnsNullForAPathTheTableDoesNotContain()
    {
        var index = Build(Tree());

        Assert.Null(index.TryMeasure(["Users", "testuser", ".does-not-exist"]));
        Assert.Null(index.TryMeasure(["Users", "nobody", ".npm-cache"]));
    }

    [Fact]
    public void MeasuresTheWholeVolumeFromTheRoot()
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddFile(21, Sibling, "b.json", allocated: 1024, logical: 1024));

        Assert.Equal(5120, index.TryMeasure([])!.Value.Allocated);
    }

    /// <summary>
    /// The update sequence fixup, exercised where it actually matters: a record whose size field
    /// lies across a fixup stride boundary, so NTFS has displaced two of its bytes into the array.
    /// A reader that does not restore them reports a size wrong by up to 2^48.
    /// </summary>
    [Fact]
    public void RestoresSizeFieldBytesDisplacedByTheSectorStamp()
    {
        const long Allocated = 0x0000_1234_5678_9ABC;

        var index = Build(Tree().AddFileWithSizeAcrossStrideBoundary(20, Cache, Allocated, logical: Allocated));

        Assert.Equal(Allocated, index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value.Allocated);
    }

    /// <summary>
    /// A table read from a disk with native 4,096-byte sectors, whose records are 4,096 bytes and
    /// stamped every 512. A reader that strides by the sector size cannot read one of them, and the
    /// volume falls back to the walk. Every stride is restored, the first holding a size field.
    /// </summary>
    [Fact]
    public void MeasuresATableOfFourKilobyteRecords()
    {
        const long Allocated = 0x0000_1234_5678_9ABC;

        var index = Build(Tree(bytesPerRecord: 4096)
            .AddFileWithSizeAcrossStrideBoundary(20, Cache, Allocated, logical: Allocated)
            .AddFile(21, Nested, "b.tgz", allocated: 8192, logical: 8000)
            .AddFile(22, Sibling, "c.json", allocated: 4096, logical: 100));

        Assert.Equal(Allocated + 8192, index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value.Allocated);
        Assert.Equal(4096, index.TryMeasure(["Users", "testuser", ".config"])!.Value.Allocated);
    }

    /// <summary>
    /// A torn write must take the record out entirely: half-applying the fixup leaves two wrong
    /// bytes per stride, which lands inside a size field often enough to matter. Taking the record
    /// out means the table no longer describes a file that exists, so the index goes with it.
    ///
    /// This used to keep the rest of the table and answer anyway. That answer was 4096 for a
    /// directory holding 12288 bytes, with nothing to distinguish it from the truth — the same
    /// failure <see cref="MftVolumeIndexBuilder"/> already refuses to commit for a region it could
    /// not read. The cost of refusing is a slow scan, which §5.5 makes visible and §6.3 makes the
    /// ordinary case anyway.
    /// </summary>
    [Fact]
    public void RefusesToBuildAnIndexWhenARecordWasTornMidWrite()
    {
        using var source = Tree()
            .AddFile(20, Cache, "good.tgz", allocated: 4096, logical: 4096)
            .AddFile(21, Cache, "torn.tgz", allocated: 8192, logical: 8192)
            .CorruptSectorStamp(21)
            .Build();

        Assert.False(MftVolumeIndexBuilder.TryBuild(source, TableTuning.Default, out _, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// A corrupt length is the same event as a torn write and must end the same way: a refused
    /// index, so the volume falls back to the walk. Throwing instead escapes every handler on the
    /// scan path, which expects only I/O failures, and the cache keeps rethrowing it for the volume.
    /// </summary>
    [Fact]
    public void RefusesToBuildAnIndexFromARecordWhoseAttributeOverrunsIt()
    {
        using var source = Tree()
            .AddFile(20, Cache, "good.tgz", allocated: 4096, logical: 4096)
            .AddFile(21, Cache, "corrupt.tgz", allocated: 8192, logical: 8192)
            .CorruptAttributeLength(21)
            .Build();

        Assert.False(MftVolumeIndexBuilder.TryBuild(source, TableTuning.Default, out _, TestContext.Current.CancellationToken));
    }

    /// <summary>The same corruption one level down, in the length of the name's value.</summary>
    [Fact]
    public void RefusesToBuildAnIndexFromARecordWhoseNameOverrunsItsAttribute()
    {
        using var source = Tree()
            .AddFile(20, Cache, "good.tgz", allocated: 4096, logical: 4096)
            .AddFile(21, Cache, "corrupt.tgz", allocated: 8192, logical: 8192)
            .CorruptFileNameValueLength(21)
            .Build();

        Assert.False(MftVolumeIndexBuilder.TryBuild(source, TableTuning.Default, out _, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The refusal above must not fire on the records a healthy volume is full of. An extension
    /// record holds attributes belonging to another record's file, and skipping it is correct
    /// rather than a loss — the base record carries the identity and the size.
    /// </summary>
    [Fact]
    public void BuildsAnIndexFromATableHoldingExtensionRecords()
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddExtensionRecord(21, baseRecordNumber: 20));

        Assert.Equal(4096, index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value.Allocated);
    }

    /// <summary>
    /// Nor on a damaged one no file wants. Whether an extension record can be read matters only to
    /// the base record that lists it, so one whose header cannot be read costs the table nothing.
    /// </summary>
    [Fact]
    public void BuildsAnIndexFromATableHoldingADamagedExtensionRecordNoFileWants()
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddExtensionRecord(21, baseRecordNumber: 20)
            .CorruptUsedLength(21));

        Assert.Equal(4096, index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value.Allocated);
    }

    /// <summary>
    /// A damaged extension record a file does want leaves that file's size unknown, so the subtree
    /// holding it is not totalled.
    /// </summary>
    [Fact]
    public void RefusesToTotalASubtreeWhoseFileWantsADamagedExtensionRecord()
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddFileWithDataInAnExtensionRecord(21, Cache, "fragmented.tgz", allocated: 4096, logical: 4096, extension: 22)
            .CorruptUsedLength(22));

        Assert.Null(index.TryMeasure(["Users", "testuser", ".npm-cache"]));
    }

    [Fact]
    public void SkipsUnusedRecordsWithoutAttachingThemToTheTree()
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddUnused(21)
            .AddUnused(22));

        Assert.Equal(4096, index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value.Allocated);
        Assert.Equal(4096, index.TryMeasure([])!.Value.Allocated);
    }

    /// <summary>
    /// A directory record can carry its own <c>$DATA</c>. Counting it would double every file the
    /// directory contains, since those are counted through their own records.
    /// </summary>
    [Fact]
    public void IgnoresADirectorysOwnDataStream()
    {
        // Two directories are in the measured subtree (.npm-cache and content-v2), each carrying a
        // non-zero $DATA stream in the fixture. Counting either would show up here.
        var index = Build(Tree().AddFile(20, Nested, "a.tgz", allocated: 4096, logical: 4096));

        Assert.Equal(4096, index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value.Allocated);
    }

    /// <summary>
    /// A parent reference this reader cannot address is a name it could not read, which makes the
    /// record one that is in use and cannot be placed — so the index is refused rather than built
    /// without it. Distinct from a record naming a parent the table simply does not hold, which is
    /// an ordinary live-volume race and is dropped.
    ///
    /// The narrowing this guards is still the point. The stray record names parent 0x1_0000_0007;
    /// truncated to 32 bits that is record 7, the profile directory — so a reader that narrows
    /// silently attaches it there, builds an index quite happily, and fails this test.
    /// </summary>
    [Fact]
    public void RefusesToBuildAnIndexFromARecordNamingAParentItCannotAddress()
    {
        using var source = Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddFileWithUnaddressableParent(21, "stray.tgz", allocated: 1_000_000)
            .Build();

        Assert.False(MftVolumeIndexBuilder.TryBuild(source, TableTuning.Default, out _, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void SurvivesARecordCountLargerThanTheTreeItDescribes()
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "a.tgz", allocated: 4096, logical: 4096)
            .AddUnused(400));

        Assert.Equal(4096, index.TryMeasure(["Users", "testuser", ".npm-cache"])!.Value.Allocated);
    }

    /// <summary>
    /// Two siblings differing only in case are a real shape, and the one the caller named is the
    /// one whose name matches exactly.
    ///
    /// <para>NTFS has held per-directory case sensitivity since Windows 10 1803 and WSL sets it on
    /// the trees it creates, so <c>Cache</c> and <c>cache</c> can sit side by side — the same shape
    /// <see cref="Deguffer.Core.Exploring.ExploreTree.ChildrenOf"/>'s comparer already breaks ties
    /// for. Resolving to the first case-insensitive match totals the other subtree and hands that
    /// number back for the path the provider named, so the size the user approves a deletion
    /// against measures a directory that is not the one being deleted.</para>
    ///
    /// <para>Asserted in both directions on one fixture, so neither half can pass vacuously: the
    /// exact match wins where one exists, and where none does the case-insensitive match still
    /// answers — which is what keeps a path given in the wrong case measurable.</para>
    /// </summary>
    [Fact]
    public void MeasuresTheChildWhoseNameMatchesExactly()
    {
        const uint UpperCache = 40;
        const uint LowerCache = 41;

        // The upper-case one is the lower record number, and child links are built in record
        // order, so a resolution that takes the first match ignoring case reaches it whichever
        // name was asked for.
        var index = Build(Tree()
            .AddDirectory(UpperCache, Profile, "Cache")
            .AddDirectory(LowerCache, Profile, "cache")
            .AddFile(42, UpperCache, "upper.bin", allocated: 8192, logical: 8000)
            .AddFile(43, LowerCache, "lower.bin", allocated: 1024, logical: 1000));

        Assert.Equal(1024, index.TryMeasure(["Users", "testuser", "cache"])!.Value.Allocated);
        Assert.Equal(8192, index.TryMeasure(["Users", "testuser", "Cache"])!.Value.Allocated);

        // No exact match, so the case-insensitive one still answers rather than the path failing.
        Assert.Equal(8192, index.TryMeasure(["Users", "testuser", "CACHE"])!.Value.Allocated);
    }

    /// <summary>
    /// §5.5's fast path, with the guard applied. The two routes have to agree about what is coming
    /// out, or the number a user sees would depend on whether Deguffer happened to be elevated.
    /// </summary>
    [Fact]
    public void LeavesFilesInsideTheGuardWindowOutOfTheTotal()
    {
        var now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

        var index = Build(Tree()
            .AddFile(20, Cache, "stale.tgz", allocated: 4096, logical: 4096,
                created: now.AddDays(-40), lastWritten: now.AddDays(-30))
            .AddFile(21, Nested, "written-just-now.tgz", allocated: 1_000_000, logical: 1_000_000,
                created: now.AddYears(-3), lastWritten: now.AddMinutes(-5)));

        var path = new[] { "Users", "testuser", ".npm-cache" };

        Assert.Equal(1_004_096, index.TryMeasure(path)!.Value.Logical);
        Assert.Equal(4096, index.TryMeasure(path, MinimumAge.WithinHours(8, now), out _)!.Value.Logical);
    }

    /// <summary>
    /// A directory's own timestamp moves whenever an entry is added, removed or renamed, so a folder
    /// that gained a file a minute ago looks brand new whatever is inside it. The guard is about
    /// files, so a stale file underneath such a folder still counts.
    ///
    /// <para>What this catches is the guard pruning the walk rather than withholding bytes — a
    /// <c>continue</c> where the accumulation should have been skipped, which drops every record
    /// below the folder. It is worth stating what it does <em>not</em> catch: exempting a directory
    /// from the byte test changes no total, because a directory's size in this table is zero by
    /// construction. That exemption was written and then removed for exactly that reason.</para>
    /// </summary>
    [Fact]
    public void CountsAStaleFileUnderADirectoryThatWasTouchedAMinuteAgo()
    {
        var now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

        var index = Build(new MftFixture()
            .AddDirectory(Users, MftRecord.RootRecordNumber, "Users")
            .AddDirectory(Profile, Users, "testuser")
            .AddDirectory(Cache, Profile, ".npm-cache", created: now.AddYears(-2), lastWritten: now.AddMinutes(-1))
            .AddDirectory(Nested, Cache, "content-v2", created: now.AddYears(-2), lastWritten: now.AddMinutes(-1))
            .AddFile(20, Nested, "stale.tgz", allocated: 4096, logical: 4096,
                created: now.AddDays(-40), lastWritten: now.AddDays(-30)));

        Assert.Equal(
            4096,
            index.TryMeasure(["Users", "testuser", ".npm-cache"], MinimumAge.WithinHours(8, now), out _)!.Value.Logical);
    }

    /// <summary>
    /// The fast path answers the same question as the walk. It has to: which route served a
    /// measurement depends on whether Deguffer is elevated, and a row's sentence must not.
    /// </summary>
    [Fact]
    public void SaysWhetherItWithheldAnythingRatherThanLeavingAZeroToBeGuessedAt()
    {
        var now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        var guard = MinimumAge.WithinHours(8, now);

        var index = Build(Tree()
            .AddFile(20, Cache, "written-just-now.tgz", allocated: 4096, logical: 4096,
                created: now.AddMinutes(-5), lastWritten: now.AddMinutes(-5)));

        var wholesaleRecent = index.TryMeasure(["Users", "testuser", ".npm-cache"], guard, out var withheld);
        var genuinelyEmpty = index.TryMeasure(["Users", "testuser", ".config"], guard, out var withheldFromEmpty);

        Assert.Equal(0, wholesaleRecent!.Value.Logical);
        Assert.Equal(0, genuinelyEmpty!.Value.Logical);

        Assert.True(withheld, "a full location was reported as holding nothing back");
        Assert.False(withheldFromEmpty, "an empty location claimed the guard held something");
    }

    /// <summary>
    /// §9 on the fast path. The table names only directories, so a store has to be recognised while
    /// the table is read or this route cannot leave it out at all — and the route a total takes
    /// depends on the process token, so it must agree with the walk about the store as about
    /// everything else. The store's path comes back in full, because the plan protects it by that
    /// path.
    /// </summary>
    [Fact]
    public void LeavesAnOutlookDataFileOutOfTheTotalAndNamesIt()
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "blob.tgz", allocated: 4096, logical: 4096)
            .AddFile(21, Nested, "archive.pst", allocated: 1_048_576, logical: 1_000_000)
            .AddFile(22, Nested, "archive.pst.txt", allocated: 512, logical: 512));

        var size = index.TryMeasure(["Users", "testuser", ".npm-cache"], MinimumAge.Off, out _, out var stores);

        Assert.Equal(4096 + 512, size!.Value.Logical);
        Assert.Equal(4096 + 512, size.Value.Allocated);
        Assert.Equal(["Users", "testuser", ".npm-cache", "content-v2", "archive.pst"], Assert.Single(stores));

        // blob.tgz and archive.pst.txt go; content-v2 and .npm-cache stay because the store keeps them.
        Assert.Equal(2, size.Value.Entries);
    }

    /// <summary>
    /// A store's name is kept so its path can be rebuilt, and nothing else changes. Only a directory
    /// is still a path component, so a store never resolves as a folder to measure into, and a search
    /// for directories by name never returns one.
    /// </summary>
    [Fact]
    public void AStoresNameNeverMakesItAPathComponentOrADirectory()
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "archive.pst", allocated: 4096, logical: 4096));

        Assert.Null(index.TryMeasure(["Users", "testuser", ".npm-cache", "archive.pst"]));
        Assert.Empty(index.TryFindDirectories([], DirectorySearches.For("archive.pst"), TestContext.Current.CancellationToken)!);
    }

    /// <summary>
    /// A file named like a store is named even where the table marks it a link, because the removal
    /// leaves it whatever it is — so the two routes and the removal agree about it, and its folders
    /// stay.
    /// </summary>
    [Fact]
    public void NamesAFileNamedLikeAStoreThatTheTableMarksALink()
    {
        var index = Build(Tree()
            .AddFile(20, Cache, "blob.tgz", allocated: 4096, logical: 4096)
            .AddFileLink(21, Nested, "archive.pst", logical: 1_000_000));

        var size = index.TryMeasure(["Users", "testuser", ".npm-cache"], MinimumAge.Off, out _, out var stores);

        Assert.Equal(["Users", "testuser", ".npm-cache", "content-v2", "archive.pst"], Assert.Single(stores));
        Assert.Equal(4096, size!.Value.Logical);

        // blob.tgz goes; content-v2 and .npm-cache stay because the store keeps them.
        Assert.Equal(1, size.Value.Entries);
    }
}
