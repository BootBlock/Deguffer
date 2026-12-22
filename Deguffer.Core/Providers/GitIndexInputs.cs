using System.Text;
using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// Everything <c>git ls-files</c> reads to say what a repository tracks, so
/// <see cref="ToolAnswerMemory"/> asks again the moment any of it changes (#1104).
///
/// <para><b>The index</b> alone lists what is tracked, and git replaces the file whenever that changes.
/// Where the repository splits it, the index names a shared one beside it. That file is named after its
/// own content and git sets its write time each time it reads it, so it is compared without that time
/// (<see cref="ToolInputs.NamedAfterContent"/>).</para>
///
/// <para><b>What leads to the index.</b> A linked worktree and a submodule have a <c>.git</c> file naming
/// the folder that holds theirs. The repository's own <c>config</c>, in the folder <c>commondir</c> names
/// for a worktree, and <c>config.worktree</c> can move the work tree that paths are listed
/// against.</para>
/// </summary>
internal static class GitIndexInputs
{
    /// <summary>
    /// The most a <c>.git</c> or <c>commondir</c> file may hold. Each is one path, and Windows' own longest
    /// is 32,767 characters.
    /// </summary>
    private const int LongestPathFile = 128 * 1024;

    private const string GitDirPrefix = "gitdir: ";

    /// <summary>
    /// The inputs for the repository at <paramref name="root"/> as it stands now, or null where they cannot
    /// be established, so that the answer is asked for every time.
    ///
    /// <para>Null, never a guess, wherever this and git could read different files: a <c>.git</c> file that
    /// does not read as git writes it, and an index that is not where this looked for it. Null for a link
    /// too, because a link's own times stay the same while the file it leads to is written.</para>
    /// </summary>
    /// <param name="git">The git asked.</param>
    public static ToolInputs? Of(string git, string root)
    {
        var dotGit = Path.Combine(root, ".git");
        var files = new List<string> { git };
        var folder = dotGit;

        if (InputStamp.Of(dotGit) is not { Presence: PathPresence.Present } entry)
        {
            return null;
        }

        if (!entry.IsDirectory)
        {
            files.Add(dotGit);

            if (PathIn(dotGit, GitDirPrefix, root) is not { } elsewhere)
            {
                return null;
            }

            folder = elsewhere;
        }

        var common = folder;
        var commonDir = Path.Combine(folder, "commondir");
        files.Add(commonDir);

        if (LongPath.ProbeEntry(commonDir) is not PathPresence.Absent)
        {
            if (PathIn(commonDir, string.Empty, folder) is not { } shared)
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

        files.Add(index);
        files.Add(Path.Combine(common, "config"));
        files.Add(Path.Combine(folder, "config.worktree"));

        // The executable is left out of this: package managers install tools as links, and one
        // updated through its link still answers this question the same way.
        return files.Skip(1).Concat(sharedIndexes).Any(IsLink)
            ? null
            : new ToolInputs { Files = files, NamedAfterContent = sharedIndexes };
    }

    /// <summary>A link there, or one Windows would not say about. Nothing there is not a link.</summary>
    private static bool IsLink(string path) =>
        LongPath.ProbeEntry(path) is not PathPresence.Absent && LongPath.IsReparsePoint(path);

    /// <summary>The shared indexes beside the index in name order, or null where the folder would not list.</summary>
    private static IReadOnlyList<string>? SharedIndexesIn(string folder)
    {
        var names = FolderEntries.Of(
            folder,
            static (ref System.IO.Enumeration.FileSystemEntry entry) =>
                entry.FileName.StartsWith("sharedindex.", StringComparison.OrdinalIgnoreCase) ? entry.ToFullPath() : null);

        return names is null ? null : [.. names.OfType<string>().Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The folder the one-line file at <paramref name="file"/> names after <paramref name="prefix"/>,
    /// relative to <paramref name="from"/> as git takes it, or null where it does not read as one.
    /// </summary>
    private static string? PathIn(string file, string prefix, string from)
    {
        if (BoundedFile.Read(file, LongestPathFile) is not { } content)
        {
            return null;
        }

        try
        {
            var text = BoundedFile.StrictUtf8.GetString(content.Span).TrimEnd('\r', '\n');

            return text.StartsWith(prefix, StringComparison.Ordinal) && text.Length > prefix.Length
                ? LongPath.Configured(Path.GetFullPath(text[prefix.Length..], from))
                : null;
        }
        catch (Exception ex) when (ex is DecoderFallbackException or ArgumentException or PathTooLongException)
        {
            // Not text, or no path can be made of it, so where git looks is not known.
            return null;
        }
    }
}
