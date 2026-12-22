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
                ? LongPath.Configured(Path.Combine(root, text[LinkPrefix.Length..]))
                : null;
        }
        catch (DecoderFallbackException)
        {
            // Not text, so not a path git could follow either.
            return null;
        }
    }
}
