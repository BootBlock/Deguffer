using System.Runtime.CompilerServices;
using Deguffer.Core.Execution;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The items Windows' Recycle Bin cannot take, which the shell deletes outright while it reports
/// success, so they never reach it (§7.1, §7.4: a removal the bin will not take fails, and is never
/// deleted outright in its place).
/// </summary>
public sealed class RecycleBinReachTests : IDisposable
{
    private const string VolumeName = @"\\?\Volume{11111111-2222-3333-4444-555555555555}\";

    private const string BinKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{11111111-2222-3333-4444-555555555555}";

    private readonly TempDirectory _temp = new();

    /// <summary>A volume whose bin may hold a gigabyte, so only the paths decide.</summary>
    private readonly RecycleBinReach _reach;

    public RecycleBinReachTests() => _reach = Reach(Limit(megabytes: 1024));

    public void Dispose() => _temp.Dispose();

    /// <summary>What the bin on the volume the scratch tree is on can take, as <paramref name="settings"/> say.</summary>
    /// <param name="held">What the bin holds, or null where Windows will not say; empty where not given.</param>
    /// <param name="fs">What a folder is listed through; the real filesystem where not given.</param>
    /// <param name="threads">How many folders are listed at once.</param>
    private RecycleBinReach Reach(FakeUserEnvironment settings, Func<string, long?>? held = null, IFileSystem? fs = null, int threads = 4) =>
        new(
            new FakeVolumeInventory().With(_temp.Path + Path.DirectorySeparatorChar, volumeName: VolumeName),
            new RecycleBinRooms(held ?? (_ => 0), settings),
            fs ?? WindowsFileSystem.Default,
            new WalkTuning(threads, WalkTuning.MinimumListingBuffer));

    private static FakeUserEnvironment Limit(int megabytes, bool keepsNothing = false) =>
        new FakeUserEnvironment(Path.GetTempPath())
            .WithRegistryNumber(BinKey, "MaxCapacity", megabytes)
            .WithRegistryNumber(BinKey, "NukeOnDelete", keepsNothing ? 1 : 0);

    /// <summary>
    /// The shell drops trailing dots from every name on a path it parses, and trailing spaces from
    /// the last, so a
    /// <c>report.</c> handed to the bin moves the <c>report</c> beside it, and a file inside
    /// <c>sub.</c> moves its namesake inside <c>sub</c>. Each is refused, and the sibling whose name
    /// the shell reads correctly is still taken.
    /// </summary>
    [Theory]
    [InlineData("report.", "report")]
    [InlineData("notes ", "notes")]
    [InlineData(@"sub.\report", @"sub\report")]
    [InlineData(@"sub..\report", @"sub\report")]
    public void AnItemWithANameTheShellRereadsIsRefused(string name, string read)
    {
        var item = Path.Combine(_temp.Path, name);
        var sibling = Path.Combine(_temp.Path, read);

        foreach (var file in new[] { item, sibling })
        {
            Directory.CreateDirectory(LongPath.Extended(Path.GetDirectoryName(file)!));
            File.WriteAllText(LongPath.Extended(file), "x");
        }

        Assert.True(File.Exists(LongPath.Extended(item)), "the fixture holds the name as spelled");
        Assert.Contains("ends in a dot or a space", _reach.WhyNot([item], TestContext.Current.CancellationToken).Single());
        Assert.Null(_reach.WhyNot([sibling], TestContext.Current.CancellationToken).Single());
    }

    /// <summary>
    /// The shell keeps a trailing space on a folder above the item, so such an item is taken: the
    /// refusal above is for names the shell rereads, not every unusual one.
    /// </summary>
    [Fact]
    public void AnItemInAFolderWhoseNameEndsInASpaceIsTaken()
    {
        var item = Path.Combine(_temp.Path, "sp ", "report");
        Directory.CreateDirectory(LongPath.Extended(Path.GetDirectoryName(item)!));
        File.WriteAllText(LongPath.Extended(item), "x");

        Assert.Null(_reach.WhyNot([item], TestContext.Current.CancellationToken).Single());
    }

    [Fact]
    public void AFileWhosePathIsTheLongestTheBinTakesIsTaken()
    {
        var file = FileOfLength(RecycleBinReach.LongestPath, "file");

        Assert.Null(_reach.WhyNot([file], TestContext.Current.CancellationToken).Single());
    }

    [Fact]
    public void AFileWhosePathIsOneCharacterLongerIsRefused()
    {
        var file = FileOfLength(RecycleBinReach.LongestPath + 1, "file");

        Assert.Contains("260 characters long", _reach.WhyNot([file], TestContext.Current.CancellationToken).Single());
    }

    /// <summary>
    /// The shell deletes a folder outright, whole, when one path anywhere inside it is too long, so
    /// a folder whose own path is short is refused for what it holds.
    /// </summary>
    [Fact]
    public void AFolderHoldingAPathTooLongForTheBinIsRefused()
    {
        var folder = _temp.CreateDirectory("folder");
        _temp.CreateFile(10, "folder", "short.txt");
        FileOfLength(RecycleBinReach.LongestPath + 1, Path.Combine("folder", "deep"));

        Assert.Contains("whose path is 260 characters long", _reach.WhyNot([folder], TestContext.Current.CancellationToken).Single());
    }

    [Fact]
    public void AFolderWhosePathsAreAllShortEnoughIsTaken()
    {
        var folder = _temp.CreateDirectory("folder");
        FileOfLength(RecycleBinReach.LongestPath, Path.Combine("folder", "deep"));
        LongNamedFile(folder, RecycleBinReach.LongestPath);

        Assert.Null(_reach.WhyNot([folder], TestContext.Current.CancellationToken).Single());
    }

    /// <summary>
    /// The walk of a folder is of everything inside it, and a confirmation waits on it, so it stops
    /// when it is cancelled rather than answering.
    /// </summary>
    [Fact]
    public void TheWalkOfAFolderStopsWhenCancelled()
    {
        var folder = _temp.CreateDirectory("folder");
        _temp.CreateFile(10, "folder", "short.txt");

        Assert.Throws<OperationCanceledException>(() => _reach.WhyNot([folder], new CancellationToken(canceled: true)));
    }

    /// <summary>The shell's bin hands its caller's token to the walk, so a confirmation can stop it.</summary>
    [Fact]
    public void TheShellsBinStopsItsWalkWhenCancelled()
    {
        var folder = _temp.CreateDirectory("folder");
        _temp.CreateFile(10, "folder", "short.txt");
        var bin = new ShellRecycleBin(StandInShell.NeverAsked([]), _reach);

        Assert.Throws<OperationCanceledException>(() => bin.WhyItCannotTake([folder], new CancellationToken(canceled: true)));
    }

    /// <summary>A link inside a folder is moved as a link, so what lies on its far side is not the folder's.</summary>
    [Fact]
    public void ALinkInsideAFolderIsNotLookedThrough()
    {
        var folder = _temp.CreateDirectory("folder");
        var target = _temp.CreateDirectory("target");
        FileOfLength(RecycleBinReach.LongestPath + 40, Path.Combine("target", "deep"));
        var link = Path.Combine(folder, "link");
        Junction.ToDirectory(link, target);
        var fs = new RecordingFileSystem(WindowsFileSystem.Default);

        Assert.Null(Reach(Limit(megabytes: 1024), fs: fs).WhyNot([folder], TestContext.Current.CancellationToken).Single());
        Assert.DoesNotContain(fs.Listed, listed => LongPath.Display(listed).StartsWith(link, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The shell deletes outright a file longer than its drive's bin can hold, and compares the length.</summary>
    [Fact]
    public void AFileLongerThanItsBinsLimitIsRefusedAndOneAsLongIsTaken()
    {
        var reach = Reach(Limit(megabytes: 1));
        var fits = _temp.CreateFile(1024 * 1024, "fits.bin");
        var over = _temp.CreateFile(1024 * 1024 + 1, "over.bin");

        Assert.Null(reach.WhyNot([fits], TestContext.Current.CancellationToken).Single());
        Assert.Contains("more than this drive's Recycle Bin can hold", reach.WhyNot([over], TestContext.Current.CancellationToken).Single());
    }

    /// <summary>The shell deletes a folder outright, whole, where its files together are longer than the bin can hold.</summary>
    [Fact]
    public void AFolderWhoseFilesTogetherAreLongerThanItsBinsLimitIsRefused()
    {
        var reach = Reach(Limit(megabytes: 1));
        var folder = _temp.CreateDirectory("folder");
        _temp.CreateFile(600 * 1024, "folder", "a.bin");
        _temp.CreateFile(600 * 1024, "folder", "inner", "b.bin");

        Assert.Contains("more than this drive's Recycle Bin can hold", reach.WhyNot([folder], TestContext.Current.CancellationToken).Single());
    }

    /// <summary>A folder whose files together are exactly as long as its bin's limit is taken, in whatever folders they are.</summary>
    [Fact]
    public void AFolderWhoseFilesTogetherAreAsLongAsItsBinsLimitIsTaken()
    {
        var folder = _temp.CreateDirectory("folder");
        _temp.CreateFile(512 * 1024, "folder", "a.bin");
        _temp.CreateFile(256 * 1024, "folder", "inner", "b.bin");
        _temp.CreateFile(256 * 1024, "folder", "other", "c.bin");

        Assert.Null(Reach(Limit(megabytes: 1)).WhyNot([folder], TestContext.Current.CancellationToken).Single());
    }

    /// <summary>
    /// Where nothing shows what the bin can take, the item is refused: a bin with no limit Windows
    /// will say, a drive with no bin Windows will describe (a removable drive has none), and a drive
    /// this cannot place. The shell would delete the item outright if the bin could not take it.
    /// </summary>
    [Fact]
    public void AnItemIsRefusedWhereNothingShowsItsBinCanTakeIt()
    {
        var file = _temp.CreateFile(10, "small.bin");
        var noSettings = new FakeUserEnvironment(Path.GetTempPath());

        Assert.Contains("would not say how much", Reach(noSettings).WhyNot([file], TestContext.Current.CancellationToken).Single());
        Assert.Contains("or the drive has none", Reach(Limit(megabytes: 1024), held: _ => null).WhyNot([file], TestContext.Current.CancellationToken).Single());
        Assert.Contains(
            "cannot tell which drive",
            new RecycleBinReach(new FakeVolumeInventory(), new RecycleBinRooms(_ => 0, Limit(1024)), WindowsFileSystem.Default, WalkTuning.Default)
                .WhyNot([file], TestContext.Current.CancellationToken).Single());
    }

    /// <summary>
    /// A bin that refuses the item whatever it holds is asked about before the walk, so a folder of any
    /// size is refused without one listing.
    /// </summary>
    [Theory]
    [InlineData("no limit")]
    [InlineData("no bin")]
    [InlineData("keeps nothing")]
    [InlineData("no drive")]
    public void AFolderABinRefusesWhateverItHoldsIsRefusedWithoutBeingListed(string bin)
    {
        var folder = _temp.CreateDirectory("folder");
        _temp.CreateFile(10, "folder", "inner", "a.bin");
        var fs = new RecordingFileSystem(WindowsFileSystem.Default);

        var reach = bin switch
        {
            "no limit" => Reach(new FakeUserEnvironment(Path.GetTempPath()), fs: fs),
            "no bin" => Reach(Limit(megabytes: 1024), held: _ => null, fs: fs),
            "keeps nothing" => Reach(Limit(megabytes: 1024, keepsNothing: true), fs: fs),
            _ => new RecycleBinReach(new FakeVolumeInventory(), new RecycleBinRooms(_ => 0, Limit(1024)), fs, WalkTuning.Default),
        };

        Assert.NotNull(reach.WhyNot([folder], TestContext.Current.CancellationToken).Single());
        Assert.Empty(fs.Listed);
    }

    /// <summary>
    /// The walk stops once the folder's files together pass the bin's limit, so a folder larger than
    /// its bin is not read to its last file. The first listing passes it here, and the folders it holds
    /// are never listed.
    /// </summary>
    [Fact]
    public void TheWalkOfAFolderStopsOnceItsFilesPassTheBinsLimit()
    {
        var folder = _temp.CreateDirectory("folder");
        _temp.CreateFile(600 * 1024, "folder", "a.bin");
        _temp.CreateFile(600 * 1024, "folder", "b.bin");

        for (var i = 0; i < 20; i++)
        {
            _temp.CreateFile(10, "folder", $"inner{i}", "c.bin");
        }

        var fs = new RecordingFileSystem(WindowsFileSystem.Default);

        Assert.Contains("more than this drive's Recycle Bin can hold", Reach(Limit(megabytes: 1), fs: fs).WhyNot([folder], TestContext.Current.CancellationToken).Single());
        Assert.Single(fs.Listed);
    }

    /// <summary>
    /// The walk stops at the first path too long for the bin, so the folders beside the one holding it
    /// are never listed. On one thread, which lists the first folder found first, so the count is exact.
    /// </summary>
    [Fact]
    public void TheWalkOfAFolderStopsAtAPathTooLongForTheBin()
    {
        var folder = _temp.CreateDirectory("folder");
        LongNamedFile(_temp.CreateDirectory("folder", "a"), RecycleBinReach.LongestPath + 1);

        for (var i = 0; i < 20; i++)
        {
            _temp.CreateFile(10, "folder", $"inner{i}", "c.bin");
        }

        var fs = new RecordingFileSystem(WindowsFileSystem.Default);

        Assert.Contains("whose path is 260 characters long", Reach(Limit(megabytes: 1024), fs: fs, threads: 1).WhyNot([folder], TestContext.Current.CancellationToken).Single());
        Assert.Equal(2, fs.Listed.Count);
    }

    /// <summary>
    /// Where one listing both holds a path too long and takes the folder past the bin's limit, the
    /// path is given. The folder is refused either way: which reason is given where two apply in
    /// different folders depends on which the walk meets first.
    /// </summary>
    [Fact]
    public void AListingHoldingBothAPathTooLongAndTooMuchGivesThePath()
    {
        var folder = _temp.CreateDirectory("folder");
        _temp.CreateFile(1024 * 1024 + 1, "folder", "a.bin");
        LongNamedFile(folder, RecycleBinReach.LongestPath + 1);

        Assert.Contains("whose path is 260 characters long", Reach(Limit(megabytes: 1)).WhyNot([folder], TestContext.Current.CancellationToken).Single());
    }

    /// <summary>A folder, not only a file, whose path is too long for the bin refuses the folder holding it.</summary>
    [Fact]
    public void AFolderHoldingAFolderWhosePathIsTooLongForTheBinIsRefused()
    {
        var folder = _temp.CreateDirectory("folder");
        var inner = Path.Combine(folder, new string('d', RecycleBinReach.LongestPath + 1 - folder.Length - 1));
        Directory.CreateDirectory(LongPath.Extended(inner));

        Assert.Contains("whose path is 260 characters long", _reach.WhyNot([folder], TestContext.Current.CancellationToken).Single());
    }

    /// <summary>
    /// A folder Windows refuses to list, wholly or part-way through, refuses the folder holding it with
    /// the folder named, as a listing that threw did.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFolderTheListingRefusesIsNamedInTheRefusal(bool partWay)
    {
        var folder = _temp.CreateDirectory("folder");
        var inner = _temp.CreateDirectory("folder", "inner");
        _temp.CreateFile(10, "folder", "inner", "a.bin");
        var reach = Reach(Limit(megabytes: 1024), fs: new UnlistableFileSystem(WindowsFileSystem.Default, inner, partWay));

        Assert.StartsWith($"Windows would not list '{inner}'", reach.WhyNot([folder], TestContext.Current.CancellationToken).Single(), StringComparison.Ordinal);
    }

    /// <summary>§6.3: every folder is listed in the extended form, so a path past MAX_PATH is not cut short.</summary>
    [Fact]
    public void EveryFolderIsListedInTheExtendedForm()
    {
        var folder = _temp.CreateDirectory("folder");
        _temp.CreateFile(10, "folder", "inner", "a.bin");
        var fs = new RecordingFileSystem(WindowsFileSystem.Default);

        Assert.Null(Reach(Limit(megabytes: 1024), fs: fs).WhyNot([folder], TestContext.Current.CancellationToken).Single());
        Assert.Equal(2, fs.Listed.Count);
        Assert.All(fs.Listed, listed => Assert.StartsWith(@"\\?\", listed, StringComparison.Ordinal));
    }

    /// <summary>A folder Windows will not list all the way down may hold a path the bin cannot take, so it is refused.</summary>
    [Fact]
    public void AFolderWindowsWillNotListAllTheWayDownIsRefused()
    {
        var folder = _temp.CreateDirectory("folder");
        var inner = _temp.CreateDirectory("folder", "inner");
        _temp.CreateFile(10, "folder", "inner", "a.bin");

        using var denied = new DeniedDirectory(inner);

        Assert.Contains("would not list", _reach.WhyNot([folder], TestContext.Current.CancellationToken).Single());
    }

    [Fact]
    public void NothingGoesToABinSetToKeepNothing()
    {
        var file = _temp.CreateFile(10, "small.bin");

        Assert.Contains("set to delete what it is sent", Reach(Limit(megabytes: 1024, keepsNothing: true)).WhyNot([file], TestContext.Current.CancellationToken).Single());
    }

    /// <summary>
    /// A list is answered item by item, each with its own reason, from one reading of each volume's
    /// bin: one for a volume reached through two of its mount points, and one for a second volume
    /// mounted at a folder, whose limit Windows does not say.
    /// </summary>
    [Fact]
    public void AListIsAnsweredItemByItemFromOneReadingOfEachVolumesBin()
    {
        var root = _temp.Path + Path.DirectorySeparatorChar;
        var alias = _temp.CreateDirectory("alias") + Path.DirectorySeparatorChar;
        var other = _temp.CreateDirectory("other") + Path.DirectorySeparatorChar;
        var fits = _temp.CreateFile(1024 * 1024, "fits.bin");
        var over = _temp.CreateFile(1024 * 1024 + 1, "over.bin");
        var throughAlias = _temp.CreateFile(10, "alias", "small.bin");
        var onOther = _temp.CreateFile(10, "other", "small.bin");
        List<string> read = [];
        var reach = new RecycleBinReach(
            new FakeVolumeInventory().With(root, alsoMountedAt: [alias], volumeName: VolumeName).With(other),
            new RecycleBinRooms(volume => { read.Add(volume); return 0; }, Limit(megabytes: 1)),
            WindowsFileSystem.Default,
            WalkTuning.Default);

        var answers = reach.WhyNot([fits, over, onOther, throughAlias, Path.Combine(_temp.Path, "gone.bin")], TestContext.Current.CancellationToken);

        Assert.Null(answers[0]);
        Assert.Contains("more than this drive's Recycle Bin can hold", answers[1], StringComparison.Ordinal);
        Assert.Contains("would not say how much", answers[2], StringComparison.Ordinal);
        Assert.Null(answers[3]);
        Assert.Null(answers[4]);
        Assert.Equal([VolumeName, other], read);
    }

    /// <summary>
    /// The shell never sees an item the bin cannot take, so it cannot delete it outright, and the item
    /// beside it in the batch still goes. The shell's move is stood in for, because the real one would
    /// delete these files.
    /// </summary>
    [Fact]
    public void TheShellIsNeverHandedAnItemTheBinCannotTakeAndTheRestOfItsBatchGoes()
    {
        var file = FileOfLength(RecycleBinReach.LongestPath + 1, "file");
        var beside = _temp.CreateFile(10, "beside.bin");
        List<string> handed = [];
        var bin = new ShellRecycleBin(
            StandInShell.Telling(path =>
            {
                handed.Add(path);
                File.Delete(LongPath.Extended(path));
                return ShellTold.Moved();
            }),
            _reach);

        var outcomes = bin.Recycle([file, beside], TestContext.Current.CancellationToken);

        Assert.Equal([beside], handed);
        Assert.False(outcomes[0].Removed);
        Assert.True(File.Exists(LongPath.Extended(file)));
        Assert.True(outcomes[1].Removed);

        // The reason the bin gives, then what became of the item, so a refusal at the removal says both.
        Assert.StartsWith(bin.WhyItCannotTake([file], TestContext.Current.CancellationToken).Single()!, outcomes[0].Message, StringComparison.Ordinal);
        Assert.EndsWith("it is still where it was.", outcomes[0].Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The shell reporting a deleted item and no item in the bin is Microsoft's word that it was not
    /// recycled, so the outcome says it was deleted outright, never that the bin holds it.
    /// </summary>
    [Fact]
    public void AnItemTheShellDeletedWithNoItemInTheBinIsReportedAsDeletedOutright()
    {
        var sink = new BinnedItem(TestContext.Current.CancellationToken);
        sink.PostDeleteItem(flags: 0, item: null!, result: 0, created: null);

        var outcome = ShellRecycleBin.Outcome(sink, failed: null, new StrongBox<bool>(), TestContext.Current.CancellationToken);

        Assert.True(outcome.DeletedOutright);
        Assert.True(outcome.Removed);
        Assert.Null(outcome.Binned);
        Assert.Contains("outright", outcome.Message);
    }

    /// <summary>A failure the shell reports for the item is a refusal that names its number, never an outright deletion.</summary>
    [Fact]
    public void AnItemTheShellFailedToDeleteIsRefusedNotReportedAsDeletedOutright()
    {
        var sink = new BinnedItem(TestContext.Current.CancellationToken);
        sink.PostDeleteItem(flags: 0, item: null!, result: unchecked((int)0x80070020), created: null);

        var outcome = ShellRecycleBin.Outcome(sink, failed: null, new StrongBox<bool>(), TestContext.Current.CancellationToken);

        Assert.False(outcome.DeletedOutright);
        Assert.False(outcome.Removed);
        Assert.Equal("Windows would not move this to the Recycle Bin (0x80070020). It is still where it was.", outcome.Message);
    }

    /// <summary>A file directly in <paramref name="folder"/> whose full path is exactly <paramref name="length"/> characters.</summary>
    private static void LongNamedFile(string folder, int length)
    {
        var file = Path.Combine(folder, new string('z', length - folder.Length - 1 - ".bin".Length) + ".bin");
        Assert.Equal(length, file.Length);
        File.WriteAllBytes(LongPath.Extended(file), new byte[10]);
    }

    /// <summary>A file under <paramref name="folder"/> whose full path, in display form, is exactly <paramref name="length"/> characters.</summary>
    private string FileOfLength(int length, string folder)
    {
        var path = Path.Combine(_temp.Path, folder);

        // Folders of 100 characters, then a file name that brings the path to the length.
        while (length - path.Length > 120)
        {
            path = Path.Combine(path, new string('d', 100));
        }

        var file = Path.Combine(path, new string('f', length - path.Length - 1 - ".bin".Length) + ".bin");
        Assert.Equal(length, file.Length);
        Directory.CreateDirectory(LongPath.Extended(path));
        File.WriteAllBytes(LongPath.Extended(file), new byte[10]);

        return file;
    }
}
