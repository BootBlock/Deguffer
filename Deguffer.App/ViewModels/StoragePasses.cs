using Deguffer.App.Shell;
using Deguffer.Core.Configuration;
using Deguffer.Core.Execution;
using Deguffer.Core.Execution.Timing;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;

namespace Deguffer.App.ViewModels;

/// <summary>
/// The Storage page's planning passes: a scan, and the re-plan of a few rows where they stand. It starts
/// each pass off the window's thread and hands every finding to the page as it lands.
///
/// <para>Apart from <see cref="CleanViewModel"/>, which owns the rows and says when a pass may run,
/// because this holds what outlives one pass: which locations the last scan measured, how much of what
/// Deguffer recognises that was, and how long each location took.</para>
/// </summary>
internal sealed class StoragePasses
{
    private readonly CleanViewModel _page;
    private readonly CleanupPlanner _planner;
    private readonly SelectionService _selections;
    private readonly PlanTimeHistory _planTimes;
    private readonly bool _isElevated;
    private readonly TimeProvider _time;

    public StoragePasses(
        CleanViewModel page,
        CleanupPlanner planner,
        SelectionService selections,
        PlanTimeHistory planTimes,
        bool isElevated,
        TimeProvider time)
    {
        _page = page;
        _planner = planner;
        _selections = selections;
        _planTimes = planTimes;
        _isElevated = isElevated;
        _time = time;
        Coverage = new ScanCoverage(planner.Providers.Count, planner.Providers.Count);
    }

    /// <summary>
    /// The locations the last scan measured, or null where it measured every one. The elevated
    /// relaunch measures them again: a user who scanned three chosen locations and asked to elevate
    /// asked for those three, not for every location, nor for whatever is ticked by then.
    /// </summary>
    public ProviderChoice? LastChosen { get; private set; }

    /// <summary>How much of what Deguffer recognises the rows on screen were measured from. See <see cref="ScanCoverage"/>.</summary>
    public ScanCoverage Coverage { get; private set; }

    /// <summary>
    /// Planning enumerates directories synchronously before its first await, so it goes on a
    /// worker — otherwise the window is frozen on a cold volume and the progress ring never spins.
    ///
    /// §5.5: rows appear as each provider finishes rather than all at once at the end. Both
    /// callbacks are <see cref="Progress{T}"/>, so the planner reports from the worker and they
    /// arrive here on the UI thread, in the order they were posted. The pass is awaited through
    /// <see cref="ProgressReports"/>, so every row is built before the totals below are read from them.
    /// </summary>
    public async Task LoadPreviewAsync(ProviderChoice? chosen, CancellationToken ct)
    {
        // Read once, so the figure the sentence states is the list the planner was handed.
        var measured = chosen?.Of(_planner.Providers);
        LastChosen = chosen;
        Coverage = new ScanCoverage(measured?.Count ?? _planner.Providers.Count, _planner.Providers.Count);

        _page.ClearRows();
        _page.WithdrawPreview();

        // Read on a worker from launch, and nearly always long before a scan gets here. Waited for
        // before the first row is built, so no row starts at its tier default because the file was
        // still being read.
        var memory = await _selections.Memory.WaitAsync(ct);

        var progress = new Progress<string>(message => _page.Report(message));
        var found = new Progress<Finding>(finding => _page.AddRowInOrder(finding, memory));

        // Fixed here, once, for the whole pass. See CleanViewModel.KeepFilesChangedWithinHours.
        var keep = MinimumAge.WithinHours(_page.KeepFilesChangedWithinHours, _time.GetUtcNow().UtcDateTime);

        // Every scan is timed, and Core keeps only one that planned every row, so which count is its call.
        var timed = new PlanTimeLog();

        await _page.Sizes.BeginAsync(ct);

        try
        {
            await Task.Run(
                () => measured is null
                    ? _planner.PlanAllAsync(keep, progress, found, timed, ct)
                    : _planner.PlanAsync(measured, keep, progress, found, timed, ct: ct),
                ct).AfterReportsAsync();
        }
        finally
        {
            await _page.Sizes.EndAsync();
        }

        _page.OfferPreview();

        // Past the finally, which a failed or cancelled pass leaves by. On a worker: it writes the file.
        await Task.Run(() => _planTimes.RecordFullPass(_planner.Providers, timed.Times, _isElevated), CancellationToken.None);
    }

    /// <summary>
    /// Plan <paramref name="providers"/> again and write each new finding over its row where the row
    /// stands. The list is told nothing: no row leaves it, none joins it and none moves, so the reader
    /// keeps their place and their focus.
    ///
    /// <para>The preview is withdrawn while it runs, as <see cref="LoadPreviewAsync"/> withdraws it.
    /// Until the last of these rows lands, the list describes the disk partly before the run and
    /// partly after it, and a re-plan that is cancelled or fails leaves it that way. Clean stays off
    /// until a scan describes the whole of it again.</para>
    /// </summary>
    /// <param name="follows">The clean this directly follows, or null for a re-plan that follows none.</param>
    public async Task ReplanAsync(IReadOnlyList<ICleanupProvider> providers, RunActivity? follows, CancellationToken ct)
    {
        _page.WithdrawPreview();

        // Read before the preview built the rows this re-plans, so this does not wait.
        var memory = await _selections.Memory.WaitAsync(ct);

        // Each finding is written over the row its provider had when the pass began, found by the
        // provider: the one instance the planner reports it by. Looked up in this map rather than
        // searched for in the list as each finding lands, so a finding with no row is passed over. A
        // search that found no row would throw inside a progress callback, where the exception reaches
        // nobody and every figure the rest of the callback owed the page is silently left behind.
        var rows = _page.Findings.ToDictionary<FindingViewModel, ICleanupProvider>(
            row => row.Finding.Provider, ReferenceEqualityComparer.Instance);

        var progress = new Progress<string>(message => _page.Report(message));
        var found = new Progress<Finding>(finding =>
        {
            if (rows.TryGetValue(finding.Provider, out var row))
            {
                _page.ReplanRow(row, finding, memory);
            }
        });

        // Fixed here, once, for the whole pass. See CleanViewModel.KeepFilesChangedWithinHours.
        var keep = MinimumAge.WithinHours(_page.KeepFilesChangedWithinHours, _time.GetUtcNow().UtcDateTime);

        await _page.Sizes.BeginAsync(ct);

        try
        {
            await Task.Run(() => _planner.PlanAsync(providers, keep, progress, found, follows: follows, ct: ct), ct).AfterReportsAsync();
        }
        finally
        {
            await _page.Sizes.EndAsync();
        }

        _page.OfferPreview();
    }
}
