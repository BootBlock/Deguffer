using Deguffer.Core.Execution;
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
    IReadOnlySet<string> Unasked)
{
    /// <summary>
    /// Whether the check keeps <paramref name="candidate"/> out of a plan: git tracks a file in it, or could
    /// not be asked. Both are "the second opinion did not clear this", and only the reason the user is told
    /// differs.
    /// </summary>
    public bool Declines(string candidate) => Tracked.Contains(candidate) || Unanswered.Contains(candidate);
}

/// <summary>
/// Asks git whether any candidate directory contains a tracked file.
///
/// Intermediate output is <c>.gitignore</c>d by every standard .NET template, so a <em>tracked</em>
/// file inside one is evidence that it is not intermediate output at all — whatever the manifest
/// beside it claims. This is a second, independent opinion on the same question the recognition
/// rule answers, and it is the one that would catch a repository which deliberately commits
/// generated files.
///
/// <para><b>What a repository answered is remembered</b> while everything git read to say it reads the same
/// (<see cref="GitIndexInputs"/>), because starting git is the whole cost and the index alone decides the
/// answer. Everything else is asked, each repository beside the others
/// (<see cref="TrackedFileListing"/>).</para>
///
/// <para>One of these serves every source-tree row that asks, so the rows share the walk up to each
/// repository and one bound on the git processes running at once.</para>
/// </summary>
/// <param name="memory">What git has already said, or null for the memory that belongs to <paramref name="runner"/>.</param>
public sealed class TrackedFileCheck(IUserEnvironment environment, IProcessRunner runner, ToolAnswerMemory? memory = null)
{
    private readonly ToolAnswerMemory _memory = memory ?? ToolAnswerMemory.For(runner);
    private readonly TrackedFileListing _listing = new(runner, new SemaphoreSlim(PassStart.ToolsAtOnce, PassStart.ToolsAtOnce));

    private volatile GitRepositoryRoots _roots = new();

    /// <summary>
    /// Forget where each repository is, so a pass finds one created or removed since the last. What git
    /// said stays, because it is compared with the repository's own files each time.
    /// </summary>
    public void Invalidate() => _roots = new GitRepositoryRoots();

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
        var repositories = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var roots = _roots;

        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();

            // Candidates outside any repository have nothing to ask about. Looked for even without git,
            // so that one is not reported as a check that failed to run.
            if (roots.Of(candidate) is not { } root)
            {
                continue;
            }

            if (git is null)
            {
                unasked.Add(candidate);
            }
            else if (root.Refused)
            {
                // A .git Windows would not describe may be this candidate's repository, so whatever an
                // outer repository says about it, or no repository at all, would be an answer about the
                // wrong question. It is declined as a question that could not be put.
                unanswered.Add(candidate);
            }
            else if (repositories.TryGetValue(root.Path, out var beside))
            {
                beside.Add(candidate);
            }
            else
            {
                repositories.Add(root.Path, [candidate]);
            }
        }

        if (git is null || repositories.Count == 0)
        {
            return new TrackedFileFindings(tracked, unanswered, unasked);
        }

        var answers = new IReadOnlyDictionary<string, bool>[repositories.Count];

        // The files git reads are read here as well as git being started, so the repositories are
        // bounded too. The listing's own bound is what holds across the rows.
        await Parallel.ForEachAsync(
            repositories.Index(),
            new ParallelOptions { MaxDegreeOfParallelism = PassStart.ToolsAtOnce, CancellationToken = ct },
            async (repository, token) =>
            {
                var (index, (root, held)) = repository;
                answers[index] = await _memory.AskForEachAsync(QuestionFor(git, root), held, token).ConfigureAwait(false);
            }).ConfigureAwait(false);

        foreach (var (index, (_, held)) in repositories.Index())
        {
            foreach (var candidate in held)
            {
                if (!answers[index].TryGetValue(candidate, out var holdsTracked))
                {
                    unanswered.Add(candidate);
                }
                else if (holdsTracked)
                {
                    tracked.Add(candidate);
                }
            }
        }

        return new TrackedFileFindings(tracked, unanswered, unasked);
    }

    private ToolPartsQuestion<bool> QuestionFor(string git, string root) => new(
        $"git ls-files|{git}|{root}",
        environment.ToolEnvironment,
        () => GitIndexInputs.Of(git, root),
        (candidates, ct) => _listing.AskAsync(git, root, candidates, ct));
}
