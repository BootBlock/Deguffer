using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The remembered answer (#1104) against a real git: that the files compared are the ones git writes when
/// what it tracks changes. The fake can only say which files Deguffer compares.
///
/// <para>Every git here starts through <see cref="ScratchGit"/>, because <see cref="TrackedFileCheckGitTests"/>
/// sets variables on this process that <see cref="GitRun"/> leaves out, while these run.</para>
/// </summary>
public sealed class TrackedFileMemoryGitTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _repository;
    private readonly ToolAnswerMemory _memory;

    public TrackedFileMemoryGitTests()
    {
        _repository = _temp.CreateDirectory("repo");

        // Years on, so nothing git writes here is too recent to trust.
        var clock = new ManualTimeProvider();
        clock.Advance(TimeSpan.FromDays(10_000));
        _memory = new ToolAnswerMemory(clock);
    }

    public void Dispose() => _temp.Dispose();

    /// <summary>
    /// Each way a file inside a cleared folder comes to be tracked, in a plain repository, in one that splits
    /// its index, and in a linked worktree. The first pass is remembered, or the second would prove nothing.
    /// </summary>
    [Theory]
    [InlineData("plain", "add --force -- Proj/obj/committed.props")]
    [InlineData("plain", "add --force --intent-to-add -- Proj/obj/committed.props")]
    [InlineData("split", "add --force -- Proj/obj/committed.props")]
    [InlineData("worktree", "add --force -- Proj/obj/committed.props")]
    public async Task FindsAFileThatCameToBeTrackedSinceTheLastPass(string kind, string command)
    {
        var place = await CreateAsync(kind);
        var candidate = Path.Combine(place, "Proj", "obj");
        Write(Path.Combine(candidate, "committed.props"));

        Assert.Empty((await CheckAsync(candidate)).Tracked);
        Assert.True(_memory.Holds($"git ls-files|{ScratchGit.Git}|{place}"), "The first answer was not remembered.");

        await ScratchGit.RunAsync(place, command);

        Assert.Equal([candidate], (await CheckAsync(candidate)).Tracked);
    }

    /// <summary>
    /// An index lost between two passes leaves git listing nothing, whatever was committed. The folder it was
    /// clear to remove is declined until the index is back, and then git answers again.
    /// </summary>
    [Theory]
    [InlineData("plain")]
    [InlineData("split")]
    [InlineData("worktree")]
    public async Task DeclinesWhileTheIndexIsGoneAndAnswersOnceItIsBack(string kind)
    {
        var place = await CreateAsync(kind);
        var candidate = Path.Combine(place, "Proj", "obj");
        Assert.False((await CheckAsync(candidate)).Declines(candidate));
        Assert.True(_memory.Holds($"git ls-files|{ScratchGit.Git}|{place}"), "The first answer was not remembered.");

        File.Delete(kind is "worktree"
            ? Path.Combine(_repository, ".git", "worktrees", "linked", "index")
            : Path.Combine(_repository, ".git", "index"));

        Assert.Equal([candidate], (await CheckAsync(candidate)).Unanswered);

        await ScratchGit.RunAsync(place, "reset --quiet");

        Assert.False((await CheckAsync(candidate)).Declines(candidate));
    }

    /// <summary>
    /// A file left unmerged by a conflicting merge is in the index at stages and not at stage zero. Git still
    /// lists it, so its folder is declined.
    /// </summary>
    [Fact]
    public async Task FindsAFileAMergeLeftUnmerged()
    {
        await CreateAsync("plain");
        var candidate = Path.Combine(_repository, "Proj", "obj");
        var file = Path.Combine(candidate, "committed.props");
        Write(file);
        Assert.Empty((await CheckAsync(candidate)).Tracked);

        await ScratchGit.RunAsync(_repository, "checkout --quiet -b other");
        await CommitAsync(file, "one side");
        await ScratchGit.RunAsync(_repository, "checkout --quiet -");
        await CommitAsync(file, "the other side");
        var merge = await ScratchGit.AskAsync(_repository, "merge other");
        Assert.False(merge.Succeeded, "The merge was meant to conflict.");

        Assert.Equal([candidate], (await CheckAsync(candidate)).Tracked);
    }

    private Task<TrackedFileFindings> CheckAsync(string candidate) =>
        new TrackedFileCheck(new FakeUserEnvironment(_temp.Path).WithExecutable("git", ScratchGit.Git), RealToolRunner.Default, _memory)
            .FindTrackedAsync([candidate], TestContext.Current.CancellationToken);

    /// <summary>A repository of <paramref name="kind"/> with one commit, and the folder it is worked in.</summary>
    private async Task<string> CreateAsync(string kind)
    {
        await ScratchGit.RunAsync(_repository, "init --quiet --template=");
        await CommitAsync(Path.Combine(_repository, "Proj", "Proj.csproj"), "<Project />");

        switch (kind)
        {
            case "split":
                await ScratchGit.RunAsync(_repository, "update-index --split-index");
                Assert.NotEmpty(Directory.GetFiles(Path.Combine(_repository, ".git"), "sharedindex.*"));
                return _repository;
            case "worktree":
                var linked = Path.Combine(_temp.Path, "linked");
                await ScratchGit.RunAsync(_repository, $"worktree add --quiet \"{linked}\"");
                return linked;
            default:
                return _repository;
        }
    }

    private async Task CommitAsync(string file, string content)
    {
        Write(file, content);
        await ScratchGit.RunAsync(_repository, "add --force --all");
        await ScratchGit.RunAsync(_repository, "commit --quiet -m fixture");
    }

    private static void Write(string file, string content = "<Project />")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }
}
