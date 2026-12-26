namespace Deguffer.Core.Providers;

/// <summary>
/// The question that lists entries of a repository's whole index, for a git that is sent to it with <c>--git-dir</c>.
///
/// <para><b>The whole index is asked for by name.</b> git lists only what is below the folder it was started in where that
/// folder is inside the work tree, says nothing of the rest, and succeeds. Deguffer's own folder is inside the
/// work tree of a repository that is checked out in the user's profile. <c>:/</c> is the top of the work tree, unless
/// <c>GIT_LITERAL_PATHSPECS</c> in the user's environment makes git take it for a file's name, and
/// <c>--full-name</c> writes each path from there.</para>
/// </summary>
internal static class GitIndexEntries
{
    /// <param name="which">The option of <c>git ls-files</c> that says which entries, and what of each.</param>
    public static string Question(string which) => $"--no-literal-pathspecs ls-files -z --full-name {which} -- :/";
}
