using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Hashing;
using System.Text;
using Deguffer.Core.Configuration;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Core.Scanning.Media;
using Deguffer.Testing;
using static Deguffer.Testing.ClaudeCodeFixture;

namespace Deguffer.Core.Tests;

/// <summary>
/// Where each conversation was held is kept from one launch to the next, so a launch opens only what
/// changed since the last, and every decision is still made from the live listing and the live list of
/// running sessions. A launch here is a row over answers and a store of its own, over the same home.
/// </summary>
public sealed class ClaudeCodePlacementStoreTests : IDisposable
{
    private const int SessionProcess = 4242;
    private const string Title = "Tidy the build scripts";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly ClaudeCodeFixture _claude;
    private readonly ConcurrentQueue<string> _opened = new();

    public ClaudeCodePlacementStoreTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path);
        _claude = new ClaudeCodeFixture(_environment);
    }

    public void Dispose() => _temp.Dispose();

    private string StorePath => ClaudeCodePlacementStore.FileOf(_environment);

    private ClaudeCodeTranscriptAnswers Launched(Action<string, Action<Stream>>? replace = null) =>
        new(new ClaudeCodeTranscriptReader(Open), new ClaudeCodePlacementStore(_environment, replace));

    private ClaudeCodeConversationProvider Provider(ClaudeCodeTranscriptAnswers answers, FakeProcessInspector? inspector = null) =>
        new(
            _environment,
            runner: new FakeProcessRunner(),
            inspector: inspector ?? FakeProcessInspector.NothingRunning,
            transcripts: answers);

    private Stream Open(string path)
    {
        _opened.Enqueue(Path.GetFileNameWithoutExtension(path));

        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    /// <summary>The sessions whose conversations a launch opened to declare what it offers, as Explore asks it to.</summary>
    private IReadOnlyList<string> OpenedByDeclaring()
    {
        _opened.Clear();
        var answers = Launched();
        Assert.NotEmpty(Provider(answers).ToolRoots);
        answers.Save();

        return [.. _opened.Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Only the placement is kept, so a plan still opens a conversation it offers, once, for its title,
    /// and none it holds back.
    /// </summary>
    [Fact]
    public async Task ASecondLaunchOpensNoUnchangedConversationForItsPlacement()
    {
        _claude.Conversation(SessionA, age: Old);
        _claude.Conversation(SessionB, OtherProjectFolder, OtherProjectPath, age: Old);

        Assert.Equal([SessionA, SessionB], OpenedByDeclaring());
        Assert.Empty(OpenedByDeclaring());

        _claude.Registered(SessionProcess, SessionC, project: OtherProjectPath);
        var running = FakeProcessInspector.NothingRunning.WithProcess(SessionProcess, ProcessLiveness.Running(null));
        var plan = await Provider(Launched(), running).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([SessionA], _opened);
        Assert.Equal(Title, Assert.Single(Assert.Single(plan.Steps).Facets, facet => facet.Label == "Title").Value);
    }

    /// <summary>
    /// §5.6: a session started in a project between two launches holds the project's conversations back,
    /// by the project the launch before read. The project's memory and an unrecognised file survive too.
    /// </summary>
    [Fact]
    public async Task ASessionStartedBetweenTwoLaunchesStillHoldsItsProjectBack()
    {
        var offered = _claude.Conversation(SessionA, age: Old);
        var occupied = _claude.Conversation(SessionB, OtherProjectFolder, OtherProjectPath, age: Old);
        var occupiedFolder = _claude.SessionFolder(SessionB, OtherProjectFolder, Old);
        var memory = _claude.Memory();
        var unrecognised = _claude.WriteText(Path.Combine(_claude.Project(OtherProjectFolder), "notes.txt"), "kept");

        var first = Launched();
        Assert.Contains(occupied, (await Provider(first).PlanAsync(ct: TestContext.Current.CancellationToken)).TargetedPaths);
        first.Save();

        _claude.Registered(SessionProcess, SessionC, project: OtherProjectPath);
        _opened.Clear();
        var provider = Provider(
            Launched(), FakeProcessInspector.NothingRunning.WithProcess(SessionProcess, ProcessLiveness.Running(null)));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(SessionB, _opened);
        Assert.Equal([offered], plan.TargetedPaths);

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.False(File.Exists(offered));
        Assert.True(File.Exists(occupied), "the occupied conversation was removed");
        Assert.True(Directory.Exists(occupiedFolder), "the occupied session's folder was removed");
        Assert.True(Directory.Exists(memory), "the project's memory was removed");
        Assert.True(File.Exists(unrecognised), "an unrecognised file was removed");
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    [Fact]
    public void AConversationWhoseLengthOrTimeChangedIsReadAgain()
    {
        var grown = _claude.Conversation(SessionA, age: Old);
        var touched = _claude.Conversation(SessionB, age: Old);
        _claude.Conversation(SessionC, age: Old);
        OpenedByDeclaring();

        var written = File.GetLastWriteTimeUtc(grown);
        File.AppendAllText(grown, "{}\n");
        File.SetLastWriteTimeUtc(grown, written);
        File.SetLastWriteTimeUtc(touched, File.GetLastWriteTimeUtc(touched) - TimeSpan.FromMinutes(1));

        Assert.Equal([SessionA, SessionB], OpenedByDeclaring());
        Assert.Empty(OpenedByDeclaring());
    }

    public static TheoryData<string> Damage() => ["cut short", "one bit", "another version", "empty", "text"];

    /// <summary>
    /// A store that is not wholly one this build wrote counts as empty, whichever project it would have
    /// named, and the launch that finds it writes a good one over it. The one of another version is whole
    /// by its checksum, so only its version refuses it.
    /// </summary>
    [Theory]
    [MemberData(nameof(Damage))]
    public void ADamagedStoreReadsEverything(string damage)
    {
        _claude.Conversation(SessionA, age: Old);
        _claude.Conversation(SessionB, age: Old);
        OpenedByDeclaring();
        Assert.Empty(OpenedByDeclaring());

        var bytes = File.ReadAllBytes(StorePath);
        File.WriteAllBytes(StorePath, Damaged(bytes, damage));

        Assert.Equal([SessionA, SessionB], OpenedByDeclaring());
        Assert.Empty(OpenedByDeclaring());
    }

    private static byte[] Damaged(byte[] bytes, string damage)
    {
        switch (damage)
        {
            case "cut short":
                return bytes[..^20];
            case "one bit":
                // Inside a project's name, so the store still parses and names another project.
                bytes[bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(ProjectPath)) + 4] ^= 1;
                return bytes;
            case "another version":
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), ClaudeCodePlacementFormat.Version + 1);
                BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(bytes.Length - 8), XxHash64.HashToUInt64(bytes.AsSpan(0, bytes.Length - 8)));
                return bytes;
            case "empty":
                return [];
            default:
                return Encoding.UTF8.GetBytes("""{"not":"this store"}""");
        }
    }

    /// <summary>A title is the user's words, and a plan has read it by the time the store is written.</summary>
    [Fact]
    public async Task TheStoreHoldsTheProjectAndNoWordOfTheConversation()
    {
        _claude.Conversation(SessionA, customTitle: "Named by the user", age: Old);
        var answers = Launched();
        await Provider(answers).PlanAsync(ct: TestContext.Current.CancellationToken);
        answers.Save();

        var stored = Encoding.UTF8.GetString(File.ReadAllBytes(StorePath));

        Assert.Contains(ProjectPath, stored, StringComparison.Ordinal);
        Assert.DoesNotContain(Title, stored, StringComparison.Ordinal);
        Assert.DoesNotContain("Named by the user", stored, StringComparison.Ordinal);
        Assert.DoesNotContain("invented", stored, StringComparison.Ordinal);
    }

    [Fact]
    public void AConversationThatWentLeavesTheStore()
    {
        var gone = _claude.Conversation(SessionA, age: Old);
        _claude.Conversation(SessionB, age: Old);
        OpenedByDeclaring();

        File.Delete(gone);
        OpenedByDeclaring();

        var kept = Assert.Single(new ClaudeCodePlacementStore(_environment).Load());
        Assert.Equal(SessionB, Path.GetFileNameWithoutExtension(kept.Path));
    }

    /// <summary>Every part of an entry comes back as it was, with a start at an offset and with none.</summary>
    [Fact]
    public void AnEntryComesBackAsItWasWritten()
    {
        ClaudeCodeStoredPlacement[] entries =
        [
            new(@"C:\Users\testuser\.claude\projects\a\1.jsonl", 12, new DateTime(2026, 11, 2, 3, 4, 5, 678, DateTimeKind.Utc),
                new(ProjectPath, new DateTimeOffset(2026, 11, 1, 2, 3, 4, 567, TimeSpan.FromMinutes(-210)))),
            new(@"C:\Users\testuser\.claude\projects\b\2.jsonl", long.MaxValue, DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc),
                new(OtherProjectPath, null)),
        ];
        using var stream = new MemoryStream();

        ClaudeCodePlacementFormat.Write(stream, entries);
        var read = ClaudeCodePlacementFormat.Read(stream.ToArray());

        Assert.Equal(entries, read);
        Assert.Equal(entries[0].Placement.Started!.Value.Offset, read![0].Placement.Started!.Value.Offset);
    }

    /// <summary>
    /// The write starts as the pass ends and the pass never waits for it: the plan and the hold's end
    /// both return while the write is held, and nothing was written while the pass was under way.
    /// </summary>
    [Fact]
    public async Task APassIsWrittenOnceBehindItsEnd()
    {
        _claude.Conversation(SessionA, age: Old);
        using var release = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        var writes = 0;
        var answers = Launched((file, write) =>
        {
            Interlocked.Increment(ref writes);
            started.Set();
            Assert.True(release.Wait(Patience), "the test never let the write go");
            StoreFile.Replace(file, write);
        });
        var provider = Provider(answers);

        using (provider.HoldCaches())
        {
            await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
            Assert.False(started.Wait(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken), "the store was written during the pass");
        }

        Assert.True(started.Wait(Patience, TestContext.Current.CancellationToken), "the pass's end started no write");
        Assert.False(File.Exists(StorePath));

        release.Set();
        answers.Save();

        Assert.Equal(1, writes);
        Assert.Single(new ClaudeCodePlacementStore(_environment).Load());
    }

    /// <summary>A write the disk refused is owed still, and a pass that changed nothing writes nothing.</summary>
    [Fact]
    public void ARefusedWriteIsTriedAgainAndAnUnchangedPassWritesNothing()
    {
        _claude.Conversation(SessionA, age: Old);
        var writes = 0;
        var answers = Launched((file, write) =>
        {
            if (Interlocked.Increment(ref writes) == 1)
            {
                throw new IOException("the disk is full");
            }

            StoreFile.Replace(file, write);
        });

        Assert.NotEmpty(Provider(answers).ToolRoots);
        answers.Save();
        answers.Save();
        Assert.Equal(2, writes);
        Assert.Single(new ClaudeCodePlacementStore(_environment).Load());

        Assert.NotEmpty(Provider(answers).ToolRoots);
        answers.Save();
        Assert.Equal(2, writes);
    }

    /// <summary>
    /// As many conversations are read at once as the volume is tuned to list, and never more. Each open
    /// waits for the rest of the bound's worth, so a smaller bound leaves the first of them waiting, and
    /// then stays open a while, so a larger one lets another in beside them.
    /// </summary>
    [Fact]
    public void ConversationsAreReadAsManyAtOnceAsTheVolumeIsTunedFor()
    {
        const int Threads = 3;

        var tuning = new ScanTuner(new FakePreferences(AppPreferences.Default with
        {
            Scanning = ScanPreferences.Default.With(StorageMedia.Unknown, new MediaScanPreferences(WalkThreads: Threads)),
        }));
        using var together = new Barrier(Threads);
        using var beyond = new ManualResetEventSlim();
        var open = 0;
        var met = new ConcurrentBag<bool>();
        var answers = new ClaudeCodeTranscriptAnswers(new ClaudeCodeTranscriptReader(_ =>
        {
            if (Interlocked.Increment(ref open) > Threads)
            {
                beyond.Set();
            }

            met.Add(together.SignalAndWait(Patience));
            beyond.Wait(TimeSpan.FromMilliseconds(100));
            Interlocked.Decrement(ref open);

            return new MemoryStream(Encoding.UTF8.GetBytes("""{"cwd":"C:\\Users\\testuser\\src","timestamp":"2026-11-01T00:00:00Z"}"""));
        }));

        // On a share of the test's own, so no other test's walk takes this volume's slots.
        var transcripts = Enumerable.Range(0, Threads * 4)
            .Select(index => new ClaudeCodeTranscript($@"\\placements.test\share\{index}.jsonl", $"{index}", DateTime.UnixEpoch, 1, IsLink: false))
            .ToList();

        var placed = answers.PlaceEach(transcripts, tuning, TestContext.Current.CancellationToken);

        Assert.Equal(transcripts.Count, met.Count);
        Assert.All(met, Assert.True);
        Assert.False(beyond.IsSet, "more were read at once than the volume is tuned for");
        Assert.All(placed, placement => Assert.Equal(@"C:\Users\testuser\src", placement!.Project));
    }
}
