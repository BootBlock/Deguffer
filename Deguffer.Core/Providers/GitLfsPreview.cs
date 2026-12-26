using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>What a prune would remove now, or why it is not offered.</summary>
/// <param name="WhyNot">Why <paramref name="Objects"/> is null, as a sentence for the plan.</param>
/// <param name="Unanswered">Whether git or Git LFS could not answer, rather than answered with a reason not to prune.</param>
internal sealed record GitLfsPreviewReading(IReadOnlyList<string>? Objects, string WhyNot, bool Unanswered);

/// <summary>
/// Asks Git LFS what its prune would remove, and holds the prune back where that includes a file that is staged and in
/// no commit, or where a file is in conflict (<see cref="GitLfsStagedFiles"/>). Asked by the preview, and by <see cref="GitLfsPruneTarget"/> at the clean.
/// </summary>
internal static class GitLfsPreview
{
    public static async Task<GitLfsPreviewReading> AskAsync(IProcessRunner runner, string git, GitLfsPrune prune, CancellationToken ct)
    {
        var checkout = prune.Checkout;
        var outcome = await GitRun.AskAsync(runner, git, prune.DryRunArguments, GitRun.Query, ct).ConfigureAwait(false);

        if (!outcome.Succeeded)
        {
            return Unanswered(GitLfsPlanNotes.DryRunFailed(checkout, outcome.Message));
        }

        if (GitLfsPruneReport.TryRead(outcome.StandardOutput) is not { } preview)
        {
            return Unanswered(GitLfsPlanNotes.Unread(checkout));
        }

        if (preview.Objects.Count == 0)
        {
            return new(preview.Objects, string.Empty, Unanswered: false);
        }

        // Read after the dry run, so a file staged while it ran is seen.
        var staged = await GitLfsStagedFiles.ReadAsync(runner, git, checkout.Store, ct).ConfigureAwait(false);

        if (staged.WhyUnread is { } unread)
        {
            return Unanswered(unread);
        }

        var removed = preview.Objects.ToHashSet(StringComparer.Ordinal);

        foreach (var index in staged.Indexes)
        {
            if (index.InConflict)
            {
                return new(null, GitLfsPlanNotes.InConflict(checkout, index.Worktree), Unanswered: false);
            }

            if (index.Oids.Any(removed.Contains))
            {
                return new(null, GitLfsPlanNotes.WouldRemoveStaged(checkout, index.Worktree), Unanswered: false);
            }
        }

        return new(preview.Objects, string.Empty, Unanswered: false);
    }

    private static GitLfsPreviewReading Unanswered(string why) => new(null, why, Unanswered: true);
}
