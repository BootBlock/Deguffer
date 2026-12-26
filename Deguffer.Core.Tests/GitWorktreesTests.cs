using Deguffer.Core.Providers;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>Where a repository's linked worktrees are checked out, as the git on this machine records it.</summary>
public sealed class GitWorktreesTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>git 2.48 and later can write the path relative to its own folder, and an earlier git ignores that setting.</summary>
    [Theory]
    [InlineData("false")]
    [InlineData("true")]
    public async Task FindsTheFolderOfAWorktreeGitMade(string relative)
    {
        var repository = await ScratchGit.RepositoryAsync(_temp.CreateDirectory("repo"));
        var side = Path.Combine(_temp.Path, "beside", "side");
        await ScratchGit.RunAsync(repository, $"-c worktree.useRelativePaths={relative} worktree add --quiet -b side \"{side}\"");
        var gitDirectory = Path.Combine(repository, ".git");

        var reading = GitWorktrees.Of(gitDirectory);

        Assert.Null(reading.WhyIncomplete);
        var linked = Assert.Single(reading.Linked);
        Assert.Equal("side", linked.Name);
        Assert.Equal(Path.Combine(gitDirectory, "worktrees", "side"), linked.GitDirectory);
        Assert.Equal(side, linked.Folder, ignoreCase: true);
        Assert.Equal([linked.Folder!], GitWorktrees.InUseQuery(gitDirectory, repository).OtherCheckouts);
    }

    /// <summary>A path of a worktree that nobody may read is reported, because a program could be working in that folder.</summary>
    [Fact]
    public void ReportsALocationItCannotRead()
    {
        var gitDirectory = _temp.CreateDirectory(".git");
        var location = Path.Combine(Directory.CreateDirectory(Path.Combine(gitDirectory, "worktrees", "side")).FullName, "gitdir");
        using var held = new FileStream(location, FileMode.Create, FileAccess.Write, FileShare.None);

        var reading = GitWorktrees.Of(gitDirectory);

        Assert.Contains($"'{location}'", reading.WhyIncomplete, StringComparison.Ordinal);
        Assert.Null(Assert.Single(reading.Linked).Folder);
    }

    [Fact]
    public void ARepositoryWithoutLinkedWorktreesHasNone()
    {
        var reading = GitWorktrees.Of(_temp.CreateDirectory(".git"));

        Assert.Empty(reading.Linked);
        Assert.Null(reading.WhyIncomplete);
    }

    /// <summary>
    /// git passes over a worktree that lost the file saying where it is, and so over a commit only that worktree is on. An
    /// entry that holds nothing of a worktree is a leftover, and says nothing.
    /// </summary>
    [Theory]
    [InlineData("HEAD", true)]
    [InlineData("index", true)]
    [InlineData("locked", false)]
    public void ReportsAWorktreeThatGitDoesNotList(string holds, bool reported)
    {
        var gitDirectory = _temp.CreateDirectory(".git");
        var entry = Directory.CreateDirectory(Path.Combine(gitDirectory, "worktrees", "side")).FullName;
        File.WriteAllText(Path.Combine(entry, holds), "text");

        var why = GitWorktrees.Of(gitDirectory).WhyIncomplete;

        Assert.Equal(reported, why is not null);
        Assert.True(why is null || why.Contains(entry, StringComparison.Ordinal), why);
    }

    /// <summary>A path below a link whose target is gone reads as absent, which is no sign that nothing is staged there.</summary>
    [Fact]
    public void ReportsAWorktreeWhoseEntryIsALinkToAPlaceThatIsNotThere()
    {
        var worktrees = _temp.CreateDirectory(Path.Combine(".git", "worktrees"));
        var target = _temp.CreateDirectory("elsewhere");
        var entry = Path.Combine(worktrees, "side");
        Junction.ToDirectory(entry, target);
        Assert.Null(GitWorktrees.Of(Path.GetDirectoryName(worktrees)!).WhyIncomplete);

        Directory.Delete(target);

        Assert.Contains($"'{entry}'", GitWorktrees.Of(Path.GetDirectoryName(worktrees)!).WhyIncomplete, StringComparison.Ordinal);
    }
}
