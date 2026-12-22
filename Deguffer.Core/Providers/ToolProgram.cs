using System.Text;

namespace Deguffer.Core.Providers;

/// <summary>
/// The files that say which program answers when Deguffer starts an executable it found on the PATH,
/// for a tool's <see cref="ToolInputs"/>.
///
/// <para><b>Scoop puts a shim on the PATH.</b> The executable there is a small starter that never
/// changes, and the <c>.shim</c> file beside it names the program it starts, under the app's
/// <c>current</c> folder (<a href="https://github.com/ScoopInstaller/Shim">Shim</a>). An update moves
/// only what <c>current</c> links to, so the shim alone would read the same across two versions of the
/// tool. The program it names is stamped as well.</para>
/// </summary>
internal static class ToolProgram
{
    /// <summary>Far past any shim, which holds a path and perhaps the arguments put before the user's.</summary>
    private const int MaximumShimBytes = 64 * 1024;

    /// <summary><paramref name="executable"/>, the shim file beside it, and the program that file names.</summary>
    public static IReadOnlyList<string> Files(string executable)
    {
        var shim = Path.ChangeExtension(executable, ".shim");

        return TargetIn(shim) is { } target ? [executable, shim, target] : [executable, shim];
    }

    /// <summary>The full path a shim file's <c>path = "..."</c> line names, or null where there is none.</summary>
    private static string? TargetIn(string shim)
    {
        if (BoundedFile.Read(shim, MaximumShimBytes) is not { } content)
        {
            return null;
        }

        string text;

        try
        {
            text = BoundedFile.StrictUtf8.GetString(content.Span);
        }
        catch (DecoderFallbackException)
        {
            // Not a shim Scoop wrote. The file itself is stamped, so a change to it still asks again.
            return null;
        }

        foreach (var line in text.AsSpan().EnumerateLines())
        {
            if (line.IndexOf('=') is var equals and > 0 && line[..equals].Trim() is "path")
            {
                var target = line[(equals + 1)..].Trim().Trim('"').ToString();

                return Path.IsPathFullyQualified(target) ? target : null;
            }
        }

        return null;
    }
}
