using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// Keeps a question about one repository from being answered by the repository around it.
///
/// <para>Where the <c>.git</c> git starts from is not a repository it can read, such as one whose
/// <c>HEAD</c> was lost in a power cut, git looks in each folder above for another. Observed with git
/// 2.56 for Windows: asked about such a repository inside a healthy one, <c>ls-files</c> read the outer
/// index, listed nothing and exited 0, which reads as "nothing tracked" for files git was never able to
/// look up.</para>
///
/// <para><b><c>GIT_CEILING_DIRECTORIES</c> stops that search</b> at the folder holding the repository, and
/// git then fails. Naming the repository with <c>--git-dir</c> would stop it too, and would also turn off
/// git's refusal to read a repository another account owns, whose configuration can name programs to
/// run.</para>
///
/// <para><b>The ceiling holds only where git compares it with the path Deguffer wrote.</b> Git resolves the
/// folder it runs in and walks up from there, so for a repository that is itself a junction, or on a
/// substituted drive, the folders above it are not the ones Deguffer sees. A ceiling cannot name a folder
/// with a <c>;</c> in its path either, because <c>;</c> separates one ceiling from the next. All three
/// were observed to let the outer repository answer, so there git is also asked whether the folder is the
/// top of the repository it found.</para>
/// </summary>
internal static class GitRepositoryBound
{
    private const string Ceilings = "GIT_CEILING_DIRECTORIES";

    /// <summary>A git query that looks for a repository at <paramref name="root"/> and in no folder above it.</summary>
    public static ToolRun QueryAt(string root) =>
        Path.GetDirectoryName(root) is { Length: > 0 } above ? GitRun.Query.Setting(Ceilings, above) : GitRun.Query;

    /// <summary>
    /// Whether git started at <paramref name="root"/> with <paramref name="run"/> reads the repository there
    /// and no other. False where that could not be established, a git that failed included.
    /// </summary>
    /// <param name="run">What <see cref="QueryAt"/> gave for <paramref name="root"/>.</param>
    public static async Task<bool> HoldsAsync(IProcessRunner runner, string git, string root, ToolRun run, CancellationToken ct)
    {
        if (CeilingHolds(root))
        {
            return true;
        }

        // Empty at the top of a work tree, and the way down from the top anywhere else.
        var below = await runner.RunAsync(git, $"-C \"{root}\" rev-parse --show-prefix", run, ct).ConfigureAwait(false);

        return below.Succeeded && string.IsNullOrWhiteSpace(below.StandardOutput);
    }

    private static bool CeilingHolds(string root) =>
        !root.Contains(Path.PathSeparator)
        && FileInformation.Default.FinalPath(root) is { } final
        && string.Equals(final, LongPath.Extended(root), StringComparison.OrdinalIgnoreCase);
}
