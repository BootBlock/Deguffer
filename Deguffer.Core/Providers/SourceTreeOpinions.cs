namespace Deguffer.Core.Providers;

/// <summary>
/// The two second opinions on the directories a row recognised: git's, on whether a file in one is tracked,
/// and the veto's, on whether something is using one.
///
/// <para>Asked beside each other, because neither needs the other's answer and starting git is most of the
/// wait. Joined here rather than by each row, because the veto then clears directories git declines, and a
/// row that forgot to take them out would offer a committed folder.</para>
/// </summary>
/// <param name="Git">What git said.</param>
/// <param name="Overruled">
/// The paths git was asked about and declined, for the row to report with those recognition declined.
/// </param>
/// <param name="Live">
/// The veto's answer for the rest. A directory git declined is not in it, so it is reported once, for git's
/// reason.
/// </param>
internal sealed record SourceTreeOpinions(
    TrackedFileFindings Git, IReadOnlyList<string> Overruled, LiveTreeVetoResult Live)
{
    /// <param name="directories">
    /// Each directory as the veto is asked about it, with the path git is asked about for it: the directory
    /// itself, or the part of it a row would remove where files beside that part are committed on purpose.
    /// </param>
    /// <param name="veto">Asks the veto, called once git is on its way.</param>
    public static async Task<SourceTreeOpinions> AskAsync(
        TrackedFileCheck tracked,
        IReadOnlyList<(string Directory, string InGit)> directories,
        Func<Task<LiveTreeVetoResult>> veto,
        CancellationToken ct)
    {
        var asked = tracked.FindTrackedAsync([.. directories.Select(directory => directory.InGit)], ct);
        var vetoed = veto();

        await Task.WhenAll(asked, vetoed).ConfigureAwait(false);

        var git = await asked.ConfigureAwait(false);
        var live = await vetoed.ConfigureAwait(false);
        var overruled = directories.Where(directory => git.Declines(directory.InGit)).ToList();

        return new SourceTreeOpinions(
            git,
            [.. overruled.Select(directory => directory.InGit)],
            live.Without(overruled.Select(directory => directory.Directory).ToHashSet(StringComparer.OrdinalIgnoreCase)));
    }
}
