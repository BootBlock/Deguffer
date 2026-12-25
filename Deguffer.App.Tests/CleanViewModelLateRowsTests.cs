using Deguffer.App.ViewModels;
using Deguffer.Core.Execution;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.App.Tests;

/// <summary>
/// How the Storage page uses a pass that is handed over while a row still waits on a long answer
/// (#1103): Clean is on for the rest, the late row lands where it stands, and what only a whole pass may
/// keep is kept once it has landed.
/// </summary>
public sealed class CleanViewModelLateRowsTests
{
    private const long Large = 64 * 1024;

    private readonly TaskCompletionSource _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly FakeCleanupProvider _cache = new("cache");
    private readonly FakeCleanupProvider _late = new("late", SafetyTier.RegenerableWithCost) { AwaitsLongAnswer = true };

    /// <summary>A page whose late row waits until <see cref="_answer"/> completes, or its pass ends.</summary>
    private StoragePage Page()
    {
        var page = new StoragePage([_late, _cache]);
        _cache.Steps = [page.Cache("cache", 1024)];
        _late.Steps = [page.Cache("store", Large)];
        _late.ProtectedPaths = [new ProtectedPath(page.ToolRoot, "The tool's own folder.", PathPresence.Present)];
        _late.AwaitWhilePlanning = ct => _answer.Task.WaitAsync(ct);
        page.ViewModel.ConfirmBeforeCleaning = false;

        return page;
    }

    /// <summary>The scan's command returns with the row still waiting. Clean is on, and the row can not be ticked.</summary>
    [Fact]
    public void CleanIsOnWhileALateRowWaits() => UiThread.Run(async () =>
    {
        using var page = Page();

        await page.ViewModel.PreviewCommand.ExecuteAsync(null);

        Assert.True(page.ViewModel.CanClean);
        Assert.False(page.ViewModel.IsBusy);
        Assert.Equal(FindingStatus.StillAnalysing, page.Row("late").Status);
        Assert.Empty(page.Row("late").Steps);
        Assert.StartsWith("Scanned 1 of 2 locations. ", page.ViewModel.Status, StringComparison.Ordinal);
        Assert.Null(page.PlanTimes.MedianOf("cache", elevated: false));
        Assert.Single(page.Sizes.Of("cache"));
        Assert.Empty(page.Sizes.Of("late"));
    });

    /// <summary>The answer is written over the row where it stands, and the pass is then a full one.</summary>
    [Fact]
    public void TheLateRowLandsWhereItStands() => UiThread.Run(async () =>
    {
        using var page = Page();
        await page.ViewModel.PreviewCommand.ExecuteAsync(null);
        FindingViewModel[] before = [.. page.ViewModel.Findings];

        _answer.SetResult();
        await Eventually.HoldsAsync(() => page.PlanTimes.MedianOf("late", elevated: false) is not null, "the pass was kept as a full one");
        await Eventually.HoldsAsync(() => page.Sizes.Of("late").Count == 1, "the late row's size was kept");

        Assert.Equal(before, page.ViewModel.Findings);
        Assert.Equal(FindingStatus.ReadyToClean, page.Row("late").Status);
        Assert.Single(page.Row("late").Steps);
        Assert.False(page.Row("late").IsSelected);
        Assert.StartsWith("65 KB can be cleaned", page.ViewModel.Status, StringComparison.Ordinal);
        Assert.NotNull(page.PlanTimes.MedianOf("cache", elevated: false));
        Assert.Equal(Large, Assert.Single(page.Sizes.Of("late")).Bytes);
    });

    /// <summary>
    /// A row that waits stands where the scan before would have placed it, so it lands close to its place in
    /// a list sorted by size.
    /// </summary>
    [Fact]
    public void AWaitingRowIsPlacedByItsLastFigure() => UiThread.Run(async () =>
    {
        using var page = Page();
        _late.AwaitsLongAnswer = false;
        _answer.SetResult();
        await page.ViewModel.PreviewCommand.ExecuteAsync(null);
        _late.AwaitsLongAnswer = true;
        _late.AwaitWhilePlanning = ct => Task.Delay(Timeout.Infinite, ct);

        await page.ViewModel.PreviewCommand.ExecuteAsync(null);

        Assert.Equal(["late", "cache"], page.ViewModel.Findings.Select(row => row.Finding.Provider.Id));
        Assert.Equal(FindingStatus.StillAnalysing, page.Row("late").Status);
    });

    /// <summary>
    /// A clean started meanwhile runs the ticked row, removes nothing of the late one, and asks for the
    /// late one again in its re-plan. Its folder is proved standing.
    /// </summary>
    [Fact]
    public void ACleanStartedMeanwhileLeavesTheLateRowAndAsksAgain() => UiThread.Run(async () =>
    {
        using var page = Page();
        var store = ((DeleteDirectoryStep)_late.Steps[0]).Path;
        await page.ViewModel.PreviewCommand.ExecuteAsync(null);
        var asked = _late.PlanCount;
        _cache.AfterCleaning = () => _cache.Steps = [];

        await page.ViewModel.CleanCommand.ExecuteAsync(null);

        Assert.Single(Assert.Single(_cache.Executed).Steps);
        Assert.Empty(Assert.Single(_late.Executed).Steps);
        Assert.True(Directory.Exists(store));
        Assert.True(Directory.Exists(page.ToolRoot));
        Assert.Equal(asked + 1, _late.PlanCount);
        Assert.Equal(FindingStatus.StillAnalysing, page.Row("late").Status);
        Assert.True(page.ViewModel.HasPreview);

        _answer.SetResult();
        await Eventually.HoldsAsync(() => page.Row("late").Status == FindingStatus.ReadyToClean, "the late row landed after the clean");
    });

    /// <summary>A scan started meanwhile ends the wait first, so the location is never asked twice at once, and lists each row once.</summary>
    [Fact]
    public void AScanStartedMeanwhileEndsTheWaitFirst() => UiThread.Run(async () =>
    {
        using var page = Page();
        int waiting = 0, most = 0;
        _late.AwaitWhilePlanning = async ct =>
        {
            most = Math.Max(most, Interlocked.Increment(ref waiting));

            try
            {
                await _answer.Task.WaitAsync(ct);
            }
            finally
            {
                Interlocked.Decrement(ref waiting);
            }
        };
        await page.ViewModel.PreviewCommand.ExecuteAsync(null);

        await page.ViewModel.PreviewCommand.ExecuteAsync(null);

        Assert.Equal(2, _late.PlanCount);
        Assert.Equal(1, most);
        Assert.Equal(2, page.ViewModel.Findings.Count);
        Assert.Equal(FindingStatus.StillAnalysing, page.Row("late").Status);
    });

    /// <summary>A late row that fails leaves the rest of the preview standing, and both the bar and the row say so.</summary>
    [Fact]
    public void ALateRowThatFailsLeavesTheRestOfThePreview() => UiThread.Run(async () =>
    {
        using var page = Page();
        _late.PlanFailure = new IOException("The device is not ready.");
        await page.ViewModel.PreviewCommand.ExecuteAsync(null);

        _answer.SetResult();
        await Eventually.HoldsAsync(() => page.ViewModel.StatusSeverity == Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error, "the bar said that the row failed");

        Assert.Equal("Deguffer could not finish checking every location: The device is not ready.", page.ViewModel.Status);
        Assert.Equal(FindingStatus.NotExamined, page.Row("late").Status);
        Assert.True(page.ViewModel.CanClean);
        Assert.Null(page.PlanTimes.MedianOf("cache", elevated: false));
    });

    /// <summary>An action that ends Deguffer after a clean ends the wait of the re-plan beside it too.</summary>
    [Fact]
    public void AnActionThatEndsDegufferEndsTheWait() => UiThread.Run(async () =>
    {
        using var page = Page();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await page.ViewModel.PreviewCommand.ExecuteAsync(null);
        _late.AwaitWhilePlanning = async ct =>
        {
            await using var _ = ct.Register(() => stopped.TrySetResult());
            await _answer.Task.WaitAsync(ct);
        };
        page.ViewModel.WhenComplete.SelectedIndex = page.ViewModel.WhenComplete.Labels
            .ToList()
            .IndexOf(WhenCleanComplete.Label(CompletionAction.ExitDeguffer));
        page.ViewModel.WhenComplete.ConfirmAsync = async _ =>
        {
            await Eventually.HoldsAsync(() => page.ViewModel.HasPreview && page.Row("late").Status == FindingStatus.StillAnalysing, "the re-plan was handed over");
            return true;
        };

        await page.ViewModel.CleanCommand.ExecuteAsync(null);

        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
    });
}
