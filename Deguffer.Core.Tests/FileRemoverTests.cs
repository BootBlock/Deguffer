using Deguffer.Core.Execution;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// Removing one named file, which arrived with <c>C:\Windows\MEMORY.DMP</c>.
///
/// The rules are <see cref="DirectoryRemover"/>'s, applied to a subject that cannot partially
/// succeed: §6.3's extended-length form on every path that reaches Win32, §5.3's "held open is
/// skipped rather than failed", and a link removed as a link rather than followed.
/// </summary>
public sealed class FileRemoverTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task RemovesTheFileAndReportsItsLength()
    {
        var file = _temp.CreateFile(8192, "dumps", "MEMORY.DMP");

        var outcome = await FileRemover.RemoveAsync(file, ct: TestContext.Current.CancellationToken);

        Assert.True(outcome.Removed);
        Assert.True(outcome.Took);
        Assert.Equal(8192, outcome.BytesReclaimed);
        Assert.True(outcome.Refused.IsEmpty);
        Assert.False(File.Exists(file));
    }

    /// <summary>
    /// A file that went between planning and execution. The post-condition the caller wants — the
    /// named path is gone — holds, so this is a success with nothing reclaimed rather than a skip. It is
    /// not something this removal took, though, and a result counting it would say an item went.
    /// </summary>
    [Fact]
    public async Task AFileThatIsAlreadyGoneCountsAsRemoved()
    {
        var outcome = await FileRemover.RemoveAsync(Path.Combine(_temp.Path, "never-existed.dmp"), ct: TestContext.Current.CancellationToken);

        Assert.True(outcome.Removed);
        Assert.False(outcome.Took, "a file that was already gone was counted as taken");
        Assert.Equal(0, outcome.BytesReclaimed);
        Assert.True(outcome.Refused.IsEmpty);
    }

    /// <summary>
    /// A directory sitting where a file was declared. It is not this step's to remove, and calling
    /// it removed would assert something untrue about a path that is still there.
    /// </summary>
    [Fact]
    public async Task ADirectoryWearingTheFileNameIsLeftAloneAndNotReportedAsRemoved()
    {
        var impostor = _temp.CreateDirectory("MEMORY.DMP");

        var outcome = await FileRemover.RemoveAsync(impostor, ct: TestContext.Current.CancellationToken);

        Assert.False(outcome.Removed);
        Assert.Equal(0, outcome.BytesReclaimed);
        Assert.True(Directory.Exists(impostor));
    }

    /// <summary>
    /// A folder link sitting where a file was declared. It goes to the deletion as a link, Windows
    /// refuses to delete a folder link as a file, and so it stays, with nothing on its far side
    /// touched or counted. A junction is the kind a user makes without privilege.
    /// </summary>
    [Theory]
    [MemberData(nameof(DirectoryLink.Kinds), MemberType = typeof(DirectoryLink))]
    public async Task AFolderLinkWearingTheFileNameIsLeftWithItsFarSideUntouched(DirectoryLinkKind kind)
    {
        var target = _temp.CreateDirectory("precious");
        var bystander = _temp.CreateFile(4096, "precious", "irreplaceable.bin");
        var link = Path.Combine(_temp.CreateDirectory("dumps"), "MEMORY.DMP");

        DirectoryLink.Create(kind, link, target);

        var outcome = await FileRemover.RemoveAsync(link, ct: TestContext.Current.CancellationToken);

        Assert.False(outcome.Removed);
        Assert.Equal(0, outcome.BytesReclaimed);
        Assert.False(outcome.Refused.IsEmpty, "a folder link was taken for a folder rather than met as a link");
        Assert.True(LongPath.IsReparsePoint(link), "a folder link was removed by a file step");
        Assert.True(File.Exists(bystander), "a file was deleted through a link");
    }

    /// <summary>
    /// A link is removed as a link, so what it stands for is untouched — and the size reported is
    /// zero rather than the target's, because nothing on the far side was reclaimed.
    /// </summary>
    [Fact]
    public async Task ALinkIsRemovedWithoutTouchingWhatItPointsAt()
    {
        var bystander = _temp.CreateFile(4096, "precious", "irreplaceable.bin");
        var link = Path.Combine(_temp.CreateDirectory("dumps"), "MEMORY.DMP");

        SymbolicLink.ToFile(link, bystander);

        var outcome = await FileRemover.RemoveAsync(link, ct: TestContext.Current.CancellationToken);

        Assert.True(outcome.Removed);
        Assert.True(outcome.Took);
        Assert.Equal(0, outcome.BytesReclaimed);
        Assert.False(File.Exists(link));
        Assert.True(File.Exists(bystander), "a file was deleted through a link");
    }

    /// <summary>
    /// Whether the named path is a folder and whether it is a link come from one read of it. Asked in
    /// two reads, the two can describe two entries.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DescribesTheNamedPathOnce(bool isLink)
    {
        var bystander = _temp.CreateFile(4096, "precious", "irreplaceable.bin");
        var path = Path.Combine(_temp.CreateDirectory("dumps"), "MEMORY.DMP");

        if (isLink)
        {
            SymbolicLink.ToFile(path, bystander);
        }
        else
        {
            File.WriteAllBytes(path, new byte[64]);
        }

        var fs = new RecordingFileSystem(WindowsFileSystem.Default);

        var outcome = await FileRemover.RemoveAsync(path, fileSystem: fs, ct: TestContext.Current.CancellationToken);

        Assert.True(outcome.Removed);
        Assert.Equal(isLink ? 0 : 64, outcome.BytesReclaimed);
        Assert.Equal(LongPath.Extended(path), Assert.Single(fs.Described));
    }

    /// <summary>
    /// A link whose target has gone — a redirected dump location whose far side was cleaned up.
    ///
    /// This pins the outcome and not the mechanism, and it is worth saying which. Windows reports a
    /// dangling link as an existing file of zero length, so the removal reaches the same answer
    /// whether or not <see cref="FileRemover"/> checks for a link first. The case is pinned because
    /// it is a real one and its correct answer is not obvious, not because it discriminates.
    /// </summary>
    [Fact]
    public async Task ALinkWhoseTargetHasGoneIsStillRemoved()
    {
        var target = _temp.CreateFile(4096, "precious", "irreplaceable.bin");
        var link = Path.Combine(_temp.CreateDirectory("dumps"), "MEMORY.DMP");

        SymbolicLink.ToFile(link, target);
        File.Delete(target);

        var outcome = await FileRemover.RemoveAsync(link, ct: TestContext.Current.CancellationToken);

        Assert.True(outcome.Removed);
        Assert.Equal(0, outcome.BytesReclaimed);
        Assert.False(LongPath.IsReparsePoint(link), "a dangling link was reported removed and left in place");
    }

    /// <summary>§5.3: something holding the file open is the OS protecting live state, not a fault.</summary>
    [Fact]
    public async Task AFileHeldOpenIsSkippedRatherThanFailing()
    {
        var file = _temp.CreateFile(2048, "dumps", "MEMORY.DMP");

        using var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);

        var outcome = await FileRemover.RemoveAsync(file, ct: TestContext.Current.CancellationToken);

        Assert.False(outcome.Removed);
        Assert.Equal(new RefusalTally(1, 2048), outcome.Refused.InUse);
        Assert.Equal(default, outcome.Refused.Denied);
        Assert.Equal(0, outcome.BytesReclaimed);
        Assert.True(File.Exists(file));
    }

    /// <summary>
    /// A file Windows itself will not let this account delete, refused below the removal rather
    /// than by a fake — the unelevated delete under the Windows directory this step is built for
    /// arrives exactly this way. It is denied, with its size, and not "in use".
    /// </summary>
    [Fact]
    public async Task AFileWindowsDeniesIsReportedAsDeniedRatherThanInUse()
    {
        var file = _temp.CreateFile(4096, "dumps", "MEMORY.DMP");

        using var undeletable = new UndeletableFile(file);

        var outcome = await FileRemover.RemoveAsync(file, ct: TestContext.Current.CancellationToken);

        Assert.False(outcome.Removed);
        Assert.Equal(new RefusalTally(1, 4096), outcome.Refused.Denied);
        Assert.Equal(default, outcome.Refused.InUse);
        Assert.True(File.Exists(file));
    }

    /// <summary>A dump written with the read-only bit set is still this provider's to remove.</summary>
    [Fact]
    public async Task ClearsTheReadOnlyBitRatherThanGivingUp()
    {
        var file = _temp.CreateFile(1024, "dumps", "MEMORY.DMP");
        File.SetAttributes(file, FileAttributes.ReadOnly);

        var outcome = await FileRemover.RemoveAsync(file, ct: TestContext.Current.CancellationToken);

        Assert.True(outcome.Removed);
        Assert.Equal(1024, outcome.BytesReclaimed);
    }

    /// <summary>
    /// The file goes between the probe and the delete — a dump WER tidied up, or an update
    /// finishing. <see cref="DirectoryRemover"/> treats the identical race as a success, and
    /// <see cref="DirectoryNotFoundException"/> derives from <see cref="IOException"/>, so without
    /// its own arm the skip path would claim Windows would not release a file that is not there.
    /// </summary>
    [Theory]
    [InlineData(typeof(FileNotFoundException))]
    [InlineData(typeof(DirectoryNotFoundException))]
    public async Task AFileThatVanishesDuringTheDeleteIsRemovedRatherThanSkipped(Type thrown)
    {
        var file = _temp.CreateFile(2048, "dumps", "MEMORY.DMP");

        var outcome = await FileRemover.RemoveAsync(
            file, MinimumAge.Off, TestContext.Current.CancellationToken, new VanishingFileSystem(WindowsFileSystem.Default, thrown));

        Assert.True(outcome.Removed);
        Assert.True(outcome.Refused.IsEmpty);
    }

    /// <summary>
    /// The real filesystem, except that the delete finds the path already gone. The race cannot be
    /// staged against a real disk, and <see cref="IFileSystem"/> exists precisely so a removal's
    /// behaviour is provable without one.
    /// </summary>
    private sealed class VanishingFileSystem(IFileSystem inner, Type thrown) : IFileSystem
    {
        public PathPresence ProbeDirectory(string path) => inner.ProbeDirectory(path);

        public PathPresence ProbeEntry(string path) => inner.ProbeEntry(path);

        public PathPresence ProbeEntry(string path, out bool? isDirectory, out bool? isLink) =>
            inner.ProbeEntry(path, out isDirectory, out isLink);

        public ListingEnd ListEntries(string directory, ListingRequest request, List<WalkEntry> into) =>
            inner.ListEntries(directory, request, into);

        public long? TryGetFileLength(string path) => inner.TryGetFileLength(path);

        public long? TryGetNewestFileTime(string path) => inner.TryGetNewestFileTime(path);

        public void DeleteFile(string path) => throw (Exception)Activator.CreateInstance(thrown)!;

        public RefusalReason? ProbeRemoval(string path) => inner.ProbeRemoval(path);

        public void DeleteDirectory(string path) => inner.DeleteDirectory(path);

        public FileAttributes? TryGetAttributes(string path) => inner.TryGetAttributes(path);

        public bool MayExist(string path) => inner.MayExist(path);

        public string? FinalPath(string path) => inner.FinalPath(path);
    }

    /// <summary>
    /// §6.3 — the assertion that actually discriminates, for the same reason
    /// <see cref="DirectoryRemoverTests.HandsEveryPathToTheFilesystemInExtendedLengthForm"/> gives:
    /// .NET prefixes a long path itself before it reaches Win32, so watching a deep file disappear
    /// stays green with the prefixing deleted outright. The form of the path is what remains
    /// observable, and it discriminates on every machine.
    /// </summary>
    [Fact]
    public async Task HandsEveryPathToTheFilesystemInExtendedLengthForm()
    {
        var deep = _temp.CreateDirectory("dumps");
        while (deep.Length < 400)
        {
            deep = Path.Combine(deep, new string('n', 40));
        }

        var file = Path.Combine(deep, "MEMORY.DMP");
        Directory.CreateDirectory(LongPath.Extended(deep));
        File.WriteAllBytes(LongPath.Extended(file), new byte[4096]);
        File.SetAttributes(LongPath.Extended(file), FileAttributes.ReadOnly);

        var recorder = new RecordingFileSystem(WindowsFileSystem.Default);
        var outcome = await FileRemover.RemoveAsync(file, MinimumAge.Off, TestContext.Current.CancellationToken, recorder);

        Assert.True(outcome.Removed);
        Assert.Equal(4096, outcome.BytesReclaimed);
        Assert.NotEmpty(recorder.Paths);
        Assert.All(
            recorder.Paths,
            path => Assert.StartsWith(@"\\?\", path, StringComparison.Ordinal));
    }

    /// <summary>
    /// The guard is asked again here, at the point of deletion, rather than trusted from the plan.
    /// A plan is made minutes before it runs, and §7.1 already settles that a refusal is decided
    /// again immediately before anything is removed.
    /// </summary>
    [Fact]
    public async Task LeavesAFileThatChangedInsideTheWindow()
    {
        var file = _temp.CreateFile(4096, "dumps", "MEMORY.DMP");

        var outcome = await FileRemover.RemoveAsync(file, MinimumAge.WithinHours(8, DateTime.UtcNow), TestContext.Current.CancellationToken);

        Assert.True(File.Exists(file), "a file inside the guard window was deleted");
        Assert.True(outcome.Kept);
        Assert.False(outcome.Removed);
        Assert.True(outcome.Refused.IsEmpty);
        Assert.Equal(0, outcome.BytesReclaimed);
    }

    /// <summary>
    /// The guard covers a link at the named path, not only a plain file. A link carries its own
    /// timestamps, so one made or retargeted after the preview is recent whatever it points at, and
    /// the plan promised to leave anything recent alone. The target is old, so a guard that read the
    /// target's times instead of the link's would let the link go.
    /// </summary>
    [Fact]
    public async Task LeavesALinkThatChangedInsideTheWindow()
    {
        var target = TempDirectory.Age(_temp.CreateFile(4096, "precious", "irreplaceable.bin"), TimeSpan.FromDays(9));
        var link = Path.Combine(_temp.CreateDirectory("dumps"), "MEMORY.DMP");

        SymbolicLink.ToFile(link, target);

        var outcome = await FileRemover.RemoveAsync(link, MinimumAge.WithinHours(8, DateTime.UtcNow), TestContext.Current.CancellationToken);

        Assert.True(File.Exists(link), "a link made a moment ago was removed under a guard");
        Assert.True(outcome.Kept);
        Assert.False(outcome.Removed);
        Assert.True(outcome.Refused.IsEmpty);
        Assert.Equal(0, outcome.BytesReclaimed);
        Assert.True(File.Exists(target), "a file was deleted through a link");
    }

    [Fact]
    public async Task RemovesAFileOlderThanTheWindow()
    {
        var file = TempDirectory.Age(_temp.CreateFile(4096, "dumps", "MEMORY.DMP"), TimeSpan.FromDays(9));

        var outcome = await FileRemover.RemoveAsync(file, MinimumAge.WithinHours(8, DateTime.UtcNow), TestContext.Current.CancellationToken);

        Assert.False(File.Exists(file));
        Assert.False(outcome.Kept);
        Assert.True(outcome.Removed);
        Assert.Equal(4096, outcome.BytesReclaimed);
    }

    /// <summary>
    /// §9 at the one remover that is handed a file by name. Whatever named it — a provider's step, a
    /// shell that skipped the policy — an Outlook mail store stays, and the outcome says why rather
    /// than reading as a refusal or as the guard.
    /// </summary>
    [Theory]
    [InlineData("archive.pst")]
    [InlineData("someone@example.com.OST")]
    public async Task LeavesAnOutlookDataFileItIsAskedToRemove(string name)
    {
        var file = TempDirectory.Age(_temp.CreateFile(4096, "Downloads", name), TimeSpan.FromDays(90));

        var outcome = await FileRemover.RemoveAsync(file, ct: TestContext.Current.CancellationToken);

        Assert.True(File.Exists(file), "an Outlook data file was deleted");
        Assert.True(outcome.MailStore);
        Assert.False(outcome.Removed);
        Assert.False(outcome.Kept);
        Assert.True(outcome.Refused.IsEmpty);
        Assert.Equal(0, outcome.BytesReclaimed);
    }

    /// <summary>The over-reach direction: a name that only resembles a store is an ordinary file.</summary>
    [Fact]
    public async Task RemovesAFileWhoseNameOnlyResemblesOne()
    {
        var file = _temp.CreateFile(4096, "Downloads", "archive.pst.txt");

        var outcome = await FileRemover.RemoveAsync(file, ct: TestContext.Current.CancellationToken);

        Assert.False(File.Exists(file));
        Assert.False(outcome.MailStore);
        Assert.True(outcome.Removed);
    }

    /// <summary>
    /// A file named like a store is left even where it carries the mark Windows puts on a link, because
    /// a OneDrive placeholder and a deduplicated file carry that mark too, and deleting either deletes
    /// its content. See <see cref="DirectoryRemoverTests.LeavesAFileNamedLikeAStoreEvenWhereItCarriesTheMarkOfALink"/>.
    /// </summary>
    [Fact]
    public async Task LeavesAFileNamedLikeAStoreEvenWhereItCarriesTheMarkOfALink()
    {
        var target = _temp.CreateFile(4096, "elsewhere", "archive.pst");
        var link = Path.Combine(_temp.CreateDirectory("Downloads"), "shortcut.pst");

        SymbolicLink.ToFile(link, target);

        var outcome = await FileRemover.RemoveAsync(link, ct: TestContext.Current.CancellationToken);

        Assert.True(LongPath.IsReparsePoint(link), "a file carrying a link's mark and named like a store was removed");
        Assert.True(outcome.MailStore);
        Assert.False(outcome.Removed);
    }
}
