using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// A repository inside another, against a real git: whatever is wrong with the inner one, the outer one
/// never answers for it. Git looks for a repository in each folder above the one it is asked about, so an
/// inner repository it cannot read was answered for by the outer one, which tracks none of the inner
/// one's files, and a folder holding committed files read as holding none.
///
/// <para>Only git can say where it stops looking, so these ask it. Each inner repository here has one
/// committed file in its <c>obj</c>, so "nothing tracked" is always the wrong answer.</para>
/// </summary>
public sealed class TrackedFileCheckNestedRepositoryTests : IDisposable
{
    private static readonly string Git = UserEnvironment.Current.FindExecutable("git")
        ?? throw new InvalidOperationException("These tests run a real git, and none was found on PATH.");

    private const string Isolated =
        "-c user.name=test -c user.email=test@example.com -c commit.gpgsign=false -c core.autocrlf=false";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task FindsTheTrackedFilesOfAHealthyInnerRepository()
    {
        var inner = await NestedAsync("outer");

        await AssertTrackedAsync(inner);
    }

    [Fact]
    public async Task DeclinesTheCandidatesOfAnInnerRepositoryGitCannotRead()
    {
        var inner = await NestedAsync("outer");
        Break(inner);

        await AssertDeclinedAsync(inner);
    }

    /// <summary>A <c>.git</c> folder with nothing in it is not a repository to git, and is one to the walk that finds it.</summary>
    [Fact]
    public async Task DeclinesTheCandidatesBesideAnEmptyGitFolder()
    {
        var outer = await RepositoryAsync(_temp.CreateDirectory("outer"));
        var inner = Directory.CreateDirectory(Path.Combine(outer, "inner")).FullName;
        Directory.CreateDirectory(Path.Combine(inner, ".git"));
        Directory.CreateDirectory(Path.Combine(inner, "obj"));

        await AssertDeclinedAsync(inner);
    }

    /// <summary><c>;</c> separates one ceiling from the next, so a ceiling cannot name this folder.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFolderNameThatACeilingCannotHoldIsStillAnsweredForByItsOwnRepository(bool healthy)
    {
        var inner = await NestedAsync("outer;one");

        if (healthy)
        {
            await AssertTrackedAsync(inner);
            return;
        }

        Break(inner);
        await AssertDeclinedAsync(inner);
    }

    /// <summary>
    /// Git resolves the junction and walks up from the folder it leads to, where a ceiling beside the
    /// junction stops nothing.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARepositoryReachedThroughAJunctionIsStillAnsweredForByItself(bool healthy)
    {
        var inner = await NestedAsync("outer");
        var link = Path.Combine(_temp.CreateDirectory("links"), "inner");
        Junction.ToDirectory(link, inner);

        if (healthy)
        {
            await AssertTrackedAsync(link);
            return;
        }

        Break(inner);
        await AssertDeclinedAsync(link);
    }

    /// <summary>The path reaches the repository in another case than the disk's, as a source folder typed in Settings can.</summary>
    [Fact]
    public async Task DeclinesInWhateverCaseThePathIsSpelled()
    {
        var inner = await NestedAsync("outer");
        Break(inner);

        await AssertDeclinedAsync(inner.ToUpperInvariant());
    }

    /// <summary>
    /// A linked worktree inside its own repository, whose <c>.git</c> file leads to a folder elsewhere: its
    /// own index answers, and once that folder cannot be read nothing does.
    /// </summary>
    [Fact]
    public async Task ALinkedWorktreeInsideItsRepositoryIsAnsweredForByItsOwnIndex()
    {
        var outer = await RepositoryAsync(_temp.CreateDirectory("outer"));
        var worktree = Path.Combine(outer, "inner");
        await GitAsync(outer, $"worktree add --quiet \"{worktree}\"");

        await AssertTrackedAsync(worktree);

        File.WriteAllText(Path.Combine(outer, ".git", "worktrees", "inner", "HEAD"), "lost");

        await AssertDeclinedAsync(worktree);
    }

    /// <summary>A ceiling the user set for other work is not the one that has to hold here.</summary>
    [Fact]
    public void TheCeilingIsTheFolderHoldingTheRepositoryWhateverWasInherited()
    {
        var run = GitRepositoryBound.QueryAt(@"C:\Source\outer\inner");

        Assert.Equal(@"C:\Source\outer", Assert.Single(run.Set, pair => pair.Key == "GIT_CEILING_DIRECTORIES").Value);
        Assert.True(run.Unset.SetEquals(GitRun.Unset));
        Assert.Empty(GitRepositoryBound.QueryAt(@"C:\").Set);
    }

    private static async Task AssertTrackedAsync(string repository)
    {
        var candidate = Path.Combine(repository, "obj");
        var findings = await CheckAsync(candidate);

        Assert.Equal([candidate], findings.Tracked);
        Assert.Empty(findings.Unanswered);
    }

    private static async Task AssertDeclinedAsync(string repository)
    {
        var candidate = Path.Combine(repository, "obj");
        var findings = await CheckAsync(candidate);

        Assert.Equal([candidate], findings.Unanswered);
        Assert.Empty(findings.Tracked);
    }

    private static Task<TrackedFileFindings> CheckAsync(string candidate) =>
        new TrackedFileCheck(new FakeUserEnvironment(Path.GetPathRoot(candidate)!).WithExecutable("git", Git), ProcessRunner.Default)
            .FindTrackedAsync([candidate], TestContext.Current.CancellationToken);

    /// <summary>A repository named <paramref name="outer"/> with another inside it, and the inner one's path.</summary>
    private async Task<string> NestedAsync(string outer)
    {
        var root = await RepositoryAsync(_temp.CreateDirectory(outer));

        return await RepositoryAsync(Directory.CreateDirectory(Path.Combine(root, "inner")).FullName);
    }

    /// <summary>Make <paramref name="root"/> a repository with one committed file in its <c>obj</c>.</summary>
    private static async Task<string> RepositoryAsync(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "obj"));
        File.WriteAllText(Path.Combine(root, "obj", "committed.props"), "<Project />");
        await GitAsync(root, "init --quiet --template=");
        await GitAsync(root, "add --force obj");
        await GitAsync(root, "commit --quiet -m fixture");
        return root;
    }

    /// <summary>Lose the repository's <c>HEAD</c>, without which git does not take the folder for a repository.</summary>
    private static void Break(string repository) => File.WriteAllText(Path.Combine(repository, ".git", "HEAD"), "lost");

    private static async Task GitAsync(string repository, string arguments)
    {
        var outcome = await ProcessRunner.Default
            .RunAsync(Git, $"{Isolated} -C \"{repository}\" {arguments}", GitRun.Query, TestContext.Current.CancellationToken);

        Assert.True(outcome.Succeeded, $"git {arguments} failed: {outcome.StandardError}");
    }
}
