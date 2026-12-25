using System.Collections.Concurrent;
using System.Collections.Specialized;
using Deguffer.App.ViewModels;
using Deguffer.Core.Execution;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;
using Microsoft.UI.Xaml.Controls;

namespace Deguffer.App.Tests;

/// <summary>
/// The Storage page's clean: which rows and steps it hands the planner, what it asks first, what it
/// reports afterwards, and how the rows it changed are planned again where they stand.
/// </summary>
public class CleanViewModelCleanTests
{
    /// <summary>
    /// §5.6's negative, from the page: a clean takes the ticked steps and nothing else. The unticked
    /// sibling, the tool's own folder (§5.2) and the file the plan protects are all still there.
    /// </summary>
    [Fact]
    public void ACleanTakesWhatIsTickedAndLeavesEverythingElseStanding()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache]);
        var taken = page.Cache("taken", 1024);
        var unticked = page.Cache("unticked", 2048);
        var config = Path.Combine(page.ToolRoot, "config.json");
        File.WriteAllText(config, "{}");
        cache.Steps = [taken, unticked];
        cache.ProtectedPaths = [new ProtectedPath(config, "The tool's settings.", PathPresence.Present)];
        page.Scan();

        page.Row("cache").Steps[1].IsSelected = false;
        page.Clean();

        Assert.False(Directory.Exists(taken.Path));
        Assert.True(Directory.Exists(unticked.Path));
        Assert.True(Directory.Exists(page.ToolRoot));
        Assert.True(File.Exists(config));

        var ran = Assert.Single(cache.Executed);
        Assert.Equal([taken.Path], ran.Steps.Select(step => step.SelectionKey));
        Assert.Contains(ran.ProtectedPaths, p => p.Path == unticked.Path);
        Assert.Equal("Safety check passed: everything Deguffer was told to leave alone is still there.", page.ViewModel.RunResult.SafetyCheck.Outcome?.Statement);
        Assert.False(page.ViewModel.RunResult.SafetyCheck.Outcome?.VerificationFailed);
        Assert.False(page.ViewModel.RunResult.SafetyCheck.OffersDiagnosticsLink);
        Assert.False(page.ViewModel.RunResult.IsDetailsOpen);
        Assert.Equal("1 KB", page.ViewModel.RunResult.RemovedLabel);
    }

    /// <summary>
    /// A clean is recorded as running while the planner deletes and while its §5.6 verdict is
    /// recorded, so neither the window nor another page's Elevate button ends the process under it,
    /// and it is let go once the run has reported.
    /// </summary>
    [Fact]
    public void ACleanIsRecordedAsRunningUntilItHasReported()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache]);
        cache.Steps = [page.Cache("taken", 1024)];
        IReadOnlyList<RunningAction> whileDeleting = [];
        var elevateWhileDeleting = true;
        cache.AfterCleaning = () =>
        {
            whileDeleting = page.Running.Current;
            elevateWhileDeleting = page.ViewModel.ElevateAndRescanCommand.CanExecute(null);
        };
        page.Scan();
        var mayEndAsTheVerdictLands = new List<bool>();
        page.ViewModel.RunResult.SafetyCheck.PropertyChanged += (_, changed) =>
        {
            if (changed.PropertyName == nameof(page.ViewModel.RunResult.SafetyCheck.Outcome) && page.ViewModel.RunResult.SafetyCheck.Outcome is not null)
            {
                mayEndAsTheVerdictLands.Add(page.Running.MayEndProcess);
            }
        };

        page.Clean();

        Assert.Equal([RunningAction.StorageClean], whileDeleting);
        Assert.False(elevateWhileDeleting);
        Assert.Equal([false], mayEndAsTheVerdictLands);
        Assert.True(page.Running.MayEndProcess);
        Assert.True(page.ViewModel.RunResult.HasRunResult);
    }

    /// <summary>
    /// The clean ended and its verdict is on the card, so a re-plan that fails says that the rows are out
    /// of date and never that the clean failed. Clean stays off until a scan.
    /// </summary>
    [Fact]
    public void ARePlanThatFailsIsNotReportedAsAFailedClean()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache]);
        var taken = page.Cache("taken", 1024);
        cache.Steps = [taken];
        cache.AfterCleaning = () => cache.PlanFailure = new IOException("The device is not ready.");
        page.Scan();
        var failures = 0;
        page.Work.Failed += (_, _) => failures++;

        page.Clean();

        Assert.False(Directory.Exists(taken.Path));
        Assert.True(Directory.Exists(page.ToolRoot));
        Assert.Equal(
            "The clean finished, but Deguffer could not scan again the rows it changed. The device is not ready. Scan to see what is there now.",
            page.ViewModel.Status);
        Assert.Equal(InfoBarSeverity.Error, page.ViewModel.StatusSeverity);
        Assert.True(page.ViewModel.RunResult.HasRunResult);
        Assert.False(page.ViewModel.HasPreview);
        Assert.Equal(1, failures);
    }

    /// <summary>
    /// The run's own alarm is what must be read before the next clean, so a re-plan that also fails does
    /// not take the bar from it.
    /// </summary>
    [Fact]
    public void ARePlanThatFailsLeavesAFailedSafetyCheckInTheBar()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache]);
        var tree = page.Cache("tree", 1024);
        cache.Steps = [tree];
        cache.ProtectedPaths = [new ProtectedPath(Path.Combine(tree.Path, "entry.bin"), "Must survive.", PathPresence.Present)];
        cache.AfterCleaning = () => cache.PlanFailure = new IOException("The device is not ready.");
        page.Scan();

        page.Clean();

        Assert.True(page.ViewModel.RunResult.SafetyCheck.Outcome!.VerificationFailed);
        Assert.Equal(page.ViewModel.RunResult.SafetyCheck.Outcome.Statement, page.ViewModel.Status);
        Assert.Equal(InfoBarSeverity.Error, page.ViewModel.StatusSeverity);
    }

    /// <summary>
    /// The re-plan directly after a clean is told which clean it follows, so a row may start from what its
    /// tool last told that clean. A scan follows none, even straight after one, and so asks afresh.
    /// </summary>
    [Fact]
    public void OnlyTheRePlanAfterACleanIsToldWhichCleanItFollows()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache]);
        cache.Steps = [page.Cache("taken", 1024)];
        page.Scan();

        page.Clean();

        Assert.Equal(2, cache.PlanCount);
        Assert.NotNull(cache.RanIn);
        Assert.Same(cache.RanIn, cache.Followed);

        page.Scan();

        Assert.Null(cache.Followed);
    }

    /// <summary>
    /// While §7's confirmation is open nothing has been removed, so the clean is not yet recorded
    /// as running, and a window closed over the dialog goes without being held.
    /// </summary>
    [Fact]
    public void ACleanIsNotRecordedAsRunningWhileItsConfirmationIsOpen()
    {
        var sdk = new FakeCleanupProvider("sdk", SafetyTier.RegenerableWithCost);
        using var page = new StoragePage([sdk]);
        sdk.Steps = [page.Cache("sdk", 4096)];
        page.Scan();
        page.Row("sdk").SetTicked(true);
        var mayEndWhileAsking = new List<bool>();
        page.Prompt.WhileAsking = () => mayEndWhileAsking.Add(page.Running.MayEndProcess);

        page.Clean();

        Assert.Equal([true], mayEndWhileAsking);
        Assert.Single(sdk.Executed);
    }

    /// <summary>
    /// A clean cancelled part-way still reports what it did and its §5.6 verdict, and plans again the
    /// rows it changed, so none of them goes on offering what has gone.
    /// </summary>
    [Fact]
    public void ACancelledCleanReportsWhatItDidAndPlansItsRowsAgain()
    {
        var first = new FakeCleanupProvider("first");
        var second = new FakeCleanupProvider("second");
        using var page = new StoragePage([first, second]);
        var taken = page.Cache("taken", 4096);
        var untouched = page.Cache("untouched", 1024);
        first.Steps = [taken];
        second.Steps = [untouched];
        first.AfterCleaning = page.PressCancel;
        page.Scan();

        page.Clean();

        Assert.False(Directory.Exists(taken.Path));
        Assert.True(Directory.Exists(untouched.Path));
        Assert.Empty(second.Executed);

        Assert.True(page.ViewModel.RunResult.HasRunResult);
        Assert.Equal("4 KB", page.ViewModel.RunResult.RemovedLabel);
        Assert.Equal(
            "Safety check passed: everything Deguffer was told to leave alone is still there. "
            + "Clean cancelled part-way. Anything already removed stays removed.",
            page.ViewModel.RunResult.SafetyCheck.Outcome?.Statement);
        Assert.Equal(page.ViewModel.RunResult.SafetyCheck.Outcome?.Statement, page.ViewModel.Status);
        Assert.Equal(InfoBarSeverity.Warning, page.ViewModel.StatusSeverity);

        Assert.Equal(2, first.PlanCount);
        Assert.True(page.ViewModel.HasPreview);
    }

    /// <summary>
    /// Cancel pressed while a tool is left to finish is answered at once: the bar names the tool and
    /// says the clean stops when it exits, and the button reads as already pressed, rather than the page
    /// reading as a clean in progress for the minutes DISM can take. A "Checking…" line from the run's
    /// last plan does not replace what the press said, and the button is itself again for the re-plan.
    /// </summary>
    [Fact]
    public void ACancelWhileAToolIsLeftToFinishSaysSoAtOnceAndTheButtonReadsAsPressed()
    {
        var store = new FakeCleanupProvider("store") { Running = new CommandUnderway("Dism.exe", CancelledCommand.Finishes) };
        var kept = new FakeCleanupProvider("kept");
        using var page = new StoragePage([store, kept]);
        store.Steps = [page.Cache("store", 4096)];
        kept.ProtectedPaths =
        [
            new ProtectedPath(page.Cache("kept", 1024).Path, "On the keep list.", PathPresence.Present, Withheld: Withholding.OnKeepList),
        ];
        page.Scan();
        page.Row("kept").SetTicked(false);

        var statuses = new List<string>();
        page.ViewModel.PropertyChanged += (_, changed) =>
        {
            if (changed.PropertyName == nameof(page.ViewModel.Status))
            {
                statuses.Add(page.ViewModel.Status);
            }
        };

        // Pressed on the window's thread while the tool is still running, as a click is.
        (string Status, InfoBarSeverity Severity, string Label, bool CanPressAgain)? pressed = null;
        store.AfterCleaning = () => page.OnThePagesThread(() =>
        {
            page.ViewModel.CancelCommand.Execute(null);
            pressed = (
                page.ViewModel.Status,
                page.ViewModel.StatusSeverity,
                page.ViewModel.CancelLabel,
                page.ViewModel.CancelCommand.CanExecute(null));
        });

        page.Clean();

        const string waiting = "Cancelling. Dism.exe is being left to finish, because stopping it part-way could do harm. "
            + "The clean stops as soon as it exits.";
        Assert.Equal((waiting, InfoBarSeverity.Warning, "Cancelling…", false), pressed);

        var fromThePress = statuses.SkipWhile(status => status != waiting).ToList();
        Assert.Equal([waiting, "Cancelling the clean…"], fromThePress.Take(2));
        Assert.DoesNotContain(fromThePress, status => status.StartsWith("Checking what", StringComparison.Ordinal));
        Assert.Single(kept.Executed);

        Assert.False(page.ViewModel.IsCancellingClean);
        Assert.Equal("Cancel", page.ViewModel.CancelLabel);
        Assert.True(page.ViewModel.CancelCommand.CanExecute(null));
    }

    /// <summary>
    /// Cancel pressed once the last deletion has finished stops nothing, so the run is reported as the
    /// clean it was, and its rows are planned again rather than left withdrawn under a spent token.
    /// </summary>
    [Fact]
    public void ACancelAfterTheLastDeletionStillReportsTheRunAndPlansItsRowsAgain()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache]);
        var taken = page.Cache("taken", 4096);
        cache.Steps = [taken];
        cache.AfterCleaning = page.PressCancel;
        page.Scan();

        page.Clean();

        Assert.False(Directory.Exists(taken.Path));
        Assert.Equal("Safety check passed: everything Deguffer was told to leave alone is still there.", page.ViewModel.RunResult.SafetyCheck.Outcome?.Statement);
        Assert.DoesNotContain("cancelled", page.ViewModel.Status, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, cache.PlanCount);
        Assert.True(page.ViewModel.HasPreview);
    }

    /// <summary>
    /// Cancel pressed while the rows are planned again stops the re-plan and nothing else: the run's
    /// own sentence stays on the bar, and here it is a §5.6 alarm, which a cancellation notice would
    /// otherwise have replaced.
    /// </summary>
    [Fact]
    public void ACancelDuringTheReplanLeavesTheRunsAlarmOnTheBar()
    {
        var first = new FakeCleanupProvider("first");
        var second = new FakeCleanupProvider("second");
        using var page = new StoragePage([first, second]);
        var taken = page.Cache("taken", 4096);
        var promised = Path.Combine(taken.Path, "promised");
        Directory.CreateDirectory(promised);
        first.Steps = [taken];
        first.ProtectedPaths = [new ProtectedPath(promised, "Must survive.", PathPresence.Present)];
        second.Steps = [page.Cache("other", 1024)];
        page.Scan();

        first.AfterCleaning = () => first.WhilePlanning = page.PressCancel;
        page.Clean();

        Assert.True(page.ViewModel.RunResult.SafetyCheck.Outcome?.VerificationFailed);
        Assert.True(page.ViewModel.RunResult.IsDetailsOpen);
        Assert.Equal(page.ViewModel.RunResult.SafetyCheck.Outcome?.Statement, page.ViewModel.Status);
        Assert.Equal(InfoBarSeverity.Error, page.ViewModel.StatusSeverity);
        Assert.False(page.ViewModel.HasPreview);
    }

    /// <summary>
    /// §5.4 and §7: the free space either side of the run is read from the volume, not worked out from
    /// what the run removed. The fake frees ten times what the step removed, so a line derived from the
    /// removed figure would say "Up 1 KB".
    /// </summary>
    [Fact]
    public void TheFreeSpaceBeforeAndAfterIsReadFromTheVolumeEitherSideOfTheRun()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache], freeBytes: 400_000);
        cache.Steps = [page.Cache("a", 1024)];
        cache.AfterCleaning = () => page.FreeSpaceBecomes(410_240);
        page.Scan();

        page.Clean();

        Assert.Equal(
            $"Up {FreeSpace.Format(10_240)} from {FreeSpace.Format(400_000)} before the clean",
            page.ViewModel.RunResult.FreeSpaceMoveText);
        Assert.Equal(FreeSpace.Format(1024), page.ViewModel.RunResult.RemovedLabel);
        Assert.Equal(410_240, page.ViewModel.FreeSpaceNow);
        Assert.True(page.ViewModel.RunResult.HasRunResult);
    }

    /// <summary>
    /// The line beside the hero figure is read against whatever the hero shows, so a later reading of
    /// the volume moves both together rather than leaving the line describing the reading before.
    /// </summary>
    [Fact]
    public void ALaterReadingOfTheVolumeMovesTheLineWithTheHeroFigure()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache], freeBytes: 400_000);
        cache.Steps = [page.Cache("a", 1024)];
        cache.AfterCleaning = () => page.FreeSpaceBecomes(410_240);
        page.Scan();
        page.Clean();

        page.ViewModel.FreeSpaceNow = 390_000;

        Assert.Equal(
            $"Down {FreeSpace.Format(10_000)} from {FreeSpace.Format(400_000)} before the clean",
            page.ViewModel.RunResult.FreeSpaceMoveText);
    }

    /// <summary>
    /// After a clean of two rows, each gets a line of its own under the verdict, and the row whose file
    /// another program held open names that refusal on its line, never in one paragraph for the run.
    /// </summary>
    [Fact]
    public void EachCleanedRowGetsALineAndTheHeldOneNamesItsRefusal()
    {
        var free = new FakeCleanupProvider("free") { Name = "Free cache" };
        var held = new FakeCleanupProvider("held") { Name = "Held cache" };
        using var page = new StoragePage([free, held]);
        free.Steps = [page.Cache("a", 1024)];
        held.Steps = [page.Cache("b", 4096)];
        held.Removes = step => new StepOutcome(step.Description, Succeeded: true, 2048, Refusals.One(RefusalReason.InUse, 2048));
        page.Scan();

        page.Clean();

        var rows = page.ViewModel.RunResult.Rows;
        Assert.Equal(2, rows.Count);
        var freed = Assert.Single(rows, row => row.Name == "Free cache");
        var kept = Assert.Single(rows, row => row.Name == "Held cache");
        Assert.Equal($"{FreeSpace.Format(1024)} removed", freed.Removed);
        Assert.Empty(freed.LeftBehind);
        Assert.Equal($"{FreeSpace.Format(2048)} removed", kept.Removed);
        Assert.Equal([$"1 file ({FreeSpace.Format(2048)}) left in place because another program had it open."], kept.LeftBehind);
        Assert.Empty(Assert.IsType<RunOutcome>(page.ViewModel.RunResult.SafetyCheck.Outcome).Detail);
        Assert.Equal("What each of the 2 locations removed, and what 1 of them left behind", page.ViewModel.RunResult.RowsHeading);
        Assert.True(page.ViewModel.RunResult.HasRowsNote);

        // A refusal is routine, so the details stay folded and the list under the card keeps its room.
        Assert.False(page.ViewModel.RunResult.IsDetailsOpen);
    }

    /// <summary>A volume that will not say leaves the move unstated, rather than worked out from one reading.</summary>
    [Fact]
    public void AVolumeThatStopsAnsweringLeavesTheChangeUnstated()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache]);
        cache.Steps = [page.Cache("a", 1024)];
        cache.AfterCleaning = () => page.Volumes.Without(page.VolumeRoot);
        page.Scan();

        page.Clean();

        Assert.Empty(page.ViewModel.RunResult.FreeSpaceMoveText);
        Assert.False(page.ViewModel.RunResult.HasFreeSpaceMove);
        Assert.Null(page.ViewModel.FreeSpaceNow);
    }

    /// <summary>
    /// A clean of every tier asks one question, which lists every row, and the dialog is built once,
    /// rather than once more for each row §7 asks something of.
    /// </summary>
    [Fact]
    public void AMixedCleanAsksOnceAboutEveryRow()
    {
        var cache = new FakeCleanupProvider("cache");
        var sdk = new FakeCleanupProvider("sdk", SafetyTier.RegenerableWithCost);
        var logs = new FakeCleanupProvider("logs", SafetyTier.UserData);
        using var page = new StoragePage([cache, sdk, logs]);
        cache.Steps = [page.Cache("npm", 1024)];
        sdk.Steps = [page.Cache("sdk", 4096)];
        logs.Steps = [page.Cache("logs", 2048)];
        page.Scan();
        page.Row("sdk").SetTicked(true);
        page.Row("logs").SetTicked(true);

        page.Clean();

        var asked = Assert.Single(page.Prompt.Asked);
        Assert.Equal(["cache", "logs", "sdk"], asked.Items.Select(i => i.ProviderId).Order());
        Assert.Equal(1, page.PromptsBuilt);
        Assert.Single(cache.Executed);
        Assert.Single(sdk.Executed);
        Assert.Single(logs.Executed);
    }

    /// <summary>
    /// Cancel stops the whole clean: no row of any tier runs, and every selected folder and the tool's
    /// root are still standing (§5.6). A Cancel that skipped only the rows needing an answer would let
    /// the Tier 1 row go.
    /// </summary>
    [Fact]
    public void CancellingTheConfirmationRemovesNothing()
    {
        var cache = new FakeCleanupProvider("cache");
        var sdk = new FakeCleanupProvider("sdk", SafetyTier.RegenerableWithCost);
        var logs = new FakeCleanupProvider("logs", SafetyTier.UserData);
        using var page = new StoragePage([cache, sdk, logs]);
        DeleteDirectoryStep[] folders = [page.Cache("npm", 1024), page.Cache("sdk", 4096), page.Cache("logs", 2048)];
        cache.Steps = [folders[0]];
        sdk.Steps = [folders[1]];
        logs.Steps = [folders[2]];
        page.Scan();
        page.Row("sdk").SetTicked(true);
        page.Row("logs").SetTicked(true);
        page.Prompt.Agrees = false;

        page.Clean();

        Assert.Single(page.Prompt.Asked);
        Assert.Empty(cache.Executed);
        Assert.Empty(sdk.Executed);
        Assert.Empty(logs.Executed);
        Assert.All(folders, folder => Assert.True(Directory.Exists(folder.Path), folder.Path));
        Assert.True(Directory.Exists(page.ToolRoot));
    }

    /// <summary>
    /// A clean cancelled while its confirmation is open says so, as a warning, and removes nothing.
    /// </summary>
    [Fact]
    public void ACleanCancelledWhileItsConfirmationIsOpenSaysNothingWasRemoved()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache]);
        var folder = page.Cache("npm", 1024);
        cache.Steps = [folder];
        page.Scan();
        page.Prompt.Cancels = true;

        page.Clean();

        Assert.Empty(cache.Executed);
        Assert.True(Directory.Exists(folder.Path));
        Assert.Equal("Clean cancelled. Nothing was removed.", page.ViewModel.Status);
        Assert.Equal(InfoBarSeverity.Warning, page.ViewModel.StatusSeverity);
        Assert.False(page.ViewModel.IsBusy);
    }

    /// <summary>
    /// A row the user unticks in the dialog is left out and the rest run, and the unticked row needs
    /// no answer. That is how a row is dropped, since Cancel stops everything.
    /// </summary>
    [Fact]
    public void ARowUntickedInTheConfirmationIsLeftOutAndTheRestRun()
    {
        var sdk = new FakeCleanupProvider("sdk", SafetyTier.RegenerableWithCost);
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([sdk, cache]);
        var sdkFolder = page.Cache("sdk", 4096);
        sdk.Steps = [sdkFolder];
        cache.Steps = [page.Cache("npm", 1024)];
        page.Scan();
        page.Row("sdk").SetTicked(true);
        page.Prompt.Unticks.Add("sdk");

        page.Clean();

        Assert.Empty(sdk.Executed);
        Assert.Single(cache.Executed);
        Assert.True(Directory.Exists(sdkFolder.Path));
    }

    /// <summary>
    /// A run of Tier 1 alone, with the user's confirmation switched off, asks nothing, so it never builds
    /// a dialog.
    /// </summary>
    [Fact]
    public void ARunNeedingNoConfirmationBuildsNoDialog()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache]);
        cache.Steps = [page.Cache("a", 1024)];
        page.Scan();
        page.ViewModel.ConfirmBeforeCleaning = false;

        page.Clean();

        Assert.Single(cache.Executed);
        Assert.Equal(0, page.PromptsBuilt);
    }

    /// <summary>
    /// A clean whose every row was left out says so, as a warning, and says it was the user's choice
    /// rather than an empty selection. The dialog's button refuses this, so the page is the second line.
    /// </summary>
    [Fact]
    public void LeavingEveryRowOutSaysNothingWasConfirmed()
    {
        var sdk = new FakeCleanupProvider("sdk", SafetyTier.RegenerableWithCost);
        using var page = new StoragePage([sdk]);
        sdk.Steps = [page.Cache("sdk", 4096)];
        page.Scan();
        page.Row("sdk").SetTicked(true);
        page.Prompt.Unticks.Add("sdk");

        page.Clean();

        Assert.Empty(sdk.Executed);
        Assert.Equal("Nothing was cleaned — no selected item was confirmed.", page.ViewModel.Status);
        Assert.Equal(InfoBarSeverity.Warning, page.ViewModel.StatusSeverity);
        Assert.False(page.ViewModel.IsBusy);
    }

    /// <summary>Reporting a refusal to someone who was never asked would describe the wrong event.</summary>
    [Fact]
    public void ACleanWithNothingTickedSaysThereWasNothingToRemove()
    {
        var sdk = new FakeCleanupProvider("sdk", SafetyTier.RegenerableWithCost);
        using var page = new StoragePage([sdk]);
        sdk.Steps = [page.Cache("sdk", 4096)];
        page.Scan();

        page.Clean();

        Assert.Equal("Nothing was cleaned — the selected items had nothing to remove.", page.ViewModel.Status);
        Assert.Empty(page.Prompt.Asked);
    }

    /// <summary>
    /// Cancelling the confirmation leaves the screen exactly as it was: nothing runs, the page is idle
    /// while the dialog is open and afterwards, and the status is not replaced.
    /// </summary>
    [Fact]
    public void CancellingTheConfirmationLeavesTheScreenAsItWas()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache]);
        cache.Steps = [page.Cache("a", 1024)];
        page.Scan();
        var status = page.ViewModel.Status;
        var busyWhileAsked = new List<bool>();
        page.Prompt.Agrees = false;
        page.Prompt.WhileAsking = () => busyWhileAsked.Add(page.ViewModel.IsBusy);

        page.Clean();

        Assert.Single(page.Prompt.Asked);
        Assert.Equal([false], busyWhileAsked);
        Assert.Empty(cache.Executed);
        Assert.Equal(status, page.ViewModel.Status);
        Assert.False(page.ViewModel.IsBusy);
    }

    /// <summary>
    /// Clean asks the narrowing for the ticked rows, off the window's thread and with the page busy, so
    /// no scan or keep can change the rows under it, then confirms and runs the plans it returned. The
    /// narrowing here answers that the unticked folder held nothing, which the disk would contradict,
    /// so a plan narrowed anywhere else would say it held content.
    /// </summary>
    [Fact]
    public void ACleanConfirmsAndRunsThePlansTheNarrowingReturnedAndNarrowsOffTheWindowsThread()
    {
        var walkedOn = new ConcurrentBag<int>();
        var scanAllowedWhileWalking = new ConcurrentBag<bool>();
        StoragePage? shown = null;
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache], narrowing: PlanNarrowings.Asking(path =>
        {
            walkedOn.Add(Environment.CurrentManagedThreadId);
            scanAllowedWhileWalking.Add(shown!.ViewModel.PreviewCommand.CanExecute(null));
            return false;
        }));
        shown = page;
        var unticked = page.Cache("unticked", 2048);
        cache.Steps = [page.Cache("taken", 1024), unticked];
        page.Scan();
        page.Row("cache").Steps[1].IsSelected = false;
        var whole = page.Row("cache").Finding.Plan!;
        var confirmedOn = new List<int>();
        page.Prompt.WhileAsking = () => confirmedOn.Add(Environment.CurrentManagedThreadId);

        page.Clean();

        var window = Assert.Single(confirmedOn);
        Assert.NotEmpty(walkedOn);
        Assert.DoesNotContain(window, walkedOn);
        Assert.Equal([false], scanAllowedWhileWalking);

        // The dialog states what the narrowed plan reclaims, never the whole row's figure.
        var ran = Assert.Single(cache.Executed);
        var asked = Assert.Single(page.Prompt.Asked);
        Assert.Equal(FreeSpace.Format(ReclaimPool.Total(ran.Steps)), asked.TotalOf(asked.Opening));
        Assert.NotEqual(FreeSpace.Format(ReclaimPool.Total(whole.Steps)), asked.TotalOf(asked.Opening));

        var declined = Assert.Single(ran.ProtectedPaths, path => path.Path == unticked.Path);
        Assert.Equal(PathPresence.Present, declined.PresenceBefore);
        Assert.False(declined.HeldContentBefore);
        Assert.True(Directory.Exists(unticked.Path));
    }

    /// <summary>
    /// A step unticked while the narrowing runs is not taken (§5.6). The checkboxes stay live while the
    /// walks run, so the step is on screen as left alone, and with no confirmation to show it the run
    /// would otherwise take it on the earlier ticks, unchecked afterwards because it was never declined.
    /// </summary>
    [Fact]
    public void AStepUntickedWhileTheRowsAreNarrowedIsLeftStandingAndProtected()
    {
        StoragePage? shown = null;
        var unticked = false;
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache], narrowing: PlanNarrowings.Asking(path =>
        {
            if (!Volatile.Read(ref unticked))
            {
                // On the page's thread, as a click lands, and waited for, so the tick changes while this
                // walk is still under way.
                shown!.OnThePagesThread(() => shown.Row("cache").Steps[0].IsSelected = false);
                Volatile.Write(ref unticked, true);
            }

            return true;
        }));
        shown = page;
        var first = page.Cache("first", 1024);
        var second = page.Cache("second", 1024);
        var third = page.Cache("third", 1024);
        cache.Steps = [first, second, third];
        page.Scan();
        page.Row("cache").Steps[2].IsSelected = false;

        page.Clean();

        Assert.True(unticked);
        var ran = Assert.Single(cache.Executed);
        Assert.Equal([second.Path], ran.TargetedPaths);
        Assert.Contains(ran.ProtectedPaths, path => path.Path == first.Path);
        Assert.Contains(ran.ProtectedPaths, path => path.Path == third.Path);
        Assert.True(Directory.Exists(first.Path));
        Assert.True(Directory.Exists(third.Path));
        Assert.False(Directory.Exists(second.Path));
    }

    /// <summary>
    /// The rows a run changed are planned again and written over where they stand: the list is told
    /// nothing, so the reader keeps their place. A row the run did not reach is not measured again.
    /// </summary>
    [Fact]
    public void TheRowsARunChangedArePlannedAgainWhereTheyStand()
    {
        var cache = new FakeCleanupProvider("cache");
        var other = new FakeCleanupProvider("other");
        using var page = new StoragePage([cache, other]);
        var a = page.Cache("a", 1024);
        var b = page.Cache("b", 2048);
        cache.Steps = [a, b];
        other.Steps = [Rows.Folder("elsewhere", 10)];
        page.Scan();
        page.Row("other").SetTicked(false);
        page.Row("cache").Steps[1].IsSelected = false;
        var row = page.Row("cache");
        cache.AfterCleaning = () => cache.Steps = [b];
        var changes = new List<NotifyCollectionChangedAction>();
        page.ViewModel.Findings.CollectionChanged += (_, e) => changes.Add(e.Action);
        var otherPlans = other.PlanCount;

        page.Clean();

        Assert.Same(row, page.Row("cache"));
        Assert.Empty(changes);
        Assert.Equal(otherPlans, other.PlanCount);
        Assert.Single(row.Steps);
        Assert.False(row.IsSelected);
        Assert.Equal("Clean", page.ViewModel.Selection.CleanLabel);
        Assert.True(page.ViewModel.HasPreview);
    }

    /// <summary>
    /// Which rows the run changed is worked out off the window's thread: it asks the machine where every
    /// location of every row on the page is, which on a large page takes long enough to freeze the
    /// window. The row it finds is still planned again, and the one beside it is not.
    ///
    /// <para>The row that did not run is the witness: nothing but that work asks where its location is.
    /// The page's free-space reading asks about the profile on the window's thread, which is one
    /// question, and not this one.</para>
    /// </summary>
    [Fact]
    public void WhichRowsARunChangedIsWorkedOutOffTheWindowsThread()
    {
        var cache = new FakeCleanupProvider("cache");
        var other = new FakeCleanupProvider("other");
        using var page = new StoragePage([cache, other]);
        cache.Steps = [page.Cache("a", 1024)];
        var elsewhere = Rows.Folder("elsewhere", 10);
        other.Steps = [elsewhere];
        page.Scan();
        page.Row("other").SetTicked(false);
        var window = Environment.CurrentManagedThreadId;
        var askedFrom = new ConcurrentQueue<int>();
        page.Volumes.Asked = path =>
        {
            if (path.Equals(elsewhere.Path, StringComparison.OrdinalIgnoreCase))
            {
                askedFrom.Enqueue(Environment.CurrentManagedThreadId);
            }
        };
        var (cachePlans, otherPlans) = (cache.PlanCount, other.PlanCount);

        page.Clean();

        Assert.NotEmpty(askedFrom);
        Assert.DoesNotContain(window, askedFrom);
        Assert.Equal(cachePlans + 1, cache.PlanCount);
        Assert.Equal(otherPlans, other.PlanCount);
    }

    /// <summary>
    /// A row the run emptied says "Already clear" once it is planned again, and the filter that hides
    /// such rows takes it out of the drawn rows on its own, so the list can show it leaving, with the
    /// empty state saying there is nothing left to clean. The row stays in the findings, ready for the
    /// filter to be switched off.
    /// </summary>
    [Fact]
    public void ARowTheRunEmptiedIsFilteredAgainWhenItIsPlannedAgain()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache]);
        cache.Steps = [page.Cache("a", 1024)];
        cache.AfterCleaning = () => cache.Steps = [];
        page.Scan();
        Assert.Equal(PreviewPlace.Listed, page.Row("cache").Place);
        var row = page.Row("cache");
        var changes = new List<NotifyCollectionChangedAction>();
        page.ViewModel.Listed.CollectionChanged += (_, e) => changes.Add(e.Action);

        page.Clean();

        Assert.Equal(FindingStatus.AlreadyClear, page.Row("cache").Status);
        Assert.Equal(PreviewPlace.Hidden, page.Row("cache").Place);
        Assert.Equal([NotifyCollectionChangedAction.Remove], changes);
        Assert.DoesNotContain(row, page.ViewModel.Listed);
        Assert.Same(row, page.Row("cache"));
        Assert.Equal("Nothing left to clean", page.ViewModel.EmptyState.Title);
    }

    /// <summary>
    /// A clean that empties every row is the best result the page can show, so the empty state says
    /// so: nothing left to clean, how far the free space moved, and a button to list the clear
    /// locations. A tool this machine lacks, hidden beside them, does not turn it back into a filter
    /// to undo.
    /// </summary>
    [Fact]
    public void ACleanThatEmptiesEveryRowSaysThereIsNothingLeftToClean()
    {
        var cache = new FakeCleanupProvider("cache");
        var absent = new FakeCleanupProvider("absent") { IsPresent = false };
        using var page = new StoragePage([cache, absent], freeBytes: 400_000);
        cache.Steps = [page.Cache("a", 1024)];
        cache.AfterCleaning = () =>
        {
            cache.Steps = [];
            page.FreeSpaceBecomes(410_240);
        };
        page.Scan();
        var empty = page.ViewModel.EmptyState;
        Assert.False(empty.IsShown);

        page.Clean();

        Assert.Equal(FindingStatus.ToolchainMissing, page.Row("absent").Status);
        Assert.True(empty.IsShown);
        Assert.Equal("Nothing left to clean", empty.Title);
        Assert.Equal(
            $"Free space is up {FreeSpace.Format(10_240)} from {FreeSpace.Format(400_000)} before the clean. "
            + "Nothing the scan found has anything left to remove.",
            empty.Message);
        Assert.Equal("Show items that are already clear", empty.Remedy);
        Assert.Equal("\uE73E", empty.Glyph);
    }

    /// <summary>The sentence follows a later reading of the volume, as the line beside the hero figure does.</summary>
    [Fact]
    public void TheEmptyStateFollowsALaterReadingOfTheFreeSpace()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache], freeBytes: 400_000);
        cache.Steps = [page.Cache("a", 1024)];
        cache.AfterCleaning = () =>
        {
            cache.Steps = [];
            page.FreeSpaceBecomes(410_240);
        };
        page.Scan();
        page.Clean();
        var raised = page.ViewModel.EmptyState.Notifications();

        page.ViewModel.FreeSpaceNow = 420_480;

        Assert.Contains(nameof(StorageEmptyState.Message), raised);
        Assert.StartsWith(
            $"Free space is up {FreeSpace.Format(20_480)} from {FreeSpace.Format(400_000)} before the clean.",
            page.ViewModel.EmptyState.Message);
    }

    /// <summary>
    /// While a clean runs, the space it has removed is counted up as each row's run finishes, and the
    /// volume is read again each time, so the used space drains by what the disk actually gave back.
    /// The count starts at nothing, takes one step per row, and ends on the figure the card states
    /// once the run is over. It is never worked out from anything but the run's own results.
    /// </summary>
    [Fact]
    public void TheSpaceACleanRemovesIsCountedAsEachRowFinishes()
    {
        var large = new FakeCleanupProvider("large");
        var small = new FakeCleanupProvider("small");
        using var page = new StoragePage([large, small], freeBytes: 400_000);
        large.Steps = [page.Cache("a", 2048)];
        small.Steps = [page.Cache("b", 1024)];

        // Only the first row's run moves the volume. A reading is taken as the page hears of a row's
        // result, which can be after the next row has started, so a second move would race it.
        large.AfterCleaning = () => page.FreeSpaceBecomes(500_000);
        page.Scan();

        var counted = new List<string>();
        var free = new List<long?>();
        page.ViewModel.CleanProgress.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CleanProgressViewModel.RemovedSoFarLabel))
            {
                counted.Add(page.ViewModel.CleanProgress.RemovedSoFarLabel);
            }
        };
        page.ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(page.ViewModel.FreeSpaceNow) && page.ViewModel.IsCleaning)
            {
                free.Add(page.ViewModel.FreeSpaceNow);
            }
        };

        page.Clean();

        Assert.Equal(3, counted.Count);
        Assert.Equal("0 B", counted[0]);
        Assert.NotEqual(counted[1], counted[2]);
        Assert.Equal(page.ViewModel.RunResult.RemovedLabel, counted[^1]);
        Assert.Equal([500_000L], free);
    }

    /// <summary>
    /// The page hears which row the run is on as it reaches each one, and what it is doing there, so the
    /// list can follow it, and hears of no row once the run is over. The clean is cancelled after the
    /// first row, so the second is only checked.
    /// </summary>
    [Fact]
    public void TheRowACleanIsOnIsFollowedAndLetGoWhenItEnds()
    {
        var large = new FakeCleanupProvider("large");
        var small = new FakeCleanupProvider("small");
        using var page = new StoragePage([large, small]);
        large.Steps = [page.Cache("a", 2048)];
        small.Steps = [page.Cache("b", 1024)];
        large.AfterCleaning = page.PressCancel;
        page.Scan();

        var heard = new List<RowUnderway?>();
        page.ViewModel.CleanProgress.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CleanProgressViewModel.Underway))
            {
                heard.Add(page.ViewModel.CleanProgress.Underway);
            }
        };

        page.Clean();

        Assert.Equal(
            [new RowUnderway(page.Row("large"), PlanStage.Removing), new RowUnderway(page.Row("small"), PlanStage.Checking), null],
            heard);
    }

    /// <summary>
    /// The run reaching a row it has already been on, to check it after removing from it, is heard as a
    /// change: a ticked row that registers a virtual disk is proved standing after the run, under the
    /// same provider. Heard as nothing, the row would go on being drawn as though it were being cleaned.
    /// </summary>
    [Fact]
    public void TheSameRowReachedAgainToBeCheckedIsHeardAsAChange()
    {
        var disk = new FakeCleanupProvider("disk");
        using var page = new StoragePage([disk]);
        disk.Steps = [page.Cache("a", 1024)];
        page.Scan();
        var row = page.Row("disk");

        var heard = new List<RowUnderway?>();
        var progress = new CleanProgressViewModel();
        progress.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CleanProgressViewModel.Underway))
            {
                heard.Add(progress.Underway);
            }
        };

        var started = progress.Start([row]);
        started(new PlanUnderway(disk, PlanStage.Removing, From: 0, Share: 1));
        started(new PlanUnderway(disk, PlanStage.Checking, From: 1, Share: 0));

        Assert.Equal([new RowUnderway(row, PlanStage.Removing), new RowUnderway(row, PlanStage.Checking)], heard);
    }

    /// <summary>
    /// How far through its own row the run is, which starts again from nothing at each row and moves
    /// on the row's scale rather than the run's: the last row here is a third of the bar, and its
    /// steps of 0.3 would be steps of 0.1 on the bar.
    /// </summary>
    [Fact]
    public void HowFarThroughItsRowTheRunIsStartsAgainAtEachRow()
    {
        var large = new FakeCleanupProvider("large");
        var small = new FakeCleanupProvider("small");
        using var page = new StoragePage([large, small]);
        large.Steps = [page.Cache("a", 2048)];
        small.Steps = [page.Cache("b", 1024)];
        small.Fractions = [0.3, 0.305, 0.6];
        page.Scan();

        var seen = new List<double>();
        page.ViewModel.CleanProgress.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CleanProgressViewModel.RowFraction))
            {
                seen.Add(Math.Round(page.ViewModel.CleanProgress.RowFraction, 6));
            }
        };

        page.Clean();

        // The large row done, the small one begun, its steps less the one too small to draw, done,
        // and nothing once the run is over.
        Assert.Equal([1.0, 0.0, 0.3, 0.6, 1.0, 0.0], seen);
    }

    /// <summary>
    /// An item list left open over a row that is planned again is closed as the row's steps are
    /// replaced: its ticks would land on steps no run takes. A list over a row the run did not reach
    /// stays open.
    /// </summary>
    [Fact]
    public void AnItemListIsClosedOnlyWhenItsRowIsPlannedAgain()
    {
        var cache = new FakeCleanupProvider("cache");
        var other = new FakeCleanupProvider("other");
        using var page = new StoragePage([cache, other]);
        cache.Steps = [page.Cache("a", 1024)];
        other.Steps = [Rows.Folder("elsewhere", 10)];
        page.Scan();
        page.Row("other").SetTicked(false);

        page.ViewModel.ShowItems(page.Row("other"));
        page.Clean();

        Assert.Same(page.Row("other"), page.ViewModel.ShownItems?.Row);

        page.ViewModel.ShowItems(page.Row("cache"));
        page.Clean();

        Assert.Null(page.ViewModel.ShownItems);
    }

    /// <summary>
    /// The bar moves in steps of half a percent at least, and always reaches the end. Every report
    /// that reaches the property re-lays out the bar, and each removal reports up to ten times a second.
    /// </summary>
    [Fact]
    public void TheProgressBarMovesOnlyByAVisibleAmountAndReachesTheEnd()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache]);
        cache.Steps = [page.Cache("a", 1024)];
        cache.Fractions = [0.001, 0.002, 0.5, 0.501, 0.504];
        page.Scan();
        var seen = new List<double>();
        page.ViewModel.CleanProgress.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CleanProgressViewModel.Percent))
            {
                seen.Add(page.ViewModel.CleanProgress.Percent);
            }
        };

        page.Clean();

        Assert.Equal([50.0, 100.0], seen);
        Assert.False(page.ViewModel.IsCleaning);
    }

    /// <summary>
    /// A protected path the run took is an alarm, and it keeps the bar as an error with every check
    /// listed under it. Ticking a row afterwards must not replace it with the scan's sentence.
    /// </summary>
    [Fact]
    public void AVerificationFailureKeepsTheBarThroughLaterTicking()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache]);
        var tree = page.Cache("tree", 1024);
        var inside = Path.Combine(tree.Path, "entry.bin");
        var other = page.Cache("other", 1024);
        cache.Steps = [tree, other];
        cache.ProtectedPaths = [new ProtectedPath(inside, "Must survive.", PathPresence.Present)];
        cache.AfterCleaning = () => (cache.Steps, cache.ProtectedPaths) = ([other], []);
        page.Scan();
        page.Row("cache").Steps[1].IsSelected = false;

        page.Clean();

        Assert.True(page.ViewModel.RunResult.SafetyCheck.Outcome?.VerificationFailed);
        Assert.True(page.ViewModel.RunResult.SafetyCheck.OffersDiagnosticsLink);
        Assert.Equal(InfoBarSeverity.Error, page.ViewModel.StatusSeverity);
        Assert.Equal(page.ViewModel.RunResult.SafetyCheck.Outcome?.Statement, page.ViewModel.Status);
        Assert.Contains(page.ViewModel.RunResult.SafetyCheck.Notes, check => check.Subject == inside);

        Assert.Equal("Clean", page.ViewModel.Selection.CleanLabel);
        page.Row("cache").Steps[0].IsSelected = true;

        Assert.Equal("Clean 1 KB", page.ViewModel.Selection.CleanLabel);
        Assert.Equal(page.ViewModel.RunResult.SafetyCheck.Outcome?.Statement, page.ViewModel.Status);
        Assert.Equal(InfoBarSeverity.Error, page.ViewModel.StatusSeverity);
    }

    /// <summary>
    /// The link on the result card copies the run Core wrote out, with the paths the card names, and
    /// the next preview takes it away with the figures it describes.
    /// </summary>
    [Fact]
    public void TheRunsDiagnosticReportDescribesTheRunOnTheCard()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache]);
        var tree = page.Cache("tree", 1024);
        var inside = Path.Combine(tree.Path, "entry.bin");
        cache.Steps = [tree];
        cache.ProtectedPaths = [new ProtectedPath(inside, "Must survive.", PathPresence.Present)];
        cache.AfterCleaning = () => (cache.Steps, cache.ProtectedPaths) = ([], []);
        page.Scan();

        page.Clean();

        var report = page.ViewModel.RunResult.SafetyCheck.Diagnostics;

        Assert.Contains($"- Deguffer: {InventedBuild.Identity.FullVersion}", report, StringComparison.Ordinal);
        Assert.Contains("- Windows: Windows 11 (10.0.26100), x64, on an ARM64 processor", report, StringComparison.Ordinal);
        Assert.Contains($"- Outcome: {Assert.IsType<RunOutcome>(page.ViewModel.RunResult.SafetyCheck.Outcome).Statement}", report, StringComparison.Ordinal);
        Assert.Contains("- Failed: `%USERPROFILE%", report, StringComparison.Ordinal);
        Assert.DoesNotContain(page.Environment.UserProfile, report, StringComparison.OrdinalIgnoreCase);

        page.Scan();

        Assert.Empty(page.ViewModel.RunResult.SafetyCheck.Diagnostics);
    }

    /// <summary>
    /// A run whose checks all passed yields the bar to the fresh scan's sentence, which then follows
    /// the ticking as it did before the run.
    /// </summary>
    [Fact]
    public void ARunThatPassedHandsTheBarBackToTheScansSentence()
    {
        var cache = new FakeCleanupProvider("cache");
        using var page = new StoragePage([cache]);
        var b = page.Cache("b", 2048);
        cache.Steps = [page.Cache("a", 1024), b];
        cache.AfterCleaning = () => cache.Steps = [b];
        page.Scan();
        page.Row("cache").Steps[1].IsSelected = false;

        page.Clean();

        Assert.Equal("2 KB can be cleaned, 0 B selected. Tick the rows you want, then Clean.", page.ViewModel.Status);

        page.Row("cache").Steps[0].IsSelected = true;

        Assert.Equal("2 KB can be cleaned, 2 KB selected. Review the rows, then Clean.", page.ViewModel.Status);
    }
}
