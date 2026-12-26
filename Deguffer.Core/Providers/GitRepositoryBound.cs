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
/// <para><b>Git is also asked which repository it reads, every time,</b> because a ceiling git does not
/// match is ignored in silence. Observed: a repository that is itself a junction, whose folders above are
/// not the ones Deguffer sees; one at the root of a substituted drive, which has no folder above to name;
/// and one below a folder with a <c>;</c> in its name, which separates one ceiling from the next. Which
/// other paths and builds of git miss a ceiling is not something Deguffer can list.</para>
/// </summary>
internal static class GitRepositoryBound
{
    private const string Ceilings = "GIT_CEILING_DIRECTORIES";

    /// <summary>A git query that looks for a repository at <paramref name="root"/> and in no folder above it.</summary>
    public static ToolRun QueryAt(string root) =>
        Path.GetDirectoryName(root) is { Length: > 0 } above ? GitRun.Query.Setting(Ceilings, above) : GitRun.Query;

    /// <summary>
    /// Whether git started at <paramref name="root"/> with <paramref name="run"/> reads the repository there:
    /// the folder is the top of its work tree, and its <c>.git</c> leads to the folder git reads. False where
    /// that could not be established, a git that failed included.
    /// </summary>
    /// <param name="own">The folder the repository keeps its own files in (<see cref="GitDirectory.Of"/>).</param>
    /// <param name="run">What <see cref="QueryAt"/> gave for <paramref name="root"/>.</param>
    public static async Task<bool> HoldsAsync(
        IProcessRunner runner,
        string git,
        string root,
        string own,
        ToolRun run,
        CancellationToken ct)
    {
        var place = await GitRun
            .AskAsync(runner, git, $"{GitRun.In(root)} rev-parse --is-inside-work-tree --show-prefix --git-dir", run, ct)
            .ConfigureAwait(false);

        // The way down from the top is the second line, empty at the top. It is empty outside a work tree
        // too, as in a folder below a bare repository, so it is an answer only beside "true". The third is
        // needed because an outer repository can name this very folder as its work tree.
        return place.Succeeded
            && place.StandardOutput.ReplaceLineEndings("\n").Split('\n') is ["true", "", { Length: > 0 } read, ""]
            && LeadToOnePlace(own, Path.Combine(root, read));
    }

    /// <summary>
    /// Why git, started at <paramref name="folder"/> and left to find the repository, does not read the one
    /// that keeps its files in <paramref name="own"/>, or null where it does. A sentence for the plan.
    ///
    /// <para>Asked before a repository is named with <c>--git-dir</c>, because git then reads one another
    /// account owns without the refusal it gives here, and what the user allowed with
    /// <c>safe.directory</c> decides only here.</para>
    /// </summary>
    public static async Task<string?> WhyNotReadAsync(
        IProcessRunner runner,
        string git,
        string folder,
        string own,
        CancellationToken ct)
    {
        var outcome = await GitRun
            .AskAsync(runner, git, $"{GitRun.In(folder)} rev-parse --git-dir", QueryAt(folder), ct)
            .ConfigureAwait(false);

        if (!outcome.Succeeded)
        {
            return $"Git would not read the repository in {own}, so nothing was asked of it. It said: {outcome.Message}";
        }

        return outcome.LastLine is { } read && LeadToOnePlace(own, Path.Combine(folder, read))
            ? null
            : $"Git does not read the repository in {own} when it looks for one there, so nothing was asked of it.";
    }

    /// <summary>
    /// Git resolves links on the way to a folder and Deguffer does not, so two spellings are compared by
    /// where each leads.
    /// </summary>
    private static bool LeadToOnePlace(string own, string answered) =>
        LongPath.Configured(answered) is { } read
        && (string.Equals(own, read, StringComparison.OrdinalIgnoreCase)
            || (FileInformation.Default.FinalPath(own) is { } expected
                && string.Equals(expected, FileInformation.Default.FinalPath(read), StringComparison.Ordinal)));
}
