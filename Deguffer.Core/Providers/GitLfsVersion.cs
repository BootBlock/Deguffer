namespace Deguffer.Core.Providers;

/// <summary>
/// Whether the installed Git LFS reads a repository's settings as git gives them.
///
/// <para>Release 3.8.1 is the first that reads the settings as git lists them. Only from there on does git's own answer say
/// which program Git LFS would start (<see cref="GitProgramSettings"/>).</para>
/// </summary>
internal static class GitLfsVersion
{
    /// <summary>The first release that reads them so.</summary>
    public static readonly Version Oldest = new(3, 8, 1);

    private const string Opening = "git-lfs/";

    /// <summary>
    /// Whether <paramref name="said"/>, what <c>git lfs version</c> printed, names <see cref="Oldest"/> or a later
    /// release. False where it names none that can be read, and for a build made before the release it names.
    /// </summary>
    public static bool IsNewEnough(string said)
    {
        if (!said.StartsWith(Opening, StringComparison.Ordinal))
        {
            return false;
        }

        var number = said.AsSpan(Opening.Length);
        var end = number.IndexOfAnyExcept("0123456789.");

        if (end >= 0 && number[end] == '-')
        {
            return false;
        }

        return Version.TryParse(end < 0 ? number : number[..end], out var version) && version >= Oldest;
    }
}
