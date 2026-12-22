namespace Deguffer.Core.Execution;

/// <summary>
/// Which of the findings chosen for a clean it runs, and in what order.
///
/// <para>A finding with nothing to remove and nothing to prove is not part of the run, so it is
/// dropped here rather than skipped inside the run's loop. One with nothing to remove and a survivor
/// to prove stays, because verifying that survivor is the whole of what it is for.</para>
///
/// <para>The rest run in the groups of <see cref="Turn"/>, whatever order the selection arrived in.
/// <c>OrderBy</c> is stable, so each group keeps the order it was given. Only the order is decided
/// here: every hold is still asked of the machine immediately before its step.</para>
/// </summary>
internal static class RunOrder
{
    public static IReadOnlyList<(Finding Finding, CleanupPlan Plan)> Of(IReadOnlyList<Finding> selected) =>
        [
            .. selected
                .Select(f => (Finding: f, Plan: f.Plan))
                .Where(p => p.Plan is { IsEmpty: false } or { HasSomethingToProve: true })
                .Select(p => (p.Finding, Plan: p.Plan!))
                .OrderBy(p => TurnOf(p.Plan)),
        ];

    private static Turn TurnOf(CleanupPlan plan) =>
        plan.IsEmpty ? Turn.OnlyProves
        : plan.Steps.Any(step => step.ServicingRecord is not null) ? Turn.Services
        : plan.Steps.Any(step => step.HeldWhileUpdating) ? Turn.MayWait
        : Turn.Ready;

    /// <summary>When a plan runs, first to last.</summary>
    private enum Turn
    {
        /// <summary>Nothing in it waits for Windows' servicing stack, so it never stands behind a wait.</summary>
        Ready,

        /// <summary>
        /// It has a step that waits for a servicing stack Deguffer woke to stop. After the plans that are
        /// ready, because the stack the scan's analysis woke goes on stopping while those run.
        /// </summary>
        MayWait,

        /// <summary>
        /// It runs DISM, which wakes the stack and leaves it running for minutes. After every plan that
        /// would wait for that stack.
        /// </summary>
        Services,

        /// <summary>
        /// It removes nothing, and its promise is about what the whole run leaves standing. Checked before
        /// a later plan had deleted anything, it would prove nothing about that plan.
        /// </summary>
        OnlyProves,
    }
}
