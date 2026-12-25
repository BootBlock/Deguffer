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
    /// The most a file that names a folder may hold. It is one path, and Windows' own longest is 32,767 characters.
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

        return isDirectory is true ? entry : NamedBy(entry, LinkPrefix, root);
    }

    /// <summary>
    /// The folder the one-line file at <paramref name="file"/> names after <paramref name="prefix"/>, relative
    /// to <paramref name="from"/> as git takes it, or null where it does not read as one.
    /// </summary>
    public static string? NamedBy(string file, string prefix, string from)
    {
        if (BoundedFile.Read(file, LongestLinkFile) is not { } content)
        {
            return null;
        }

        try
        {
            var text = BoundedFile.StrictUtf8.GetString(content.Span).TrimEnd('\r', '\n');

            return text.StartsWith(prefix, StringComparison.Ordinal) && text.Length > prefix.Length
                ? Resolved(text[prefix.Length..], from)
                : null;
        }
        catch (DecoderFallbackException)
        {
            // Git may still make a path of these bytes, and Deguffer cannot say which.
            return null;
        }
    }

    /// <summary>
    /// A relative path is taken from where <paramref name="from"/> leads, as git takes it. From the spelling
    /// of a junction or a substituted drive, its <c>..</c> would name the folder around the link instead.
    /// </summary>
    private static string? Resolved(string named, string from)
    {
        if (Path.IsPathFullyQualified(named))
        {
            return LongPath.Configured(named);
        }

        return FileInformation.Default.FinalPath(from) is { } place
            ? LongPath.Configured(Path.Combine(place, named))
            : null;
    }
}
