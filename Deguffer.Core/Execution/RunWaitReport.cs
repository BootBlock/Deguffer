namespace Deguffer.Core.Execution;

/// <summary>Tells a clean's caller which plan it is on, and what that plan is waiting on.</summary>
internal sealed class RunWaitReport : IProgress<RunWait?>
{
    private readonly CleanReporters _reporters;
    private readonly string _name;
    private readonly string _status;
    private RunWait? _current;

    private RunWaitReport(CleanReporters reporters, string name, string status)
    {
        _reporters = reporters;
        _name = name;
        _status = status;
    }

    /// <summary>Reports that the run is on <paramref name="plan"/>, and hears its waits from here.</summary>
    /// <param name="reporters">Where the run reports.</param>
    /// <param name="name">The row the plan belongs to.</param>
    /// <param name="plan">The plan about to run.</param>
    public static RunWaitReport Begin(CleanReporters reporters, string name, CleanupPlan plan)
    {
        var status = plan.IsEmpty ? $"Checking what {name} left alone…" : $"Cleaning {name}…";
        reporters.Status?.Report(status);

        return new RunWaitReport(reporters, name, status);
    }

    public void Report(RunWait? value)
    {
        _current?.Ended(_reporters, _status);
        _current = value;
        value?.Began(_reporters, _name);
    }
}
