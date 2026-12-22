using System.Text;
using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <param name="Tracked">Candidates git reported as holding tracked files.</param>
/// <param name="Unanswered">
/// Candidates git was asked about and did not answer for, and candidates whose repository could not
/// be found because Windows would not say whether a <c>.git</c> above them is there. Distinct from
/// <see cref="Tracked"/> because nothing was learned about them either way, and distinct from an
/// empty result because the question could not be answered rather than never being needed.
/// </param>
/// <param name="Unasked">
/// Candidates inside a repository that git was never asked about, because git could not be found.
/// Not declined, because the recognition rule is what decides, but counted so the plan can say the
/// check did not run rather than read the same as one that ran and found nothing tracked.
/// </param>
public sealed record TrackedFileFindings(
    IReadOnlySet<string> Tracked,
    IReadOnlySet<string> Unanswered,
    IReadOnlySet<string> Unasked);

/// <summary>
/// Asks git whether any candidate directory contains a tracked file.
///
/// Intermediate output is <c>.gitignore</c>d by every standard .NET template, so a <em>tracked</em>
/// file inside one is evidence that it is not intermediate output at all — whatever the manifest
/// beside it claims. This is a second, independent opinion on the same question the recognition
/// rule answers, and it is the one that would catch a repository which deliberately commits
/// generated files.
///
/// Invocations are per repository, split only where the command line demands it, and never per
/// directory. Candidates are passed as pathspecs, so a source root holding fifty projects across
/// three repositories costs three listings — a per-directory check would cost more than the walk
/// it is protecting. Beside the listing, each repository is asked once whether it is the one git
/// reads (<see cref="GitRepositoryBound"/>), and one with no index whether it ever held anything
/// (<see cref="GitIndex"/>).
/// </summary>
public sealed class TrackedFileCheck(IUserEnvironment environment, IProcessRunner runner)
{
    /// <summary>
    /// How many characters of pathspecs one invocation may carry.
    ///
    /// CreateProcess caps a command line at 32,767 characters, and overrunning it fails the launch
    /// outright rather than truncating. The ~2,700 held back covers the fixed prefix — the flags,
    /// <c>ls-files</c>, the <c>--</c> separator — and the quoted repository root, which is the only
    /// other part of the command line that varies in length.
    /// </summary>
    private const int PathspecBudget = 30_000;

    /// <summary>
    /// What git could be told about <paramref name="candidates"/>, compared case-insensitively by
    /// the caller.
    ///
    /// Where git is absent, nothing is found tracked and nothing is declined: this check is
    /// corroboration, and the recognition rule is what decides. A machine without git installed
    /// gets the recognition rule alone, which is the same protection every other provider relies on.
    /// The candidates it would have asked about come back as
    /// <see cref="TrackedFileFindings.Unasked"/>, so that is said rather than silent. Git being
    /// present and not answering is a different thing entirely, and comes back as
    /// <see cref="TrackedFileFindings.Unanswered"/> for the caller to decline. So does a candidate
    /// whose repository Windows would not describe, because git could not be asked the right
    /// question about it.
    /// </summary>
    public async Task<TrackedFileFindings> FindTrackedAsync(
        IReadOnlyList<string> candidates,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        var tracked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unanswered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unasked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var git = candidates.Count == 0 ? null : environment.FindExecutable("git");
        var roots = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var refused = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var repository in candidates.GroupBy(
                     candidate => FindRepositoryRoot(candidate, roots, refused),
                     StringComparer.OrdinalIgnoreCase))
        {
            // Before the null-key test, not after it: grouping is lazy, so FindRepositoryRoot's walk
            // up the ancestors runs during this enumeration. A source folder that is not a
            // repository at all would otherwise stat its way through every candidate with no check
            // at all, the batch loop below never being reached.
            ct.ThrowIfCancellationRequested();

            // Candidates outside any repository have nothing to ask about.
            if (repository.Key is not { } root)
            {
                continue;
            }

            // Grouped even without git, so that a candidate outside any repository, which git would
            // not have been asked about either, is not reported as a check that failed to run.
            if (git is null)
            {
                unasked.UnionWith(repository);
                continue;
            }

            // A .git Windows would not describe may be this candidate's repository, so whatever an
            // outer repository says about it, or no repository at all, would be an answer about the
            // wrong question. It is declined as a question that could not be put.
            if (refused.Contains(root))
            {
                unanswered.UnionWith(repository);
                continue;
            }

            // A .git file that names no folder leaves nothing to hold git's answer against.
            if (GitDirectory.Of(root) is not { } own)
            {
                unanswered.UnionWith(repository);
                continue;
            }

            var run = GitRepositoryBound.QueryAt(root);
            var bound = GitRepositoryBound.HoldsAsync(runner, git, root, own, run, ct);
            var believed = GitIndex.CanBeBelievedAsync(runner, git, root, own, run, ct);
            var listing = ListAsync(git, root, run, [.. repository], ct);

            await Task.WhenAll(bound, believed, listing).ConfigureAwait(false);

            // A listing from any other repository, or from an index that is not there, says nothing about
            // these, whatever it lists, so they are declined as a question git would not answer.
            if (!await bound.ConfigureAwait(false) || !await believed.ConfigureAwait(false))
            {
                unanswered.UnionWith(repository);
                continue;
            }

            var listed = await listing.ConfigureAwait(false);
            tracked.UnionWith(listed.Tracked);
            unanswered.UnionWith(listed.Unanswered);
        }

        return new TrackedFileFindings(tracked, unanswered, unasked);
    }

    /// <summary>
    /// What git lists as tracked in <paramref name="candidates"/>, all of them in the repository at
    /// <paramref name="root"/>, and the ones it would not answer for.
    /// </summary>
    private async Task<(HashSet<string> Tracked, HashSet<string> Unanswered)> ListAsync(
        string git,
        string root,
        ToolRun run,
        IReadOnlyList<string> candidates,
        CancellationToken ct)
    {
        var tracked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unanswered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var relative = candidates.ToDictionary(
            candidate => ToGitPath(root, candidate),
            candidate => candidate,
            StringComparer.OrdinalIgnoreCase);

        foreach (var batch in Batch(relative))
        {
            ct.ThrowIfCancellationRequested();

            // --no-literal-pathspecs, because GIT_LITERAL_PATHSPECS=1 inherited from the user's
            // environment stops git reading the magic GitPathspec writes. Every pathspec is
            // then taken as a path beginning ":(", matches nothing, and git answers "nothing
            // tracked" successfully for every candidate.
            var outcome = await runner.RunAsync(
                git,
                $"--no-literal-pathspecs {GitRun.In(root)} ls-files -z --{batch.Pathspecs}",
                run,
                ct).ConfigureAwait(false);

            if (!outcome.Succeeded)
            {
                // A batch git would not answer for — a broken index, a partial clone, a launch
                // that failed. Reporting "no tracked files" for directories that were never
                // examined is precisely the failure this check exists to prevent, so they are
                // declined rather than passed.
                unanswered.UnionWith(batch.ByPath.Values);
                continue;
            }

            MarkTracked(outcome.StandardOutput, batch.ByPath, tracked);
        }

        return (tracked, unanswered);
    }

    /// <summary>
    /// Split the candidates into invocations whose pathspecs each fit <see cref="PathspecBudget"/>,
    /// each with its pathspecs already written as arguments.
    ///
    /// A repository contributing a few hundred deep paths overruns a single command line, and the
    /// launch failure that follows is indistinguishable at the call site from a clean "nothing is
    /// tracked". Grouping by repository is preserved: batching exists to keep the command line
    /// legal, not to reintroduce the process-per-directory cost that grouping avoids.
    /// </summary>
    private static IEnumerable<(Dictionary<string, string> ByPath, string Pathspecs)> Batch(
        IReadOnlyDictionary<string, string> byPath)
    {
        var batch = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pathspecs = new StringBuilder();

        foreach (var (path, candidate) in byPath)
        {
            var pathspec = GitPathspec.For(path);

            // The separating space, and the two quotes the argument string wraps the pathspec in.
            var cost = pathspec.Length + 3;

            // A single pathspec over the budget on its own still goes out alone rather than being
            // dropped: git is then the one that refuses it, and a refusal declines the candidate.
            if (batch.Count > 0 && pathspecs.Length + cost > PathspecBudget)
            {
                yield return (batch, pathspecs.ToString());
                batch = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                pathspecs.Clear();
            }

            batch.Add(path, candidate);
            pathspecs.Append(" \"").Append(pathspec).Append('"');
        }

        if (batch.Count > 0)
        {
            yield return (batch, pathspecs.ToString());
        }
    }

    /// <summary>
    /// Attribute each tracked path git listed back to the candidate that contains it. Output is NUL
    /// separated (<c>-z</c>) because git otherwise quotes and escapes any path with a non-ASCII or
    /// unusual character, and a mangled path would silently fail to match its candidate.
    /// </summary>
    private static void MarkTracked(
        string output,
        IReadOnlyDictionary<string, string> byPath,
        HashSet<string> tracked)
    {
        foreach (var line in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            // Ignoring case in every letter, as Windows does: this is also what discards the paths a
            // GitPathspec glob matches beyond its candidate.
            foreach (var (path, candidate) in byPath)
            {
                if (line.StartsWith(path + '/', StringComparison.OrdinalIgnoreCase))
                {
                    tracked.Add(candidate);
                }
            }
        }
    }

    /// <summary>A repository-relative path in the form git speaks: forward slashes, no drive.</summary>
    private static string ToGitPath(string repositoryRoot, string candidate) =>
        LongPath.Relative(repositoryRoot, candidate).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>
    /// The repository containing <paramref name="candidate"/>, or null if it is not in one.
    ///
    /// Found by walking up for <c>.git</c> rather than by asking git: this runs per candidate, and
    /// the whole point of grouping is to avoid a process per directory. <c>.git</c> is matched as
    /// either a directory or a file, because a worktree and a submodule both record it as a file.
    ///
    /// <para>The walk stops at a <c>.git</c> Windows would not describe, and adds the directory
    /// holding it to <paramref name="refused"/>. Walking past it would find an outer repository, or
    /// none, and answer "nothing tracked" for a candidate that repository does not hold.</para>
    ///
    /// Every directory the walk passes is remembered in <paramref name="known"/> with the answer it
    /// led to, because sibling projects share almost all of their ancestors, and without it each
    /// candidate would probe the same directories again. The answer for a directory is the nearest
    /// repository at or above it, so it holds for every candidate beneath that directory.
    /// </summary>
    private static string? FindRepositoryRoot(
        string candidate,
        Dictionary<string, string?> known,
        HashSet<string> refused)
    {
        var visited = new List<string>();
        string? root = null;

        for (var directory = Path.GetDirectoryName(candidate.TrimEnd(Path.DirectorySeparatorChar));
             !string.IsNullOrEmpty(directory);
             directory = Path.GetDirectoryName(directory))
        {
            if (known.TryGetValue(directory, out root))
            {
                break;
            }

            visited.Add(directory);
            var git = Path.Combine(directory, ".git");

            var presence = LongPath.ProbeEntry(git);

            if (presence is PathPresence.Refused)
            {
                refused.Add(directory);
            }

            if (presence is not PathPresence.Absent)
            {
                root = directory;
                break;
            }
        }

        foreach (var directory in visited)
        {
            known[directory] = root;
        }

        return root;
    }
}
