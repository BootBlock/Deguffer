using Deguffer.Core.Execution;
using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// The index of one repository as it stood at one moment, so that a missing one is never read as a
/// repository that tracks nothing.
///
/// <para>Git takes an index that is not there for an empty one. Observed with git 2.56 for Windows: in a
/// repository with a commit and no index, <c>ls-files</c> listed nothing and exited 0. A damaged copy or a
/// repair that was stopped half-way leaves that, and the files are still committed. An index git cannot
/// read makes it fail, and so does a split one whose shared part is gone.</para>
///
/// <para><b>Two readings are compared</b>, one from before git started and one from after it answered. A repair
/// deletes the index and writes another, so a listing taken between the two is empty although an index is
/// there on both sides of it. Git replaces the file for an ordinary change as well, and from here the two
/// look the same.</para>
/// </summary>
/// <param name="Presence">
/// Whether git finds an index there. <see cref="PathPresence.Refused"/> where that could not be established.
/// </param>
/// <param name="File">Which file it is, or null where the file system does not say.</param>
/// <param name="Created">When it was created, which is all that tells two files apart where <paramref name="File"/> is null.</param>
internal readonly record struct GitIndex(PathPresence Presence, FileIdentity? File, long Created)
{
    /// <summary>The index in <paramref name="own"/>, the folder a repository keeps its own files in (<see cref="GitDirectory.Of"/>).</summary>
    public static GitIndex In(string own)
    {
        var path = Path.Combine(own, "index");
        var presence = LongPath.ProbeEntry(path, out _, out bool? isLink);

        if (presence is not PathPresence.Present)
        {
            return new(presence, null, 0);
        }

        // Git follows a link, and one that leads nowhere is a missing index to it.
        if (isLink is not false)
        {
            if (FileInformation.Default.FinalPath(path) is not { } target)
            {
                return new(PathPresence.Refused, null, 0);
            }

            path = target;
        }

        var stamp = InputStamp.Identified(path);

        if (stamp.Presence is PathPresence.Refused)
        {
            stamp = InputStamp.Of(path);
        }

        return new(stamp.Presence, stamp.Identity, stamp.Created);
    }

    /// <summary>
    /// Whether git confirms that nothing was ever added to a repository with no index, as <c>git init</c>
    /// leaves one, which is the only one an empty listing is true of. False where git did not say so clearly, a
    /// git that failed included.
    /// </summary>
    /// <param name="ask">Runs one git command in the repository.</param>
    public static async Task<bool> NothingWasEverAddedAsync(Func<string, Task<CommandOutcome>> ask)
    {
        // Both, because either alone can miss what was tracked. A branch that was lost with the index leaves
        // its objects and no commit to reach, and a repository copied without its objects still has its refs.
        var commits = ask("rev-list --max-count=1 --all --reflog");
        var objects = ask("count-objects -v");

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
