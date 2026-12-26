using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>A linked worktree of a repository.</summary>
/// <param name="Name">git's name for it, the folder that stands for it in the git directory.</param>
/// <param name="GitDirectory">That folder, which holds the worktree's own <c>HEAD</c> and <c>index</c>.</param>
/// <param name="Folder">Where it is checked out, or null where git recorded no folder.</param>
internal sealed record GitWorktree(string Name, string GitDirectory, string? Folder);

/// <param name="WhyIncomplete">Why a worktree, or where one is, may be missing from the list, as a sentence for the plan, or null.</param>
internal sealed record GitWorktreeReading(IReadOnlyList<GitWorktree> Linked, string? WhyIncomplete);

/// <summary>
/// The linked worktrees of a repository, as git records them: a folder for each in <c>worktrees</c> in the git directory,
/// with a <c>gitdir</c> file that names the <c>.git</c> file of the checkout. git writes that path in full, or relative to
/// the folder it stands in (<c>worktree.useRelativePaths</c>).
/// </summary>
internal static class GitWorktrees
{
    private const string WorktreesFolder = "worktrees";

    private const string LocationFile = "gitdir";

    /// <summary>The files in an entry that say what its worktree has checked out and staged.</summary>
    private static readonly string[] WorktreeFiles = ["HEAD", "index"];

    public static GitWorktreeReading Of(string gitDirectory)
    {
        var folder = Path.Combine(gitDirectory, WorktreesFolder);
        var children = ChildDirectories.Under(folder);

        if (children.Unreadable)
        {
            return new([], UnreadableRoot.WhyItCouldNotBeReached(folder));
        }

        var linked = new List<GitWorktree>();
        string? whyIncomplete = null;

        // git reads an entry that is a link through it, and Deguffer only reads here, so a link is an entry too.
        foreach (var child in children.Directories.Concat(children.Links))
        {
            var entry = Path.Combine(folder, child.Name);
            var location = Path.Combine(entry, LocationFile);
            var gitFile = GitDirectory.NamedBy(location, prefix: string.Empty, from: entry);

            if (gitFile is null)
            {
                whyIncomplete ??= WhyDoubted(entry, location);
            }

            linked.Add(new GitWorktree(child.Name, entry, Path.GetDirectoryName(gitFile)));
        }

        return new(linked, whyIncomplete);
    }

    /// <summary>
    /// Why an entry that names no folder can still be a worktree somebody uses, or null for what a worktree that was not
    /// removed whole leaves behind, which holds nothing of one.
    /// </summary>
    private static string? WhyDoubted(string entry, string location)
    {
        // A path below a link to a drive that is not connected reads as absent, so the link itself is asked first.
        if (FileInformation.Default.FinalPath(entry) is null)
        {
            return UnreadableRoot.WhyItCouldNotBeReached(entry);
        }

        if (LongPath.ProbeFile(location) is not PathPresence.Absent)
        {
            return UnreadableRoot.WhyItCouldNotBeReached(location);
        }

        // git passes over an entry without the file, and with it over the commit that its worktree is on.
        return WorktreeFiles.Any(file => LongPath.ProbeFile(Path.Combine(entry, file)) is not PathPresence.Absent)
            ? $"Git does not list the worktree in {entry}, because its '{LocationFile}' file is missing, so Git LFS cannot tell "
                + "which files that worktree needs. Run 'git worktree repair' in the worktree, or delete that folder if you no "
                + "longer need it, and then scan again."
            : null;
    }

    /// <summary>
    /// What the in-use check asks about a repository: a program working in its checkout, or in any linked worktree, which
    /// uses the same git directory.
    /// </summary>
    public static LiveTreeQuery InUseQuery(string gitDirectory, string workTree) =>
        new(gitDirectory, workTree) { OtherCheckouts = [.. Of(gitDirectory).Linked.Select(linked => linked.Folder).OfType<string>()] };
}
