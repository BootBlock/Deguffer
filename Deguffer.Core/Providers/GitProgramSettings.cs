using System.Collections.Frozen;

namespace Deguffer.Core.Providers;

/// <summary>
/// Which of a repository's settings would have git or Git LFS start a program for a prune or for its preview.
///
/// <para>The user's own configuration may name a program, which is how signing in is set up. One a repository
/// names came with the repository, and neither a scan nor a clean is where the user agreed to run it.</para>
/// </summary>
internal static class GitProgramSettings
{
    /// <summary>The scopes of the configuration that belongs to the repository, with what it includes.</summary>
    private static readonly FrozenSet<string> RepositoryScopes = FrozenSet.Create(StringComparer.Ordinal, "local", "worktree");

    /// <summary>
    /// What <c>git lfs install --local</c> writes for a filter, now and in earlier versions. They name Git LFS
    /// itself, which the user installed.
    /// </summary>
    private static readonly FrozenSet<string> GitLfsFilters = FrozenSet.Create(
        StringComparer.Ordinal,
        "git-lfs clean -- %f",
        "git-lfs clean %f",
        "git-lfs filter-process",
        "git-lfs filter-process --skip");

    /// <summary>The key in the repository's own configuration that names a program, or null where none does.</summary>
    public static string? ProgramNamedIn(IEnumerable<GitSetting> settings) =>
        settings.FirstOrDefault(setting =>
            RepositoryScopes.Contains(setting.Scope) && setting.Value.Length > 0 && NamesAProgram(setting))?.Key;

    /// <summary>
    /// Whether git 2.56 or git-lfs 3.8.1 starts the value of <paramref name="setting"/> while it works out what to
    /// keep or asks a server about an object: the ssh command, what answers for a password, a transfer agent
    /// (<c>docs/man/git-lfs-config.adoc</c>) or its arguments, which Git LFS hands to a shell beside it,
    /// and a filter, which git runs on a changed file to compare it. Git LFS's own filter starts its extensions in turn.
    /// </summary>
    private static bool NamesAProgram(GitSetting setting) =>
        setting.Key.Equals("core.sshcommand", StringComparison.OrdinalIgnoreCase)
        || setting.Key.Equals("core.askpass", StringComparison.OrdinalIgnoreCase)
        || setting.KeyIsWithin("credential.", "helper")
        || setting.KeyIsWithin("lfs.", "standalonetransferagent")
        || setting.KeyIsWithin("lfs.customtransfer.", ".path")
        || setting.KeyIsWithin("lfs.customtransfer.", ".args")
        || setting.KeyIsWithin("lfs.extension.", ".clean")
        || ((setting.KeyIsWithin("filter.", ".clean") || setting.KeyIsWithin("filter.", ".process")) && !GitLfsFilters.Contains(setting.Value));
}
