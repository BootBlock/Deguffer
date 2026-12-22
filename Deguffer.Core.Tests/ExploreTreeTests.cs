using Deguffer.Core.Exploring;
using Deguffer.Core.Scanning;

namespace Deguffer.Core.Tests;

/// <summary>
/// The assembly step both of §5.5's routes share: invert the parent links, total each subtree, and
/// order every child list.
///
/// A mistake here is invisible rather than loud. The picture still draws, every rectangle still has
/// a plausible area, and the only symptom is that a directory is shown smaller than it is — which
/// is the same failure mode <see cref="MftVolumeIndexTests"/> exists for, arriving through the other
/// half of the code.
/// </summary>
public class ExploreTreeTests
{
    // A synthetic profile tree. Paths are invented rather than copied from a real machine.
    private const string Root = @"C:\Users\testuser";

    [Fact]
    public void TotalsEverySubtreeThroughEveryLevelAboveIt()
    {
        var builder = new ExploreTreeBuilder(Root);

        var top = builder.AddChildren(ExploreTreeBuilder.RootNode, [
            Directory("AppData"),
            File("notes.txt", 50),
        ]);

        var appData = top;
        var middle = builder.AddChildren(appData, [Directory("Local")]);
        var local = middle;
        var deep = builder.AddChildren(local, [Directory("npm-cache"), File("settings.json", 200)]);

        builder.AddChildren(deep, [File("a.tgz", 4000), File("b.tgz", 6000)]);

        var tree = builder.Build(ExploreChildOrder.BySize);

        Assert.Equal(10_000, tree.SizeOf(deep));
        Assert.Equal(10_200, tree.SizeOf(local));
        Assert.Equal(10_200, tree.SizeOf(appData));
        Assert.Equal(10_250, tree.TotalBytes);
    }

    /// <summary>
    /// Every level, not only the root's. A treemap packs each row from the largest remaining child,
    /// so a level left unsorted deeper in the tree draws a subtree whose rectangles are in no order
    /// at all — and nothing about the picture says which level went wrong.
    /// </summary>
    [Fact]
    public void OrdersEveryLevelLargestFirst()
    {
        var builder = new ExploreTreeBuilder(Root);

        var top = builder.AddChildren(ExploreTreeBuilder.RootNode, [
            File("small.bin", 10),
            Directory("cache"),
            File("medium.bin", 500),
        ]);

        var cache = top + 1;
        builder.AddChildren(cache, [File("c.tgz", 7), File("a.tgz", 9000), File("b.tgz", 300)]);

        var tree = builder.Build(ExploreChildOrder.BySize);

        Assert.Equal(["cache", "medium.bin", "small.bin"], NamesOfChildren(tree, tree.RootNode));
        Assert.Equal(["a.tgz", "b.tgz", "c.tgz"], NamesOfChildren(tree, cache));
    }

    /// <summary>
    /// Siblings of one size come out in name order whatever order the scan recorded them in, so two
    /// scans of the same disk lay them out alike, and a map moving from one layout to the next does
    /// not show equal siblings trading places. Recorded here against name order: a sort that left
    /// the order it was given, or reversed it, would fail.
    /// </summary>
    [Fact]
    public void EqualSizedSiblingsAreInNameOrderWhateverOrderTheyWereRecordedIn()
    {
        var builder = new ExploreTreeBuilder(Root);

        var first = builder.AddChildren(ExploreTreeBuilder.RootNode, [
            File("delta.bin", 4096),
            File("bravo.bin", 4096),
            File("echo.bin", 4096),
            File("alpha.bin", 4096),
            File("charlie.bin", 4096),
        ]);

        var tree = builder.Build(ExploreChildOrder.BySize);

        Assert.Equal(["alpha.bin", "bravo.bin", "charlie.bin", "delta.bin", "echo.bin"], NamesOfChildren(tree, tree.RootNode));
        Assert.Equal([first + 3, first + 1, first + 4, first, first + 2], tree.ChildrenOf(tree.RootNode).ToArray());
    }

    /// <summary>
    /// Siblings whose names share a long prefix, as a component store's do, or differ only past ASCII,
    /// are in the order their names put them in, in both orders a tree is assembled in. The sort
    /// reaches that order by a key of each name's first characters (<see cref="NameSortKeys"/>), and
    /// these are the names a key alone cannot order.
    /// </summary>
    [Theory]
    [InlineData(ExploreChildOrder.BySize)]
    [InlineData(ExploreChildOrder.ByName)]
    public void EqualSizedSiblingsAlikeForTheirFirstCharactersAreStillInNameOrder(ExploreChildOrder order)
    {
        var builder = new ExploreTreeBuilder(Root);

        builder.AddChildren(ExploreTreeBuilder.RootNode, [
            File("amd64_microsoft-windows-zipfldr.manifest", 4096),
            File("AMD64_Microsoft-Windows-Audio.manifest", 4096),
            File("amd64_microsoft-windows-\u00E9tat.manifest", 4096),
            File("amd64_microsoft-windows-audio.cat", 4096),
            File("r\u00E9sum\u00E9-2.txt", 4096),
            File("r\u00E9sum\u00E9-1.txt", 4096),
            File("amd64_microsoft-windows-b.manifest", 4096),
        ]);

        var tree = builder.Build(order);

        Assert.Equal(
            [
                "amd64_microsoft-windows-audio.cat",
                "AMD64_Microsoft-Windows-Audio.manifest",
                "amd64_microsoft-windows-b.manifest",
                "amd64_microsoft-windows-zipfldr.manifest",
                "amd64_microsoft-windows-\u00E9tat.manifest",
                "r\u00E9sum\u00E9-1.txt",
                "r\u00E9sum\u00E9-2.txt",
            ],
            NamesOfChildren(tree, tree.RootNode));
    }

    /// <summary>
    /// The name order of equal siblings holds in a directory large enough that the runtime sorts it
    /// rather than inserting it, where the sort itself is unstable. Recorded in an order neither
    /// sorted nor reversed, so only the tie-break can put them in name order: a tie broken by
    /// anything else, a hash randomised per process included, would fail.
    /// </summary>
    [Fact]
    public void EqualSizedSiblingsTooManyToInsertAreStillInNameOrder()
    {
        const int Count = 64;

        // 37 shares no factor with 64, so this visits every index once, in an order that is not a run.
        var recorded = Enumerable.Range(0, Count).Select(i => i * 37 % Count).ToArray();
        var builder = new ExploreTreeBuilder(Root);

        var first = builder.AddChildren(
            ExploreTreeBuilder.RootNode, [.. recorded.Select(i => File($"pack-{i:D2}.tgz", 4096))]);

        var tree = builder.Build(ExploreChildOrder.BySize);

        Assert.Equal(
            Enumerable.Range(0, Count).Select(i => $"pack-{i:D2}.tgz"),
            NamesOfChildren(tree, tree.RootNode));
        Assert.Equal(
            Enumerable.Range(0, Count).Select(i => first + Array.IndexOf(recorded, i)),
            tree.ChildrenOf(tree.RootNode).ToArray());
    }

    [Fact]
    public void RebuildsTheFullPathOfADeepNodeAndAnswersTheRootWithItsOwnPath()
    {
        var builder = new ExploreTreeBuilder(Root);

        var node = ExploreTreeBuilder.RootNode;
        foreach (var component in (string[])["AppData", "Local", "npm-cache", "content-v2"])
        {
            node = builder.AddChildren(node, [Directory(component)]);
        }

        var leaf = builder.AddChildren(node, [File("sha512.tgz", 1234)]);
        var tree = builder.Build(ExploreChildOrder.BySize);

        Assert.Equal(Root, tree.PathOf(tree.RootNode));
        Assert.Equal(Path.Combine(Root, @"AppData\Local\npm-cache\content-v2"), tree.PathOf(node));
        Assert.Equal(Path.Combine(Root, @"AppData\Local\npm-cache\content-v2\sha512.tgz"), tree.PathOf(leaf));
    }

    /// <summary>
    /// A <c>node_modules</c> tree is exactly the shape this feature exists to draw, and it is the
    /// shape that overflows a recursive traversal. The depth here is far past anything on a disk on
    /// purpose: a limit that only bites at real depths is one that ships and is met by a user.
    ///
    /// <para>Three traversals are exercised at once, because all three walk the same chain and any
    /// one of them written recursively takes the process down rather than failing a test:
    /// the top-down ordering, the roll-up that rides on it, and <see cref="ExploreTree.PathOf"/>.
    /// </para>
    /// </summary>
    [Fact]
    public void TotalsAndWalksATreeFarDeeperThanAnyStackWouldTake()
    {
        const int levels = 100_000;

        var builder = new ExploreTreeBuilder(Root);
        var node = ExploreTreeBuilder.RootNode;

        for (var level = 0; level < levels; level++)
        {
            node = builder.AddChildren(node, [Directory("node_modules")]);
        }

        builder.AddChildren(node, [File("index.js", 512)]);

        var tree = builder.Build(ExploreChildOrder.BySize);

        Assert.Equal(512, tree.TotalBytes);
        Assert.Equal(levels, tree.PathOf(node).Split(Path.DirectorySeparatorChar).Count(c => c == "node_modules"));
    }

    [Fact]
    public void ReportsNoUnknownSizesForATreeThatWasFullyMeasured()
    {
        var builder = new ExploreTreeBuilder(Root);

        var top = builder.AddChildren(ExploreTreeBuilder.RootNode, [Directory("cache")]);
        builder.AddChildren(top, [File("a.tgz", 4096)]);

        Assert.False(builder.Build(ExploreChildOrder.BySize).HasUnknownSizes);
    }

    /// <summary>
    /// One node the scan could not size makes every total above it a lower bound, all the way to the
    /// root. Reporting the root's figure as a measurement is the one thing a size picture must not
    /// do — and the node that could not be sized is usually several levels down, where nothing above
    /// it would otherwise hear about it.
    /// </summary>
    [Fact]
    public void CarriesAnUnknownSizeUpEveryLevelToTheRoot()
    {
        var builder = new ExploreTreeBuilder(Root);

        var top = builder.AddChildren(ExploreTreeBuilder.RootNode, [Directory("cache"), Directory("logs")]);
        var cache = top;
        var logs = top + 1;

        var nested = builder.AddChildren(cache, [Directory("content-v2")]);
        builder.AddChildren(logs, [File("a.log", 10)]);

        builder.MarkSizeUnknown(nested);

        var tree = builder.Build(ExploreChildOrder.BySize);

        Assert.True(tree.HasUnknownSizeBelow(nested));
        Assert.True(tree.HasUnknownSizeBelow(cache));
        Assert.True(tree.HasUnknownSizes);
        Assert.False(tree.HasUnknownSizeBelow(logs));
    }

    /// <summary>
    /// A table read from a live volume holds records whose parent chain never reaches the root — a
    /// directory removed mid-read leaves its children pointing at a record that has been reused, and
    /// two of those can point at each other. Totalling one into anything would attribute bytes to a
    /// directory that does not contain them, and a cycle would stop the traversal terminating at
    /// all.
    ///
    /// <para>Built through <see cref="ExploreTree.Create"/> rather than the builder, because the
    /// builder cannot express it: everything it records hangs off something it already recorded.
    /// </para>
    /// </summary>
    [Fact]
    public void CountsNothingThatCannotBeReachedFromTheRoot()
    {
        // 3 and 4 are each other's parent: present, sized, and reachable from nothing. 5 is a slot
        // no reader filled, which is what a free record looks like.
        var names = new NamePool();
        int[] nameNumbers = [.. new[] { "testuser", "cache", "a.tgz", "orphan", "orphan-parent", "" }.Select(name => names.Intern(name))];
        const ExploreNodeFlags folder = ExploreNodeFlags.Directory | ExploreNodeFlags.Present;

        var tree = ExploreTree.Create(
            Root,
            rootNode: 0,
            nameNumbers,
            names.Freeze(),
            parents: [0, 0, 1, 4, 3, 0],
            sizes: [0, 0, 100, 500, 700, 900],
            lengths: [0, 0, 150, 500, 700, 900],
            storage: new FileStorage[6],
            flags: [folder, folder, ExploreNodeFlags.Present, folder, folder, ExploreNodeFlags.None],
            created: new ExploreTimestamp[6],
            modified: new ExploreTimestamp[6],
            visibility: new FileVisibility[6],
            childOrder: ExploreChildOrder.BySize, ct: TestContext.Current.CancellationToken);

        Assert.Equal(100, tree.TotalBytes);
        Assert.Equal(150, tree.TotalLength);
        Assert.Equal(["cache"], NamesOfChildren(tree, tree.RootNode));
    }

    /// <summary>
    /// What <see cref="ExploreChildOrder.ByName"/> is for, as an assertion: two snapshots of one
    /// scan, taken as a directory below fills in, order the root's children identically.
    /// </summary>
    [Fact]
    public void ANameOrderedTreeKeepsItsSiblingsWhereTheyAreAsTheyGrow()
    {
        var builder = GrowingScan(out var cache);

        var early = builder.Build(ExploreChildOrder.ByName);

        // The walk reaches the cache, which turns out to hold more than everything else together.
        builder.AddChildren(cache, [File("big.bin", 9_000_000)]);

        var later = builder.Build(ExploreChildOrder.ByName);

        Assert.Equal(["apps", "cache", "zzz.bin"], NamesOfChildren(early, early.RootNode));
        Assert.Equal(["apps", "cache", "zzz.bin"], NamesOfChildren(later, later.RootNode));
        Assert.Equal(ExploreChildOrder.ByName, later.ChildOrder);
    }

    /// <summary>
    /// The same two snapshots under a size order, which is the churn the name order exists to stop.
    /// Stated as its own test rather than left implied, because a stability test that would pass
    /// against either order proves nothing — every sibling here changes place between the two.
    /// </summary>
    [Fact]
    public void ASizeOrderedTreeRearrangesItselfAsItsChildrenGrow()
    {
        var builder = GrowingScan(out var cache);

        var early = builder.Build(ExploreChildOrder.BySize);

        builder.AddChildren(cache, [File("big.bin", 9_000_000)]);

        var later = builder.Build(ExploreChildOrder.BySize);

        Assert.Equal(["zzz.bin", "apps", "cache"], NamesOfChildren(early, early.RootNode));
        Assert.Equal(["cache", "zzz.bin", "apps"], NamesOfChildren(later, later.RootNode));
        Assert.Equal(ExploreChildOrder.BySize, later.ChildOrder);
    }

    /// <summary>
    /// Compared without regard to case, because a directory holding <c>Apps</c> and <c>zzz.bin</c>
    /// drawn in ordinal order puts every capitalised name before every lower-case one — which reads
    /// as no order at all to somebody looking at the list.
    /// </summary>
    [Fact]
    public void ANameOrderIgnoresCase()
    {
        var builder = new ExploreTreeBuilder(Root);

        // Every capital letter sorts ahead of every lower-case one ordinally, so this is the
        // order that separates the two comparisons rather than one they agree on.
        builder.AddChildren(ExploreTreeBuilder.RootNode, [
            File("Zebra.bin", 10),
            File("apples.bin", 10),
            File("mangoes.bin", 10),
            File("Bananas.bin", 10),
        ]);

        var tree = builder.Build(ExploreChildOrder.ByName);

        Assert.Equal(
            ["apples.bin", "Bananas.bin", "mangoes.bin", "Zebra.bin"],
            NamesOfChildren(tree, tree.RootNode));
    }

    /// <summary>
    /// A scan part way through a directory that is about to dwarf its siblings. The root holds one
    /// of each thing a walk records — a directory already measured, a directory not yet descended
    /// into, and a file — and <paramref name="cache"/> is the one still to fill in.
    /// </summary>
    private static ExploreTreeBuilder GrowingScan(out int cache)
    {
        var builder = new ExploreTreeBuilder(Root);

        var top = builder.AddChildren(ExploreTreeBuilder.RootNode, [
            Directory("apps"),
            Directory("cache"),
            File("zzz.bin", 5000),
        ]);

        builder.AddChildren(top, [File("a.bin", 100)]);

        cache = top + 1;
        return builder;
    }

    /// <summary>
    /// A directory reports the newest write anywhere at or below it, not its own timestamp.
    ///
    /// <para>The distinction is the whole reason the roll-up exists. NTFS moves a directory's own
    /// timestamp when an entry is added, removed or renamed and leaves it alone when an entry's
    /// contents change — so <c>node_modules</c> whose layout was fixed two years ago and whose files
    /// were rewritten this morning reads as two years idle from its own date. That is the reading
    /// §8's first open question needed, and it is the one that would invite a deletion.</para>
    ///
    /// <para>Every level above is asserted, not only the one holding the file. A roll-up that
    /// stopped at the parent would pass on the deepest directory and leave the drive root dated by
    /// whenever Windows was installed.</para>
    /// </summary>
    [Fact]
    public void ADirectoryIsDatedByTheNewestWriteBeneathItAtEveryLevel()
    {
        var builder = new ExploreTreeBuilder(Root, Stamp(At(2019, 1, 1)), Stamp(At(2019, 1, 1)));

        var top = builder.AddChildren(ExploreTreeBuilder.RootNode, [
            Directory("AppData", made: At(2020, 1, 1), touched: At(2020, 6, 1)),
        ]);

        var cache = builder.AddChildren(top, [
            Directory("npm-cache", made: At(2021, 1, 1), touched: At(2021, 6, 1)),
        ]);

        builder.AddChildren(cache, [
            File("old.tgz", 100, made: At(2022, 1, 1), touched: At(2022, 1, 1)),
            File("new.tgz", 100, made: At(2021, 1, 1), touched: At(2024, 9, 30)),
        ]);

        var tree = builder.Build(ExploreChildOrder.BySize);

        foreach (var node in new[] { tree.RootNode, top, cache })
        {
            Assert.Equal(At(2024, 9, 30), tree.ModifiedOf(node).Utc);
        }
    }

    /// <summary>
    /// A creation date is the one of the three rolled-up facts that means something on its own, so
    /// it stays the node's own. A directory made in 2020 is a 2020 directory however new the file
    /// somebody dropped into it this morning, and that is what tells the age of an installation
    /// apart from the age of its contents.
    /// </summary>
    [Fact]
    public void ACreationDateIsNeverRolledUp()
    {
        var builder = new ExploreTreeBuilder(Root, Stamp(At(2019, 1, 1)), Stamp(At(2019, 1, 1)));

        var top = builder.AddChildren(ExploreTreeBuilder.RootNode, [
            Directory("AppData", made: At(2020, 1, 1), touched: At(2020, 1, 1)),
        ]);

        builder.AddChildren(top, [File("new.tgz", 100, made: At(2024, 9, 30), touched: At(2024, 9, 30))]);

        var tree = builder.Build(ExploreChildOrder.BySize);

        Assert.Equal(At(2020, 1, 1), tree.CreatedOf(top).Utc);
        Assert.Equal(At(2019, 1, 1), tree.CreatedOf(tree.RootNode).Utc);

        // And the modified date did move, so the assertion above is about the creation date rather
        // than about a tree in which nothing was carried at all.
        Assert.Equal(At(2024, 9, 30), tree.ModifiedOf(top).Utc);
    }

    /// <summary>
    /// One child nothing could date must not undate the directory holding it. Unknown is the
    /// smallest value there is, so it loses to every real date without needing a case of its own —
    /// and a folder reported as undated because one file in it was unreadable is a column the user
    /// stops trusting.
    /// </summary>
    [Fact]
    public void AnUndatedChildDoesNotUndateThePathAboveIt()
    {
        var builder = new ExploreTreeBuilder(Root);

        var top = builder.AddChildren(ExploreTreeBuilder.RootNode, [Directory("cache")]);

        builder.AddChildren(top, [
            File("dated.tgz", 100, made: At(2023, 5, 5), touched: At(2023, 5, 5)),
            File("undated.tgz", 100),
        ]);

        var tree = builder.Build(ExploreChildOrder.BySize);

        Assert.Equal(At(2023, 5, 5), tree.ModifiedOf(top).Utc);

        // The undated child still says so for itself. Inheriting its parent's answer would put a
        // date on something nothing dated.
        var undated = tree.ChildrenOf(top).ToArray().Single(n => tree.NameOf(n) == "undated.tgz");

        Assert.False(tree.ModifiedOf(undated).IsKnown);
    }

    /// <summary>
    /// A tree in which nothing carried a date at all stays undated, rather than acquiring one from
    /// the zero the arrays start at. The start of the Windows epoch in an age column is the oldest
    /// invitation there is to delete something.
    /// </summary>
    [Fact]
    public void ATreeWithNoDatesAtAllReportsNone()
    {
        var builder = new ExploreTreeBuilder(Root);

        builder.AddChildren(ExploreTreeBuilder.RootNode, [File("a.tgz", 100)]);

        var tree = builder.Build(ExploreChildOrder.BySize);

        Assert.False(tree.ModifiedOf(tree.RootNode).IsKnown);
        Assert.False(tree.CreatedOf(tree.RootNode).IsKnown);
    }

    /// <summary>
    /// Assembling a tree allocates what the finished tree keeps and one order array, and nothing
    /// that grows: a walk assembles a tree on every snapshot, and on a disk of millions of nodes a
    /// list doubling through the large object heap, a cursor array or a key array per directory is
    /// a hundred megabytes thrown away each time.
    ///
    /// <para>What is kept is the child starts and the child list, four bytes a node each. The order
    /// is four more, so twelve in all, and the bound leaves one for the key buffer and the tree
    /// itself. A tree whose every node is reached keeps the arrays it was handed, so nothing is
    /// copied for one. The sort's name keys are sixteen bytes a distinct name rather than a node, and
    /// this tree's files share one name.</para>
    /// </summary>
    [Theory]
    [InlineData(ExploreChildOrder.BySize)]
    [InlineData(ExploreChildOrder.ByName)]
    public void AssemblingATreeAllocatesNothingThatGrowsOrRepeatsPerDirectory(ExploreChildOrder order)
    {
        const int folders = 1_000;
        const int filesInEach = 100;
        const int count = 1 + folders + (folders * filesInEach);

        new FoldersOfFiles(folders, filesInEach).Assemble(order);

        var fixture = new FoldersOfFiles(folders, filesInEach);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var tree = fixture.Assemble(order);
        var perNode = (GC.GetAllocatedBytesForCurrentThread() - before) / count;

        Assert.Equal(folders * filesInEach, tree.TotalBytes);
        Assert.Equal(filesInEach, tree.ChildrenOf(1).Length);

        // From twelve, so that a measurement that missed the large object heap, where every one
        // of these arrays is, fails rather than passing at nothing.
        Assert.InRange(perNode, 12, 13);
    }

    /// <summary>
    /// A tree that leaves nodes out keeps a copy of every column for the nodes it keeps, and that copy
    /// is what an Explore tree costs for as long as it is shown. The file table's reader always
    /// leaves nodes out, because it sizes its arrays to the whole volume.
    ///
    /// <para>The copies are the name number, parent, created and modified times at four bytes each,
    /// the size and length at eight, and the storage, visibility and flags at a byte each: 35. The
    /// child links are copied at eight, and the renumbering's two maps are eight more. The links and
    /// order made before anything is left out are the twelve that
    /// <see cref="AssemblingATreeAllocatesNothingThatGrowsOrRepeatsPerDirectory"/> counts, for 63 in
    /// all, and the bound leaves one for the key buffer and the tree itself as that test does. A
    /// <c>bool[]</c> for each flag was two bytes a node more.</para>
    /// </summary>
    [Fact]
    public void ATreeThatLeavesNodesOutKeepsOneByteOfFlagsANode()
    {
        const int folders = 1_000;
        const int filesInEach = 100;
        const int reached = 1 + folders + (folders * filesInEach);

        new FoldersOfFiles(folders, filesInEach, unreached: 1).Assemble(ExploreChildOrder.BySize);

        var fixture = new FoldersOfFiles(folders, filesInEach, unreached: 1);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var tree = fixture.Assemble(ExploreChildOrder.BySize);
        var perNode = (GC.GetAllocatedBytesForCurrentThread() - before) / reached;

        Assert.Equal(reached, tree.NodeCount);
        Assert.Equal(folders * filesInEach, tree.TotalBytes);
        Assert.InRange(perNode, 63, 64);
    }

    /// <summary>
    /// A root holding <c>folders</c> folders of <c>filesInEach</c> one-byte files each, as the arrays
    /// a reader hands to <see cref="ExploreTree.Create"/>, made before anything is measured. The
    /// <c>unreached</c> nodes after them are present but each its own parent, as a record the file
    /// table holds outside the scan's root is.
    /// </summary>
    private sealed class FoldersOfFiles
    {
        private readonly int[] _nameNumbers;
        private readonly NamePool.Frozen _names;
        private readonly int[] _parents;
        private readonly int[] _nameRanks;
        private readonly long[] _sizes;
        private readonly ExploreNodeFlags[] _flags;
        private readonly long[] _lengths;
        private readonly FileStorage[] _storage;
        private readonly ExploreTimestamp[] _created;
        private readonly ExploreTimestamp[] _modified;
        private readonly FileVisibility[] _visibility;

        public FoldersOfFiles(int folders, int filesInEach, int unreached = 0)
        {
            var reached = 1 + folders + (folders * filesInEach);
            var count = reached + unreached;
            _nameNumbers = new int[count];
            _parents = new int[count];
            _nameRanks = new int[count];
            _sizes = new long[count];
            _flags = new ExploreNodeFlags[count];
            _lengths = new long[count];
            _storage = new FileStorage[count];
            _created = new ExploreTimestamp[count];
            _modified = new ExploreTimestamp[count];
            _visibility = new FileVisibility[count];

            Array.Fill(_flags, ExploreNodeFlags.Present);

            for (var node = reached; node < count; node++)
            {
                _parents[node] = node;
            }

            var names = new NamePool();
            Array.Fill(_nameNumbers, names.Intern("f"));
            _names = names.Freeze();

            for (var folder = 0; folder < folders; folder++)
            {
                var node = 1 + folder;
                _nameRanks[node] = folder;
                _flags[node] |= ExploreNodeFlags.Directory;

                for (var file = 0; file < filesInEach; file++)
                {
                    var leaf = 1 + folders + (folder * filesInEach) + file;
                    _parents[leaf] = node;
                    _nameRanks[leaf] = file;
                    _sizes[leaf] = 1;
                }
            }
        }

        /// <summary>Once only: assembling totals each subtree into the arrays.</summary>
        public ExploreTree Assemble(ExploreChildOrder order) =>
            ExploreTree.Create(
                Root, 0, _nameNumbers, _names, _parents, _sizes, _lengths, _storage, _flags,
                _created, _modified, _visibility, order,
                new TreeAssemblyOptions(NameRanks: order is ExploreChildOrder.ByName ? _nameRanks : null));
    }

    private static DateTime At(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static ExploreChild Directory(string name, DateTime? made = null, DateTime? touched = null) =>
        new(name, IsDirectory: true, IsLink: false, Size: 0, Stamp(made), Stamp(touched));

    private static ExploreChild File(string name, long size, DateTime? made = null, DateTime? touched = null) =>
        new(name, IsDirectory: false, IsLink: false, size, Stamp(made), Stamp(touched));

    private static ExploreTimestamp Stamp(DateTime? when) =>
        when is { } value ? ExploreTimestamp.FromUtc(value) : ExploreTimestamp.Unknown;

    private static List<string> NamesOfChildren(ExploreTree tree, int node)
    {
        var names = new List<string>();

        foreach (var child in tree.ChildrenOf(node))
        {
            names.Add(tree.NameOf(child));
        }

        return names;
    }
}
