using Deguffer.Core.Providers;

namespace Deguffer.Core.Execution;

/// <summary>
/// The rows on the page that have no answer yet: one still waiting for it, or one whose wait was ended
/// (<see cref="CleanupPlan.LacksItsAnswer"/>).
/// </summary>
public static class UnansweredRows
{
    /// <summary>
    /// <paramref name="providers"/>, and every row of <paramref name="shown"/> with no answer.
    ///
    /// <para>For a re-plan of a few rows. It ends the pass those rows wait in, because two passes must
    /// never ask Windows the same long question at once, so it owes them the question again. Left out,
    /// each would say that it was stopped until the next scan.</para>
    /// </summary>
    public static IReadOnlyList<ICleanupProvider> JoinedTo(IReadOnlyList<ICleanupProvider> providers, IEnumerable<Finding> shown)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(shown);

        return [.. providers.Union(shown.Where(finding => finding.Plan is { LacksItsAnswer: true }).Select(finding => finding.Provider))];
    }
}
