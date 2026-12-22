using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// Keeps a missing index from being read as a repository that tracks nothing.
///
/// <para>Git takes an index that is not there for an empty one. Observed with git 2.56 for Windows: in a
/// repository with a commit and no index, <c>ls-files</c> listed nothing and exited 0. A damaged copy or a
/// repair that was stopped half-way leaves that, and the files are still committed. An index git cannot
/// read makes it fail, and so does a split one whose shared part is gone.</para>
/// </summary>
internal static class GitIndex
{
    /// <summary>
    /// Whether an empty listing from the repository at <paramref name="root"/> means that it tracks nothing:
    /// its index is there, or git confirms that nothing was ever added to it. False where neither could be
    /// established, a git that failed included.
    /// </summary>
    /// <param name="own">The folder the repository keeps its own files in (<see cref="GitDirectory.Of"/>).</param>
    /// <param name="run">What <see cref="GitRepositoryBound.QueryAt"/> gave for <paramref name="root"/>.</param>
    public static async Task<bool> CanBeBelievedAsync(
        IProcessRunner runner,
        string git,
        string root,
        string own,
        ToolRun run,
        CancellationToken ct)
    {
        var index = Path.Combine(own, "index");
        var presence = LongPath.ProbeEntry(index, out _, out bool? isLink);

        if (presence is not PathPresence.Absent)
        {
            // Git follows a link, and one that leads nowhere is a missing index to it.
            return presence is PathPresence.Present
                && (isLink is false || FileInformation.Default.FinalPath(index) is not null);
        }

        // Both, because either alone can miss what was tracked. A branch that was lost with the index leaves
        // its objects and no commit to reach, and a repository copied without its objects still has its refs.
        var commits = runner.RunAsync(git, $"{GitRun.In(root)} rev-list --max-count=1 --all --reflog", run, ct);
        var objects = runner.RunAsync(git, $"{GitRun.In(root)} count-objects -v", run, ct);

        await Task.WhenAll(commits, objects).ConfigureAwait(false);

        return HoldsNoCommit(await commits.ConfigureAwait(false)) && HoldsNoObject(await objects.ConfigureAwait(false));
    }

    /// <summary>None to name, and nothing on the error stream, because an empty answer with a warning beside it is unclear.</summary>
    private static bool HoldsNoCommit(CommandOutcome commits) =>
        commits.Succeeded
        && string.IsNullOrWhiteSpace(commits.StandardOutput)
        && string.IsNullOrWhiteSpace(commits.StandardError);

    /// <summary>
    /// None of its own, loose or packed, and no other store it borrows them from. A pack that lost its own
    /// index is counted as garbage, and a store that is gone is only a warning, so each of those is unclear.
    /// </summary>
    private static bool HoldsNoObject(CommandOutcome objects)
    {
        if (!objects.Succeeded || !string.IsNullOrWhiteSpace(objects.StandardError))
        {
            return false;
        }

        var lines = objects.StandardOutput.ReplaceLineEndings("\n").Split('\n');

        return lines.Contains("count: 0")
            && lines.Contains("in-pack: 0")
            && lines.Contains("garbage: 0")
            && !lines.Any(line => line.StartsWith("alternate:", StringComparison.Ordinal));
    }
}
