using Deguffer.App.Shell;
using Deguffer.App.ViewModels;
using Deguffer.Core.Configuration;
using Deguffer.Core.Execution;
using Deguffer.Core.Safety;
using Deguffer.Testing;
using Microsoft.UI.Xaml.Controls;

namespace Deguffer.App.Tests;

/// <summary>
/// The "When complete" box on the Storage page: what it lists and remembers, and how the page carries
/// the choice out once a clean has finished. Which runs are followed is Core's rule; these tests hold
/// the page to calling it, to counting down first, and to doing nothing it was not asked to.
/// </summary>
public sealed class WhenCompleteTests
{
    [Fact]
    public void AFinishedCleanCountsDownThenCarriesOutTheChoice()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache]);
        var taken = page.Cache("taken", 1024);
        cache.Steps = [taken];
        page.Scan();
        var countdowns = Answer(page, true);
        Choose(page, CompletionAction.ShutDown);

        page.Clean();

        Assert.Equal([CompletionAction.ShutDown], countdowns);
        Assert.Equal([CompletionAction.ShutDown], page.Session.Performed);

        // The choice changes what follows a clean and nothing about what it takes (§5.6).
        Assert.False(Directory.Exists(taken.Path));
        Assert.True(Directory.Exists(page.ToolRoot));
    }

    [Fact]
    public void ACancelledCountdownLeavesTheMachineAlone()
    {
        using var page = Cleanable();
        var countdowns = Answer(page, false);
        Choose(page, CompletionAction.Restart);

        page.Clean();

        Assert.Equal([CompletionAction.Restart], countdowns);
        Assert.Empty(page.Session.Performed);
    }

    [Fact]
    public void DoNothingAsksNothing()
    {
        using var page = Cleanable();
        var countdowns = Answer(page, true);

        page.Clean();

        Assert.Equal(CompletionAction.Nothing, page.ViewModel.WhenComplete.Selected);
        Assert.Empty(countdowns);
        Assert.Empty(page.Session.Performed);
    }

    /// <summary>The verdict must be read before the next run, and a machine that is off cannot show it.</summary>
    [Fact]
    public void AVerificationFailureIsNotFollowed()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache]);
        var tree = page.Cache("tree", 1024);
        cache.Steps = [tree];
        cache.ProtectedPaths = [new ProtectedPath(Path.Combine(tree.Path, "entry.bin"), "Must survive.", PathPresence.Present)];
        page.Scan();
        var countdowns = Answer(page, true);
        Choose(page, CompletionAction.ShutDown);

        page.Clean();

        Assert.True(page.ViewModel.RunResult.SafetyCheck.Outcome?.VerificationFailed);
        Assert.Empty(countdowns);
        Assert.Empty(page.Session.Performed);
    }

    /// <summary>Whoever cancelled the clean is at the machine.</summary>
    [Fact]
    public void ACancelledCleanIsNotFollowed()
    {
        var first = new FakeCleanupProvider("first");
        var second = new FakeCleanupProvider("second");
        using var page = new StoragePage([first, second]);
        first.Steps = [page.Cache("first", 1024)];
        second.Steps = [page.Cache("second", 1024)];
        first.AfterCleaning = page.PressCancel;
        page.Scan();
        var countdowns = Answer(page, true);
        Choose(page, CompletionAction.LogOff);

        page.Clean();

        Assert.Empty(countdowns);
        Assert.Empty(page.Session.Performed);
    }

    /// <summary>
    /// Nobody comes back to the page after one of these, so the countdown opens while the rows the run
    /// changed are still planned again, with the run's verdict already on the page and nothing left
    /// running that would hold the count. The action ends that planning.
    /// </summary>
    [Theory]
    [InlineData(CompletionAction.ExitDeguffer)]
    [InlineData(CompletionAction.LogOff)]
    [InlineData(CompletionAction.Restart)]
    [InlineData(CompletionAction.ShutDown)]
    public void AnActionThatEndsDegufferCountsDownBesideTheRePlanAndEndsIt(CompletionAction action)
    {
        var replan = new HeldRePlan();
        using var page = replan.Page();
        Choose(page, action);
        var opened = new List<(bool HasVerdict, bool Replanning, bool MayEnd)>();
        page.ViewModel.WhenComplete.ConfirmAsync = async _ =>
        {
            await replan.Started.WaitAsync(HeldRePlan.Limit);
            opened.Add((
                page.ViewModel.RunResult.SafetyCheck.Outcome is { VerificationFailed: false },
                page.ViewModel.IsBusy && !replan.Ended,
                page.Running.MayEndProcess));
            return true;
        };
        var exits = 0;
        page.ViewModel.WhenComplete.ExitRequested += (_, _) => exits++;

        page.Clean();

        Assert.Equal([(true, true, true)], opened);
        Assert.True(replan.WasStopped);
        Assert.Equal(action == CompletionAction.ExitDeguffer ? 1 : 0, exits);
        Assert.Equal(action == CompletionAction.ExitDeguffer ? [] : [action], page.Session.Performed);
        Assert.True(Directory.Exists(page.ToolRoot));
    }

    /// <summary>The machine comes back to the page after one of these, so the page is up to date first.</summary>
    [Theory]
    [InlineData(CompletionAction.Lock)]
    [InlineData(CompletionAction.Sleep)]
    [InlineData(CompletionAction.Hibernate)]
    public void AnActionThatComesBackToThePageWaitsForTheRePlan(CompletionAction action)
    {
        using var page = Cleanable();
        Choose(page, action);
        var opened = new List<(bool HasPreview, bool Busy)>();
        page.ViewModel.WhenComplete.ConfirmAsync = _ =>
        {
            opened.Add((page.ViewModel.HasPreview, page.ViewModel.IsBusy));
            return Task.FromResult(true);
        };

        page.Clean();

        Assert.Equal([(true, false)], opened);
        Assert.Equal([action], page.Session.Performed);
    }

    /// <summary>Whoever cancelled the countdown is at the page, so the rows go on to be up to date, and it asks once.</summary>
    [Fact]
    public void ACancelledCountdownLeavesTheRePlanRunning()
    {
        var replan = new HeldRePlan();
        using var page = replan.Page();
        Choose(page, CompletionAction.ShutDown);
        var countdowns = 0;
        page.ViewModel.WhenComplete.ConfirmAsync = async _ =>
        {
            countdowns++;
            await replan.Started.WaitAsync(HeldRePlan.Limit);
            replan.Release();
            return false;
        };

        page.Clean();

        Assert.Equal(1, countdowns);
        Assert.False(replan.WasStopped);
        Assert.True(page.ViewModel.HasPreview);
        Assert.Empty(page.Session.Performed);
    }

    /// <summary>The page's Cancel under the countdown is a user at the machine, as it is at any other point in a clean.</summary>
    [Fact]
    public void ACancelPressedUnderTheCountdownStopsTheAction()
    {
        var replan = new HeldRePlan();
        using var page = replan.Page();
        Choose(page, CompletionAction.ShutDown);
        page.ViewModel.WhenComplete.ConfirmAsync = async _ =>
        {
            await replan.Started.WaitAsync(HeldRePlan.Limit);
            page.ViewModel.CancelCommand.Execute(null);
            return true;
        };

        page.Clean();

        Assert.True(replan.WasStopped);
        Assert.Empty(page.Session.Performed);
    }

    /// <summary>
    /// Windows can refuse once the re-plan has ended for the action. The refusal is what the bar is left
    /// saying, and Clean stays off, because the rows were not all planned again.
    /// </summary>
    [Fact]
    public void ARefusalOfAnActionThatEndedTheRePlanIsReportedOverAPageThatNeedsAScan()
    {
        var replan = new HeldRePlan();
        using var page = replan.Page();
        Choose(page, CompletionAction.Restart);
        page.Session.Refusal = "The device is not ready.";
        page.ViewModel.WhenComplete.ConfirmAsync = async _ =>
        {
            await replan.Started.WaitAsync(HeldRePlan.Limit);
            return true;
        };

        page.Clean();

        Assert.Equal(
            "The clean finished, but Deguffer could not restart this PC. The device is not ready.",
            page.ViewModel.Status);
        Assert.False(page.ViewModel.HasPreview);
        Assert.False(page.ViewModel.IsBusy);
    }

    /// <summary>A re-plan that fails beside the countdown is not the clean's failure, and does not hide that Windows refused.</summary>
    [Fact]
    public void ARefusalIsReportedWhereTheRePlanFailedToo()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache]);
        cache.Steps = [page.Cache("taken", 1024)];
        cache.AfterCleaning = () => cache.PlanFailure = new UnauthorizedAccessException("Access is denied.");
        page.Scan();
        Answer(page, true);
        Choose(page, CompletionAction.Restart);
        page.Session.Refusal = "The device is not ready.";

        page.Clean();

        Assert.Equal([CompletionAction.Restart], page.Session.Performed);
        Assert.Equal(
            "The clean finished, but Deguffer could not restart this PC. The device is not ready.",
            page.ViewModel.Status);
    }

    /// <summary>
    /// Cancel is still on screen while the rows the run changed are planned again, and pressing it
    /// there interrupts no deletion, so the run's own outcome is not a cancelled one.
    /// </summary>
    [Fact]
    public void ACancelPressedWhileTheRowsArePlannedAgainIsNotFollowed()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache]);
        cache.Steps = [page.Cache("taken", 1024)];
        cache.AfterCleaning = () => cache.WhilePlanning = page.PressCancel;
        page.Scan();
        var countdowns = Answer(page, true);
        Choose(page, CompletionAction.Lock);

        page.Clean();

        Assert.True(page.ViewModel.RunResult.HasRunResult);
        Assert.Empty(countdowns);
        Assert.Empty(page.Session.Performed);
    }

    /// <summary>A clean nobody confirmed never ran, so there is nothing to follow.</summary>
    [Fact]
    public void ADeclinedCleanIsNotFollowed()
    {
        var sdk = new FakeCleanupProvider("sdk", SafetyTier.RegenerableWithCost);
        using var page = new StoragePage([sdk]);
        sdk.Steps = [page.Cache("sdk", 4096)];
        page.Scan();
        page.Row("sdk").SetTicked(true);
        page.Prompt.Agrees = false;
        var countdowns = Answer(page, true);
        Choose(page, CompletionAction.ShutDown);

        page.Clean();

        Assert.Empty(sdk.Executed);
        Assert.Empty(countdowns);
        Assert.Empty(page.Session.Performed);
    }

    /// <summary>Choosing to shut down part-way through a long clean is the ordinary way to use the box.</summary>
    [Fact]
    public void TheChoiceIsReadWhenTheCleanEnds()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache]);
        cache.Steps = [page.Cache("taken", 1024)];
        cache.AfterCleaning = () => page.OnThePagesThread(() => Choose(page, CompletionAction.Lock));
        page.Scan();
        Answer(page, true);

        page.Clean();

        Assert.Equal([CompletionAction.Lock], page.Session.Performed);
    }

    /// <summary>Closing Deguffer is the window's to do, through the same guard as its close button.</summary>
    [Fact]
    public void ExitAsksTheWindowAndNotTheSession()
    {
        using var page = Cleanable();
        Answer(page, true);
        Choose(page, CompletionAction.ExitDeguffer);
        var exits = 0;
        page.ViewModel.WhenComplete.ExitRequested += (_, _) => exits++;

        page.Clean();

        Assert.Equal(1, exits);
        Assert.Empty(page.Session.Performed);
    }

    [Fact]
    public void ARefusalIsReportedWithWindowsReason()
    {
        using var page = Cleanable();
        Answer(page, true);
        Choose(page, CompletionAction.Hibernate);
        page.Session.Refusal = "The request is not supported.";

        page.Clean();

        Assert.Equal(
            "The clean finished, but Deguffer could not hibernate this PC. The request is not supported.",
            page.ViewModel.Status);
        Assert.Equal(InfoBarSeverity.Error, page.ViewModel.StatusSeverity);
    }

    /// <summary>A view that never supplies a countdown has no way to warn anybody, so nothing is carried out.</summary>
    [Fact]
    public void NothingIsCarriedOutWithoutACountdown()
    {
        using var page = Cleanable();
        Choose(page, CompletionAction.ShutDown);

        page.Clean();

        Assert.Empty(page.Session.Performed);
    }

    [Fact]
    public void TheChoiceIsRememberedForTheNextLaunch()
    {
        using var page = Cleanable();

        Choose(page, CompletionAction.Restart);

        Assert.Equal(CompletionAction.Restart, page.Preferences.Current.WhenCleanComplete);
        Assert.Equal(
            CompletionAction.Restart,
            new WhenCompleteViewModel(new PreferenceService(new PreferenceStore(page.Environment)), page.Session).Selected);
    }

    /// <summary>
    /// A stored choice this machine cannot carry out is shown as Do nothing, and left on disk so that
    /// switching hibernation back on brings it back.
    /// </summary>
    [Fact]
    public void AChoiceTheMachineCannotMakeShowsAsDoNothingAndStaysStored()
    {
        using var page = Cleanable();
        Choose(page, CompletionAction.Hibernate);
        var preferences = new PreferenceService(new PreferenceStore(page.Environment));

        var box = new WhenCompleteViewModel(preferences, new FakeWindowsSession { CanHibernate = false });

        Assert.Equal(CompletionAction.Nothing, box.Selected);
        Assert.DoesNotContain("Hibernate", box.Labels);
        Assert.Equal(CompletionAction.Hibernate, preferences.Current.WhenCleanComplete);
    }

    [Fact]
    public void TheBoxListsWhatTheMachineOffersByName()
    {
        using var page = Cleanable();

        Assert.Equal(
            ["Do nothing", "Exit Deguffer", "Lock PC", "Log off", "Sleep", "Hibernate", "Restart PC", "Shut down PC"],
            page.ViewModel.WhenComplete.Labels);
    }

    /// <summary>
    /// A page of one row to clean, whose re-plan waits until it is stopped or released. It waits for no
    /// longer than <see cref="Limit"/>, so a countdown that waits for the re-plan fails its test rather
    /// than hang it.
    /// </summary>
    private sealed class HeldRePlan
    {
        public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public bool WasStopped { get; private set; }

        public bool Ended { get; private set; }

        public void Release() => _released.TrySetResult();

        public StoragePage Page()
        {
            var cache = new FakeCleanupProvider("cache");
            var page = new StoragePage([cache]);
            cache.Steps = [page.Cache("taken", 1024)];
            cache.AfterCleaning = () => cache.AwaitWhilePlanning = HoldAsync;
            page.Scan();

            return page;
        }

        private async Task HoldAsync(CancellationToken ct)
        {
            _started.TrySetResult();

            try
            {
                await Task.WhenAny(_released.Task, Task.Delay(Limit, ct));
                WasStopped = ct.IsCancellationRequested;
                ct.ThrowIfCancellationRequested();
            }
            finally
            {
                Ended = true;
            }
        }
    }

    private static StoragePage Cleanable()
    {
        var cache = new FakeCleanupProvider("cache");
        var page = new StoragePage([cache]);
        cache.Steps = [page.Cache("taken", 1024)];
        page.Scan();

        return page;
    }

    private static void Choose(StoragePage page, CompletionAction action) =>
        page.ViewModel.WhenComplete.SelectedIndex = page.ViewModel.WhenComplete.Labels
            .ToList()
            .IndexOf(WhenCleanComplete.Label(action));

    /// <summary>Answer every countdown with <paramref name="due"/>, and return the actions counted down to.</summary>
    private static List<CompletionAction> Answer(StoragePage page, bool due)
    {
        var countdowns = new List<CompletionAction>();
        page.ViewModel.WhenComplete.ConfirmAsync = countdown =>
        {
            countdowns.Add(countdown.Action);
            return Task.FromResult(due);
        };

        return countdowns;
    }
}
