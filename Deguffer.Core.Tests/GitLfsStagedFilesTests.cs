using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// What the git and the git-lfs on this machine say of a large file that only an index names
/// (<see cref="GitLfsStagedFiles"/>). Each test first shows that prune would remove the file, so none can pass because
/// prune kept it.
///
/// <para>The pointers and their objects are written by hand, so no test depends on how this machine sets up the filter of
/// Git LFS.</para>
/// </summary>
public sealed class GitLfsStagedFilesTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>
    /// The file is found by its content, whatever the attributes say of comparing it, and where the worktree's folder is
    /// not there, as on a drive that is not connected.
    /// </summary>
    [Theory]
    [InlineData("", false)]
    [InlineData("*.bin binary", false)]
    [InlineData("", true)]
    public async Task APruneThatWouldRemoveAFileStagedInALinkedWorktreeIsHeldBack(string attributes, bool folderGone)
    {
        var (repository, side) = await RepositoryWithAWorktreeAsync();
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(repository, ".git", "info")).FullName, "attributes"), attributes + "\n");
        var staged = Store(repository, side, 'a');
        await ScratchGit.RunAsync(side, "add art.bin");

        if (folderGone)
        {
            Directory.Move(side, side + "-elsewhere");
        }

        var reading = await ReadAsync(repository);
        var index = Assert.Single(reading.Indexes);
        Assert.Equal("side", index.Worktree);
        Assert.Equal([staged], index.Oids);
        Assert.False(index.InConflict);

        await AssertHeldBackAsync(repository, staged, "The worktree 'side' of repo has a file that is staged");
    }

    /// <summary>A stash that did not apply cleanly and was dropped leaves its version of the file in the index alone.</summary>
    [Fact]
    public async Task APruneThatWouldRemoveAVersionOfAFileInConflictIsHeldBack()
    {
        var (repository, side) = await RepositoryWithAWorktreeAsync();
        Store(repository, side, 'a');
        await ScratchGit.RunAsync(side, "add art.bin");
        await ScratchGit.RunAsync(side, "commit --quiet -m first");
        var stashed = Store(repository, side, 'b');
        await ScratchGit.RunAsync(side, "stash push --quiet");
        Store(repository, side, 'c');
        await ScratchGit.RunAsync(side, "commit --quiet -a -m second");
        Assert.False((await ScratchGit.AskAsync(side, "stash pop --quiet")).Succeeded);
        await ScratchGit.RunAsync(side, "stash drop --quiet");

        Assert.True(Assert.Single((await ReadAsync(repository)).Indexes).InConflict);

        await AssertHeldBackAsync(repository, stashed, "The worktree 'side' of repo has a file in conflict");
    }

    private async Task<(string Repository, string Side)> RepositoryWithAWorktreeAsync()
    {
        var repository = await ScratchGit.RepositoryAsync(_temp.CreateDirectory("repo"));
        await ScratchGit.RunAsync(repository, "config remote.origin.url https://example.test/game.git");
        var side = Path.Combine(_temp.Path, "side");
        await ScratchGit.RunAsync(repository, $"worktree add --quiet -b side \"{side}\"");
        return (repository, side);
    }

    /// <summary>Writes the pointer of a large file in <paramref name="checkout"/> and its object in the store.</summary>
    private static string Store(string repository, string checkout, char digit)
    {
        var oid = new string(digit, 64);
        var folder = Directory.CreateDirectory(Path.Combine(repository, ".git", "lfs", "objects", oid[..2], oid[2..4])).FullName;
        File.WriteAllText(Path.Combine(folder, oid), "nine byte");
        File.WriteAllText(Path.Combine(checkout, "art.bin"), $"version https://git-lfs.github.com/spec/v1\noid sha256:{oid}\nsize 9\n");
        return oid;
    }

    private static GitLfsStore StoreOf(string repository) => new(Path.Combine(repository, ".git"), Submodule: null);

    private static async Task<GitLfsStagedReading> ReadAsync(string repository)
    {
        var reading = await GitLfsStagedFiles.ReadAsync(RealToolRunner.Default, ScratchGit.Git, StoreOf(repository), TestContext.Current.CancellationToken);
        Assert.Null(reading.WhyUnread);
        return reading;
    }

    private static async Task AssertHeldBackAsync(string repository, string oid, string because)
    {
        var settings = await GitLfsSettings.ReadAsync(RealToolRunner.Default, ScratchGit.Git, StoreOf(repository), TestContext.Current.CancellationToken);
        Assert.True(settings.Checkout is not null, settings.WhyNot);
        var prune = new GitLfsPrune(settings.Checkout, "origin");

        var dryRun = await GitRun.AskAsync(
            RealToolRunner.Default, ScratchGit.Git, prune.DryRunArguments, GitRun.Query, TestContext.Current.CancellationToken);
        Assert.Contains(oid, GitLfsPruneReport.TryRead(dryRun.StandardOutput)!.Objects);

        var preview = await GitLfsPreview.AskAsync(RealToolRunner.Default, ScratchGit.Git, prune, TestContext.Current.CancellationToken);
        Assert.Null(preview.Objects);
        Assert.False(preview.Unanswered);
        Assert.StartsWith(because, preview.WhyNot, StringComparison.Ordinal);
    }
}
