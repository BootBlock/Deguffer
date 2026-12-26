using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// §7's second opinion, exercised at the point where it stops being one invocation.
///
/// A monorepo contributing several hundred deep paths overruns the command line CreateProcess will
/// accept, and the launch failure that follows arrives at the call site looking exactly like a
/// clean "nothing here is tracked". Those are the cases here: that the command is split, that the
/// split loses nothing, and that a question git declined to answer is never read as a yes.
///
/// The candidate directories are synthetic paths that need not exist — only the repository root is
/// on disk, because that is the sole part of this the filesystem is consulted for. That is what
/// makes a nine-hundred-directory repository a fast test.
/// </summary>
public sealed class TrackedFileCheckTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly string _repository;

    public TrackedFileCheckTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path).WithExecutable("git");
        _repository = _temp.CreateDirectory("repo");
        GitFolderFixture.Create(_repository);
    }

    public void Dispose() => _temp.Dispose();

    /// <summary>
    /// Candidates deep enough that a few hundred of them exceed the budget, which is the shape a
    /// real monorepo has — nesting, not breadth, is what makes the command line long.
    /// </summary>
    private IReadOnlyList<string> Candidates(int count) =>
    [
        .. Enumerable.Range(0, count).Select(i =>
            Path.Combine(_repository, "services", $"Service{i:D4}".PadRight(60, 'x'), "src", "obj")),
    ];

    private TrackedFileCheck Create(FakeProcessRunner runner) => new(_environment, runner);

    /// <summary>Git, where the environment says it is: the fake answers no other program.</summary>
    private string Git => _environment.FindExecutable("git")!;

    /// <summary>Git answering every listing with no tracked file.</summary>
    private FakeProcessRunner GitListingNothing() => GitInItsRepository().Responding(Git, "ls-files", string.Empty);

    /// <summary>Git reading the repository it is asked about, with its listings still to be given.</summary>
    private FakeProcessRunner GitInItsRepository() => new FakeProcessRunner().ReadingTheRepositoryAsked(Git);

    /// <summary>The runs that list tracked files, without the question of which repository git reads.</summary>
    private static IReadOnlyList<Invocation> Listings(FakeProcessRunner runner) =>
        [.. runner.Invocations.Where(i => i.Arguments.Contains("ls-files", StringComparison.Ordinal))];

    /// <summary>
    /// git lists paths in UTF-8 whatever the console's code page, so its listing is read that way. Read
    /// in a console's OEM code page, a non-ASCII path matched no candidate.
    /// </summary>
    [Fact]
    public async Task ReadsWhatGitListsAsUtf8()
    {
        var runner = GitListingNothing();

        await Create(runner).FindTrackedAsync(Candidates(1), TestContext.Current.CancellationToken);

        Assert.Equal(ToolOutputEncoding.Utf8, Assert.Single(Listings(runner)).Run.Output);
    }

    /// <summary>
    /// The command is split, and the answer is the union of every part. A tracked file reported by
    /// the last invocation counts for exactly as much as one reported by the first — accumulating
    /// only until the first answer arrives would leave most of the repository unexamined while
    /// reporting a result.
    /// </summary>
    [Fact]
    public async Task SplitsALargeRepositoryAndUnionsWhatEachInvocationReports()
    {
        var candidates = Candidates(900);
        var first = candidates[0];
        var last = candidates[^1];

        // Each invocation answers only for what it was actually asked about, so a result attributed
        // to a batch that was never sent cannot pass this by accident.
        var runner = GitInItsRepository().Replying(Git, arguments =>
        {
            if (!arguments.Contains("ls-files", StringComparison.Ordinal))
            {
                return null;
            }

            var listed = new[] { first, last }
                .Where(c => arguments.Contains(Pathspec(c), StringComparison.OrdinalIgnoreCase))
                .Select(c => Pathspec(c) + "/committed.props\0");

            return new CommandOutcome(0, string.Concat(listed), string.Empty);
        });

        var findings = await Create(runner).FindTrackedAsync(candidates, TestContext.Current.CancellationToken);

        Assert.True(Listings(runner).Count > 1, $"Expected a split, got {Listings(runner).Count} listing(s).");
        Assert.Equal([first, last], findings.Tracked.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Empty(findings.Unanswered);
    }

    /// <summary>
    /// Every candidate is asked about exactly once. A dropped one is a directory the check silently
    /// vouched for without examining; a duplicated one is the process cost grouping exists to avoid.
    /// </summary>
    [Fact]
    public async Task NeitherDropsNorRepeatsACandidateAcrossTheSplit()
    {
        var candidates = Candidates(900);
        var runner = GitListingNothing();

        await Create(runner).FindTrackedAsync(candidates, TestContext.Current.CancellationToken);

        var asked = Listings(runner)
            .SelectMany(i => i.Arguments.Split('"', StringSplitOptions.RemoveEmptyEntries))
            .Where(part => part.Contains("/obj", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(candidates.Count, asked.Count);
        Assert.Equal(
            candidates.Select(Asked).Order(StringComparer.OrdinalIgnoreCase),
            asked.Order(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Every pathspec carries its own magic, and git is told to read it. A literal pathspec with no
    /// <c>icase</c> matches the index case-sensitively, so a directory the index spells in another
    /// case reads as holding nothing tracked. Global literal mode, from <c>--literal-pathspecs</c> or
    /// from <c>GIT_LITERAL_PATHSPECS=1</c> in the user's environment, makes git take the magic as
    /// part of the path, which matches nothing at all.
    /// </summary>
    [Fact]
    public async Task AsksAboutEachCandidateLiterallyAndWithoutRegardToCase()
    {
        var candidates = Candidates(3);
        var runner = GitListingNothing();

        await Create(runner).FindTrackedAsync(candidates, TestContext.Current.CancellationToken);

        var asked = Assert.Single(Listings(runner));
        Assert.Equal(
            $"{GitRun.Settings} --no-literal-pathspecs -C \"{_repository}\" ls-files -z --{string.Concat(candidates.Select(c => $" \"{Asked(c)}\""))}",
            asked.Arguments);
    }

    /// <summary>
    /// No invocation may exceed what CreateProcess will accept, or the split has not solved the
    /// problem it exists for.
    /// </summary>
    [Fact]
    public async Task KeepsEveryInvocationInsideTheCommandLineLimit()
    {
        var runner = GitListingNothing();

        await Create(runner).FindTrackedAsync(Candidates(2000), TestContext.Current.CancellationToken);

        // The executable path counts towards the limit too, so it is measured with the arguments
        // rather than the budget being checked against the arguments alone.
        Assert.All(runner.Invocations, i =>
        {
            var commandLine = i.FileName.Length + 1 + i.Arguments.Length;
            Assert.True(commandLine < 32_767, $"Command line was {commandLine} characters.");
        });
    }

    /// <summary>
    /// The fail-closed rule at batch granularity. One batch erroring declines the candidates in it
    /// and only those: the rest were answered for, and discarding them too would make one broken
    /// repository silently shrink the plan everywhere else.
    /// </summary>
    [Fact]
    public async Task DeclinesTheCandidatesInABatchGitWouldNotAnswerAndNoOthers()
    {
        var candidates = Candidates(900);
        var refused = candidates[^1];

        var runner = GitInItsRepository().Replying(Git, arguments =>
            arguments.Contains(Pathspec(refused), StringComparison.OrdinalIgnoreCase)
                ? new CommandOutcome(128, string.Empty, "fatal: index file corrupt")
                : null);

        var findings = await Create(runner).FindTrackedAsync(candidates, TestContext.Current.CancellationToken);

        Assert.Contains(refused, findings.Unanswered);
        Assert.Empty(findings.Tracked);

        // Only the batch that failed is declined — everything git did answer for is still cleared.
        Assert.True(
            findings.Unanswered.Count < candidates.Count,
            "A single failed batch declined the whole repository.");
        Assert.DoesNotContain(candidates[0], findings.Unanswered);
    }

    /// <summary>
    /// Git absent is not git failing. There is no second opinion to be had, the recognition rule
    /// governs alone — the same protection every other provider relies on — and nothing is declined
    /// on the strength of a question that was never asked. Every candidate git would have been asked
    /// about is reported as unasked, so the plan can say the check did not run.
    /// </summary>
    [Fact]
    public async Task AsksNothingAndDeclinesNothingWhenGitIsNotInstalled()
    {
        var runner = new FakeProcessRunner();
        var candidates = Candidates(900);

        var findings = await new TrackedFileCheck(new FakeUserEnvironment(_temp.Path), runner)
            .FindTrackedAsync(candidates, TestContext.Current.CancellationToken);

        Assert.Empty(runner.Invocations);
        Assert.Empty(findings.Tracked);
        Assert.Empty(findings.Unanswered);
        Assert.Equal(candidates.Count, findings.Unasked.Count);
        Assert.True(findings.Unasked.SetEquals(candidates));
    }

    /// <summary>
    /// A candidate outside any repository has no tracked files to ask about, whether git is
    /// installed or not. Reporting it as unasked would tell the user a check was skipped that could
    /// never have applied.
    /// </summary>
    [Fact]
    public async Task DoesNotReportACandidateOutsideAnyRepositoryAsUnasked()
    {
        var outside = Path.Combine(_temp.CreateDirectory("loose"), "Example", "obj");
        var inside = Candidates(1)[0];

        var findings = await new TrackedFileCheck(new FakeUserEnvironment(_temp.Path), new FakeProcessRunner())
            .FindTrackedAsync([outside, inside], TestContext.Current.CancellationToken);

        Assert.Equal([inside], findings.Unasked);
    }

    /// <summary>
    /// A repository nested inside another, such as a submodule, is its own repository. The walk up
    /// for <c>.git</c> is remembered between candidates, and what it remembers must not let a
    /// candidate in the outer repository take the inner one's root, or the reverse, whichever is
    /// walked first.
    /// </summary>
    [Fact]
    public async Task AsksEachNestedRepositoryAboutItsOwnCandidates()
    {
        var inner = Path.Combine(_repository, "external", "Library");
        Directory.CreateDirectory(inner);
        File.WriteAllText(Path.Combine(inner, ".git"), "gitdir: ../../.git/modules/Library");

        var innerFirst = Path.Combine(inner, "src", "A", "obj");
        var outer = Path.Combine(_repository, "external", "B", "obj");
        var innerSecond = Path.Combine(inner, "src", "C", "obj");
        var runner = GitListingNothing();

        await Create(runner).FindTrackedAsync([innerFirst, outer, innerSecond], TestContext.Current.CancellationToken);

        Assert.Equal(2, Listings(runner).Count);
        Assert.Contains(runner.Invocations, i =>
            i.Arguments.Contains($"-C \"{inner}\"", StringComparison.OrdinalIgnoreCase)
            && i.Arguments.Contains($"\"{Magic}src/A/obj\"", StringComparison.Ordinal)
            && i.Arguments.Contains($"\"{Magic}src/C/obj\"", StringComparison.Ordinal));
        Assert.Contains(runner.Invocations, i =>
            i.Arguments.Contains($"-C \"{_repository}\"", StringComparison.OrdinalIgnoreCase)
            && i.Arguments.Contains($"\"{Magic}external/B/obj\"", StringComparison.Ordinal)
            && !i.Arguments.Contains("src/", StringComparison.Ordinal));
    }

    /// <summary>
    /// A <c>.git</c> Windows will not describe may be the candidate's own repository. Read as absent,
    /// the walk went on to the outer repository, which answered "nothing tracked" about a candidate it
    /// does not hold, and the candidate was never declined. A candidate beside it in the outer
    /// repository is still asked about.
    /// </summary>
    [Fact]
    public async Task DeclinesTheCandidatesUnderAGitFolderWindowsWillNotDescribe()
    {
        var inner = Path.Combine(_repository, "external", "Library");
        var innerGit = Directory.CreateDirectory(Path.Combine(inner, ".git")).FullName;
        var underInner = Path.Combine(inner, "src", "A", "obj");
        var outer = Path.Combine(_repository, "external", "B", "obj");
        var runner = GitListingNothing();

        using var denied = DeniedDirectory.WithUnreadableAttributes(innerGit);

        var findings = await Create(runner).FindTrackedAsync([underInner, outer], TestContext.Current.CancellationToken);

        Assert.Equal([underInner], findings.Unanswered);
        var asked = Assert.Single(Listings(runner));
        Assert.All(runner.Invocations, i => Assert.DoesNotContain($"-C \"{inner}\"", i.Arguments, StringComparison.OrdinalIgnoreCase));
        Assert.Contains($"-C \"{_repository}\"", asked.Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"\"{Magic}external/B/obj\"", asked.Arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("src/A/obj", asked.Arguments, StringComparison.Ordinal);
    }

    /// <summary>Git installed and asked leaves nothing unasked, whatever it answered.</summary>
    [Fact]
    public async Task ReportsNothingUnaskedWhenGitIsInstalled()
    {
        var findings = await Create(GitListingNothing()).FindTrackedAsync(Candidates(50), TestContext.Current.CancellationToken);

        Assert.Empty(findings.Unasked);
    }

    /// <summary>
    /// A small repository is one listing, and one question of which repository git reads. Batching must
    /// not have turned the common case into a process per directory.
    /// </summary>
    [Fact]
    public async Task CostsOneListingAndOneQuestionForAnOrdinaryRepository()
    {
        var runner = GitListingNothing();

        await Create(runner).FindTrackedAsync(Candidates(50), TestContext.Current.CancellationToken);

        Assert.Single(Listings(runner));
        Assert.Equal(2, runner.Invocations.Count);
    }

    /// <summary>
    /// A listing counts only where git says it reads the repository asked about. Each of these is git
    /// saying otherwise, or not saying: a folder below the top of another work tree, a folder outside the
    /// work tree of the repository found, another repository whose work tree is this folder, an answer cut
    /// short, no answer at all, and a git that failed whatever it printed.
    /// </summary>
    [Theory]
    [InlineData("true\nexternal/Library/\n.git\n", 0)]
    [InlineData("false\n\n.git\n", 0)]
    [InlineData("true\n\n../.git\n", 0)]
    [InlineData("true\n\n", 0)]
    [InlineData("", 0)]
    [InlineData("true\n\n.git\n", 128)]
    public async Task DeclinesEveryCandidateWhereGitDoesNotSayItReadsTheirRepository(string answer, int exitCode)
    {
        var candidates = Candidates(3);
        var runner = new FakeProcessRunner()
            .Responding(Git, "rev-parse", answer, exitCode)
            .Responding(Git, "ls-files", Pathspec(candidates[0]) + "/committed.props\0");

        var findings = await Create(runner).FindTrackedAsync(candidates, TestContext.Current.CancellationToken);

        Assert.True(findings.Unanswered.SetEquals(candidates));
        Assert.Empty(findings.Tracked);
    }

    /// <summary>
    /// A <c>.git</c> file that does not read as git writes one leads nowhere Deguffer can name, so nothing
    /// says that the repository git reads is this one. Git says here that it reads the very folder a looser
    /// reading of the file would name.
    /// </summary>
    [Theory]
    [InlineData("nonsense../elsewhere", "../elsewhere")]
    [InlineData("gitdir: ", ".")]
    [InlineData("", ".")]
    public async Task DeclinesEveryCandidateWhereTheGitFileNamesNoFolder(string content, string read)
    {
        var (candidate, findings) = await CheckUnderAGitFileAsync(content, read);

        Assert.Equal([candidate], findings.Unanswered);
    }

    /// <summary>The folder a <c>.git</c> file names is the one git has to read, and no other.</summary>
    [Theory]
    [InlineData("../elsewhere", true)]
    [InlineData("../another", false)]
    public async Task AnswersOnlyFromTheFolderTheGitFileNames(string read, bool answered)
    {
        var (candidate, findings) = await CheckUnderAGitFileAsync("gitdir: ../elsewhere\n", read);

        string[] declined = answered ? [] : [candidate];
        Assert.Equal(declined, findings.Unanswered);
    }

    /// <summary>Check one candidate under a <c>.git</c> file holding <paramref name="content"/>, where git says it reads <paramref name="read"/>.</summary>
    private async Task<(string Candidate, TrackedFileFindings Findings)> CheckUnderAGitFileAsync(string content, string read)
    {
        var worktree = _temp.CreateDirectory("worktree");
        GitFolderFixture.WithIndex(worktree);
        GitFolderFixture.WithIndex(Path.Combine(_temp.Path, "elsewhere"));
        GitFolderFixture.WithIndex(Path.Combine(_temp.Path, "another"));
        File.WriteAllText(Path.Combine(worktree, ".git"), content);
        var candidate = Path.Combine(worktree, "src", "obj");
        var runner = new FakeProcessRunner()
            .Responding(Git, "rev-parse", $"true\n\n{read}\n")
            .Responding(Git, "ls-files", string.Empty);

        return (candidate, await Create(runner).FindTrackedAsync([candidate], TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// With no index, an empty listing counts only where git says both that no commit can be reached and
    /// that the repository holds no object. Each other row is one of them saying otherwise, or not saying.
    /// </summary>
    [Theory]
    [InlineData("", 0, "count: 0\nsize: 0\nin-pack: 0\npacks: 0\ngarbage: 0\n", 0, true)]
    [InlineData("0123456789abcdef0123456789abcdef01234567\n", 0, "count: 0\nin-pack: 0\ngarbage: 0\n", 0, false)]
    [InlineData("", 128, "count: 0\nin-pack: 0\ngarbage: 0\n", 0, false)]
    [InlineData("", 0, "count: 3\nin-pack: 0\ngarbage: 0\n", 0, false)]
    [InlineData("", 0, "count: 0\nin-pack: 3\ngarbage: 0\n", 0, false)]
    [InlineData("", 0, "count: 0\nin-pack: 0\ngarbage: 0\nalternate: C:/Source/shared/objects\n", 0, false)]
    [InlineData("", 0, "count: 0\nin-pack: 0\ngarbage: 1\n", 0, false)]
    [InlineData("", 0, "", 0, false)]
    [InlineData("", 0, "count: 0\nin-pack: 0\ngarbage: 0\n", 128, false)]
    public async Task WithNoIndexAnEmptyListingCountsOnlyWhereNothingWasEverAdded(
        string commits, int commitsExit, string objects, int objectsExit, bool believed)
    {
        File.Delete(Path.Combine(_repository, ".git", "index"));
        var candidates = Candidates(1);
        var runner = GitListingNothing()
            .Responding(Git, "rev-list", commits, commitsExit)
            .Responding(Git, "count-objects", objects, objectsExit);

        var findings = await Create(runner).FindTrackedAsync(candidates, TestContext.Current.CancellationToken);

        Assert.Equal(believed ? 0 : 1, findings.Unanswered.Count);
        Assert.Empty(findings.Tracked);
    }

    /// <summary>An empty answer with a warning beside it does not confirm that nothing was ever added.</summary>
    [Theory]
    [InlineData("rev-list", "warning: ignoring broken ref refs/heads/main")]
    [InlineData("count-objects", "error: object directory C:/Source/shared/objects does not exist")]
    public async Task WithNoIndexAWarningBesideEitherAnswerDeclines(string command, string warning)
    {
        File.Delete(Path.Combine(_repository, ".git", "index"));
        var candidates = Candidates(1);
        var runner = GitListingNothing().Replying(Git, arguments =>
            !arguments.Contains("rev-list", StringComparison.Ordinal) && !arguments.Contains("count-objects", StringComparison.Ordinal)
                ? null
                : new CommandOutcome(
                    0,
                    arguments.Contains("count-objects", StringComparison.Ordinal) ? "count: 0\nin-pack: 0\ngarbage: 0\n" : string.Empty,
                    arguments.Contains(command, StringComparison.Ordinal) ? warning : string.Empty));

        var findings = await Create(runner).FindTrackedAsync(candidates, TestContext.Current.CancellationToken);

        Assert.True(findings.Unanswered.SetEquals(candidates));
    }

    /// <summary>
    /// An index Windows will not describe, and one that is a link to a file that is gone, may each be the
    /// index of a repository with commits, whatever git says it holds.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeclinesEveryCandidateWhereTheIndexCannotBeSeenToBeThere(bool refused)
    {
        var index = Path.Combine(_repository, ".git", "index");
        using var denied = refused ? DeniedDirectory.WithUnreadableFile(index) : null;

        if (!refused)
        {
            // The link is proved to be one Windows follows before its target goes.
            var target = Path.Combine(_temp.Path, "target");
            File.Move(index, target);
            SymbolicLink.ToFile(index, target);
            File.Delete(target);
        }

        var candidates = Candidates(1);
        var runner = GitListingNothing();
        var findings = await Create(runner).FindTrackedAsync(candidates, TestContext.Current.CancellationToken);

        Assert.True(findings.Unanswered.SetEquals(candidates));
        Assert.Empty(runner.Invocations);
    }

    /// <summary>The listing and the question of which repository git reads start together, so neither waits for the other.</summary>
    [Fact]
    public async Task ListsWhileGitSaysWhichRepositoryItReads()
    {
        var both = new HeldRuns(2);
        var runner = GitListingNothing().Holding(Git, "-C", both);

        var findings = await Create(runner).FindTrackedAsync(Candidates(1), TestContext.Current.CancellationToken);

        Assert.True(both.StartedTogether);
        Assert.Empty(findings.Unanswered);
    }

    /// <summary>The magic a candidate is asked about with when its path is all ASCII, as these are.</summary>
    private const string Magic = ":(literal,icase)";

    private string Pathspec(string candidate) =>
        Path.GetRelativePath(_repository, candidate).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>A candidate as it appears in the command line, magic included.</summary>
    private string Asked(string candidate) => Magic + Pathspec(candidate);
}
