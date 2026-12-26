using System.Text;
using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// Asks one git about directories in one repository: whether each contains a tracked file.
///
/// <para>Candidates are passed as pathspecs, so a repository costs one listing, split only where the
/// command line demands it, and never one per directory. Beside the listing, git is asked once which
/// repository it reads (<see cref="GitRepositoryBound"/>), and one with no index whether anything was ever
/// added to it (<see cref="GitIndex"/>).</para>
/// </summary>
/// <param name="places">
/// How many git processes run at once, shared by every row that asks, because the cost of a query is
/// starting the process.
/// </param>
internal sealed class TrackedFileListing(IProcessRunner runner, SemaphoreSlim places)
{
    /// <summary>
    /// How many characters of pathspecs one invocation may carry.
    ///
    /// CreateProcess caps a command line at 32,767 characters, and overrunning it fails the launch
    /// outright rather than truncating. The ~2,700 held back covers the fixed prefix — the settings, the flags,
    /// <c>ls-files</c>, the <c>--</c> separator — and the quoted repository root, which is the only
    /// other part of the command line that varies in length.
    /// </summary>
    private const int PathspecBudget = 30_000;

    /// <summary>
    /// Whether git tracks a file in each of <paramref name="candidates"/>, all of them in the repository at
    /// <paramref name="root"/>. A candidate git would not answer for is left out: every one of them where
    /// the listing came from another repository, or from an index that was not there throughout, because
    /// that says nothing about these.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, bool>> AskAsync(
        string git,
        string root,
        IReadOnlyList<string> candidates,
        CancellationToken ct)
    {
        var answers = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        // A .git file that names no folder leaves nothing to hold git's answer against.
        if (GitDirectory.Of(root) is not { } own)
        {
            return answers;
        }

        var index = GitIndex.In(own);

        if (index.Presence is PathPresence.Refused)
        {
            return answers;
        }

        var run = GitRepositoryBound.QueryAt(root);
        var bound = InPlaceAsync(() => GitRepositoryBound.HoldsAsync(runner, git, root, own, run, ct), ct);
        var believed = index.Presence is PathPresence.Present
            ? Task.FromResult(true)
            : GitIndex.NothingWasEverAddedAsync(
                arguments => InPlaceAsync(() => GitRun.AskAsync(runner, git, $"{GitRun.In(root)} {arguments}", run, ct), ct));
        var listings = Task.WhenAll(Batch(root, candidates).Select(batch => ListAsync(git, root, run.Setting("LC_ALL", "C"), batch, ct)));

        await Task.WhenAll(bound, believed, listings).ConfigureAwait(false);

        if (!await bound.ConfigureAwait(false) || !await believed.ConfigureAwait(false) || GitIndex.In(own) != index)
        {
            return answers;
        }

        foreach (var (batch, tracked) in await listings.ConfigureAwait(false))
        {
            // A batch git would not answer for — a broken index, a partial clone, a launch that failed.
            // Reporting "no tracked files" for directories that were never examined is precisely the
            // failure this check exists to prevent, so they are left out.
            if (tracked is null)
            {
                continue;
            }

            foreach (var candidate in batch.ByPath.Values)
            {
                answers[candidate] = tracked.Contains(candidate);
            }
        }

        return answers;
    }

    /// <summary>The candidates in <paramref name="batch"/> git lists a tracked file in, or null where it did not answer.</summary>
    private async Task<(PathspecBatch Batch, HashSet<string>? Tracked)> ListAsync(
        string git,
        string root,
        ToolRun run,
        PathspecBatch batch,
        CancellationToken ct)
    {
        // --no-literal-pathspecs, because GIT_LITERAL_PATHSPECS=1 inherited from the user's
        // environment stops git reading the magic GitPathspec writes. Every pathspec is
        // then taken as a path beginning ":(", matches nothing, and git answers "nothing
        // tracked" successfully for every candidate.
        var outcome = await InPlaceAsync(
            () => GitRun.AskAsync(
                runner,
                git,
                $"--no-literal-pathspecs {GitRun.In(root)} ls-files -z --{batch.Pathspecs}",
                run,
                ct),
            ct).ConfigureAwait(false);

        return (batch, outcome.Succeeded && !SaysItCouldNotRead(outcome) ? HoldingTracked(outcome.StandardOutput, batch.ByPath) : null);
    }

    /// <summary>
    /// Whether git listed what it could and said that it could not read the rest.
    ///
    /// <para>A sparse index names a folder outside the sparse checkout by its tree, and git reads the tree to
    /// list what is below it. In a partial clone that does not have the tree, git 2.56 for Windows was observed
    /// to write <c>error: Could not read</c>, list nothing for that folder and exit 0. Read in the C locale,
    /// because git translates the word.</para>
    /// </summary>
    private static bool SaysItCouldNotRead(CommandOutcome outcome) =>
        outcome.StandardError.StartsWith("error:", StringComparison.Ordinal)
        || outcome.StandardError.Contains("\nerror:", StringComparison.Ordinal);

    private async Task<T> InPlaceAsync<T>(Func<Task<T>> ask, CancellationToken ct)
    {
        await places.WaitAsync(ct).ConfigureAwait(false);

        try
        {
            return await ask().ConfigureAwait(false);
        }
        finally
        {
            places.Release();
        }
    }

    /// <summary>
    /// Split the candidates into invocations whose pathspecs each fit <see cref="PathspecBudget"/>,
    /// each with its pathspecs already written as arguments.
    ///
    /// A repository contributing a few hundred deep paths overruns a single command line, and the
    /// launch failure that follows is indistinguishable at the call site from a clean "nothing is
    /// tracked".
    /// </summary>
    private static IEnumerable<PathspecBatch> Batch(string root, IReadOnlyList<string> candidates)
    {
        // Every path once: two candidates that differ only in case are one folder, and one question.
        var asked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batch = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pathspecs = new StringBuilder();

        foreach (var candidate in candidates)
        {
            var path = ToGitPath(root, candidate);

            if (!asked.Add(path))
            {
                continue;
            }

            var pathspec = GitPathspec.For(path);

            // The separating space, and the two quotes the argument string wraps the pathspec in.
            var cost = pathspec.Length + 3;

            // A single pathspec over the budget on its own still goes out alone rather than being
            // dropped: git is then the one that refuses it, and a refusal declines the candidate.
            if (batch.Count > 0 && pathspecs.Length + cost > PathspecBudget)
            {
                yield return new PathspecBatch(batch, pathspecs.ToString());
                batch = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                pathspecs.Clear();
            }

            batch.Add(path, candidate);
            pathspecs.Append(" \"").Append(pathspec).Append('"');
        }

        if (batch.Count > 0)
        {
            yield return new PathspecBatch(batch, pathspecs.ToString());
        }
    }

    /// <summary>
    /// The candidates in <paramref name="byPath"/> that contain a path in <paramref name="listing"/>, which
    /// is NUL separated (<c>-z</c>) because git otherwise quotes and escapes any path with a non-ASCII or
    /// unusual character, and a mangled path would silently fail to match its candidate.
    ///
    /// <para>Each folder on the way down a listed path is looked up, every one of them because candidates
    /// can be nested and a file in the inner one is in both. The lookup ignores case in every letter, as
    /// Windows does, and is also what discards the paths a <see cref="GitPathspec"/> glob matches beyond
    /// its candidate. Read as spans, because a repository that commits its output can list tens of
    /// thousands of paths.</para>
    /// </summary>
    internal static HashSet<string> HoldingTracked(string listing, Dictionary<string, string> byPath)
    {
        var tracked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidateAt = byPath.GetAlternateLookup<ReadOnlySpan<char>>();

        foreach (var range in listing.AsSpan().Split('\0'))
        {
            var path = listing.AsSpan()[range];

            for (var end = 0; end < path.Length; end++)
            {
                if (path[end] == '/' && candidateAt.TryGetValue(path[..end], out var candidate))
                {
                    tracked.Add(candidate);
                }
            }
        }

        return tracked;
    }

    /// <summary>A repository-relative path in the form git speaks: forward slashes, no drive.</summary>
    private static string ToGitPath(string repositoryRoot, string candidate) =>
        LongPath.Relative(repositoryRoot, candidate).Replace(Path.DirectorySeparatorChar, '/');

    /// <param name="ByPath">Each candidate by its path in the repository.</param>
    /// <param name="Pathspecs">The same candidates as arguments.</param>
    private sealed record PathspecBatch(Dictionary<string, string> ByPath, string Pathspecs);
}
