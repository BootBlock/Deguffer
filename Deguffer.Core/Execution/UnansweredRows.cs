using Deguffer.Core.Providers;

namespace Deguffer.Core.Execution;

/// <summary>
/// The rows on the page that have no answer yet: one still waiting for it, or one whose wait was ended
/// (<see cref="CleanupPlan.LacksItsAnswer"/>).
/// </summary>
public static class UnansweredRows
{
    /// <summary>
    /// <paramref name="providers"/>, and where a row of <paramref name="shown"/> has no answer, every row
    /// there that waits on a long one.
    ///
    /// <para>For a re-plan of a few rows. It ends the pass those rows wait in, because two passes must
    /// never ask Windows the same long question at once, so it owes them the question again. Left out,
    /// each would say that it was stopped until the next scan.</para>
    ///
    /// <para><b>A row that landed just before the pass ended is asked again with the others.</b> Rows can
    /// share one answer, as the component store's two do. Asked again for one of them alone, the page would
    /// show two readings of one store, one from before the clean and one from after it.</para>
    /// </summary>
    public static IReadOnlyList<ICleanupProvider> JoinedTo(IReadOnlyList<ICleanupProvider> providers, IEnumerable<Finding> shown)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(shown);

        return shown.Any(LacksItsAnswer)
            ? [.. providers.Union(shown.Where(finding => LacksItsAnswer(finding) || finding.Provider is IAwaitsLongAnswer { AwaitsLongAnswer: true }).Select(finding => finding.Provider))]
            : providers;
    }

    private static bool LacksItsAnswer(Finding finding) => finding.Plan is { LacksItsAnswer: true };
}
