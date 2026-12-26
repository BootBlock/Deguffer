using System.Buffers;
using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// One Git LFS store and the work tree it is checked out in, and the arguments that send git to
/// exactly those two.
///
/// <para><b>Every argument names its target, so nothing is left for git to work out.</b> git is
/// started in Deguffer's own folder (<see cref="ProcessRunner"/>), so <c>--git-dir</c> and
/// <c>--work-tree</c> are given rather than <c>-C</c>, which leaves git to find them. It starts without
/// the variables that name another index, object store or set of refs (<see cref="GitRun"/>),
/// which git reads over these arguments. <c>lfs.storage</c> is set on the command line to the store the plan
/// measured, because git-lfs otherwise reads it from configuration when it runs: a value set after the
/// preview would send prune to a store shared with other repositories, which its manual says must
/// never be pruned. Observed against git-lfs 3.8.1: with <c>lfs.storage</c> configured elsewhere,
/// this still prunes the repository's own store.</para>
///
/// <para>Paths are given with forward slashes, which git and git-lfs read as Windows paths, so a
/// path that ends in a separator, such as a drive's root, cannot escape its closing quote.</para>
/// </summary>
/// <param name="Remotes">The names of the repository's remotes, as git reads them from <c>remote.&lt;name&gt;.url</c>.</param>
internal sealed record GitLfsCheckout(GitLfsStore Store, string WorkTree, IReadOnlyList<string> Remotes)
{
    /// <summary>What stands for bytes that are no UTF-8, so what git wrote is not known.</summary>
    public const char Unreadable = '\uFFFD';

    private static readonly SearchValues<char> NotInAnArgument = SearchValues.Create(['"', '\\', Unreadable]);

    /// <summary>
    /// What Git LFS reports about the repository, its endpoints and the remote prune checks among
    /// them, read with the pins every other command has (<see cref="GitLfsRemote"/>).
    /// </summary>
    public string EnvironmentArguments => Arguments("lfs env");

    /// <summary>The argument that sends git to <paramref name="gitDirectory"/>, a store's or a linked worktree's, for every query about it.</summary>
    public static string GitDirectoryArgument(string gitDirectory) => Quoted("--git-dir=" + Forward(gitDirectory));

    /// <summary>The names of the repository's submodules (<see cref="GitLfsSubmodules"/>).</summary>
    public IReadOnlyList<string> Submodules { get; init; } = [];

    /// <summary>
    /// The settings with which git compares no submodule, one for each, over what the repository says. Empty
    /// for a repository with none.
    /// </summary>
    public string SubmoduleSettings => string.Join(' ', Submodules.Select(name => $"-c {Quoted($"submodule.{name}.ignore=all")}"));

    /// <summary><paramref name="command"/>, sent to this git directory, work tree and store.</summary>
    public string Arguments(string command) =>
        $"{GitDirectoryArgument(Store.GitDirectory)} {Quoted("--work-tree=" + Forward(WorkTree))} "
        + $"-c {Quoted("lfs.storage=" + Forward(Store.Storage))} {command}";

    /// <summary>
    /// Whether <paramref name="name"/>, which a repository chose, is one argument once <see cref="Quoted"/>: a quote in it
    /// would end the argument and start others, and a backslash can take the closing quote with it.
    /// </summary>
    public static bool CanBeQuoted(string name) => !name.AsSpan().ContainsAny(NotInAnArgument) && !name.Any(char.IsControl);

    /// <summary>One argument, quoted whole, so a path or a remote's name with spaces in it stays one.</summary>
    public static string Quoted(string argument) => $"\"{argument}\"";

    /// <summary>A path as git is given it, with forward slashes.</summary>
    public static string Forward(string path) => LongPath.Display(path).Replace('\\', '/');
}

/// <summary>A store's checkout, or why it is not offered.</summary>
/// <param name="WhyNot">Why <paramref name="Checkout"/> is null, as a sentence for the plan.</param>
/// <param name="Unanswered">
/// Whether git or Windows could not answer, rather than answered with a reason not to prune. A row
/// holding only those was not examined.
/// </param>
internal sealed record GitLfsCheckoutReading(GitLfsCheckout? Checkout, string WhyNot, bool Unanswered);

/// <summary>
/// What git's configuration says about a store: where it is checked out, whether git-lfs keeps its
/// objects somewhere else, which remotes the repository has, and whether it would have git start a
/// program of its own. Read once git has agreed to read the repository.
///
/// <para><b>The settings are read twice, and only the second reading decides.</b> A file can be included for one work
/// tree alone (<c>includeIf "worktree:…"</c>), and git told of no work tree leaves it out. So the first reading says where
/// the checkout is, and the second is made with the arguments every later command has.</para>
///
/// <para><b>A program the repository names is a reason not to prune</b> (<see cref="GitProgramSettings"/>).
/// Setting the keys aside instead would compare the files, or ask the server, in a way the repository does not
/// work with.</para>
/// </summary>
internal static class GitLfsSettings
{
    private const string WorkTreeKey = "core.worktree";

    private const string StorageKey = "lfs.storage";

    private const string RemotePrefix = "remote.";

    private const string RemoteSuffix = ".url";

    public static async Task<GitLfsCheckoutReading> ReadAsync(
        IProcessRunner runner,
        string git,
        GitLfsStore store,
        CancellationToken ct)
    {
        // A submodule's git directory is asked for where it is, because only its configuration says where it
        // is checked out, and that is not read until git agrees to.
        var folder = store.Submodule is null ? Path.GetDirectoryName(store.GitDirectory)! : store.GitDirectory;

        if (await GitRepositoryBound.WhyNotReadAsync(runner, git, folder, store.GitDirectory, ct).ConfigureAwait(false) is { } unread)
        {
            return Unanswered(unread);
        }

        var placing = await GitRun
            .AskAsync(runner, git, $"{GitLfsCheckout.GitDirectoryArgument(store.GitDirectory)} {GitSetting.Query}", GitRun.Query, ct)
            .ConfigureAwait(false);

        if (!placing.Succeeded)
        {
            return Unread(store, placing);
        }

        // The last value wins, as it does for git.
        var configured = GitSetting.In(placing.StandardOutput).LastOrDefault(setting => setting.Key == WorkTreeKey)?.Value;

        if (WorkTreeOf(configured, store) is not { } workTree)
        {
            return Refused(
                $"git does not say where the submodule {store.Submodule} is checked out ({WorkTreeKey} is not set in "
                + $"{store.GitDirectory}), so Git LFS cannot tell which of its objects the checkout needs.");
        }

        return LongPath.ProbeDirectory(workTree) switch
        {
            PathPresence.Present => await CheckedOutAsync(runner, git, new GitLfsCheckout(store, workTree, []), ct).ConfigureAwait(false),
            PathPresence.Refused => Unanswered(UnreadableRoot.WhyItCouldNotBeReached(workTree)),
            _ => Refused(
                $"{store.GitDirectory} is checked out in {workTree}, which is not there, so Git LFS cannot tell which of "
                + "its objects the checkout needs."),
        };
    }

    /// <summary>What git's settings say with <paramref name="checkout"/> named, as every later command names it.</summary>
    private static async Task<GitLfsCheckoutReading> CheckedOutAsync(
        IProcessRunner runner,
        string git,
        GitLfsCheckout checkout,
        CancellationToken ct)
    {
        var store = checkout.Store;
        var outcome = await GitRun.AskAsync(runner, git, checkout.Arguments(GitSetting.Query), GitRun.Query, ct).ConfigureAwait(false);

        if (!outcome.Succeeded)
        {
            return Unread(store, outcome);
        }

        // Deguffer's own arguments are listed too, and say nothing about the repository.
        var settings = GitSetting.In(outcome.StandardOutput).Where(setting => setting.Scope != GitSetting.CommandScope).ToList();

        if (GitProgramSettings.ProgramNamedIn(settings) is { } program)
        {
            return Refused(
                $"The settings of the repository in {store.GitDirectory} name a program for Git or Git LFS to run ({program}). "
                + "Deguffer does not run a program that a repository names, so nothing is offered for it. If you trust that "
                + "program, run 'git lfs prune --verify-remote --verify-unreachable' in the repository yourself. Do not leave "
                + "out the second option: without it, Git LFS can remove the only copy of a file.");
        }

        string? storage = null;
        var remotes = new List<string>();

        foreach (var setting in settings)
        {
            switch (setting.Key)
            {
                case StorageKey:
                    storage = setting.Value;
                    break;

                case var remote when remote.Length > RemotePrefix.Length + RemoteSuffix.Length
                    && remote.StartsWith(RemotePrefix, StringComparison.Ordinal)
                    && remote.EndsWith(RemoteSuffix, StringComparison.Ordinal):
                    remotes.Add(remote[RemotePrefix.Length..^RemoteSuffix.Length]);
                    break;
            }
        }

        if (storage is not null && !NamesTheStore(storage, store))
        {
            return Refused(
                $"Git LFS is set to keep the objects for {store.GitDirectory} in '{storage}' (lfs.storage). Git LFS's own "
                + "manual says not to prune a store that several repositories may share, so it is left alone.");
        }

        return await GitLfsSubmodules.NamedAsync(runner, git, checkout with { Remotes = remotes }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Where git takes the work tree to be. A relative <c>core.worktree</c> is relative to the git
    /// directory. Unset, a repository's work tree is the folder holding its <c>.git</c>, and a
    /// submodule's is unknown, because its git directory is not inside it.
    /// </summary>
    private static string? WorkTreeOf(string? configured, GitLfsStore store) =>
        configured is { Length: > 0 }
            ? Resolved(configured, store)
            : store.Submodule is null
                ? Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(store.GitDirectory))
                : null;

    /// <summary>
    /// Whether a configured <c>lfs.storage</c> is the store's own folder anyway. A relative one is
    /// relative to the git directory (<c>fs/fs.go</c>).
    /// </summary>
    private static bool NamesTheStore(string configured, GitLfsStore store) =>
        Resolved(configured, store) is { } resolved
        && Path.TrimEndingDirectorySeparator(resolved).Equals(
            Path.TrimEndingDirectorySeparator(LongPath.Display(store.Storage)),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>A configured path as git reads it: as it stands where it is absolute, and relative to the git directory where not.</summary>
    private static string? Resolved(string configured, GitLfsStore store) =>
        LongPath.Configured(Path.IsPathFullyQualified(configured) ? configured : Path.Combine(store.GitDirectory, configured));

    private static GitLfsCheckoutReading Unread(GitLfsStore store, CommandOutcome outcome) =>
        Unanswered($"git could not read its configuration for {store.GitDirectory}. It said: {outcome.Message}");

    private static GitLfsCheckoutReading Refused(string why) => new(null, why, Unanswered: false);

    private static GitLfsCheckoutReading Unanswered(string why) => new(null, why, Unanswered: true);
}
