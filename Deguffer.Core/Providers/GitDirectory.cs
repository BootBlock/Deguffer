using System.Text;
using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// The folder a repository keeps its own files in: the <c>.git</c> folder at its top, or the one a
/// <c>.git</c> file there names, as a linked worktree and a submodule have.
/// </summary>
internal static class GitDirectory
{
    /// <summary>
    /// The most a <c>.git</c> file may hold. It is one path, and Windows' own longest is 32,767 characters.
    /// </summary>
    private const int LongestLinkFile = 128 * 1024;

    private const string LinkPrefix = "gitdir: ";

    /// <summary>
    /// The folder for the repository at <paramref name="root"/>, or null where it cannot be established: Windows
    /// would not describe the <c>.git</c>, or it is a file that does not read as git writes one.
    /// </summary>
    public static string? Of(string root)
    {
        var entry = Path.Combine(root, ".git");

        if (LongPath.ProbeEntry(entry, out bool? isDirectory) is not PathPresence.Present)
        {
            return null;
        }

        return isDirectory is true ? entry : NamedBy(entry, root);
    }

    private static string? NamedBy(string file, string root)
    {
        if (BoundedFile.Read(file, LongestLinkFile) is not { } content)
        {
            return null;
        }

        try
        {
            var text = BoundedFile.StrictUtf8.GetString(content.Span).TrimEnd('\r', '\n');

            return text.StartsWith(LinkPrefix, StringComparison.Ordinal) && text.Length > LinkPrefix.Length
                ? Resolved(text[LinkPrefix.Length..], root)
                : null;
        }
        catch (DecoderFallbackException)
        {
            // Git may still make a path of these bytes, and Deguffer cannot say which.
            return null;
        }
    }

    /// <summary>
    /// A relative path is taken from where <paramref name="root"/> leads, as git takes it. From the spelling
    /// of a junction or a substituted drive, its <c>..</c> would name the folder around the link instead.
    /// </summary>
    private static string? Resolved(string named, string root)
    {
        if (Path.IsPathFullyQualified(named))
        {
            return LongPath.Configured(named);
        }

        return FileInformation.Default.FinalPath(root) is { } place
            ? LongPath.Configured(Path.Combine(place, named))
            : null;
    }
}
