using Deguffer.Core.Execution;

namespace Deguffer.Core.Providers;

/// <summary>
/// A row whose plan waits on one long answer from Windows or a tool that no other row needs, so a pass
/// can hand over the rest of the preview without it. DISM's analysis of the component store is the case:
/// it lasted 16 to 60 seconds past every other row of a scan, and Clean was off for all of them.
///
/// <para><b>Declaring it is the whole of what a row does.</b> The pass plans the row beside its slots,
/// says that it waits once every other row has landed, and reports it again when its plan ends. See
/// <see cref="ReadyPass"/>.</para>
/// </summary>
public interface IAwaitsLongAnswer
{
    /// <summary>
    /// Whether this pass's plan may wait on the answer. False where the answer is known to come at once,
    /// such as a refusal, so the row then takes its turn as any other does. Read on the planner's thread
    /// as the pass starts, so it asks the disk nothing.
    /// </summary>
    bool AwaitsLongAnswer { get; }

    /// <summary>What the row says while it waits, and what it says where the wait ended with no answer.</summary>
    Task<UnansweredPlan> DescribeWaitAsync(CancellationToken ct = default);
}

/// <summary>
/// The two plans a row can have without its long answer. Neither has a step, so neither can be ticked or
/// cleaned, and both protect the location, so a clean that runs without the answer still proves it
/// standing (§5.6).
/// </summary>
/// <param name="Waiting">While the answer is still being worked out.</param>
/// <param name="Stopped">Once the pass ended first: a scan or a clean started, or the plan failed.</param>
public sealed record UnansweredPlan(CleanupPlan Waiting, CleanupPlan Stopped);
