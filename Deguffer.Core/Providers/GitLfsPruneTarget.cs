using Deguffer.Core.Execution;
using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// Whether <c>git lfs prune</c>, run now, would still act on the repository's own store while
/// nothing is working in the repository.
///
/// <para><b>Prune takes no lock, and decides what to keep from what git says when it runs.</b> An
/// object <c>git add</c> has stored but not yet recorded in the index is one prune does not know is
/// wanted, and can remove (<c>commands/command_prune.go</c>, git-lfs 3.8.1). A program working in the
/// repository, an editor's own git included, is how that happens, so the step does not run while
/// one is, as a build directory is not removed under one. The preview asked the same question.</para>
///
/// <para><b>And a link made since would share the store.</b> The command pins <c>lfs.storage</c> to
/// the store's folder (<see cref="GitLfsCheckout"/>), and that folder reached through a junction is
/// another repository's store too.</para>
///
/// <para><b>The repository's configuration is read again as well</b>, because prune reads it when it runs, and
/// what the preview was offered on may no longer be what it says (<see cref="GitLfsSettings"/>). So is what is staged in each worktree, which prune does not see
/// (<see cref="GitLfsStagedFiles"/>).</para>
///
/// <para><b>And the remote.</b> The command names the remote and not its address, and Git LFS takes the word of a folder
/// for every file without looking (<see cref="GitLfsRemote"/>). A remote moved to a folder since the preview, or an
/// <c>.lfsconfig</c> that a checkout brought, would leave prune with no server to ask.</para>
/// </summary>
internal sealed class GitLfsPruneTarget(
    ILiveTreeInspector inspector,
    IProcessRunner runner,
    string git,
    GitLfsPrune prune) : ICommandTargetCheck
{
    public async Task<string?> WhyNotAsync(RunCommandStep step, CancellationToken ct)
    {
        var checkout = prune.Checkout;

        switch (GitLfsStores.StandingOf(checkout.Store))
        {
            case GitLfsStoreStanding.Absent:
                return $"{checkout.Store.Objects} is no longer there";

            case GitLfsStoreStanding.Unreachable:
                return $"Windows would not describe {checkout.Store.Objects}, so Deguffer cannot tell whether it is still "
                    + "this repository's own store";

            case GitLfsStoreStanding.Linked:
                return $"{checkout.Store.Objects} is now reached through a link, so it may be a store other repositories "
                    + "share, which Git LFS's manual says not to prune";
        }

        var reading = await GitLfsSettings.ReadAsync(runner, git, checkout.Store, ct).ConfigureAwait(false);

        if (reading.Checkout is not { } now)
        {
            return $"Git's answers about {checkout.WorkTree} no longer allow it. {reading.WhyNot.TrimEnd('.')}";
        }

        // The command names the checkout the preview found, and git includes settings by that name.
        if (!now.WorkTree.Equals(checkout.WorkTree, StringComparison.OrdinalIgnoreCase))
        {
            return $"{checkout.Store.GitDirectory} was checked out in {checkout.WorkTree} at the preview, and is now checked out in {now.WorkTree}";
        }

        // The command names the submodules the preview found, and git would compare one added since.
        if (now.SubmoduleSettings != checkout.SubmoduleSettings)
        {
            return $"the submodules of {checkout.WorkTree} have changed since the preview";
        }

        var remote = await GitLfsRemote.ReadAsync(runner, git, now, ct).ConfigureAwait(false);

        if (remote.Prune is not { } still)
        {
            return $"the remote is no longer one Deguffer can use. {remote.WhyNot.TrimEnd('.')}";
        }

        // The address just read is of the remote Git LFS would check now, and the command names the other one.
        if (still.Remote != prune.Remote)
        {
            return $"Git LFS checked the remote '{prune.Remote}' of {checkout.WorkTree} at the preview, and now checks '{still.Remote}'";
        }

        // The table the preview or an earlier check read is dropped where it is past the limit, as a
        // build directory's check drops it.
        inspector.DiscardOlderThan(IUseCheck.ReadingLimit);

        // The question the preview asked.
        var asked = GitWorktrees.InUseQuery(checkout.Store.GitDirectory, checkout.WorkTree);
        var findings = await inspector.FindLiveAsync([asked], ct).ConfigureAwait(false);

        if (findings.Live.FirstOrDefault(tree => tree.Directory.Equals(asked.Directory, StringComparison.OrdinalIgnoreCase)) is { } live)
        {
            return $"something is using {checkout.WorkTree} ({string.Join("; ", live.Holders)}), and Git LFS's prune could "
                + "remove an object git is still adding. Close it and clean again";
        }

        return findings.IsAnswered(asked.Directory)
            ? await WhyStagedAsync(ct).ConfigureAwait(false)
            : $"{LiveTreeVeto.CannotTell} repository";
    }

    /// <summary>
    /// Why a file staged now holds prune back, or null. The dry run walks the repository's refs and history, so
    /// it is run again only where something is staged that it could name.
    /// </summary>
    private async Task<string?> WhyStagedAsync(CancellationToken ct)
    {
        var staged = await GitLfsStagedFiles.ReadAsync(runner, git, prune.Checkout.Store, ct).ConfigureAwait(false);

        if (staged is { WhyUnread: null, Indexes.Count: 0 })
        {
            return null;
        }

        var preview = await GitLfsPreview.AskAsync(runner, git, prune, ct).ConfigureAwait(false);

        return preview.Objects is null ? preview.WhyNot.TrimEnd('.') : null;
    }
}
