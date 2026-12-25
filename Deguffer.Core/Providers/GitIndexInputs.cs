using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// Everything in a repository that <c>git ls-files</c> reads to say what is tracked there, so
/// <see cref="ToolAnswerMemory"/> asks again the moment any of it changes (#1104).
///
/// <para><b>The index</b> alone lists what is tracked, and git replaces the file whenever that changes, so
/// it is also compared by which file it is (<see cref="ToolInputs.Identified"/>): a repository put in the
/// place of another can bring an index of the same size and times.
/// Where the repository splits it, the index names a shared one beside it. That file is named after its
/// own content and git sets its write time each time it reads it, so it is compared without that time
/// (<see cref="ToolInputs.NamedAfterContent"/>).</para>
///
/// <para><b>What leads to the index.</b> A linked worktree and a submodule have a <c>.git</c> file naming
/// the folder that holds theirs. The repository's own <c>config</c>, in the folder <c>commondir</c> names
/// for a worktree, and <c>config.worktree</c> can move the work tree that paths are listed
/// against. <c>HEAD</c> says nothing about what is tracked, and without it git reads no repository
/// there at all, so a repository that loses it is asked about again.</para>
///
/// <para><b>The user's own and the system's configuration are left out.</b> git takes the work tree from
/// the repository's configuration alone, so theirs can stop git answering (<c>safe.directory</c>) and
/// cannot change what the index lists. An answer given before that is still what the index says.</para>
/// </summary>
internal static class GitIndexInputs
{
    /// <summary>
    /// The inputs for the repository at <paramref name="root"/> as it stands now, or null where they cannot
    /// be established, so that the answer is asked for every time.
    ///
    /// <para>Null, never a guess, wherever this and git could read different files: a <c>.git</c> file that
    /// does not read as git writes it, and an index that is not where this looked for it, which git takes for
    /// an empty one (<see cref="GitIndex"/>). Null for a link
    /// too, because a link's own times stay the same while the file it leads to is written.</para>
    /// </summary>
    /// <param name="git">The git asked.</param>
    public static ToolInputs? Of(string git, string root)
    {
        if (GitDirectory.Of(root) is not { } folder)
        {
            return null;
        }

        var files = new List<string> { git };
        var dotGit = Path.Combine(root, ".git");

        // A folder there is not stamped: its own times move whenever git writes any file in it.
        if (!string.Equals(folder, dotGit, StringComparison.OrdinalIgnoreCase))
        {
            files.Add(dotGit);
        }

        var common = folder;
        var commonDir = Path.Combine(folder, "commondir");
        files.Add(commonDir);

        if (LongPath.ProbeEntry(commonDir) is not PathPresence.Absent)
        {
            if (GitDirectory.NamedBy(commonDir, string.Empty, folder) is not { } shared)
            {
                return null;
            }

            common = shared;
        }

        var index = Path.Combine(folder, "index");

        if (LongPath.ProbeEntry(index) is not PathPresence.Present || SharedIndexesIn(folder) is not { } sharedIndexes)
        {
            return null;
        }

        files.Add(Path.Combine(common, "config"));
        files.Add(Path.Combine(folder, "config.worktree"));
        files.Add(Path.Combine(folder, "HEAD"));

        // The executable is left out of this: package managers install tools as links, and one
        // updated through its link still answers this question the same way.
        return files.Skip(1).Append(index).Concat(sharedIndexes).Any(IsLink)
            ? null
            : new ToolInputs { Files = files, Identified = [index], NamedAfterContent = sharedIndexes };
    }

    /// <summary>A link there, or one Windows would not say about. Nothing there is not a link.</summary>
    private static bool IsLink(string path) =>
        LongPath.ProbeEntry(path, out _, out bool? isLink) is not PathPresence.Absent && isLink is not false;

    /// <summary>The shared indexes beside the index in name order, or null where the folder would not list.</summary>
    private static IReadOnlyList<string>? SharedIndexesIn(string folder)
    {
        var names = FolderEntries.Of(
            folder,
            static (ref System.IO.Enumeration.FileSystemEntry entry) =>
                entry.FileName.StartsWith("sharedindex.", StringComparison.OrdinalIgnoreCase) ? entry.ToFullPath() : null);

        return names is null ? null : [.. names.OfType<string>().Order(StringComparer.Ordinal)];
    }
}
