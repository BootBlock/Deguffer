using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// A repository with no index, against a real git, which takes that for an index with nothing in it. Each
/// repository here that has a commit has one file in its <c>obj</c>, so "nothing tracked" is the wrong answer.
/// </summary>
public sealed class TrackedFileCheckMissingIndexTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task DeclinesTheCandidatesOfARepositoryWithACommitAndNoIndex()
    {
        var repository = await ScratchGit.RepositoryAsync(_temp.CreateDirectory("repo"));
        File.Delete(Path.Combine(repository, ".git", "index"));

        await ScratchGit.AssertDeclinedAsync(repository);
    }

    /// <summary>The state <c>git init</c> leaves: git has nothing to track, and says so.</summary>
    [Fact]
    public async Task ARepositoryNothingWasEverAddedToTracksNothing()
    {
        var repository = Path.GetDirectoryName(_temp.CreateDirectory("repo", "obj"))!;
        await ScratchGit.RunAsync(repository, "init --quiet --template=");

        await ScratchGit.AssertNothingTrackedAsync(repository);
    }

    /// <summary>A file that was added and never committed was tracked, and its object is all that says so.</summary>
    [Fact]
    public async Task DeclinesTheCandidatesOfARepositoryWhoseOnlyAdditionWasLostWithTheIndex()
    {
        var repository = Path.GetDirectoryName(_temp.CreateDirectory("repo", "obj"))!;
        File.WriteAllText(Path.Combine(repository, "obj", "added.props"), "<Project />");
        await ScratchGit.RunAsync(repository, "init --quiet --template=");
        await ScratchGit.RunAsync(repository, "add --force obj");
        File.Delete(Path.Combine(repository, ".git", "index"));

        await ScratchGit.AssertDeclinedAsync(repository);
    }

    /// <summary>
    /// The branches and their history went with the index, so no commit can be reached, and the objects are out
    /// of reach too: in a pack that lost its own index, or in another repository's store that is gone. Git
    /// counts no object in either, and what else it says of each is all that is left to decline on.
    /// </summary>
    [Theory]
    [InlineData("pack without its index")]
    [InlineData("borrowed store that is gone")]
    public async Task DeclinesTheCandidatesOfARepositoryWhoseObjectsAreOutOfReachToo(string kind)
    {
        var source = await ScratchGit.RepositoryAsync(_temp.CreateDirectory("source"));
        var repository = source;

        if (kind is "pack without its index")
        {
            await ScratchGit.RunAsync(repository, "repack -a -d --quiet");
            var packs = Path.Combine(repository, ".git", "objects", "pack");
            Array.ForEach(Directory.GetFiles(packs), file => File.SetAttributes(file, FileAttributes.Normal));
            File.Delete(Assert.Single(Directory.GetFiles(packs, "*.idx")));
        }
        else
        {
            repository = Path.Combine(_temp.Path, "borrower");
            await ScratchGit.RunAsync(source, $"clone --quiet --shared --template= . \"{repository}\"");
            Directory.Move(Path.Combine(source, ".git", "objects"), Path.Combine(_temp.Path, "gone"));
        }

        var own = Path.Combine(repository, ".git");
        File.Delete(Path.Combine(own, "index"));
        File.Delete(Path.Combine(own, "packed-refs"));
        Directory.Delete(Path.Combine(own, "refs"), recursive: true);
        Directory.Delete(Path.Combine(own, "logs"), recursive: true);
        Directory.CreateDirectory(Path.Combine(own, "refs"));

        var commits = await ScratchGit.AskAsync(repository, "rev-list --max-count=1 --all --reflog");
        var objects = await ScratchGit.AskAsync(repository, "count-objects -v");
        Assert.True(commits is { Succeeded: true, StandardOutput: "" }, "A commit can still be reached.");
        var counted = objects.StandardOutput.ReplaceLineEndings("\n").Split('\n');
        Assert.Contains("count: 0", counted);
        Assert.Contains("in-pack: 0", counted);

        await ScratchGit.AssertDeclinedAsync(repository);
    }

    /// <summary>Its index is its own, in a folder of its repository's, whose own index is still there.</summary>
    [Fact]
    public async Task DeclinesTheCandidatesOfALinkedWorktreeWithNoIndexOfItsOwn()
    {
        var repository = await ScratchGit.RepositoryAsync(_temp.CreateDirectory("repo"));
        var worktree = Path.Combine(_temp.Path, "linked");
        await ScratchGit.RunAsync(repository, $"worktree add --quiet \"{worktree}\"");
        File.Delete(Path.Combine(repository, ".git", "worktrees", "linked", "index"));

        await ScratchGit.AssertDeclinedAsync(worktree);
        await ScratchGit.AssertTrackedAsync(repository);
    }

    /// <summary>Its index is in a folder of the outer repository's, whose own index is still there.</summary>
    [Fact]
    public async Task DeclinesTheCandidatesOfASubmoduleWithNoIndexOfItsOwn()
    {
        var outer = await ScratchGit.RepositoryAsync(_temp.CreateDirectory("outer"), "src");
        var inner = await ScratchGit.RepositoryAsync(Path.Combine(outer, "inner"));
        var modules = Directory.CreateDirectory(Path.Combine(outer, ".git", "modules")).FullName;
        Directory.Move(Path.Combine(inner, ".git"), Path.Combine(modules, "inner"));
        File.WriteAllText(Path.Combine(inner, ".git"), "gitdir: ../.git/modules/inner\n");
        File.Delete(Path.Combine(modules, "inner", "index"));

        await ScratchGit.AssertDeclinedAsync(inner);
    }

    /// <summary>A split index names a shared one beside it. Git fails without it, which declines.</summary>
    [Fact]
    public async Task DeclinesTheCandidatesOfARepositoryWhoseSplitIndexLostItsSharedPart()
    {
        var repository = await ScratchGit.RepositoryAsync(_temp.CreateDirectory("repo"));
        await ScratchGit.RunAsync(repository, "update-index --split-index");
        await ScratchGit.AssertTrackedAsync(repository);

        File.Delete(Assert.Single(Directory.GetFiles(Path.Combine(repository, ".git"), "sharedindex.*")));

        await ScratchGit.AssertDeclinedAsync(repository);
    }
}
