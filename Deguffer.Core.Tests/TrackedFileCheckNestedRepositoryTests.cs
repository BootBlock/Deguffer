using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// A repository inside another, against a real git: whatever is wrong with the inner one, the outer one
/// never answers for it. Git looks for a repository in each folder above the one it is asked about, and the
/// outer one tracks none of the inner one's files, so its answer is that a folder holding committed files
/// holds none.
///
/// <para>Only git can say where it stops looking, so these ask it. Each inner repository here has one
/// committed file in its <c>obj</c> and the repository around it tracks nothing there, so "nothing tracked"
/// is always the wrong answer, and the one the outer repository gives.</para>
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
        var outer = await RepositoryAsync(_temp.CreateDirectory("outer"), "src");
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

    /// <summary>
    /// An outer repository with no work tree around the inner one: git gives an empty way down from the top
    /// there, as it does at the top itself, and still lists the outer index.
    /// </summary>
    [Theory]
    [InlineData("core.bare true")]
    [InlineData("core.worktree ../../elsewhere")]
    public async Task AnOuterRepositoryWhoseWorkTreeIsNotAroundTheInnerOneDoesNotAnswerForIt(string setting)
    {
        _temp.CreateDirectory("elsewhere");
        var inner = await NestedAsync("outer;one");
        await GitAsync(Path.GetDirectoryName(inner)!, $"config {setting}");
        Break(inner);

        await AssertDeclinedAsync(inner);
    }

    /// <summary>
    /// The outer repository names the inner folder as its work tree, so git says it is at the top. A ceiling
    /// stops it, and where none can, only the folder git says it reads tells the two repositories apart.
    /// </summary>
    [Theory]
    [InlineData("outer")]
    [InlineData("outer;one")]
    public async Task AnOuterRepositoryWhoseWorkTreeIsTheInnerFolderDoesNotAnswerForIt(string outer)
    {
        var inner = await NestedAsync(outer);
        await GitAsync(Path.GetDirectoryName(inner)!, "config core.worktree ../inner");
        Break(inner);

        await AssertDeclinedAsync(inner);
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
    /// A submodule as git lays one out: a <c>.git</c> file with a relative path to a folder in the outer
    /// repository, whose own settings name the work tree back. Reached through a junction too, where git
    /// spells that folder as it is, and where the relative path leads nowhere from the junction's own place.
    /// </summary>
    [Fact]
    public async Task ASubmoduleIsAnsweredForByItsOwnIndexWhateverPathLeadsToIt()
    {
        var outer = await RepositoryAsync(_temp.CreateDirectory("outer"), "src");
        var inner = await RepositoryAsync(Directory.CreateDirectory(Path.Combine(outer, "inner")).FullName);
        var modules = Directory.CreateDirectory(Path.Combine(outer, ".git", "modules")).FullName;
        Directory.Move(Path.Combine(inner, ".git"), Path.Combine(modules, "inner"));
        File.WriteAllText(Path.Combine(inner, ".git"), "gitdir: ../.git/modules/inner\n");
        await GitAsync(inner, "config core.worktree ../../../inner");

        await AssertTrackedAsync(inner);

        var links = _temp.CreateDirectory("links");
        Junction.ToDirectory(Path.Combine(links, "outer"), outer);
        Junction.ToDirectory(Path.Combine(links, "inner"), inner);

        await AssertTrackedAsync(Path.Combine(links, "outer", "inner"));
        await AssertTrackedAsync(Path.Combine(links, "inner"));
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

    [Fact]
    public void TheCeilingIsTheFolderHoldingTheRepositoryAndADriveHasNone()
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
        var root = await RepositoryAsync(_temp.CreateDirectory(outer), "src");

        return await RepositoryAsync(Directory.CreateDirectory(Path.Combine(root, "inner")).FullName);
    }

    /// <summary>Make <paramref name="root"/> a repository with one committed file in its <paramref name="folder"/>.</summary>
    private static async Task<string> RepositoryAsync(string root, string folder = "obj")
    {
        Directory.CreateDirectory(Path.Combine(root, folder));
        File.WriteAllText(Path.Combine(root, folder, "committed.props"), "<Project />");
        await GitAsync(root, "init --quiet --template=");
        await GitAsync(root, $"add --force {folder}");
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
