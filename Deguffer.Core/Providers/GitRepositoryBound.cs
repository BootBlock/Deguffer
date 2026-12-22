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
    /// Whether <paramref name="root"/> is the top of the work tree git reads when it starts there with
    /// <paramref name="run"/>. False where that could not be established, a git that failed included.
    /// </summary>
    /// <param name="run">What <see cref="QueryAt"/> gave for <paramref name="root"/>.</param>
    public static async Task<bool> HoldsAsync(IProcessRunner runner, string git, string root, ToolRun run, CancellationToken ct)
    {
        var place = await runner
            .RunAsync(git, $"-C \"{root}\" rev-parse --is-inside-work-tree --show-prefix", run, ct)
            .ConfigureAwait(false);

        // The way down from the top follows on a line of its own, empty at the top. It is empty outside a
        // work tree too, as in a folder below a bare repository, so it is an answer only beside "true".
        return place.Succeeded && place.StandardOutput.AsSpan().Trim() is "true";
    }
}
