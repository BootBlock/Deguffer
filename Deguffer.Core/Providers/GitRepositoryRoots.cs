using System.Collections.Concurrent;
using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <param name="Path">The directory holding the <c>.git</c>.</param>
/// <param name="Refused">
/// Whether Windows would not describe that <c>.git</c>, so it may be a repository and may not.
/// </param>
internal sealed record GitRepositoryRoot(string Path, bool Refused);

/// <summary>
/// Which repository holds each directory, found by walking up for <c>.git</c> and remembered for as long
/// as this lives, which is one planning pass (<see cref="TrackedFileCheck.Invalidate"/>).
///
/// <para>By walking rather than by asking git, because this runs per candidate, and the whole point of
/// grouping candidates by repository is to avoid a process per directory. <c>.git</c> is matched as
/// either a directory or a file, because a worktree and a submodule both record it as a file.</para>
///
/// <para>Every directory a walk passes is remembered with the answer it led to, because sibling projects
/// share almost all of their ancestors, and so do the rows that ask. The answer for a directory is the
/// nearest repository at or above it, so it holds for every candidate beneath that directory. Two rows
/// walking the same ancestors at once find the same answer, so whichever is kept is right.</para>
/// </summary>
internal sealed class GitRepositoryRoots
{
    private readonly ConcurrentDictionary<string, GitRepositoryRoot?> _known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The repository containing <paramref name="candidate"/>, or null if it is not in one.
    ///
    /// <para>The walk stops at a <c>.git</c> Windows would not describe. Walking past it would find an
    /// outer repository, or none, and answer "nothing tracked" for a candidate that repository does not
    /// hold.</para>
    /// </summary>
    public GitRepositoryRoot? Of(string candidate)
    {
        var visited = new List<string>();
        GitRepositoryRoot? root = null;

        for (var directory = Path.GetDirectoryName(candidate.TrimEnd(Path.DirectorySeparatorChar));
             !string.IsNullOrEmpty(directory);
             directory = Path.GetDirectoryName(directory))
        {
            if (_known.TryGetValue(directory, out root))
            {
                break;
            }

            visited.Add(directory);

            var presence = LongPath.ProbeEntry(Path.Combine(directory, ".git"));

            if (presence is not PathPresence.Absent)
            {
                root = new GitRepositoryRoot(directory, presence is PathPresence.Refused);
                break;
            }
        }

        foreach (var directory in visited)
        {
            _known[directory] = root;
        }

        return root;
    }
}
