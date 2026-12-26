using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>What one index of a repository holds that no commit does.</summary>
/// <param name="Worktree">The linked worktree the index is of, by git's name for it, or null for the repository's own checkout.</param>
/// <param name="Oids">The object of each large file staged in it.</param>
/// <param name="InConflict">Whether a file in it is in conflict, whose versions git does not list as staged.</param>
internal sealed record GitLfsStagedIndex(string? Worktree, IReadOnlyList<string> Oids, bool InConflict);

/// <summary>Each index that holds something no commit does, or why git could not say.</summary>
internal sealed record GitLfsStagedReading(IReadOnlyList<GitLfsStagedIndex> Indexes, string? WhyUnread);

/// <summary>
/// Which large files are staged and in no commit, in the repository's checkout and in every linked worktree of it.
///
/// <para><b>Git LFS's prune does not see one that is staged in a linked worktree alone.</b> Prune starts a git in each
/// worktree to compare its index, and that git inherits the git directory Deguffer names
/// (<see cref="GitLfsCheckout"/>), so it compares the repository's own index every time. No commit names the
/// object, so <c>--verify-remote</c> alone does not stop at it either, and the only stored copy goes. Observed with git
/// 2.56 and git-lfs 3.8.1. The clean has every object checked (<see cref="GitLfsPrune"/>) and would stop at it, but then
/// it removes nothing at all, so a repository in this state is not offered.</para>
///
/// <para>So each index is asked for here, through its own git directory. The question compares the
/// index with the last commit and never looks at a checkout, so it answers for a worktree whose folder is on a drive
/// that is not connected too, which prune passes over.</para>
///
/// <para><b>Nor does it see one in conflict, in any checkout.</b> A dropped stash or a merge that was fetched and not kept can
/// leave the index as the one place that names a version, and git shows no change for a file in conflict.</para>
/// </summary>
internal static class GitLfsStagedFiles
{
    private const string IndexFile = "index";

    private const string Opening = "+oid sha256:";

    private const int OidLength = 64;

    /// <summary>
    /// The staged changes to a Git LFS pointer, as text whatever the attributes say of the file, each file whole
    /// rather than as a change to the one it was renamed from, with no program for showing a change.
    /// </summary>
    private const string Changes =
        "diff-index --cached -p -U0 --text --no-renames --no-color --no-ext-diff --no-textconv --ignore-submodules=all "
        + "\"-G^oid sha256:\" HEAD --";

    private static readonly string Conflicts = GitIndexEntries.Question("--unmerged");

    public static async Task<GitLfsStagedReading> ReadAsync(IProcessRunner runner, string git, GitLfsStore store, CancellationToken ct)
    {
        var worktrees = GitWorktrees.Of(store.GitDirectory);

        if (worktrees.WhyIncomplete is { } why)
        {
            return new([], why);
        }

        // A worktree without an index has nothing staged, and git answers for a leftover folder with an error.
        (string? Worktree, string GitDirectory)[] places =
        [
            (null, store.GitDirectory),
            .. worktrees.Linked
                .Where(linked => LongPath.ProbeFile(Path.Combine(linked.GitDirectory, IndexFile)) is not PathPresence.Absent)
                .Select(linked => ((string?)linked.Name, linked.GitDirectory)),
        ];

        var read = new (GitLfsStagedIndex? Index, string? WhyUnread)[places.Length];
        var options = new ParallelOptions { MaxDegreeOfParallelism = GitLfsObjectProvider.StoresAtOnce, CancellationToken = ct };

        await Parallel.ForEachAsync(Enumerable.Range(0, places.Length), options, async (index, token) =>
            read[index] = await IndexAsync(runner, git, places[index].Worktree, places[index].GitDirectory, token).ConfigureAwait(false))
            .ConfigureAwait(false);

        return read.FirstOrDefault(answer => answer.WhyUnread is not null).WhyUnread is { } unread
            ? new([], unread)
            : new([.. read.Select(answer => answer.Index!).Where(index => index.InConflict || index.Oids.Count > 0)], WhyUnread: null);
    }

    private static async Task<(GitLfsStagedIndex? Index, string? WhyUnread)> IndexAsync(
        IProcessRunner runner,
        string git,
        string? worktree,
        string gitDirectory,
        CancellationToken ct)
    {
        var answers = await Task.WhenAll(new[] { Changes, Conflicts }.Select(question => GitRun
            .AskAsync(runner, git, $"{GitLfsCheckout.GitDirectoryArgument(gitDirectory)} {question}", GitRun.Query, ct)))
            .ConfigureAwait(false);

        // git can list what it could, say on its error stream what it could not read, and succeed.
        if (answers.FirstOrDefault(answer => !answer.Succeeded || answer.StandardError.Length > 0) is { } failed)
        {
            return (null, $"git could not list the staged files of {gitDirectory}. It said: {(failed.Succeeded ? failed.StandardError.Trim() : failed.Message)}");
        }

        return (new GitLfsStagedIndex(worktree, [.. ObjectsIn(answers[0].StandardOutput)], !string.IsNullOrWhiteSpace(answers[1].StandardOutput)), null);
    }

    private static IEnumerable<string> ObjectsIn(string changes) => changes
        .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
        .Where(line => line.Length == Opening.Length + OidLength && line.StartsWith(Opening, StringComparison.Ordinal))
        .Select(line => line[Opening.Length..]);
}
