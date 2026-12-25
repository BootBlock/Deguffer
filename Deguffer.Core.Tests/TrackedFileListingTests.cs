using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// How many git processes run at once, and which candidate each listed path is counted against (#444).
/// A path counted against no candidate clears a folder that holds a committed file.
/// </summary>
public sealed class TrackedFileListingTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;

    public TrackedFileListingTests() => _environment = new FakeUserEnvironment(_temp.Path).WithExecutable("git");

    public void Dispose() => _temp.Dispose();

    private string Git => _environment.FindExecutable("git")!;

    /// <summary>Every candidate a listed path is inside, and none it is not.</summary>
    [Theory]
    [InlineData("a/obj/file", "a/obj", true)]
    [InlineData("a/obj/deep/down/file", "a/obj", true)]
    [InlineData("A/OBJ/file", "a/obj", true)]
    [InlineData("ÜBUNG/obj/file", "übung/obj", true)]
    [InlineData("a/objx/file", "a/obj", false)]
    [InlineData("a/obj", "a/obj", false)]
    [InlineData("b/a/obj/file", "a/obj", false)]
    [InlineData("a/file", "a/obj", false)]
    [InlineData("", "a/obj", false)]
    public void CountsAPathAgainstTheCandidateItIsInside(string listed, string candidate, bool holds)
    {
        var tracked = TrackedFileListing.HoldingTracked(listed + "\0", ByPath(candidate));

        string[] expected = holds ? [candidate] : [];
        Assert.Equal(expected, tracked);
    }

    /// <summary>Candidates can be nested, and a file in the inner one is in both. The last path may have no separator after it.</summary>
    [Fact]
    public void CountsAPathAgainstEveryCandidateAroundItAndReadsEveryPath()
    {
        var byPath = ByPath("a/obj", "a/obj/nested/obj", "b/obj", "c/obj");

        var tracked = TrackedFileListing.HoldingTracked("a/obj/nested/obj/file\0other/file\0b/obj/last", byPath);

        Assert.Equal(["a/obj", "a/obj/nested/obj", "b/obj"], tracked.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The case the check exists for is a repository that commits its output, which can list tens of thousands
    /// of paths. The work is one lookup a folder level, so nothing is built for a path or for a pair of path
    /// and candidate.
    /// </summary>
    [Fact]
    public void BuildsNothingForEachPathListed()
    {
        var byPath = ByPath([.. Enumerable.Range(0, 200).Select(i => $"services/Service{i:D3}/obj")]);
        var listing = string.Concat(Enumerable.Range(0, 10_000).Select(i => $"services/Service{i % 200:D3}/obj/generated/File{i}.cs\0"));
        TrackedFileListing.HoldingTracked(listing, byPath);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var tracked = TrackedFileListing.HoldingTracked(listing, byPath);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(200, tracked.Count);
        Assert.InRange(allocated, 0, 64 * 1024);
    }

    /// <summary>One repository does not wait for another, and one that fails declines only its own candidates.</summary>
    [Fact]
    public async Task AsksRepositoriesAtOnceAndKeepsAFailureInItsOwn()
    {
        var healthy = Repository("healthy");
        var broken = Repository("broken");
        var listings = new HeldRuns(2);
        var runner = new FakeProcessRunner()
            .Replying(Git, arguments => arguments.Contains("rev-parse", StringComparison.Ordinal) ? new CommandOutcome(0, "true\n\n.git\n", string.Empty)
                : arguments.Contains("broken", StringComparison.Ordinal) ? new CommandOutcome(128, string.Empty, "fatal: index file corrupt")
                : new CommandOutcome(0, "src/obj/committed.props\0", string.Empty))
            .Holding(Git, "ls-files", listings);

        var findings = await new TrackedFileCheck(_environment, runner).FindTrackedAsync([healthy, broken], TestContext.Current.CancellationToken);

        Assert.True(listings.StartedTogether);
        Assert.Equal([healthy], findings.Tracked);
        Assert.Equal([broken], findings.Unanswered);
    }

    /// <summary>
    /// Two rows asking at once share one bound, so many repositories never start many processes in the same
    /// instant. The first runs are held until as many as the bound allows are open, and then a moment longer, so
    /// a run beyond the bound is open beside them. A repository with no index is asked two questions more, and
    /// they count too.
    /// </summary>
    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 4)]
    public async Task RunsNoMoreGitProcessesAtOnceThanTheBoundAcrossTheRows(bool indexed, int runsEach)
    {
        string[] candidates = [.. Enumerable.Range(0, PassStart.ToolsAtOnce * 2).Select(i => Repository($"repo{i}", indexed))];
        var runs = new HeldRuns(PassStart.ToolsAtOnce, settle: TimeSpan.FromMilliseconds(500));
        var runner = new FakeProcessRunner().ReadingTheRepositoryAsked(Git).Responding(Git, "ls-files", string.Empty).Holding(Git, "-C", runs);
        var check = new TrackedFileCheck(_environment, runner);
        var ct = TestContext.Current.CancellationToken;

        await Task.WhenAll(check.FindTrackedAsync(candidates, ct), check.FindTrackedAsync(candidates, ct));

        Assert.Equal(candidates.Length * 2 * runsEach, runs.Started);
        Assert.Equal(PassStart.ToolsAtOnce, runs.MostAtOnce);
    }

    /// <summary>Two spellings of one folder are one question, and the answer is given for both.</summary>
    [Fact]
    public async Task AnswersForAFolderNamedTwiceInDifferentCase()
    {
        var candidate = Repository("repo");
        var other = Path.Combine(Path.GetDirectoryName(candidate)!, "OBJ");
        var runner = new FakeProcessRunner().ReadingTheRepositoryAsked(Git).Responding(Git, "ls-files", "src/obj/committed.props\0");

        var findings = await new TrackedFileCheck(_environment, runner).FindTrackedAsync([candidate, other], TestContext.Current.CancellationToken);

        Assert.True(findings.Declines(candidate));
        Assert.True(findings.Declines(other));
        Assert.Equal(2, runner.Invocations.Count);
    }

    private string Repository(string name, bool indexed = true)
    {
        GitFolderFixture.Create(Path.Combine(_temp.Path, name));

        if (!indexed)
        {
            File.Delete(Path.Combine(_temp.Path, name, ".git", "index"));
        }

        return Path.Combine(_temp.Path, name, "src", "obj");
    }

    private static Dictionary<string, string> ByPath(params string[] candidates) =>
        candidates.ToDictionary(candidate => candidate, StringComparer.OrdinalIgnoreCase);
}
