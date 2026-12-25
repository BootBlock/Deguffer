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

    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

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

    /// <summary>
    /// Scan, and fail where the command does not return: every test here answers the late row only after
    /// it, so a page that waited for that row would otherwise hold the test for good.
    /// </summary>
    private static Task PreviewAsync(StoragePage page) => page.ViewModel.PreviewCommand.ExecuteAsync(null).WaitAsync(Deadline);

    /// <summary>
    /// <see cref="PreviewAsync"/>, then the late row's question under way: the command returns without
    /// waiting for the row even to be asked, and a test that counts the questions needs this one counted.
    /// </summary>
    private async Task ScanAsync(StoragePage page)
    {
        var asked = _late.PlanCount;
        await PreviewAsync(page);
        await Eventually.HoldsAsync(() => _late.PlanCount > asked, "the scan asked the late row");
    }

    private static Task CleanAsync(StoragePage page) => page.ViewModel.CleanCommand.ExecuteAsync(null).WaitAsync(Deadline);

    /// <summary>The scan's command returns with the row still waiting. Clean is on, and the row can not be ticked.</summary>
    [Fact]
    public void CleanIsOnWhileALateRowWaits() => UiThread.Run(async () =>
    {
        using var page = Page();

        await ScanAsync(page);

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
        await ScanAsync(page);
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
        await ScanAsync(page);
        _late.AwaitsLongAnswer = true;
        _late.AwaitWhilePlanning = ct => Task.Delay(Timeout.Infinite, ct);

        await ScanAsync(page);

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
        await ScanAsync(page);
        var asked = _late.PlanCount;
        _cache.AfterCleaning = () => _cache.Steps = [];

        await CleanAsync(page);

        Assert.Single(Assert.Single(_cache.Executed).Steps);
        Assert.Empty(Assert.Single(_late.Executed).Steps);
        Assert.True(Directory.Exists(store));
        Assert.True(Directory.Exists(page.ToolRoot));
        await Eventually.HoldsAsync(() => _late.PlanCount > asked, "the clean asked the late row again");
        Assert.Equal(asked + 1, _late.PlanCount);
        Assert.Equal(FindingStatus.StillAnalysing, page.Row("late").Status);
        Assert.True(page.ViewModel.HasPreview);

        _answer.SetResult();
        await Eventually.HoldsAsync(() => page.Row("late").Status == FindingStatus.ReadyToClean, "the late row landed after the clean");
    });

    /// <summary>
    /// A late row that lands while the clean's question is open is as if it had landed before Clean was
    /// pressed: it keeps the tick it had, and the clean takes only what the question named.
    /// </summary>
    [Fact]
    public void ARowThatLandsWhileTheQuestionIsOpenIsNotCleaned() => UiThread.Run(async () =>
    {
        using var page = Page();
        var store = ((DeleteDirectoryStep)_late.Steps[0]).Path;
        page.ViewModel.ConfirmBeforeCleaning = true;
        await ScanAsync(page);
        var asked = _late.PlanCount;
        page.Prompt.BeforeAnswering = async () =>
        {
            _answer.SetResult();
            await Eventually.HoldsAsync(() => page.Row("late").Status == FindingStatus.ReadyToClean, "the late row landed");
            page.Row("late").SetTicked(true);
        };
        _cache.AfterCleaning = () => _cache.Steps = [];

        await CleanAsync(page);

        Assert.Equal(["cache"], Assert.Single(page.Prompt.Asked).Items.Select(item => item.ProviderId));
        Assert.Single(Assert.Single(_cache.Executed).Steps);
        Assert.Empty(_late.Executed);
        Assert.True(Directory.Exists(store));
        Assert.Equal(asked, _late.PlanCount);
        Assert.Equal(FindingStatus.ReadyToClean, page.Row("late").Status);
        Assert.True(page.ViewModel.CanClean);
    });

    /// <summary>
    /// A late row whose answer comes at the moment the clean ends its pass has landed: it keeps what it
    /// found and is not asked again, nothing of it is removed, and its folder is still proved standing.
    /// </summary>
    [Fact]
    public void ARowThatLandsAsTheCleanEndsItsPassHasLanded() => UiThread.Run(async () =>
    {
        using var page = Page();
        var store = ((DeleteDirectoryStep)_late.Steps[0]).Path;
        _late.AwaitWhilePlanning = async ct =>
        {
            await using var _ = ct.Register(() => _answer.TrySetResult());
            await _answer.Task;
        };
        await ScanAsync(page);
        _cache.AfterCleaning = () => _cache.Steps = [];

        await CleanAsync(page);

        Assert.Equal(1, _late.PlanCount);
        Assert.Equal(FindingStatus.ReadyToClean, page.Row("late").Status);
        Assert.Single(page.Row("late").Steps);
        Assert.Empty(Assert.Single(_late.Executed).Steps);
        Assert.True(Directory.Exists(store));
        Assert.True(Directory.Exists(page.ToolRoot));
        Assert.NotNull(page.PlanTimes.MedianOf("late", elevated: false));
        Assert.Equal(Large, Assert.Single(page.Sizes.Of("late")).Bytes);
        Assert.True(page.ViewModel.HasPreview);
    });

    /// <summary>
    /// A scan held by a row whose answer never comes ends when the user cancels it, whether or not the row
    /// said that it might wait.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AScanThatNoAnswerComesToCanBeCancelled(bool declared) => UiThread.Run(async () =>
    {
        using var page = Page();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _late.AwaitsLongAnswer = declared;
        _cache.AwaitWhilePlanning = ct =>
        {
            started.TrySetResult();
            return Task.Delay(Timeout.Infinite, ct);
        };

        var scan = PreviewAsync(page);
        await started.Task.WaitAsync(Deadline);
        page.ViewModel.CancelCommand.Execute(null);
        await scan;

        Assert.False(page.ViewModel.IsBusy);
        Assert.False(page.ViewModel.HasPreview);
        Assert.Equal("Scan cancelled. Nothing was changed.", page.ViewModel.Status);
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
        await ScanAsync(page);

        await ScanAsync(page);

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
        await ScanAsync(page);

        _answer.SetResult();
        await Eventually.HoldsAsync(() => page.ViewModel.StatusSeverity == Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error, "the bar said that the row failed");

        Assert.Equal("Deguffer could not finish checking every location: The device is not ready.", page.ViewModel.Status);
        Assert.Equal(FindingStatus.NotExamined, page.Row("late").Status);
        Assert.True(page.ViewModel.CanClean);
        Assert.Null(page.PlanTimes.MedianOf("cache", elevated: false));
    });

    /// <summary>
    /// A late row that fails while the page's thread still builds the rows before it is a failed scan, not
    /// one whose failure nobody is told of.
    /// </summary>
    [Fact]
    public void ALateRowThatFailsBeforeThePageIsHandedOverFailsTheScan() => UiThread.Run(async () =>
    {
        using var page = Page();
        _late.PlanFailure = new IOException("The device is not ready.");
        page.ViewModel.Findings.CollectionChanged += (_, _) =>
        {
            // The pass gives up what it held last of all, so it is over once nothing is held.
            if (page.ViewModel.Findings.Any(row => row.Status == FindingStatus.StillAnalysing) && _answer.TrySetResult())
            {
                Assert.True(SpinWait.SpinUntil(() => _late.Holds == 0, Deadline));
            }
        };

        await ScanAsync(page);

        Assert.Equal("Scan failed: The device is not ready.", page.ViewModel.Status);
        Assert.Equal(FindingStatus.NotExamined, page.Row("late").Status);
        Assert.False(page.ViewModel.CanClean);
    });

    /// <summary>An action that ends Deguffer after a clean ends the wait of the re-plan beside it too.</summary>
    [Fact]
    public void AnActionThatEndsDegufferEndsTheWait() => UiThread.Run(async () =>
    {
        using var page = Page();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await ScanAsync(page);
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

        await CleanAsync(page);

        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
    });
}
