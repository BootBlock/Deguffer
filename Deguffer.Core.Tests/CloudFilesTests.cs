using System.Diagnostics;
using Deguffer.Core.Cloud;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The real Cloud Files calls, against a sync root this suite registers and connects itself.
///
/// <para>This process is that root's sync app while it is connected, and Windows shows a connected sync
/// app what it hides from everyone else. A test of what Deguffer's own calls see therefore disconnects
/// first (<see cref="ScratchSyncRoot.Disconnect"/>), which is how Deguffer's process always sees a root.
/// </para>
///
/// <para>Every claim <see cref="ICloudFiles"/> makes is one the rest of the suite relies on through
/// <see cref="FakeCloudFiles"/>, so each is observed here once: that a listing tells a placeholder from
/// an ordinary file, that describing one downloads nothing, and that a release changes the one pin it
/// was asked to and no other. Nothing here touches a real sync app's root.</para>
/// </summary>
[Collection(ScratchSyncRootTests.Collection)]
public sealed class CloudFilesTests : IDisposable
{
    private const int Megabyte = 1024 * 1024;

    /// <summary><c>FILE_ATTRIBUTE_UNPINNED</c>, which <c>CfSetPinState</c> sets on an ordinary file too.</summary>
    private const FileAttributes Unpinned = (FileAttributes)0x0010_0000;

    private readonly TempDirectory _temp = new();
    private readonly ScratchSyncRoot _root;
    private readonly ICloudFiles _cloud = CloudFiles.Default;

    /// <summary>
    /// xUnit disposes nothing whose constructor threw, so a root that cannot be registered takes the
    /// scratch folder with it here.
    /// </summary>
    public CloudFilesTests()
    {
        var made = false;

        try
        {
            _root = new ScratchSyncRoot(_temp.CreateDirectory("Synced"));
            made = true;
        }
        finally
        {
            if (!made)
            {
                _temp.Dispose();
            }
        }
    }

    public void Dispose()
    {
        try
        {
            _root.Dispose();
        }
        finally
        {
            _temp.Dispose();
        }
    }

    /// <summary>
    /// Windows leaves a root under <c>AppData\Local</c> out of its list, and the suite's scratch folder is
    /// under it, so this one root is registered in a scratch tree in the profile folder instead.
    /// </summary>
    [Fact]
    public void ListsARootUnderTheNameItsSyncAppRegistered()
    {
        using var profile = TempDirectory.InProfile();
        using var root = new ScratchSyncRoot(profile.CreateDirectory("Synced"));

        var roots = _cloud.SyncRoots();

        Assert.NotNull(roots);
        var listed = Assert.Single(roots, candidate => candidate.Id == root.Id);

        Assert.Equal(root.Path, listed.Path, ignoreCase: true);
        Assert.Equal(ScratchSyncRoot.ProviderName, listed.ProviderName);
        Assert.DoesNotContain(roots, candidate => candidate.Id == _root.Id);
    }

    [Fact]
    public void ReportsTheSyncAppAsRunningOnlyWhileItIsConnected()
    {
        Assert.Equal(SyncProviderState.Running, _cloud.ProviderState(_root.Path));

        _root.Disconnect();

        Assert.Equal(SyncProviderState.NotRunning, _cloud.ProviderState(_root.Path));
    }

    [Fact]
    public void AFolderThatIsNoSyncRootIsNotReportedAsRunning()
    {
        Assert.Equal(SyncProviderState.Unknown, _cloud.ProviderState(_temp.CreateDirectory("Ordinary")));
    }

    [Fact]
    public void TellsAPlaceholderFromAnOrdinaryFileByTheListingAlone()
    {
        var local = _root.LocalCopy("local.bin", Megabyte);
        var plain = _root.PlainFile("plain.bin", Megabyte);
        var folder = _root.Folder("Folder");

        _root.Disconnect();
        var listed = _cloud.List(_root.Path, TestContext.Current.CancellationToken).ToDictionary(e => e.Path, StringComparer.OrdinalIgnoreCase);

        Assert.True(listed[local].IsPlaceholder);
        Assert.False(listed[plain].IsPlaceholder);
        Assert.True(listed[folder] is { IsPlaceholder: true, IsDirectory: true, IsOtherLink: false });
        Assert.All(listed.Values, entry => Assert.False(entry.IsOtherLink));
    }

    /// <summary>
    /// A placeholder is a reparse point too, so the listing reads the tag to tell one from a link. A
    /// link of either kind is reported as a link and never as a placeholder, which is what keeps the
    /// walk from going through it.
    /// </summary>
    [Theory]
    [MemberData(nameof(DirectoryLink.Kinds), MemberType = typeof(DirectoryLink))]
    public void TellsALinkFromAPlaceholderByTheListingAlone(DirectoryLinkKind kind)
    {
        var folder = _root.Folder("Folder");
        var link = _root.At("Linked");
        DirectoryLink.Create(kind, link, _temp.CreateDirectory("Elsewhere"));

        _root.Disconnect();
        var listed = _cloud.List(_root.Path, TestContext.Current.CancellationToken).ToDictionary(e => e.Path, StringComparer.OrdinalIgnoreCase);

        Assert.True(listed[link] is { IsOtherLink: true, IsPlaceholder: false, IsDirectory: true });
        Assert.True(listed[folder] is { IsOtherLink: false, IsPlaceholder: true });
    }

    [Fact]
    public void DescribesEachPlaceholderState()
    {
        var local = _root.LocalCopy("local.bin", Megabyte);
        var edited = _root.LocalCopy("edited.bin", Megabyte);
        File.AppendAllText(edited, "a local edit");
        var pinned = _root.LocalCopy("pinned.bin", Megabyte);
        _root.Pin(pinned, PinState.Pinned);
        _root.Disconnect();

        Assert.Equal(new { OnDisk = (long)Megabyte, Modified = 0L, InSync = true, Pin = PinState.Unspecified }, Shape(local));
        Assert.True(_cloud.Read(edited).Placeholder is { InSync: false, ModifiedBytes: > 0 });
        Assert.Equal(PinState.Pinned, _cloud.Read(pinned).Placeholder!.Pin);
    }

    [Fact]
    public void ReadsAnOrdinaryFileAsPresentAndNotAPlaceholder()
    {
        var plain = _root.PlainFile("plain.bin", 10);
        _root.Disconnect();

        var reading = _cloud.Read(plain);

        Assert.Equal(PathPresence.Present, reading.Presence);
        Assert.Null(reading.Placeholder);
        Assert.Equal(PathPresence.Absent, _cloud.Read(_root.At("missing.bin")).Presence);
    }

    /// <summary>
    /// The handle a read opens is its presence probe, so where none opens it gives the attribute
    /// probe's answer: a name no entry can have is absent, as that probe says, and so is a file named
    /// with a trailing separator, whose open fails differently. A file Windows will not describe is
    /// refused rather than gone.
    /// </summary>
    [Theory]
    [InlineData("a<b.bin")]
    [InlineData(@"plain.bin\")]
    public void AReadThatOpensNothingAnswersAsTheAttributeProbeDoes(string name)
    {
        _root.PlainFile("plain.bin", 10);
        var refused = _root.PlainFile("refused.bin", 10);
        _root.Disconnect();

        var unopened = _root.Path + Path.DirectorySeparatorChar + name;

        Assert.Equal(PathPresence.Absent, LongPath.ProbeEntry(unopened));
        Assert.Equal(PathPresence.Absent, _cloud.Read(unopened).Presence);
        Assert.Equal(ReleaseResult.Gone, _cloud.Release(unopened, ResolvedAt(unopened), _ => true).Result);

        using var denied = DeniedDirectory.WithUnreadableFile(refused);

        Assert.Equal(PathPresence.Refused, _cloud.Read(refused).Presence);
    }

    [Fact]
    public void ListsAnOnlineOnlyFileAsAPlaceholder()
    {
        _root.OnlineOnly("online.bin", 5 * Megabyte);
        _root.Disconnect();

        Assert.True(Assert.Single(_cloud.List(_root.Path, TestContext.Current.CancellationToken)).IsPlaceholder);
    }

    /// <summary>
    /// Asked while the scratch root is connected, because only a connected sync app is asked for data:
    /// its count of requests is the evidence. The read that follows proves the count is live, since a
    /// test whose counter could never move would pass whatever Deguffer did.
    /// </summary>
    [Fact]
    public async Task DescribingAnOnlineOnlyFileDownloadsNothing()
    {
        var online = _root.OnlineOnly("online.bin", 5 * Megabyte);

        var reading = _cloud.Read(online);
        _cloud.Release(online, ResolvedAt(online), _ => false);

        Assert.Equal(0, _root.FetchRequests);
        Assert.Equal(0, reading.Placeholder!.OnDiskBytes);

        _ = Task.Run(() => File.ReadAllBytes(online));
        var clock = Stopwatch.StartNew();

        while (_root.FetchRequests == 0 && clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.True(_root.FetchRequests > 0, "Reading the file's data asked the sync app for nothing.");
    }

    [Fact]
    public void ReleaseUnpinsAnEligiblePlaceholderAndReportsWhatItHeld()
    {
        var local = _root.LocalCopy("local.bin", Megabyte);
        _root.Disconnect();

        var answer = _cloud.Release(local, ResolvedAt(local), _ => true);

        Assert.Equal(new ReleaseAnswer(ReleaseResult.Requested, Megabyte), answer);
        Assert.Equal(PinState.Unpinned, _cloud.Read(local).Placeholder!.Pin);
        Assert.True(File.Exists(local));

        // Unpinning alone frees nothing: releasing the data is the sync app's work.
        Assert.Equal(Megabyte, _cloud.Read(local).Placeholder!.OnDiskBytes);
    }

    /// <summary>The rule is asked of the file as it is, through the handle that would unpin it.</summary>
    [Fact]
    public void ReleaseLeavesAFileTheRuleNoLongerAllows()
    {
        var edited = _root.LocalCopy("edited.bin", Megabyte);
        File.AppendAllText(edited, "a local edit");
        _root.Disconnect();
        var asked = false;

        var answer = _cloud.Release(edited, ResolvedAt(edited), now =>
        {
            asked = true;
            return now.InSync && now.ModifiedBytes == 0;
        });

        Assert.True(asked, "The rule was never asked of the file.");
        Assert.Equal(ReleaseResult.NoLongerEligible, answer.Result);
        Assert.Equal(PinState.Unspecified, _cloud.Read(edited).Placeholder!.Pin);
    }

    /// <summary>
    /// <c>CfSetPinState</c> itself sets the unpinned attribute on an ordinary file without complaint, as
    /// a probe showed. The release must never reach it, whatever the rule says.
    /// </summary>
    [Fact]
    public void ReleaseNeverUnpinsAnOrdinaryFile()
    {
        var plain = _root.PlainFile("plain.bin", Megabyte);
        _root.Disconnect();

        var answer = _cloud.Release(plain, ResolvedAt(plain), _ => true);

        Assert.Equal(ReleaseResult.NoLongerEligible, answer.Result);
        Assert.False(File.GetAttributes(plain).HasFlag(Unpinned));
    }

    [Fact]
    public void ReleaseOfAFileThatHasGoneSaysSo()
    {
        var missing = _root.At("missing.bin");

        Assert.Equal(ReleaseResult.Gone, _cloud.Release(missing, ResolvedAt(missing), _ => true).Result);
    }

    /// <summary>
    /// A folder above the file turned into a link since the preview: the name the plan holds now leads
    /// to a different placeholder, and that one is left as it is however eligible it looks.
    /// </summary>
    [Theory]
    [MemberData(nameof(DirectoryLink.Kinds), MemberType = typeof(DirectoryLink))]
    public void ReleaseLeavesAFileReachedThroughALinkAboveIt(DirectoryLinkKind kind)
    {
        _root.Folder("Real");
        var real = _root.LocalCopy(Path.Combine("Real", "file.bin"), Megabyte);
        DirectoryLink.Create(kind, _root.At("Linked"), _root.At("Real"));
        var named = _root.At("Linked", "file.bin");
        _root.Disconnect();

        var answer = _cloud.Release(named, ResolvedAt(named), _ => true);

        Assert.Equal(ReleaseResult.NoLongerEligible, answer.Result);
        Assert.Equal(PinState.Unspecified, _cloud.Read(real).Placeholder!.Pin);
    }

    /// <summary>
    /// A root the user reaches through a link of their own: the file named through the link resolves to
    /// its place under the root's own location, so it is released.
    /// </summary>
    [Theory]
    [MemberData(nameof(DirectoryLink.Kinds), MemberType = typeof(DirectoryLink))]
    public void ReleaseUnpinsAFileUnderARootReachedThroughALinkOfTheUsersOwn(DirectoryLinkKind kind)
    {
        var real = _root.LocalCopy("file.bin", Megabyte);
        var alias = Path.Join(_temp.Path, "Alias");
        DirectoryLink.Create(kind, alias, _root.Path);
        var named = Path.Join(alias, "file.bin");
        _root.Disconnect();

        var resolved = _cloud.Resolve(alias)!.Value.Join("file.bin");
        var answer = _cloud.Release(named, resolved, _ => true);

        Assert.Equal(new ReleaseAnswer(ReleaseResult.Requested, Megabyte), answer);
        Assert.Equal(PinState.Unpinned, _cloud.Read(real).Placeholder!.Pin);
    }

    /// <summary>
    /// The root is named from its volume's device, the form every file a release checks is compared in,
    /// so no comparison makes Windows name the volume by its drive letter.
    /// </summary>
    [Fact]
    public void ResolveNamesARootFromItsVolumesDevice()
    {
        var resolved = _cloud.Resolve(_root.Path)!.Value.Value;

        Assert.StartsWith(@"\Device\", resolved, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(@"\Synced", resolved, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The walk and the rules over real placeholders: a folder's pin reaches the files inside it, which
    /// report no pin of their own, and only the one file that should go is chosen.
    /// </summary>
    [Fact]
    public void TheWalkChoosesOnlyWhatTheRulesAllowOnARealRoot()
    {
        var goes = _root.LocalCopy("goes.bin", Megabyte);
        _root.LocalCopy("edited.bin", Megabyte);
        File.AppendAllText(_root.At("edited.bin"), "a local edit");
        _root.PlainFile("plain.bin", Megabyte);
        _root.OnlineOnly("online.bin", Megabyte);
        var kept = _root.Folder("Kept");
        _root.LocalCopy(Path.Combine("Kept", "inside.bin"), Megabyte);
        _root.Pin(kept, PinState.Pinned);
        _root.Disconnect();

        Assert.Equal(PinState.Unspecified, _cloud.Read(_root.At("Kept", "inside.bin")).Placeholder!.Pin);

        var selection = Assert.Single(PlaceholderWalk.Of(_cloud, [_root.Path], MinimumAge.Off, WalkTuning.Default.Threads, TestContext.Current.CancellationToken));

        Assert.Equal([goes], selection.Files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(1, selection.HeldFor(HeldBack.Pinned).Files);
        Assert.Equal(1, selection.HeldFor(HeldBack.NotInSync).Files);
    }

    /// <summary>
    /// Where <paramref name="path"/> must turn out to be, as a clean works it out: its place under the
    /// root's resolved location. The scratch folder can be named in its short form, which Windows
    /// resolves to the long one.
    /// </summary>
    private VolumeDevicePath ResolvedAt(string path) =>
        _cloud.Resolve(_root.Path)!.Value.Join(Path.GetRelativePath(_root.Path, path));

    private object Shape(string path) => _cloud.Read(path).Placeholder is { } p
        ? new { OnDisk = p.OnDiskBytes, Modified = p.ModifiedBytes, p.InSync, p.Pin }
        : throw new InvalidOperationException($"{path} is not a placeholder.");
}
