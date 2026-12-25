using Deguffer.Core.Execution.Timing;

namespace Deguffer.Core.Execution;

/// <summary>
/// What a planning pass has said about each of its rows: that it waits, that it landed, or that it was
/// stopped while it waited.
///
/// <para>One report at a time, so a caller's progress handler never runs beside itself: the preview's
/// inserts each row into a list that is not safe to change from two threads at once. The same lock keeps
/// the order true, so a row never says that it waits after it has landed.</para>
/// </summary>
internal sealed class RowReports(int count, IProgress<Finding>? found, IProgress<ProviderPlanTime>? timed)
{
    private readonly Lock _gate = new();

    // In the providers' order, whatever order they finish in, so the sort breaks a tie the same way on
    // every pass.
    private readonly Finding?[] _landed = new Finding?[count];

    /// <summary>Row <paramref name="index"/>'s own finding, with its time just before it.</summary>
    public void Land(int index, Finding finding, ProviderPlanTime time)
    {
        lock (_gate)
        {
            _landed[index] = finding;
            timed?.Report(time);
            found?.Report(finding);
        }
    }

    /// <summary>
    /// What row <paramref name="index"/> says while it has no plan of its own. Nothing where it has landed.
    /// Returns whether it was said.
    /// </summary>
    public bool SayUnlessLanded(int index, Finding finding)
    {
        lock (_gate)
        {
            if (_landed[index] is not null)
            {
                return false;
            }

            found?.Report(finding);
            return true;
        }
    }

    /// <summary>Every finding, largest first, once each row has landed.</summary>
    public IReadOnlyList<Finding> LargestFirst()
    {
        lock (_gate)
        {
            return [.. _landed.OfType<Finding>().OrderByDescending(finding => finding.EstimatedBytes)];
        }
    }
}
