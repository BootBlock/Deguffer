using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// The submodules of a checkout, by the names under which git is told not to compare them.
///
/// <para>Git LFS asks git what a checkout has changed, and to compare a submodule git starts a second git
/// inside it, which follows the submodule's own settings. Prune needs nothing from there, because a submodule has
/// a store of its own. <c>diff.ignoreSubmodules</c> has no effect on the question Git LFS asks (observed with git
/// 2.56 and git-lfs 3.8.1). <c>submodule.&lt;name&gt;.ignore</c> has, for a submodule that <c>.gitmodules</c> names.
/// A checkout with one it does not name, or names in a way git can read otherwise, is not offered.</para>
/// </summary>
internal static class GitLfsSubmodules
{
    private const string FileName = ".gitmodules";

    private const string PathOpening = "submodule.";

    private const string PathEnding = ".path";

    /// <summary>Every entry of the index, each with its mode, its object, its stage, a tab and its path.</summary>
    private static readonly string Index = GitIndexEntries.Question("--stage");

    /// <summary>The mode of an entry that is a submodule, or a repository added without being made one.</summary>
    private const string SubmoduleMode = "160000 ";

    /// <summary>The stage of an entry that is not in conflict.</summary>
    private const char Merged = '0';

    /// <summary><paramref name="checkout"/> with the names of its submodules, or why it is not offered.</summary>
    public static async Task<GitLfsCheckoutReading> NamedAsync(
        IProcessRunner runner,
        string git,
        GitLfsCheckout checkout,
        CancellationToken ct)
    {
        var index = await GitRun.AskAsync(runner, git, checkout.Arguments(Index), GitRun.Query, ct).ConfigureAwait(false);

        // git can list what it could, say on its error stream what it could not read, and succeed.
        if (!index.Succeeded || index.StandardError.Length > 0)
        {
            return Unanswered($"git could not list the files of {checkout.WorkTree}. It said: {index.StandardError.Trim()}");
        }

        var paths = PathsIn(index.StandardOutput);

        if (paths.Count == 0)
        {
            return new(checkout, string.Empty, Unanswered: false);
        }

        var file = Path.Combine(checkout.WorkTree, FileName);

        switch (LongPath.ProbeEntry(file))
        {
            case PathPresence.Refused:
                return Unanswered(UnreadableRoot.WhyItCouldNotBeReached(file));

            case PathPresence.Absent:
                return Unnamed(checkout, paths.First());
        }

        var recorded = await GitRun
            .AskAsync(runner, git, GitSetting.QueryOf(GitLfsCheckout.Forward(file)), GitRun.Query, ct)
            .ConfigureAwait(false);

        return recorded.Succeeded
            ? Named(checkout, paths, [.. GitSetting.In(recorded.StandardOutput)])
            : Unanswered($"git could not read {file}. It said: {recorded.Message}");
    }

    /// <summary>
    /// The path of every submodule in the index, and of a <c>.gitmodules</c> in conflict, which git then does not
    /// read and which is never the path of a submodule it names.
    /// </summary>
    private static HashSet<string> PathsIn(string index)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);

        foreach (var range in index.AsSpan().Split('\0'))
        {
            var entry = index.AsSpan(range);
            var tab = entry.IndexOf('\t');

            if (tab > 0
                && (entry.StartsWith(SubmoduleMode, StringComparison.Ordinal)
                    || (entry[(tab + 1)..].SequenceEqual(FileName) && entry[tab - 1] != Merged)))
            {
                paths.Add(entry[(tab + 1)..].ToString());
            }
        }

        return paths;
    }

    private static GitLfsCheckoutReading Named(GitLfsCheckout checkout, HashSet<string> paths, IReadOnlyList<GitSetting> recorded)
    {
        var settings = recorded.Where(setting => setting.KeyIsWithin(PathOpening, PathEnding)).ToList();
        var names = settings
            .Where(setting => setting.Key.Length > PathOpening.Length + PathEnding.Length)
            .ToLookup(setting => setting.Value, setting => setting.Key[PathOpening.Length..^PathEnding.Length], StringComparer.Ordinal);

        // A key that is cut at a line end in its name can be any submodule's, and git keeps one path of a name with two.
        var doubtful = settings.Any(setting => !setting.Key.EndsWith(PathEnding, StringComparison.Ordinal))
            || settings.DistinctBy(setting => setting.Key, StringComparer.Ordinal).Count() < settings.Count;

        return paths.FirstOrDefault(path => doubtful || !IsReadByGit(path) || !names[path].Any() || !names[path].All(CanBeGiven)) is { } unnamed
            ? Unnamed(checkout, unnamed)
            : new(
                checkout with { Submodules = [.. paths.SelectMany(path => names[path]).Order(StringComparer.Ordinal)] },
                string.Empty,
                Unanswered: false);
    }

    /// <summary>Whether git takes <paramref name="path"/> for a submodule's path, and it was read as git wrote it.</summary>
    private static bool IsReadByGit(string path) => !path.StartsWith('-') && !path.Contains(GitLfsCheckout.Unreadable);

    /// <summary>
    /// Whether <paramref name="name"/> reaches git as it stands, and git takes it for a submodule's name, which it does
    /// not where a part of it is <c>..</c>. On the command line an <c>=</c> would end the key.
    /// </summary>
    private static bool CanBeGiven(string name) =>
        !name.Contains("..", StringComparison.Ordinal)
        && !name.Contains('=')
        && GitLfsCheckout.CanBeQuoted(name);

    private static GitLfsCheckoutReading Unnamed(GitLfsCheckout checkout, string path) => new(
        null,
        $"The repository in {checkout.WorkTree} has another repository in it, '{path}', and its {FileName} file does not name that "
        + "one clearly. Deguffer then cannot stop Git from following that repository's settings, so nothing is offered.",
        Unanswered: false);

    private static GitLfsCheckoutReading Unanswered(string why) => new(null, why, Unanswered: true);
}
