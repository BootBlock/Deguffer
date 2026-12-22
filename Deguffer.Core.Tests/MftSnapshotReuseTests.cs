using Deguffer.Core.Exploring;
using Deguffer.Core.Scanning;
using Deguffer.Core.Scanning.Mft;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// A file-table read's snapshots copy only the flags and parents, read every other column where the
/// parse threads write it, and reuse what they assemble with from one snapshot to the next (#1015),
/// and the finished tree reuses it after them (#1083).
/// </summary>
public sealed class MftSnapshotReuseTests
{
    private const string Root = @"C:\";
    private const int VolumeRoot = (int)MftRecord.RootRecordNumber;

    private static readonly ExploreTimestamp Older = ExploreTimestamp.FromUtc(new DateTime(2024, 3, 1, 0, 0, 0, DateTimeKind.Utc));
    private static readonly ExploreTimestamp Newer = ExploreTimestamp.FromUtc(new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc));

    /// <summary>
    /// After the first, which makes what the snapshots draw from, no snapshot allocates anything sized
    /// to the table: only what its tree keeps. A copy of all nine columns of every slot is 35 bytes a
    /// slot, and child starts, an order and a renumbering made afresh are four bytes a slot each, so
    /// the bound here, a quarter of a byte a slot, is about half a percent of what a snapshot making
    /// those would allocate.
    ///
    /// <para>Measured on the thread that assembles each snapshot, which is the thread that reports,
    /// because the snapshots are assembled on the spot.</para>
    /// </summary>
    [Fact]
    public void NoSnapshotAfterTheFirstAllocatesAnythingSizedToTheTable()
    {
        const uint lastRecord = (4 * MftPassProgress.Interval) + 10;
        using var source = new MftFixture()
            .AddDirectory(16, MftRecord.RootRecordNumber, "Users")
            .AddDirectory(17, 16, "testuser")
            .AddFile(18, 17, "notes.txt", allocated: 4096, logical: 4000)
            .AddFile(19, 17, "music.flac", allocated: 8192, logical: 8000)
            .AddUnused(lastRecord)
            .WithoutBitmap()
            .Build();

        var allocations = new List<long>();
        var trees = new List<ExploreTree>();
        var clock = new ManualTimeProvider();
        var progress = new CallbackProgress<ExploreProgress>(report =>
        {
            if (report.Snapshot is { } tree)
            {
                trees.Add(tree);
            }

            clock.Advance(ScanSnapshots.Interval);
        });

        var assembly = new SnapshotAssembly(
            assemble =>
            {
                var before = GC.GetAllocatedBytesForCurrentThread();
                assemble();
                allocations.Add(GC.GetAllocatedBytesForCurrentThread() - before);

                return Task.CompletedTask;
            },
            () => ExploreChildOrder.ByName);

        MftExploreReader.Read(source, Root, [], TableTuning.Default, progress, TestContext.Current.CancellationToken, assembly, clock);

        Assert.True(allocations.Count >= 3, $"The read assembled {allocations.Count} snapshots, not one at each of four reports.");
        Assert.All(trees, tree => Assert.Equal(4096 + 8192, tree.TotalBytes));

        foreach (var allocated in allocations.Skip(1))
        {
            Assert.InRange(allocated, 0, lastRecord / 4);
        }
    }

    /// <summary>
    /// A slot whose flags are not yet written is drawn as nothing, whatever its other columns hold,
    /// and so is the volume's root, which is forced present before its record is read: its size,
    /// dates and visibility are none of its own until its flags say it was described.
    /// </summary>
    [Fact]
    public void ASnapshotDrawsNothingOfASlotStillBeingDescribed()
    {
        var (columns, names) = Table(count: 10);
        var file = names.Intern("notes.txt");

        Describe(columns, 6, VolumeRoot, names.Intern("Users"), ExploreNodeFlags.Directory, size: 0);
        Describe(columns, 7, 6, file, ExploreNodeFlags.None, size: 100, Older);

        // Half described: every column but the flags.
        WriteAllButFlags(columns, VolumeRoot, VolumeRoot, names.Intern("root"), size: 999, Newer);
        WriteAllButFlags(columns, 8, 6, names.Intern("half.bin"), size: 5000, Newer);

        var tree = Snapshot(columns, names, new MftSnapshotColumns(columns.Count));

        Assert.Equal(3, tree.NodeCount);
        Assert.Equal(100, tree.TotalBytes);
        Assert.Equal(100, tree.LengthOf(tree.RootNode));
        Assert.Equal(Older, tree.ModifiedOf(tree.RootNode));
        Assert.Equal(default, tree.CreatedOf(tree.RootNode));
        Assert.Equal(FileVisibility.Shown, tree.VisibilityOf(tree.RootNode));
        Assert.Equal(Root, tree.NameOf(tree.RootNode));
        Assert.Null(ExploreTreePaths.TryNodeAt(tree, Root + @"Users\half.bin"));
    }

    /// <summary>
    /// A snapshot writes nothing to the columns the parse threads are filling, even where its root
    /// reaches every slot and nothing would otherwise be left out: the totals, the root's name and
    /// parent, and the volume root's forced flags all go into what the snapshot owns.
    /// </summary>
    [Fact]
    public void ASnapshotWritesNothingToTheColumnsTheReadIsFilling()
    {
        var (columns, names) = Table(count: 8);

        Describe(columns, VolumeRoot, parent: 0, names.Intern("."), ExploreNodeFlags.None, size: 0);

        for (var slot = 0; slot < columns.Count; slot++)
        {
            if (slot != VolumeRoot)
            {
                Describe(columns, slot, VolumeRoot, names.Intern($"file-{slot}"), ExploreNodeFlags.None, size: 10 + slot, Older);
            }
        }

        var before = Copy(columns);
        var tree = Snapshot(columns, names, new MftSnapshotColumns(columns.Count));

        Assert.Equal(columns.Count, tree.NodeCount);
        Assert.Equal(Enumerable.Range(0, columns.Count).Where(slot => slot != VolumeRoot).Sum(slot => 10L + slot), tree.TotalBytes);
        Assert.Equal(before, Copy(columns));
    }

    /// <summary>
    /// A run of snapshots drawn from one set of reused room, as the read keeps it, draws each tree as
    /// one drawn from a whole copy of the columns with nothing reused: the same nodes, names, totals,
    /// dates and order of children, by name and by size. Between them, records arrive under the scan's folder and
    /// outside it, with names never met before, and a scan of one folder keeps only its own names, so
    /// the names are numbered again in each tree while the sort keys kept between snapshots are
    /// numbered as the read numbers them.
    /// </summary>
    [Theory]
    [InlineData(ExploreChildOrder.ByName)]
    [InlineData(ExploreChildOrder.BySize)]
    public void ASnapshotDrawnFromReusedRoomDrawsWhatOneFromAWholeCopyDraws(ExploreChildOrder order)
    {
        const int count = 400;
        var (columns, names) = Table(count);
        var reused = new MftSnapshotColumns(count);
        var next = 16;

        Describe(columns, next++, VolumeRoot, names.Intern("Users"), ExploreNodeFlags.Directory, size: 0);
        var users = next - 1;

        foreach (var (inside, outside) in new[] { (5, 60), (12, 90), (1, 120), (20, 0) })
        {
            for (var i = 0; i < inside; i++, next++)
            {
                // Names that sort differently by key and by number, and some alike for more than the
                // sixteen characters a key holds.
                var name = (next % 3) switch
                {
                    0 => $"zeta-{count - next}",
                    1 => $"a-very-long-shared-prefix-{next}",
                    _ => $"Mid-{next}",
                };

                Describe(columns, next, users, names.Intern(name), ExploreNodeFlags.None, size: 512 * (next % 4), next % 2 == 0 ? Older : Newer);
            }

            // Names whose keys differ, out of the order they are met in, so a key found by the wrong
            // number would put the folder's children out of order rather than tie and be compared whole.
            for (var i = 0; i < outside; i++, next++)
            {
                Describe(columns, next, VolumeRoot, names.Intern($"{next * 7919 % 1000:D3}-elsewhere-on-the-volume"), ExploreNodeFlags.None, size: 1);
            }

            var fromReused = Snapshot(columns, names, reused, order, ["Users"]);
            var fromCopy = Snapshot(WholeCopy(columns), names, own: null, order, ["Users"]);

            Assert.Equal(Drawn(fromCopy), Drawn(fromReused));
        }
    }

    /// <summary>
    /// The finished tree of a read that took snapshots is assembled in the room they kept, and
    /// allocates nothing sized to the table: only what its tree keeps (#1083). A read that took none
    /// makes that room afresh, at least the child starts, the order and the renumbering at four bytes
    /// a slot each, which shows the measure sees what the finished tree allocates.
    ///
    /// <para>Measured by the tree-assembly stage of the read's own timings, on a clock that reads the
    /// bytes the read's thread has allocated in place of the time: every stage ends on that thread.</para>
    /// </summary>
    [Fact]
    public void TheFinishedTreeOfAReadThatTookSnapshotsAllocatesNothingSizedToTheTable()
    {
        const uint lastRecord = (4 * MftPassProgress.Interval) + 10;

        var afterSnapshots = FinishedTreeAllocation(lastRecord, takeSnapshots: true);
        var withoutSnapshots = FinishedTreeAllocation(lastRecord, takeSnapshots: false);

        Assert.InRange(afterSnapshots, 0, lastRecord / 4);
        Assert.True(withoutSnapshots > 12L * lastRecord, $"A read with no snapshots allocated {withoutSnapshots} bytes for its finished tree.");
    }

    /// <summary>
    /// The finished tree assembled in the room a read's snapshots kept is the tree assembled in room
    /// of its own, slot for slot: the same node numbers, names, totals, dates and children in order.
    /// Between the last snapshot and the finished tree, records arrive with names never met before,
    /// and the further names of hard-linked files join as nodes numbered after every record, with
    /// names of their own: few enough for the room the snapshots made, and more than it holds, which
    /// the finished tree has to make again.
    /// </summary>
    [Theory]
    [InlineData(6, false)]
    [InlineData(6, true)]
    [InlineData(80, false)]
    [InlineData(80, true)]
    public void TheFinishedTreeDrawnInTheSnapshotsRoomIsTheOneDrawnInRoomOfItsOwn(int links, bool scoped)
    {
        const int count = 400;
        var (columns, names) = Table(count);
        var reused = new MftSnapshotColumns(count);
        string[] components = scoped ? ["Users"] : [];
        var next = 16;

        Describe(columns, next++, VolumeRoot, names.Intern("Users"), ExploreNodeFlags.Directory, size: 0);
        var users = next - 1;

        (int Inside, int Outside)[] rounds = [(5, 60), (12, 90), (30, 40)];

        for (var round = 0; round < rounds.Length; round++)
        {
            var (inside, outside) = rounds[round];

            for (var i = 0; i < inside; i++, next++)
            {
                Describe(columns, next, users, names.Intern(NameFor(next)), ExploreNodeFlags.None, size: 512 * (next % 4), next % 2 == 0 ? Older : Newer);
            }

            for (var i = 0; i < outside; i++, next++)
            {
                Describe(columns, next, VolumeRoot, names.Intern($"{next * 7919 % 1000:D3}-elsewhere-on-the-volume"), ExploreNodeFlags.None, size: 1);
            }

            // The last round arrives after the last snapshot, as the end of the table does.
            if (round < rounds.Length - 1)
            {
                Snapshot(columns, names, reused, ExploreChildOrder.ByName, components);
            }
        }

        var linkColumns = new MftExploreColumns(links);

        for (var i = 0; i < links; i++)
        {
            var record = 17 + (i % 40);

            Describe(linkColumns, i, i % 3 == 0 ? VolumeRoot : users, names.Intern(NameFor(count + i)), ExploreNodeFlags.None, columns.Sizes[record], columns.Modified[record]);
        }

        // Copied first, because the finished read roots by its own columns, and writes the root's parent there.
        var (ownColumns, ownLinks) = (WholeCopy(columns), WholeCopy(linkColumns));
        var inReusedRoom = Finished(columns, linkColumns, names, components, reused.Scratch);
        var inOwnRoom = Finished(ownColumns, ownLinks, names, components, scratch: null);

        Assert.Equal(Slots(inOwnRoom), Slots(inReusedRoom));
    }

    /// <summary>Names that sort differently by key and by number, and some alike for more than the sixteen characters a key holds.</summary>
    private static string NameFor(int number) => (number % 3) switch
    {
        0 => $"zeta-{1000 - number}",
        1 => $"a-very-long-shared-prefix-{number}",
        _ => $"Mid-{number}",
    };

    private static long FinishedTreeAllocation(uint lastRecord, bool takeSnapshots)
    {
        using var source = new MftFixture()
            .AddDirectory(16, MftRecord.RootRecordNumber, "Users")
            .AddDirectory(17, 16, "testuser")
            .AddFile(18, 17, "notes.txt", allocated: 4096, logical: 4000)
            .AddHardLinkedFile(19, [(17, "music.flac"), (16, "shared.flac")], allocated: 8192, logical: 8000)
            .AddFile(lastRecord - 1, 17, "arrived-last.txt", allocated: 4096, logical: 4000)
            .AddUnused(lastRecord)
            .WithoutBitmap()
            .Build();

        var snapshots = 0;
        var clock = new ManualTimeProvider();
        var progress = new CallbackProgress<ExploreProgress>(report =>
        {
            snapshots += report.Snapshot is null ? 0 : 1;
            clock.Advance(ScanSnapshots.Interval);
        });

        var assembly = takeSnapshots
            ? new SnapshotAssembly(assemble => { assemble(); return Task.CompletedTask; }, () => ExploreChildOrder.ByName)
            : null;

        var timings = new MftStageTimings(new AllocationClock());
        var read = MftExploreReader.Read(source, Root, [], TableTuning.Default, progress, default, assembly, clock, timings);

        // The linked file is drawn under each of its names, as the walk draws it.
        Assert.Equal(4096 + (2 * 8192) + 4096, read.Tree?.TotalBytes);
        Assert.Equal(takeSnapshots, snapshots > 0);

        return timings.Of(MftBuildStage.TreeAssembly).Ticks;
    }

    private static ExploreTree Finished(
        MftExploreColumns columns, MftExploreColumns links, NamePool names, string[] components, SnapshotScratch? scratch)
    {
        var rootPath = Path.Combine([Root, .. components]);
        var rootName = names.Intern(rootPath);

        return MftExploreRooting.Assemble(
            columns,
            links,
            names.Freeze(),
            rootName,
            rootPath,
            components,
            new MftExploreRooting.AssembledAs(ExploreChildOrder.BySize, LowerBound: false, MatchCaseOnly: false, Snapshot: null, scratch),
            TestContext.Current.CancellationToken).Tree ?? throw new Xunit.Sdk.XunitException("The finished tree found no root.");
    }

    /// <summary>Every node by its number, each with its figures and its children by number, in order.</summary>
    private static List<string> Slots(ExploreTree tree) =>
    [
        $"root {tree.RootNode} of {tree.NodeCount}",
        .. Enumerable.Range(0, tree.NodeCount).Select(node => string.Join(
            ' ',
            node,
            tree.PathOf(node),
            tree.ParentOf(node),
            tree.SizeOf(node),
            tree.LengthOf(node),
            tree.StorageOf(node),
            tree.ModifiedOf(node),
            tree.CreatedOf(node),
            tree.VisibilityOf(node),
            tree.HasUnknownSizeBelow(node),
            tree.IsDirectory(node),
            string.Join('/', tree.ChildrenOf(node).ToArray()))),
    ];

    /// <summary>A clock whose time is the bytes the thread reading it has allocated, one tick a byte.</summary>
    private sealed class AllocationClock : TimeProvider
    {
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => GC.GetAllocatedBytesForCurrentThread();
    }

    private static MftExploreColumns WholeCopy(MftExploreColumns columns)
    {
        var copy = new MftExploreColumns(columns.Count);

        columns.NameNumbers.CopyTo(copy.NameNumbers, 0);
        columns.Parents.CopyTo(copy.Parents, 0);
        columns.Sizes.CopyTo(copy.Sizes, 0);
        columns.Lengths.CopyTo(copy.Lengths, 0);
        columns.Storage.CopyTo(copy.Storage, 0);
        columns.Flags.CopyTo(copy.Flags, 0);
        columns.Created.CopyTo(copy.Created, 0);
        columns.Modified.CopyTo(copy.Modified, 0);
        columns.Visibility.CopyTo(copy.Visibility, 0);

        return copy;
    }

    private static (MftExploreColumns Columns, NamePool Names) Table(int count) => (new MftExploreColumns(count), new NamePool());

    /// <param name="own">
    /// What the snapshot draws from beside <paramref name="columns"/>, or null to hand over
    /// <paramref name="columns"/> themselves, as the finished read does.
    /// </param>
    private static ExploreTree Snapshot(
        MftExploreColumns columns,
        NamePool names,
        MftSnapshotColumns? own,
        ExploreChildOrder order = ExploreChildOrder.ByName,
        string[]? components = null)
    {
        components ??= [];
        var rootPath = Path.Combine([Root, .. components]);

        if (own is not null)
        {
            columns.CopyPresent(own, TestContext.Current.CancellationToken);
        }

        var rootName = names.Intern(rootPath);

        return MftExploreRooting.Assemble(
            columns,
            links: null,
            names.Freeze(),
            rootName,
            rootPath,
            components,
            new MftExploreRooting.AssembledAs(order, LowerBound: true, MatchCaseOnly: true, Snapshot: own, Scratch: own?.Scratch),
            TestContext.Current.CancellationToken).Tree ?? throw new Xunit.Sdk.XunitException("The snapshot found no root.");
    }

    private static void Describe(
        MftExploreColumns columns, int slot, int parent, int name, ExploreNodeFlags kind, long size, ExploreTimestamp modified = default)
    {
        WriteAllButFlags(columns, slot, parent, name, size, modified);
        columns.Flags[slot] = ExploreNodeFlags.Present | kind;
    }

    private static void WriteAllButFlags(MftExploreColumns columns, int slot, int parent, int name, long size, ExploreTimestamp modified)
    {
        columns.NameNumbers[slot] = name;
        columns.Parents[slot] = parent;
        columns.Sizes[slot] = size;
        columns.Lengths[slot] = size;
        columns.Storage[slot] = FileStorage.Compressed;
        columns.Created[slot] = modified;
        columns.Modified[slot] = modified;
        columns.Visibility[slot] = FileVisibility.Hidden;
    }

    private static string Copy(MftExploreColumns columns) => string.Join(
        '|',
        string.Join(',', columns.NameNumbers),
        string.Join(',', columns.Parents),
        string.Join(',', columns.Sizes),
        string.Join(',', columns.Lengths),
        string.Join(',', columns.Storage),
        string.Join(',', columns.Flags),
        string.Join(',', columns.Created),
        string.Join(',', columns.Modified),
        string.Join(',', columns.Visibility));

    /// <summary>Every node from the root down, each with its figures and its children in order.</summary>
    private static List<string> Drawn(ExploreTree tree)
    {
        var drawn = new List<string>();
        var pending = new Stack<int>([tree.RootNode]);

        while (pending.TryPop(out var node))
        {
            var children = tree.ChildrenOf(node).ToArray();

            drawn.Add(string.Join(
                ' ',
                tree.PathOf(node),
                tree.SizeOf(node),
                tree.LengthOf(node),
                tree.StorageOf(node),
                tree.ModifiedOf(node),
                tree.CreatedOf(node),
                tree.VisibilityOf(node),
                tree.HasUnknownSizeBelow(node),
                string.Join('/', children.Select(tree.NameOf))));

            foreach (var child in children)
            {
                pending.Push(child);
            }
        }

        return drawn;
    }
}
