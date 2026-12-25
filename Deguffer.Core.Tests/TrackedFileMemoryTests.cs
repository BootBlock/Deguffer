using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// What a repository answered is used again only while everything git read to say it reads the same (#1104).
/// Used a moment too long, it clears a folder that has since come to hold a committed file, so each input
/// that can change the answer is changed here, and the next pass must start git again.
///
/// <para>Git is a fake whose starts are counted. The repository's own files are real, because they are what
/// the memory compares. The clock stands years after them, so none is too recent to trust unless a test
/// says so.</para>
/// </summary>
public sealed class TrackedFileMemoryTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly ManualTimeProvider _clock = new();
    private readonly string _repository;
    private readonly string _index;
    private readonly string _committed;
    private readonly string _ignored;

    public TrackedFileMemoryTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path).WithExecutable("git");
        _repository = _temp.CreateDirectory("repo");
        _index = Path.Combine(_repository, ".git", "index");
        _committed = Path.Combine(_repository, "Committed", "obj");
        _ignored = Path.Combine(_repository, "Ignored", "obj");
        WriteRepository(Path.Combine(_repository, ".git"));
        _clock.Advance(TimeSpan.FromDays(10_000));
    }

    public void Dispose() => _temp.Dispose();

    private string Git => _environment.FindExecutable("git")!;

    [Fact]
    public async Task StartsGitNoTimesOnALaterPassOverAnUnchangedRepository()
    {
        var runner = GitTrackingTheCommitted();
        var check = Create(runner);

        await AssertAnswersAsync(check);
        Assert.Equal(2, runner.Invocations.Count);

        await AssertAnswersAsync(check);
        Assert.Equal(2, runner.Invocations.Count);
    }

    /// <summary>Each thing git reads to answer, changed between two passes.</summary>
    public static TheoryData<string> Changes => ["index", "config", "config.worktree", "HEAD", "shared index", "commondir"];

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task AsksAgainOnceAnythingGitReadsHasChanged(string change)
    {
        var runner = GitTrackingTheCommitted();
        var check = Create(runner);
        await AssertAnswersAsync(check);
        var folder = Path.Combine(_repository, ".git");

        switch (change)
        {
            case "index":
                File.AppendAllText(_index, "one more entry");
                break;
            case "shared index":
                File.WriteAllText(Path.Combine(folder, "sharedindex.0123456789"), "DIRC");
                break;
            case "commondir":
                File.WriteAllText(Path.Combine(folder, "commondir"), ".\n");
                break;
            default:
                File.AppendAllText(Path.Combine(folder, change), "changed");
                break;
        }

        await AssertAnswersAsync(check);

        Assert.Equal(4, runner.Invocations.Count);
    }

    /// <summary>
    /// The index changed in a way its size and times do not show: written to the same length with its times
    /// set back, and another file of the same size and times put in its place, as a copied repository is.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AsksAgainWhereTheIndexKeepsItsSizeAndTimes(bool replaced)
    {
        var runner = GitTrackingTheCommitted();
        var check = Create(runner);
        await AssertAnswersAsync(check);
        var before = new FileInfo(_index);
        var (length, created, written) = (before.Length, before.CreationTimeUtc, before.LastWriteTimeUtc);
        var target = replaced ? _index + ".lock" : _index;

        File.WriteAllText(target, new string('x', (int)length));

        if (replaced)
        {
            File.Delete(_index);
            File.Move(target, _index);
        }

        File.SetCreationTimeUtc(_index, created);
        File.SetLastWriteTimeUtc(_index, written);
        var after = new FileInfo(_index);
        Assert.Equal((length, created, written), (after.Length, after.CreationTimeUtc, after.LastWriteTimeUtc));

        await AssertAnswersAsync(check);

        Assert.Equal(4, runner.Invocations.Count);
    }

    /// <summary>
    /// Which file the index is, held apart from its times: replacing one also moves its change time, so the
    /// test above cannot tell the two comparisons apart.
    /// </summary>
    [Fact]
    public void AStampOfTheIndexSaysWhichFileItIs()
    {
        var copy = _index + ".copy";
        File.Copy(_index, copy);

        var stamp = InputStamp.Identified(_index);
        var other = InputStamp.Identified(copy);

        Assert.NotNull(stamp.Identity);
        Assert.NotNull(other.Identity);
        Assert.NotEqual(stamp, stamp with { Identity = other.Identity });
        Assert.Equal(stamp, InputStamp.Identified(_index));
    }

    /// <summary>A worktree or a submodule whose <c>.git</c> file comes to name another folder has another index.</summary>
    [Fact]
    public async Task AsksAgainOnceTheGitFileNamesAnotherFolder()
    {
        var linked = _temp.CreateDirectory("linked");
        WriteRepository(_temp.CreateDirectory("first"));
        WriteRepository(_temp.CreateDirectory("second"));
        var link = Path.Combine(linked, ".git");
        File.WriteAllText(link, "gitdir: ../first\n");
        var read = "../first";
        var runner = new FakeProcessRunner().Replying(
            Git, arguments => new CommandOutcome(0, arguments.Contains("rev-parse", StringComparison.Ordinal) ? $"true\n\n{read}\n" : string.Empty, string.Empty));
        var check = Create(runner);
        var candidate = Path.Combine(linked, "src", "obj");

        await FindAsync(check, candidate);
        await FindAsync(check, candidate);
        Assert.Equal(2, runner.Invocations.Count);

        File.WriteAllText(link, "gitdir: ../second\n");
        read = "../second";

        Assert.Empty((await FindAsync(check, candidate)).Unanswered);
        Assert.Equal(4, runner.Invocations.Count);
    }

    /// <summary>A repository created below another between two passes holds the candidate from then on.</summary>
    [Fact]
    public async Task FindsARepositoryCreatedBetweenTwoPasses()
    {
        var runner = GitTrackingTheCommitted();
        var check = Create(runner);
        await AssertAnswersAsync(check);
        var inner = Path.Combine(_repository, "Ignored");
        WriteRepository(Path.Combine(inner, ".git"));

        await FindAsync(check, _ignored);

        Assert.Contains(runner.Invocations, run => run.Arguments.Contains($"-C \"{inner}\"", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A folder nobody asked about before is asked about, and only that one. The answers join, whichever row
    /// asked, so a pass over both then starts nothing.
    /// </summary>
    [Fact]
    public async Task AsksOnlyAboutACandidateNotAskedBefore()
    {
        var runner = GitTrackingTheCommitted();
        var check = Create(runner);

        await FindAsync(check, _ignored);
        var findings = await FindAsync(check, _ignored, _committed);

        Assert.Equal([_committed], findings.Tracked);
        Assert.Equal(4, runner.Invocations.Count);
        Assert.DoesNotContain("Ignored", Listings(runner)[1].Arguments, StringComparison.Ordinal);

        await AssertAnswersAsync(check);
        Assert.Equal(4, runner.Invocations.Count);
    }

    /// <summary>A git that failed, or that read another repository, said nothing to remember, and is asked again.</summary>
    [Theory]
    [InlineData("ls-files")]
    [InlineData("rev-parse")]
    public async Task NeverRemembersAnAnswerGitDidNotGive(string failing)
    {
        var broken = true;
        var runner = GitTrackingTheCommitted(arguments =>
            broken && arguments.Contains(failing, StringComparison.Ordinal) ? new CommandOutcome(128, string.Empty, "fatal") : null);
        var check = Create(runner);

        Assert.True((await FindAsync(check, _committed, _ignored)).Unanswered.SetEquals([_committed, _ignored]));

        broken = false;
        await AssertAnswersAsync(check);
        Assert.Equal(4, runner.Invocations.Count);
    }

    /// <summary>
    /// Without an index to compare there is nothing to say that an answer still stands. Git confirms that
    /// nothing was ever added here, so each pass has an answer it could have kept.
    /// </summary>
    [Fact]
    public async Task AsksEveryTimeWhereThereIsNoIndex()
    {
        File.Delete(_index);
        var runner = GitWithNothingAdded();
        var check = Create(runner);

        for (var pass = 1; pass <= 2; pass++)
        {
            var findings = await FindAsync(check, _ignored);

            Assert.False(findings.Declines(_ignored));
            Assert.Empty(findings.Unasked);
            Assert.Equal(4 * pass, runner.Invocations.Count);
        }
    }

    /// <summary>
    /// An index that goes between two passes takes the remembered answer with it. Git then lists nothing for
    /// every folder, so the folder it cleared before is declined beside the one it did not. The index put back
    /// is another file, so git is asked again and answers for both.
    /// </summary>
    [Fact]
    public async Task DeclinesWhereARememberedIndexHasGoneAndAsksAgainOnceItIsBack()
    {
        var runner = GitTrackingTheCommitted(arguments => File.Exists(_index) || arguments.Contains("rev-parse", StringComparison.Ordinal)
            ? null
            : new CommandOutcome(
                0,
                arguments.Contains("rev-list", StringComparison.Ordinal) ? "0123456789abcdef0123456789abcdef01234567\n" : string.Empty,
                string.Empty));
        var check = Create(runner);
        await AssertAnswersAsync(check);
        await AssertAnswersAsync(check);
        Assert.Equal(2, runner.Invocations.Count);
        var content = File.ReadAllBytes(_index);

        File.Delete(_index);

        for (var pass = 1; pass <= 2; pass++)
        {
            var findings = await FindAsync(check, _committed, _ignored);

            Assert.True(findings.Unanswered.SetEquals([_committed, _ignored]));
            Assert.Empty(findings.Tracked);
            Assert.Equal(2 + (4 * pass), runner.Invocations.Count);
        }

        File.WriteAllBytes(_index, content);

        await AssertAnswersAsync(check);
        Assert.Equal(12, runner.Invocations.Count);
        await AssertAnswersAsync(check);
        Assert.Equal(12, runner.Invocations.Count);
    }

    /// <summary>
    /// A repair deletes the index and writes another. A listing taken between the two is empty, with an index
    /// there before git started and after it answered, so nothing it says is used or remembered. The same
    /// holds for one moved away and back, which is one file throughout, and for one that is still missing when
    /// git has answered.
    /// </summary>
    [Theory]
    [InlineData("written again")]
    [InlineData("moved back")]
    [InlineData("still missing")]
    public async Task DeclinesWhereTheIndexWasTakenAwayWhileGitListed(string then)
    {
        var repairing = true;
        var content = File.ReadAllBytes(_index);
        var runner = GitTrackingTheCommitted(arguments =>
        {
            if (!repairing || !arguments.Contains("ls-files", StringComparison.Ordinal))
            {
                return null;
            }

            switch (then)
            {
                case "moved back":
                    File.Move(_index, _index + ".aside");
                    File.Move(_index + ".aside", _index);
                    break;
                case "written again":
                    File.Delete(_index);
                    File.WriteAllBytes(_index, content);
                    break;
                default:
                    File.Delete(_index);
                    break;
            }

            return new CommandOutcome(0, string.Empty, string.Empty);
        });
        var check = Create(runner);

        var findings = await FindAsync(check, _committed, _ignored);

        Assert.True(findings.Unanswered.SetEquals([_committed, _ignored]));
        Assert.Equal(2, runner.Invocations.Count);

        repairing = false;
        File.WriteAllBytes(_index, content);
        await AssertAnswersAsync(check);
        Assert.Equal(4, runner.Invocations.Count);
    }

    /// <summary>A link's own times stay the same while the file it leads to is written.</summary>
    [Fact]
    public async Task AsksEveryTimeWhereTheIndexIsALink()
    {
        var elsewhere = Path.Combine(_temp.Path, "index-elsewhere");
        File.Move(_index, elsewhere);
        SymbolicLink.ToFile(_index, elsewhere);
        var runner = GitTrackingTheCommitted();
        var check = Create(runner);

        await AssertAnswersAsync(check);
        await AssertAnswersAsync(check);

        Assert.Equal(4, runner.Invocations.Count);
    }

    /// <summary>An index can be written twice within one tick of a coarse clock, so one written just now is not trusted.</summary>
    [Fact]
    public async Task AsksAgainWhereTheIndexWasWrittenJustBeforeGitStarted()
    {
        var runner = GitTrackingTheCommitted();
        var check = new TrackedFileCheck(_environment, runner, new ToolAnswerMemory(TimeProvider.System));
        File.AppendAllText(_index, "just now");

        await AssertAnswersAsync(check);
        await AssertAnswersAsync(check);

        Assert.Equal(4, runner.Invocations.Count);
    }

    /// <summary>A commit that lands while git answers leaves an answer that may be about either index, so neither folder has one.</summary>
    [Fact]
    public async Task AsksAgainWhereTheIndexChangedWhileGitAnswered()
    {
        var changed = false;
        var runner = GitTrackingTheCommitted(arguments =>
        {
            if (!changed && arguments.Contains("ls-files", StringComparison.Ordinal))
            {
                changed = true;
                File.AppendAllText(_index, "during");
            }

            return null;
        });
        var check = Create(runner);

        Assert.True((await FindAsync(check, _committed, _ignored)).Unanswered.SetEquals([_committed, _ignored]));
        await AssertAnswersAsync(check);

        Assert.Equal(4, runner.Invocations.Count);
    }

    /// <summary>A cancelled pass ends as cancelled, and leaves nothing behind for the next to use.</summary>
    [Fact]
    public async Task RemembersNothingFromACancelledPass()
    {
        using var cancelled = new CancellationTokenSource();
        var runner = GitTrackingTheCommitted(arguments =>
        {
            cancelled.Cancel();
            return null;
        });
        var check = Create(runner);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check.FindTrackedAsync([_committed, _ignored], cancelled.Token));
        var started = runner.Invocations.Count;

        await AssertAnswersAsync(check);

        Assert.Equal(started + 2, runner.Invocations.Count);
    }

    /// <summary>With git gone the check did not run, whatever git said while it was there.</summary>
    [Fact]
    public async Task ReportsACandidateAsUnaskedOnceGitIsGone()
    {
        var memory = new ToolAnswerMemory(_clock);
        var runner = GitTrackingTheCommitted();
        await AssertAnswersAsync(new TrackedFileCheck(_environment, runner, memory));

        var findings = await FindAsync(new TrackedFileCheck(new FakeUserEnvironment(_temp.Path), runner, memory), _committed);

        Assert.Equal([_committed], findings.Unasked);
        Assert.Empty(findings.Tracked);
    }

    private TrackedFileCheck Create(FakeProcessRunner runner) => new(_environment, runner, new ToolAnswerMemory(_clock));

    /// <summary>A pass of its own, which finds each repository afresh.</summary>
    private static Task<TrackedFileFindings> FindAsync(TrackedFileCheck check, params string[] candidates)
    {
        check.Invalidate();
        return check.FindTrackedAsync(candidates, TestContext.Current.CancellationToken);
    }

    private async Task AssertAnswersAsync(TrackedFileCheck check)
    {
        var findings = await FindAsync(check, _committed, _ignored);

        Assert.Equal([_committed], findings.Tracked);
        Assert.Empty(findings.Unanswered);
        Assert.Empty(findings.Unasked);
    }

    private static IReadOnlyList<Invocation> Listings(FakeProcessRunner runner) =>
        [.. runner.Invocations.Where(run => run.Arguments.Contains("ls-files", StringComparison.Ordinal))];

    /// <summary>Git listing the one committed file wherever it is asked about it, unless <paramref name="first"/> replies.</summary>
    private FakeProcessRunner GitTrackingTheCommitted(Func<string, CommandOutcome?>? first = null) =>
        new FakeProcessRunner().Replying(Git, arguments => first?.Invoke(arguments) ?? new CommandOutcome(
            0,
            arguments.Contains("rev-parse", StringComparison.Ordinal) ? "true\n\n.git\n"
                : arguments.Contains("Committed/obj", StringComparison.Ordinal) ? "Committed/obj/committed.props\0"
                : string.Empty,
            string.Empty));

    /// <summary>Git in a repository as <c>git init</c> leaves it: it lists nothing, reaches no commit and holds no object.</summary>
    private FakeProcessRunner GitWithNothingAdded() =>
        new FakeProcessRunner().ReadingTheRepositoryAsked(Git).Responding(Git, "count-objects", "count: 0\nin-pack: 0\ngarbage: 0\n");

    /// <summary>The files of a repository this compares, holding nothing git could read.</summary>
    private static void WriteRepository(string folder)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "HEAD"), "ref: refs/heads/main\n");
        File.WriteAllText(Path.Combine(folder, "config"), "[core]\n");
        File.WriteAllText(Path.Combine(folder, "index"), "DIRC");
    }
}
