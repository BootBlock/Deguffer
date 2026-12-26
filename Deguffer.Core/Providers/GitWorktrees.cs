using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>A linked worktree of a repository.</summary>
/// <param name="Name">git's name for it, the folder that stands for it in the git directory.</param>
/// <param name="GitDirectory">That folder, which holds the worktree's own <c>HEAD</c> and <c>index</c>.</param>
/// <param name="Folder">Where it is checked out, or null where git recorded no folder.</param>
internal sealed record GitWorktree(string Name, string GitDirectory, string? Folder);

/// <param name="Unreadable">A folder or file Windows would not let Deguffer read, so what is listed may not be all, or null.</param>
internal sealed record GitWorktreeReading(IReadOnlyList<GitWorktree> Linked, string? Unreadable);

/// <summary>
/// The linked worktrees of a repository, as git records them: a folder for each in <c>worktrees</c> in the git directory,
/// with a <c>gitdir</c> file that names the <c>.git</c> file of the checkout. git writes that path in full, or relative to
/// the folder it stands in (<c>worktree.useRelativePaths</c>).
/// </summary>
internal static class GitWorktrees
{
    private const string WorktreesFolder = "worktrees";

    private const string LocationFile = "gitdir";

    public static GitWorktreeReading Of(string gitDirectory)
    {
        var folder = Path.Combine(gitDirectory, WorktreesFolder);
        var children = ChildDirectories.Under(folder);

        if (children.Unreadable)
        {
            return new([], folder);
        }

        var linked = new List<GitWorktree>();
        string? unreadable = null;

        // git reads an entry that is a link through it, and Deguffer only reads here, so a link is an entry too.
        foreach (var child in children.Directories.Concat(children.Links))
        {
            var entry = Path.Combine(folder, child.Name);
            var location = Path.Combine(entry, LocationFile);
            var gitFile = GitDirectory.NamedBy(location, prefix: string.Empty, from: entry);

            // git passes over an entry without the file when it lists the worktrees.
            if (gitFile is null && LongPath.ProbeFile(location) is not PathPresence.Absent)
            {
                unreadable ??= location;
            }

            linked.Add(new GitWorktree(child.Name, entry, Path.GetDirectoryName(gitFile)));
        }

        return new(linked, unreadable);
    }

    /// <summary>
    /// What the in-use check asks about a repository: a program working in its checkout, or in any linked worktree, which
    /// uses the same git directory.
    /// </summary>
    public static LiveTreeQuery InUseQuery(string gitDirectory, string workTree) =>
        new(gitDirectory, workTree) { OtherCheckouts = [.. Of(gitDirectory).Linked.Select(linked => linked.Folder).OfType<string>()] };
}
