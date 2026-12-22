using System.Collections.Specialized;
using Deguffer.App.ViewModels;
using Deguffer.Core.Configuration;
using Deguffer.Core.Execution;
using Deguffer.Core.Exploring;
using Deguffer.Core.Exploring.Acting;
using Deguffer.Core.Exploring.Hidden;
using Deguffer.Core.Exploring.Layout;
using Deguffer.Core.Exploring.Rendering;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;
using static Deguffer.App.Tests.CollectionChanges;

namespace Deguffer.App.Tests;

/// <summary>
/// How the Explore page holds Core's decisions together: the order it is built in, where each way
/// of re-pointing it leaves the drive box and the folder, what a scan's snapshots do to the rows and
/// the selection, and which notes and controls are on screen when.
/// </summary>
public sealed class ExploreViewModelTests : IDisposable
{

    private readonly ExploreFixture _explore = new();

    public void Dispose() => _explore.Dispose();

    /// <summary>
    /// The page is built with nothing but its seams: no window, no XAML runtime, no real volumes.
    /// It opens on the first drive Explore will scan, with nothing refused, and offers an elevated
    /// scan before anything has been scanned.
    /// </summary>
    [Fact]
    public void OpensOnTheFirstDriveItWillScanWithTheElevatedScanOffered()
    {
        _explore.Volumes
            .With(@"A:\", features: VolumeFeatures.RemoteStorage)
            .With(@"C:\")
            .With(@"D:\");

        var page = _explore.Page();

        Assert.Equal(@"C:\", page.Targeting.SelectedDrive?.RootPath);
        Assert.Null(page.Targeting.ScopeFolder);
        Assert.Empty(page.Status.Sentence);
        Assert.True(page.ScanCommand.CanExecute(null));
        Assert.True(page.Elevation.CanElevate);
        Assert.Equal(ElevationOffer.Label(hasScanned: false), page.Elevation.ElevateLabel);
        Assert.Empty(page.Legend);
        Assert.Empty(_explore.Relaunches);
    }

    [Fact]
    public void AnElevatedPageOffersNoElevation()
    {
        _explore.Volumes.With(@"C:\");

        Assert.False(_explore.Page(isElevated: true).Elevation.CanElevate);
    }

    /// <summary>
    /// Elevating ends this process, and a clean still running on the Storage page would end with
    /// it, unverified and unreported. The button waits for it, and comes back when it ends. Scanning
    /// does not end the process, so it is not held.
    /// </summary>
    [Fact]
    public void ElevatingWaitsForAnActionRunningOnAnotherPage()
    {
        _explore.Volumes.With(@"C:\");
        var page = _explore.Page();
        var raised = 0;
        page.Elevation.ElevateAndRescanCommand.CanExecuteChanged += (_, _) => raised++;

        var clean = _explore.Running.Begin(RunningAction.StorageClean);

        Assert.False(page.Elevation.ElevateAndRescanCommand.CanExecute(null));
        Assert.True(page.ScanCommand.CanExecute(null));

        clean.Dispose();

        Assert.True(page.Elevation.ElevateAndRescanCommand.CanExecute(null));
        Assert.Equal(2, raised);
    }

    /// <summary>
    /// Where every volume is refused, the page opens on one and says why it will not scan it, rather
    /// than opening with a dead button and nothing said.
    /// </summary>
    [Fact]
    public void WhereEveryDriveIsRefusedThePageOpensSayingWhy()
    {
        _explore.Volumes.With(@"G:\", features: VolumeFeatures.RemoteStorage);

        var page = _explore.Page();

        Assert.Equal(@"G:\", page.Targeting.SelectedDrive?.RootPath);
        Assert.Equal(DriveChoice.RemoteStorageRefusal, page.Status.Sentence);
        Assert.False(page.ScanCommand.CanExecute(null));
    }

    /// <summary>
    /// A removal policy that is already built when the page is made announces itself inside the
    /// selection's constructor, before the page has subscribed to anything. Nothing may be lost by
    /// that: the first selection is still answered by the policy rather than by the answer that it is still being worked out, and
    /// the notes still come up to say so.
    /// </summary>
    [Fact]
    public void APolicyBuiltBeforeThePageSubscribesStillAnswersTheFirstSelection() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\");
        _explore.Build = _ => Task.FromResult(_explore.Policy("Kept for a reason.", @"C:\kept"));

        var page = _explore.Page();
        var tree = Drive(ExploreFixture.Folder("kept"), ExploreFixture.Folder("loose"));
        var raised = new List<string?>();

        await _explore.ScanAsync(page, ExploreScan.Fast(tree));

        page.Notes.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        page.Selection.Select([Child(tree, "kept")]);

        await Eventually.HoldsAsync(() => page.Selection.Note == "Kept for a reason.", "the refusal stated");
        Assert.True(page.Notes.ShowsPanel);

        // The notes are the selection's as much as the page's, and the card follows the selection.
        Assert.Contains(nameof(ExploreNoteCard.ShowsPanel), raised);
        Assert.Contains(nameof(ExploreNoteCard.ShowsButton), raised);
    });

    /// <summary>
    /// Choosing a drive in the picker drops the folder, and puts the elevation offer back to what it
    /// says before anything is scanned: it describes what the button would scan now.
    /// </summary>
    [Fact]
    public void PickingADriveDropsTheFolderAndPutsTheOfferBack() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\").With(@"D:\");
        var page = _explore.Page();

        page.Targeting.ScopeTo(@"C:\Users\testuser");
        await _explore.ScanAsync(page, ExploreScan.Fast(new ExploreTreeBuilder(@"C:\Users\testuser").Build(ExploreChildOrder.BySize)));

        Assert.False(page.Elevation.CanElevate);
        Assert.Equal(ElevationOffer.Label(hasScanned: true), page.Elevation.ElevateLabel);

        page.Targeting.SelectedDrive = page.Targeting.Drives.Single(drive => drive.RootPath == @"D:\");

        Assert.Null(page.Targeting.ScopeFolder);
        Assert.True(page.Elevation.CanElevate);
        Assert.Equal(ElevationOffer.Label(hasScanned: false), page.Elevation.ElevateLabel);
    });

    [Fact]
    public void ScopingToAFolderMovesTheDriveBoxToTheVolumeHoldingIt()
    {
        _explore.Volumes.With(@"C:\").With(@"D:\");
        var page = _explore.Page();

        page.Targeting.ScopeTo(@"D:\Photos");

        Assert.Equal(@"D:\", page.Targeting.SelectedDrive?.RootPath);
        Assert.Equal(@"D:\Photos", page.Targeting.ScopeFolder);
        Assert.True(page.Targeting.IsScopedToFolder);
    }

    /// <summary>
    /// A choice that is not a folder on a disk is not thrown about from an <c>async void</c> handler,
    /// which ends the process. It leaves the target where it was and says why, and the next folder
    /// chosen takes the sentence back.
    /// </summary>
    [Fact]
    public void AChoiceThatIsNotAFolderOnADiskLeavesTheTargetAndSaysSo()
    {
        _explore.Volumes.With(@"C:\").With(@"D:\");
        var page = _explore.Page();
        page.Targeting.ScopeTo(@"D:\Photos");

        page.Targeting.ScopeTo(string.Empty);

        Assert.Equal(@"D:\", page.Targeting.SelectedDrive?.RootPath);
        Assert.Equal(@"D:\Photos", page.Targeting.ScopeFolder);
        Assert.Equal(PickedFolder.NotOnDisk, page.Status.Sentence);

        page.Targeting.ScopeTo(@"C:\Users\testuser");

        Assert.Equal(@"C:\Users\testuser", page.Targeting.ScopeFolder);
        Assert.Empty(page.Status.Sentence);
    }

    /// <summary>
    /// A choice that is not a folder on a disk leaves a refused target where it was, so the refusal
    /// is still said beside it: Scan stays greyed out, and the reason must not go with the choice.
    /// </summary>
    [Fact]
    public void AChoiceThatIsNotAFolderOnADiskKeepsTheStandingRefusalSaid()
    {
        _explore.Volumes.With(@"C:\").With(@"C:\Cloud\", features: VolumeFeatures.RemoteStorage);
        var page = _explore.Page();
        page.Targeting.ScopeTo(@"C:\Cloud\Photos");

        page.Targeting.ScopeTo(string.Empty);

        Assert.Equal($"{PickedFolder.NotOnDisk} {DriveChoice.RemoteStorageRefusal}", page.Status.Sentence);
        Assert.False(page.ScanCommand.CanExecute(null));

        page.Targeting.ScopeTo(@"C:\Users\testuser");

        Assert.Empty(page.Status.Sentence);
    }

    /// <summary>
    /// A folder on cloud storage is refused on the status line, and the refusal is taken back once
    /// the page points somewhere it will scan — its own sentence, and nobody else's.
    /// </summary>
    [Fact]
    public void ARefusalIsStatedAndTakenBackButNothingElseIs()
    {
        _explore.Volumes.With(@"C:\").With(@"C:\Cloud\", features: VolumeFeatures.RemoteStorage);
        var page = _explore.Page();

        page.Targeting.ScopeTo(@"C:\Cloud\Photos");

        Assert.Equal(DriveChoice.RemoteStorageRefusal, page.Status.Sentence);
        Assert.False(page.ScanCommand.CanExecute(null));

        page.Targeting.ScopeTo(@"C:\Users\testuser");

        Assert.Empty(page.Status.Sentence);
        Assert.True(page.ScanCommand.CanExecute(null));

        page.Targeting.ScopeTo(@"C:\Cloud\Photos");
        page.Status.Say(StatusLine.Said("Something another part of the page said."));
        page.Targeting.ScopeTo(@"C:\Users\testuser");

        Assert.Equal("Something another part of the page said.", page.Status.Sentence);
    }

    /// <summary>
    /// An elevated replacement is pointed where the page it replaced was. A drive that has gone, with
    /// no folder beside it, restores nothing, and the page must not scan its default on the strength
    /// of it.
    /// </summary>
    [Fact]
    public void PointingAtAGoneDriveRestoresNothing()
    {
        _explore.Volumes.With(@"C:\").With(@"D:\");
        var page = _explore.Page();

        Assert.False(page.Targeting.PointAt(@"E:\", null));
        Assert.Equal(@"C:\", page.Targeting.SelectedDrive?.RootPath);

        Assert.True(page.Targeting.PointAt(@"D:\", @"D:\Photos"));
        Assert.Equal(@"D:\", page.Targeting.SelectedDrive?.RootPath);
        Assert.Equal(@"D:\Photos", page.Targeting.ScopeFolder);
    }

    /// <summary>
    /// An elevated replacement asked to rescan a whole drive scans that drive. The page is built
    /// before any drive is read, and pointed only once its first showing has read them: pointed at
    /// construction, it found no row for the drive, scanned nothing, and named the default drive.
    /// </summary>
    [Fact]
    public async Task AnElevatedReplacementIsPointedOnceItsDrivesAreRead()
    {
        _explore.Volumes.With(@"C:\").With(@"D:\");
        var page = _explore.Built(isElevated: true);

        Assert.True(await page.Targeting.ShownAsync(new ExploreRequest(@"D:\", null), TestContext.Current.CancellationToken));
        Assert.Equal(@"D:\", page.Targeting.SelectedDrive?.RootPath);
        Assert.True(page.ScanCommand.CanExecute(null));
    }

    /// <summary>
    /// A drive taken away between two readings moves the page to one nobody picked, and a folder on
    /// the drive that went goes with it.
    /// </summary>
    [Fact]
    public async Task AReadingThatLosesTheChosenDriveDropsTheFolder()
    {
        _explore.Volumes.With(@"C:\").With(@"E:\");
        var page = _explore.Page();

        page.Targeting.ScopeTo(@"E:\Photos");
        _explore.Volumes.Without(@"E:\");
        _explore.Time.Advance(DriveList.FreshFor);
        await page.Targeting.RefreshDrivesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(@"C:\", page.Targeting.SelectedDrive?.RootPath);
        Assert.Null(page.Targeting.ScopeFolder);
    }

    /// <summary>
    /// The drives are read off the window's thread, so the picker can be used while they are. A
    /// drive picked then is the reader's choice: it drops the folder on the drive they left, and the
    /// reading that lands after it does not put the old drive back.
    /// </summary>
    [Fact]
    public void ADrivePickedWhileTheDrivesAreReadIsTheReadersChoice() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\").With(@"D:\");
        var page = _explore.Page();

        page.Targeting.ScopeTo(@"C:\Users\testuser");

        var release = _explore.Volumes.HoldRefreshes();
        _explore.Time.Advance(DriveList.FreshFor);
        var reading = page.Targeting.RefreshDrivesAsync(TestContext.Current.CancellationToken);

        page.Targeting.SelectedDrive = page.Targeting.Drives.Single(drive => drive.RootPath == @"D:\");

        Assert.False(reading.IsCompleted, "The reading was meant to be under way when the drive was picked.");

        release();
        await reading;

        Assert.Equal(@"D:\", page.Targeting.SelectedDrive?.RootPath);
        Assert.Null(page.Targeting.ScopeFolder);
    });

    /// <summary>
    /// The picker lets go of its selection while the list under it changes, writing null back
    /// through its binding. That is not the reader choosing no drive, so a reading that hands the
    /// chosen drive back keeps the folder and the offer the last scan made.
    /// </summary>
    [Fact]
    public void AReadingThatHandsTheDriveBackKeepsTheFolderAndTheOffer() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\");
        var page = _explore.Page();

        page.Targeting.ScopeTo(@"C:\Users\testuser");
        await _explore.ScanAsync(page, ExploreScan.Fast(new ExploreTreeBuilder(@"C:\Users\testuser").Build(ExploreChildOrder.BySize)));

        // What a ComboBox does when the collection under its selected item changes.
        page.Targeting.Drives.CollectionChanged += (_, _) => page.Targeting.SelectedDrive = null;

        _explore.Volumes.With(@"E:\");
        _explore.Time.Advance(DriveList.FreshFor);
        await page.Targeting.RefreshDrivesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(@"C:\", page.Targeting.SelectedDrive?.RootPath);
        Assert.Equal(@"C:\Users\testuser", page.Targeting.ScopeFolder);
        Assert.False(page.Elevation.CanElevate);
        Assert.Equal(ElevationOffer.Label(hasScanned: true), page.Elevation.ElevateLabel);
    });

    /// <summary>
    /// A page restored to a folder before any drive was listed has the box filled in by the first
    /// reading. That is not a move: the scan was never pointed at a drive, so the folder and the
    /// offer its scan made both stay.
    /// </summary>
    [Fact]
    public void AReadingThatGivesTheBoxItsFirstDriveKeepsTheFolderAndTheOffer() => UiThread.Run(async () =>
    {
        var page = _explore.Page();

        Assert.True(page.Targeting.PointAt(null, @"C:\Users\testuser"));
        Assert.Null(page.Targeting.SelectedDrive);

        await _explore.ScanAsync(page, ExploreScan.Fast(new ExploreTreeBuilder(@"C:\Users\testuser").Build(ExploreChildOrder.BySize)));

        Assert.False(page.Elevation.CanElevate);

        _explore.Volumes.With(@"C:\");
        _explore.Time.Advance(DriveList.FreshFor);
        await page.Targeting.RefreshDrivesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(@"C:\", page.Targeting.SelectedDrive?.RootPath);
        Assert.Equal(@"C:\Users\testuser", page.Targeting.ScopeFolder);
        Assert.False(page.Elevation.CanElevate);
    });

    /// <summary>
    /// A finished scan covers what it started on, a drive here, though a folder was chosen while it
    /// ran. It takes its progress sentence off the status line and puts nothing there, so the line
    /// takes no room under the map. The route's note and the elevation offer are the scan's.
    /// </summary>
    [Fact]
    public void AFinishedScanClearsTheStatusLineAndKeepsItsRouteNote() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\", totalBytes: 12_000, freeBytes: 6_000);
        var page = _explore.Page();
        var builder = new ExploreTreeBuilder(@"C:\");
        var refused = builder.AddChildren(ExploreTreeBuilder.RootNode, [ExploreFixture.Folder("refused"), ExploreFixture.File("file", 7_000)]);

        builder.MarkSizeUnknown(refused);

        var scan = ExploreScan.Walked(builder.Build(ExploreChildOrder.BySize), FallbackReason.NotElevated);
        var running = page.ScanCommand.ExecuteAsync(null);

        page.Targeting.ScopeTo(@"C:\Users\testuser");
        _explore.Scanner.Current.Finish(scan);
        await running;

        Assert.Equal(@"C:\", _explore.Scanner.Current.Root);
        Assert.Equal(StatusLine.Empty, page.Status.Line);
        Assert.False(page.Status.HasSentence);
        Assert.True(page.ShapeFacts(scan.Tree, refused)?.LowerBound);
        Assert.False(page.ShapeFacts(scan.Tree, refused + 1)?.LowerBound);
        Assert.True(page.Notes.HasRouteNote);
        Assert.True(page.Elevation.CanElevate);
    });

    /// <summary>
    /// A rescan of the same place that numbers its entries afresh, as the file table's does when a
    /// folder made before them appears, is still the same directory measured again. The rows stay
    /// the same rows at the entries' new numbers, so the reader keeps their place in the list, and
    /// what was picked stays picked.
    /// </summary>
    [Fact]
    public void ARescanThatNumbersTheEntriesAfreshKeepsTheRowsAndWhatIsPicked() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\");
        var page = _explore.Listed();

        var first = new ExploreTreeBuilder(@"C:\");
        var users = first.AddChildren(ExploreTreeBuilder.RootNode, [
            ExploreFixture.File("Users.bin", 300),
            ExploreFixture.File("Windows.bin", 200),
        ]);
        await _explore.ScanAsync(page, ExploreScan.Fast(first.Build(ExploreChildOrder.BySize)));

        page.Selection.Select([users + 1]);
        var windows = page.Listing.Rows.Single(row => row.Name == "Windows.bin");
        var changes = Watch(page.Listing.Rows);

        var second = new ExploreTreeBuilder(@"C:\");
        var moved = second.AddChildren(ExploreTreeBuilder.RootNode, [
            ExploreFixture.File("Earlier.bin", 100),
            ExploreFixture.File("Users.bin", 300),
            ExploreFixture.File("Windows.bin", 200),
        ]) + 2;
        await _explore.ScanAsync(page, ExploreScan.Fast(second.Build(ExploreChildOrder.BySize)));

        // The case under test: the entry under another number.
        Assert.NotEqual(users + 1, moved);

        Assert.Equal([moved], page.Selection.Nodes);
        Assert.Same(windows, page.Listing.Rows.Single(row => row.Name == "Windows.bin"));
        Assert.Equal(moved, windows.Node);
        Assert.Equal([NotifyCollectionChangedAction.Add], changes);
    });

    /// <summary>
    /// A snapshot is the same directory measured again. What is picked stays picked, and the rows
    /// are brought up to date in place, so the reader keeps their place in the list while the scan
    /// runs. The finished tree is in a different order, so the rows are rebuilt; the selection
    /// still names what it named.
    /// </summary>
    [Fact]
    public void ASnapshotKeepsWhatIsPickedAndTheRowsWhereTheyAre() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\");
        var page = _explore.Listed();
        var builder = new ExploreTreeBuilder(@"C:\");
        var users = builder.AddChildren(ExploreTreeBuilder.RootNode, [
            ExploreFixture.Folder("Users"),
            ExploreFixture.Folder("Windows"),
        ]);

        var running = page.ScanCommand.ExecuteAsync(null);
        var scan = _explore.Scanner.Current;

        scan.Report(new ExploreProgress(2, null, 0, builder.Snapshot(ExploreChildOrder.ByName)));
        await Task.Yield();

        Assert.False(page.Selection.CanAct);
        Assert.Equal(["Users", "Windows"], page.Listing.Rows.Select(row => row.Name));

        page.Selection.Select([users + 1]);
        var windows = page.Listing.Rows.Single(row => row.Node == users + 1);
        var changes = Watch(page.Listing.Rows);

        builder.AddChildren(ExploreTreeBuilder.RootNode, [ExploreFixture.Folder("Program Files")]);
        scan.Report(new ExploreProgress(3, null, 0, builder.Snapshot(ExploreChildOrder.ByName)));
        await Task.Yield();

        Assert.Equal([users + 1], page.Selection.Nodes);
        Assert.Equal([NotifyCollectionChangedAction.Add], changes);
        Assert.Same(windows, page.Listing.Rows.Single(row => row.Node == users + 1));

        scan.Finish(ExploreScan.Fast(builder.Build(ExploreChildOrder.BySize)));
        await running;

        Assert.Equal([users + 1], page.Selection.Nodes);
        Assert.Equal([NotifyCollectionChangedAction.Add, NotifyCollectionChangedAction.Reset], changes);
        Assert.True(page.Selection.CanAct);
    });

    /// <summary>
    /// The scan is asked for each snapshot in the order the view on screen needs, at the time it takes
    /// the snapshot: by size under the treemap the reader chose, so the treemap is what is drawn while
    /// the scan runs, and by name once they switch to the list.
    /// </summary>
    [Fact]
    public void TheScanIsAskedForSnapshotsInTheOrderTheViewOnScreenNeeds() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:");
        var page = _explore.Page();
        page.SelectedView = ExploreView.Treemap;

        var running = page.ScanCommand.ExecuteAsync(null);
        var scan = _explore.Scanner.Current;

        Assert.Equal(ExploreChildOrder.BySize, scan.SnapshotOrder);

        page.SelectedView = ExploreView.List;
        Assert.Equal(ExploreChildOrder.ByName, scan.SnapshotOrder);

        page.SelectedView = ExploreView.Sunburst;
        Assert.Equal(ExploreChildOrder.BySize, scan.SnapshotOrder);

        scan.Finish(ExploreScan.Fast(new ExploreTreeBuilder(@"C:").Build(ExploreChildOrder.BySize)));
        await running;
    });

    /// <summary>
    /// A cancelled scan takes its last snapshot with it. A partial tree draws and navigates like a
    /// finished one, so leaving it up states a total for the drive that is wrong by whatever was left.
    /// </summary>
    [Fact]
    public void CancellingAScanTakesItsSnapshotOffTheScreen() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\");
        var page = _explore.Listed();
        var builder = new ExploreTreeBuilder(@"C:\");
        builder.AddChildren(ExploreTreeBuilder.RootNode, [ExploreFixture.Folder("Users")]);

        var running = page.ScanCommand.ExecuteAsync(null);

        _explore.Scanner.Current.Report(new ExploreProgress(1, null, 0, builder.Snapshot(ExploreChildOrder.ByName)));
        await Task.Yield();

        Assert.NotNull(page.Tree);
        Assert.NotEmpty(page.Listing.Rows);

        page.ScanCancelCommand.Execute(null);
        await running;

        Assert.Null(page.Tree);
        Assert.Empty(page.Listing.Rows);
        Assert.Empty(page.Listing.Trail);
        Assert.Equal("Scan cancelled. Nothing was measured.", page.Status.Sentence);
        Assert.False(page.IsBusy);
    });

    /// <summary>
    /// A scan's removal policy is built from what the scan found, so the folders it listed are read
    /// from its tree rather than listed again beside it, and the policy cannot finish before the scan.
    /// </summary>
    [Fact]
    public void AScanBuildsItsPolicyFromTheTreeItFound() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\");
        var page = _explore.Page();
        var tree = Drive(ExploreFixture.Folder("Users"));

        var running = page.ScanCommand.ExecuteAsync(null);
        var reaching = _explore.Scopes[^1].ReachAsync(@"C:\Users");

        Assert.False(reaching.IsCompleted);

        _explore.Scanner.Current.Finish(ExploreScan.Fast(tree));
        await running;

        var reached = await reaching.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(FolderReach.Listed, reached.Reach);
        Assert.Same(tree, reached.Listing);
    });

    /// <summary>
    /// A scan that ends without a tree leaves the page with whatever it had, so the policy built for it
    /// looks everywhere rather than only where the scan was going to look.
    /// </summary>
    [Fact]
    public void ACancelledScanBuildsAPolicyThatLooksEverywhere() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\").With(@"D:\");
        var page = _explore.Page();
        page.Targeting.SelectedDrive = page.Targeting.Drives.Single(drive => drive.RootPath == @"D:\");

        var running = page.ScanCommand.ExecuteAsync(null);
        page.ScanCancelCommand.Execute(null);
        await running;

        // Bounded, so a scan that never hands its answer over fails here rather than hanging. The
        // second scope is the scan's, after the one the page was opened with.
        Assert.Equal(2, _explore.Scopes.Count);
        Assert.Equal(FolderReach.Reached, (await _explore.Scopes[^1].ReachAsync(@"C:\Users").WaitAsync(TimeSpan.FromSeconds(10))).Reach);
    });

    /// <summary>A step into a folder starts with nothing picked, and a file leads nowhere.</summary>
    [Fact]
    public void AStepIntoAFolderStartsWithNothingPicked() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\");
        var page = _explore.Listed();
        var builder = new ExploreTreeBuilder(@"C:\");
        var users = builder.AddChildren(ExploreTreeBuilder.RootNode, [
            ExploreFixture.Folder("Users"),
            ExploreFixture.File("pagefile.sys", 100),
        ]);

        builder.AddChildren(users, [ExploreFixture.Folder("testuser")]);
        await _explore.ScanAsync(page, ExploreScan.Fast(builder.Build(ExploreChildOrder.BySize)));

        page.Descend(users + 1);

        Assert.Equal(ExploreTreeBuilder.RootNode, page.CurrentNode);

        page.Selection.Select([users]);
        page.Descend(users);

        Assert.Equal(users, page.CurrentNode);
        Assert.Empty(page.Selection.Nodes);
        Assert.Equal(["testuser"], page.Listing.Rows.Select(row => row.Name));
    });

    /// <summary>
    /// A step into another folder is a list about something else, so the rows are replaced and the
    /// list is told once. Cleared and then filled a row at a time, a step into a folder of thousands
    /// of entries would tell the bound list thousands of times in one turn of the UI thread.
    /// </summary>
    [Fact]
    public void AStepIntoAnotherFolderTellsTheListOnce() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\");
        var page = _explore.Listed();
        var builder = new ExploreTreeBuilder(@"C:\");
        var users = builder.AddChildren(ExploreTreeBuilder.RootNode, [
            ExploreFixture.Folder("Users"),
            ExploreFixture.File("pagefile.sys", 100),
        ]);

        builder.AddChildren(users, [
            ExploreFixture.File("a.bin", 300),
            ExploreFixture.File("b.bin", 200),
            ExploreFixture.File("c.bin", 150),
        ]);
        await _explore.ScanAsync(page, ExploreScan.Fast(builder.Build(ExploreChildOrder.BySize)));

        var changes = Watch(page.Listing.Rows);

        page.Descend(users);

        Assert.Equal([NotifyCollectionChangedAction.Reset], changes);
        Assert.Equal(["a.bin", "b.bin", "c.bin"], page.Listing.Rows.Select(row => row.Name));
    });

    /// <summary>
    /// A removal takes its row out of the list, one removal rather than a rebuild. The tree on screen
    /// is what is left, so the folder cannot be opened or picked, and the notes button says one of the
    /// notes is a warning.
    /// </summary>
    [Fact]
    public void ARemovedFolderLeavesTheListAndCannotBeOpenedOrPicked() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(Path.GetPathRoot(_explore.Temp.Path)!);
        var page = _explore.Listed();
        var (tree, folder) = _explore.OnDisk();
        var busy = new List<bool>();

        page.Targeting.ScopeTo(tree.PathOf(tree.RootNode));
        await _explore.ScanAsync(page, ExploreScan.Fast(tree));

        page.Notes.Dismissed = true;
        var changes = Watch(page.Listing.Rows);
        page.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ExploreViewModel.IsBusy))
            {
                busy.Add(page.IsBusy);
            }
        };

        page.Selection.Select([folder]);
        await page.Selection.DeleteCommand.ExecuteAsync(null);

        Assert.Equal([NotifyCollectionChangedAction.Remove], changes);
        Assert.DoesNotContain(page.Listing.Rows, row => row.Node == folder);
        Assert.False(page.Tree!.Holds(folder));
        Assert.Same(tree, page.Tree.Scanned);
        Assert.StartsWith("Moved 'old'", page.Status.Sentence);
        Assert.Equal([true, false], busy);
        Assert.True(page.Notes.ShowsButton);
        Assert.Contains("One of them is a warning", page.Notes.ButtonLabel);

        page.Descend(folder);

        Assert.Equal(tree.RootNode, page.CurrentNode);

        page.Selection.Select([folder]);

        Assert.Empty(page.Selection.Nodes);

        // A rescan is a new tree. What was removed from the last one says nothing about it.
        var (rescan, again) = _explore.OnDisk();
        await _explore.ScanAsync(page, ExploreScan.Fast(rescan));

        Assert.Contains(page.Listing.Rows, row => row.Node == again);
        Assert.Null(page.Selection.StaleNote);
    });

    /// <summary>
    /// After a removal every size on the page leaves out what went, as the map does: the folder it
    /// went from, that folder's share of the one above, and the total. The rows are the same rows,
    /// brought up to date, and the reader stays where they were.
    /// </summary>
    [Fact]
    public void ARemovalTakesWhatWentOutOfEverySize() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(Path.GetPathRoot(_explore.Temp.Path)!);
        var page = _explore.Listed();
        var (tree, folder) = _explore.OnDisk();
        var file = tree.ChildrenOf(folder)[0];

        page.Targeting.ScopeTo(tree.PathOf(tree.RootNode));
        await _explore.ScanAsync(page, ExploreScan.Fast(tree));

        var old = Assert.Single(page.Listing.Rows, row => row.Node == folder);
        var keep = Assert.Single(page.Listing.Rows, row => row.Node != folder);

        Assert.Equal(FreeSpace.Format(10), old.SizeLabel);

        page.Selection.Select([file]);
        await page.Selection.DeleteCommand.ExecuteAsync(null);

        Assert.False(File.Exists(tree.PathOf(file)));
        Assert.Equal(5, page.Tree!.TotalBytes);
        Assert.Equal(tree.RootNode, page.CurrentNode);
        Assert.Equal([keep, old], page.Listing.Rows);
        Assert.Equal(FreeSpace.Format(0), old.SizeLabel);
        Assert.Equal(0, old.Share);
        Assert.Equal(100, keep.Share);
        Assert.StartsWith("1 item(s) have been removed since this scan.", page.Selection.StaleNote);

        // §5.6: what was not picked is still there, and so is the folder it was in.
        Assert.True(Directory.Exists(tree.PathOf(folder)));
        Assert.True(File.Exists(tree.PathOf(keep.Node)));
    });

    /// <summary>
    /// A removal frees space on the volume, and the page reads the volume again rather than drawing
    /// the freed space beside the scan as in use and unaccounted for.
    /// </summary>
    [Fact]
    public void ARemovalReadsTheVolumeAgain() => UiThread.Run(async () =>
    {
        var page = _explore.Page();
        var (tree, folder) = _explore.OnDisk();
        var root = tree.PathOf(tree.RootNode) + Path.DirectorySeparatorChar;

        _explore.Volumes.With(Path.GetPathRoot(_explore.Temp.Path)!).With(root, totalBytes: 1_000, freeBytes: 100);

        page.Targeting.ScopeTo(tree.PathOf(tree.RootNode));
        await _explore.ScanAsync(page, ExploreScan.Fast(tree));

        var scanned = page.Volume;

        Assert.Equal(100, scanned.FreeBytes);

        // What the volume will say once the folder has gone.
        _explore.Volumes.Without(root).With(root, totalBytes: 1_000, freeBytes: 110);

        page.Selection.Select([folder]);
        await page.Selection.DeleteCommand.ExecuteAsync(null);

        Assert.Equal(scanned with { FreeBytes = 110 }, page.Volume);
        Assert.Equal(5, page.Tree!.TotalBytes);

        // Neither the scan's end nor the removal drops the list for the window's thread to read
        // again: that read asks every volume the machine has mounted.
        Assert.Equal(0, _explore.Volumes.InvalidateCount);
    });

    /// <summary>
    /// #301: a removal that took something beside what was picked names the check that failed, by
    /// the folder it failed on and what went, beside the sentence that counts it. The sentence asks
    /// the user to look at the folders, and a count does not say which. The next sentence takes the
    /// list with it, because the folders it named are not what a scan is about.
    /// </summary>
    [Fact]
    public void AFailedCheckAfterARemovalIsNamedBesideTheStatus() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(Path.GetPathRoot(_explore.Temp.Path)!);
        _explore.Bin = new FakeRecycleBin(path =>
        {
            Directory.Delete(path, recursive: true);
            File.Delete(Path.Combine(Path.GetDirectoryName(path)!, "keep.bin"));

            return new RecycleOutcome(Removed: true);
        });

        var page = _explore.Page();
        var (tree, folder) = _explore.OnDisk();
        var root = tree.PathOf(tree.RootNode);

        page.Targeting.ScopeTo(root);
        await _explore.ScanAsync(page, ExploreScan.Fast(tree));

        Assert.False(page.Status.HasChecks);

        page.Selection.Select([folder]);
        await page.Selection.DeleteCommand.ExecuteAsync(null);

        Assert.Contains("did not pass", page.Status.Sentence, StringComparison.Ordinal);
        Assert.True(page.Status.HasChecks);

        var check = Assert.Single(page.Status.Checks);
        Assert.Equal(root, check.Subject);
        Assert.Equal(VerificationOutcome.Failed, check.Outcome);
        Assert.Contains("'keep.bin'", check.Detail, StringComparison.Ordinal);

        var (rescan, _) = _explore.OnDisk();
        await _explore.ScanAsync(page, ExploreScan.Fast(rescan));

        Assert.DoesNotContain("did not pass", page.Status.Sentence, StringComparison.Ordinal);
        Assert.Empty(page.Status.Checks);
        Assert.False(page.Status.HasChecks);
    });

    /// <summary>
    /// A removal whose checks all pass, straight after one whose check failed, empties the list
    /// rather than leaving the earlier removal's folders beside a sentence that passed.
    /// </summary>
    [Fact]
    public void ARemovalThatPassesTakesTheEarlierListAway() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(Path.GetPathRoot(_explore.Temp.Path)!);
        var takeNeighbour = true;
        _explore.Bin = new FakeRecycleBin(path =>
        {
            Directory.Delete(path, recursive: true);

            if (takeNeighbour)
            {
                File.Delete(Path.Combine(Path.GetDirectoryName(path)!, "keep.bin"));
            }

            return new RecycleOutcome(Removed: true);
        });

        var root = _explore.Temp.CreateDirectory("scan");
        _explore.Temp.CreateFile(10, "scan", "first", "a.bin");
        _explore.Temp.CreateFile(10, "scan", "second", "b.bin");
        _explore.Temp.CreateFile(5, "scan", "keep.bin");

        var builder = new ExploreTreeBuilder(root);
        builder.AddChildren(ExploreTreeBuilder.RootNode, [
            ExploreFixture.Folder("first"),
            ExploreFixture.Folder("second"),
            ExploreFixture.File("keep.bin", 5),
        ]);
        var tree = builder.Build(ExploreChildOrder.BySize);
        int Named(string name) => tree.ChildrenOf(tree.RootNode).ToArray().Single(node => Path.GetFileName(tree.PathOf(node)) == name);
        var page = _explore.Page();

        page.Targeting.ScopeTo(root);
        await _explore.ScanAsync(page, ExploreScan.Fast(tree));

        page.Selection.Select([Named("first")]);
        await page.Selection.DeleteCommand.ExecuteAsync(null);

        Assert.True(page.Status.HasChecks);

        takeNeighbour = false;
        page.Selection.Select([Named("second")]);
        await page.Selection.DeleteCommand.ExecuteAsync(null);

        Assert.StartsWith("Moved 'second'", page.Status.Sentence, StringComparison.Ordinal);
        Assert.Empty(page.Status.Checks);
        Assert.False(page.Status.HasChecks);
    });

    /// <summary>
    /// A walked scan's route note reaches the card, and the reader's choice moves it between the panel
    /// and the button, each change said to the card. Which of the two shows is <see cref="ExploreNotes"/>'s.
    /// </summary>
    [Fact]
    public void TheRouteNoteAndTheReadersChoiceReachTheCard() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\");
        var page = _explore.Page();
        var raised = new List<string?>();

        page.Notes.Dismissed = true;

        Assert.False(page.Notes.ShowsButton);

        await _explore.ScanAsync(page, ExploreScan.Walked(Drive(ExploreFixture.Folder("Users")), FallbackReason.NotElevated));

        Assert.True(page.Notes.ShowsButton);
        Assert.False(page.Notes.ShowsPanel);
        Assert.DoesNotContain("warning", page.Notes.ButtonLabel);

        page.Notes.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        page.Notes.Dismissed = false;

        Assert.True(page.Notes.ShowsPanel);
        Assert.False(page.Notes.ShowsButton);
        Assert.Contains(nameof(ExploreNoteCard.ShowsPanel), raised);
        Assert.Contains(nameof(ExploreNoteCard.ShowsButton), raised);
    });

    /// <summary>
    /// Each panel round the picture follows <see cref="ExploreDisplay"/> as each of its facts changes:
    /// a running scan's tree, the finished one, the view, the colouring, the look and the contrast.
    /// Each change is said to the page for every panel it moves, whether or not the step names it,
    /// and the Files search and the kinds of file are started and stopped with them.
    /// </summary>
    [Fact]
    public void ThePanelsFollowTheDisplayAsEachOfItsFactsChanges() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\");
        var page = _explore.Page();
        var builder = new ExploreTreeBuilder(@"C:\");
        var raised = new List<string?>();

        builder.AddChildren(ExploreTreeBuilder.RootNode, [ExploreFixture.Folder("Users")]);
        page.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        page.DrawingOptions.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        // Every value the page hands on, so a value that moves without being said fails the step it
        // moved in, not only one a step names.
        var forwarded = new Dictionary<string, Func<object?>>
        {
            [nameof(ExploreViewModel.ShowsLegend)] = () => page.ShowsLegend,
            [nameof(ExploreViewModel.ShowsFileFilters)] = () => page.ShowsFileFilters,
            [nameof(ExploreViewModel.ShowsGrowth)] = () => page.ShowsGrowth,
            [nameof(ExploreViewModel.ShowsTypes)] = () => page.ShowsTypes,
            [nameof(ExploreViewModel.ShowsShortcutFolders)] = () => page.ShowsShortcutFolders,
            [nameof(ExploreViewModel.ShowsMapControls)] = () => page.ShowsMapControls,
            [nameof(ExploreViewModel.ShowsKept)] = () => page.ShowsKept,
            [nameof(ExploreViewModel.HasNoTree)] = () => page.HasNoTree,
            [nameof(ExploreViewModel.ViewNote)] = () => page.ViewNote,
            [nameof(ExploreViewModel.HasViewNote)] = () => page.HasViewNote,
            [nameof(ExploreViewModel.SelectedScheme)] = () => page.SelectedScheme,
            [nameof(ExploreDrawingOptions.ShowsAppearance)] = () => page.DrawingOptions.ShowsAppearance,
            [nameof(ExploreDrawingOptions.ColouringHint)] = () => page.DrawingOptions.ColouringHint,
        };

        void Changes(Action change, params string[] said)
        {
            var before = forwarded.ToDictionary(value => value.Key, value => value.Value());
            raised.Clear();
            change();
            Assert.All(said, name => Assert.Contains(name, raised));
            Assert.All(
                forwarded.Where(value => !Equals(before[value.Key], value.Value())),
                moved => Assert.Contains(moved.Key, raised));
            Follows(page);
        }

        Follows(page);

        var running = page.ScanCommand.ExecuteAsync(null);

        raised.Clear();
        _explore.Scanner.Current.Report(new ExploreProgress(1, null, 0, builder.Snapshot(ExploreChildOrder.ByName)));
        await Task.Yield();

        Assert.Contains(nameof(ExploreViewModel.ViewNote), raised);
        Assert.Contains(nameof(ExploreViewModel.ShowsMapControls), raised);
        Follows(page);
        Assert.NotNull(page.ViewNote);

        Changes(
            () => page.SelectedView = ExploreView.Sunburst,
            nameof(ExploreViewModel.ViewNote), nameof(ExploreViewModel.ShowsMapControls), nameof(ExploreViewModel.SelectedScheme));

        _explore.Scanner.Current.Finish(ExploreScan.Fast(builder.Build(ExploreChildOrder.BySize)));
        await running;
        Follows(page);

        Changes(() => page.SelectedView = ExploreView.Treemap, nameof(ExploreViewModel.ShowsMapControls));
        Assert.True(page.ShowsMapControls);

        Changes(() => page.SelectedColouring = ExploreColouring.Age, nameof(ExploreViewModel.ShowsLegend));
        Assert.True(page.ShowsLegend);

        Changes(() => page.MapInContrast = true, nameof(ExploreViewModel.ShowsLegend));
        Changes(() => page.MapInContrast = false, nameof(ExploreViewModel.ShowsLegend));
        Changes(
            () => page.SelectedView = ExploreView.Files,
            nameof(ExploreViewModel.ShowsFileFilters), nameof(ExploreViewModel.ShowsLegend),
            nameof(ExploreDrawingOptions.ShowsAppearance), nameof(ExploreDrawingOptions.ColouringHint));
        Assert.False(page.DrawingOptions.ShowsAppearance);
        Changes(() => page.SelectedColouring = ExploreColouring.Growth, nameof(ExploreViewModel.ShowsGrowth));
        Changes(
            () => page.SelectedColouring = ExploreColouring.Type,
            nameof(ExploreViewModel.ShowsGrowth), nameof(ExploreViewModel.ShowsTypes), nameof(ExploreDrawingOptions.ShowsAppearance));
        Assert.True(page.DrawingOptions.ShowsAppearance);
        Changes(
            () => page.Files.ListingIndex = 1,
            nameof(ExploreDrawingOptions.ShowsAppearance), nameof(ExploreDrawingOptions.ColouringHint));
        Assert.False(page.DrawingOptions.ShowsAppearance);
        Changes(
            () => page.Files.ListingIndex = 0,
            nameof(ExploreDrawingOptions.ShowsAppearance), nameof(ExploreDrawingOptions.ColouringHint));
        Changes(
            () => page.Look = MapLook.Default with { Treemap = ExploreScheme.Deep },
            nameof(ExploreViewModel.SelectedScheme), nameof(ExploreViewModel.ShowsLegend));
        Changes(() => page.SelectedView = ExploreView.List, nameof(ExploreViewModel.ShowsFileFilters));
    });

    /// <summary>
    /// A new look, or a change to a picture drawn in other colours, rewrites the legend's bands where
    /// they are rather than clearing it, so the legend is always in the colours the map is drawn in.
    /// </summary>
    [Fact]
    public void ANewSchemeRewritesTheLegendInPlace()
    {
        _explore.Volumes.With(@"C:\");
        var page = _explore.Page();
        page.SelectedView = ExploreView.Treemap;
        page.SelectedColouring = ExploreColouring.Age;
        var changes = Watch(page.Legend);

        page.Look = MapLook.Default with { Treemap = ExploreScheme.Vivid, Icicle = ExploreScheme.Deep };

        Assert.Equal(ExploreScheme.Vivid, page.SelectedScheme);
        AssertBands(AgePalette.Bands(ExploreScheme.Vivid), page.Legend);

        page.SelectedView = ExploreView.Icicle;

        Assert.Equal(ExploreScheme.Deep, page.SelectedScheme);
        AssertBands(AgePalette.Bands(ExploreScheme.Deep), page.Legend);
        Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, changes);

        static void AssertBands(IReadOnlyList<AgeBand> bands, IEnumerable<ExploreLegendBand> legend)
        {
            Assert.Equal(bands.Select(band => band.Label), legend.Select(band => band.Label));
            Assert.Equal(
                bands.Select(band => (band.Colour.Red, band.Colour.Green, band.Colour.Blue)),
                legend.Select(band => (band.Swatch.R, band.Swatch.G, band.Swatch.B)));
            Assert.All(legend, band => Assert.Equal(255, band.Swatch.A));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheUnaccountedNoteIsTheOneForThisProcessAndThisVolume(bool isElevated) => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\", totalBytes: 12_000, freeBytes: 6_000);
        _explore.Hidden.Answer = new HiddenSpace(ShadowStorage.Refused, new ReservedStorage(Statement.Stated, 500));
        var page = _explore.Page(isElevated);
        var tree = Drive(ExploreFixture.File("file", 3_000));

        await _explore.ScanAsync(page, ExploreScan.Fast(tree));
        page.Hover(new ExploreHit(ExploreTile.Unaccounted, 2_500));

        Assert.Equal(MapBlock.Unaccounted.Readout, page.Readout.Name);
        Assert.Equal(ExploreUnaccountedNote.For(isElevated, page.Volume, tree.TotalBytes, ScanStrategy.MasterFileTable), page.Readout.Note);
        Assert.Contains("Reserved storage", page.Readout.Note);
    });

    /// <summary>
    /// The line under the map names the aggregate and the free space as the map's labels and a screen
    /// reader do, with their sizes and nothing more to say of them.
    /// </summary>
    [Fact]
    public void TheLineUnderTheMapNamesABlockAsTheMapDoes() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\", totalBytes: 12_000, freeBytes: 6_000);
        var page = _explore.Page();

        await _explore.ScanAsync(page, ExploreScan.Fast(Drive(ExploreFixture.File("file", 3_000))));

        foreach (var block in (MapBlock[])[MapBlock.Aggregate, MapBlock.FreeSpace])
        {
            page.Hover(new ExploreHit(block.Node, 6_000));

            Assert.Equal(block.Readout, page.Readout.Name);
            Assert.Equal(FreeSpace.Format(6_000), page.Readout.Figures);
            Assert.Equal(string.Empty, page.Readout.Note);
        }
    });

    /// <summary>
    /// Windows' figures are read once, for the volume the finished scan covered, and each block they
    /// draw is described from them.
    /// </summary>
    [Fact]
    public void AWholeVolumeIsDrawnWithWindowsFiguresReadOnceForIt() => UiThread.Run(async () =>
    {
        var shadow = new ShadowStorage(Statement.Stated, 400, 1_000, 2_000);
        _explore.Volumes.With(@"C:\", totalBytes: 12_000, freeBytes: 6_000);
        _explore.Hidden.Answer = new HiddenSpace(shadow, new ReservedStorage(Statement.Stated, 500));
        var page = _explore.Page();

        await _explore.ScanAsync(page, ExploreScan.Fast(Drive(ExploreFixture.File("file", 3_000))));

        Assert.Equal([@"C:\"], _explore.Hidden.Asked);
        Assert.Equal(new VolumeParts(1_000, 500, 1_500, 6_000), page.VolumeBeside.Parts(3_000));

        page.Hover(new ExploreHit(ExploreTile.ShadowCopies, 1_000));

        Assert.Equal(MapBlock.ShadowCopies.Readout, page.Readout.Name);
        Assert.Equal(FreeSpace.Format(1_000), page.Readout.Figures);
        Assert.Equal(HiddenSpaceNote.ShadowCopies(shadow), page.Readout.Note);

        page.Hover(new ExploreHit(ExploreTile.ReservedStorage, 500));

        Assert.Equal(MapBlock.ReservedStorage.Readout, page.Readout.Name);
        Assert.Equal(HiddenSpaceNote.ReservedStorage(), page.Readout.Note);
    });

    /// <summary>
    /// The volume is read beside the scan: Windows is asked about the hidden space before the scan
    /// finishes, and the map is drawn while the list of every mounted volume is still being read. The
    /// scan is kept once that list is in.
    /// </summary>
    [Fact]
    public void AFinishedScanIsDrawnWhileTheListOfVolumesIsStillBeingRead() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\", totalBytes: 12_000, freeBytes: 6_000, volumeName: @"\\?\Volume{5e1d7c42-8a3b-4f6e-b912-3c4d5e6f7a80}\");
        var page = _explore.Page();
        var tree = Drive(ExploreFixture.File("file", 3_000));
        var release = _explore.Volumes.HoldRefreshes();

        var running = page.ScanCommand.ExecuteAsync(null);

        await Eventually.HoldsAsync(() => _explore.Hidden.Asked.Count > 0, "Windows is asked about the hidden space while the scan runs");
        Assert.Equal([@"C:\"], _explore.Hidden.Asked);

        _explore.Scanner.Current.Finish(ExploreScan.Fast(tree));
        await Eventually.HoldsAsync(() => page.Tree is not null, "the finished scan is drawn");

        Assert.Same(tree, page.Tree!.Scanned);
        Assert.Equal(new VolumeSpace(12_000, 6_000), page.Volume);
        Assert.Equal(StatusLine.Empty, page.Status.Line);
        Assert.False(running.IsCompleted, "The list of volumes was meant to be held while the map was drawn.");
        Assert.Empty(_explore.History.Kept(@"\\?\Volume{5e1d7c42-8a3b-4f6e-b912-3c4d5e6f7a80}\"));

        release();
        await running;

        Assert.Single(_explore.History.Kept(@"\\?\Volume{5e1d7c42-8a3b-4f6e-b912-3c4d5e6f7a80}\"));
        Assert.False(page.IsBusy);
    });

    /// <summary>
    /// A scan that walked for a reason elevating cannot fix still offers it where Windows refused a
    /// figure, because the elevated scan would draw that figure.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARefusedFigureKeepsTheElevationOffered(bool refused) => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\", totalBytes: 12_000, freeBytes: 6_000);
        _explore.Hidden.Answer = refused ? new HiddenSpace(ShadowStorage.Refused, default) : HiddenSpace.None;
        var page = _explore.Page();

        await _explore.ScanAsync(
            page, ExploreScan.Walked(Drive(ExploreFixture.File("file", 3_000)), FallbackReason.NotNtfsVolume));

        Assert.Equal(refused, page.Elevation.CanElevate);
    });

    /// <summary>
    /// Where the scan counted System Volume Information, the storage is inside it, and pointing at it
    /// says how much of it Windows states is the storage.
    /// </summary>
    [Fact]
    public void SystemVolumeInformationCountedByTheScanSaysWhatWindowsStatesIsInIt() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\", totalBytes: 12_000, freeBytes: 6_000);
        _explore.Hidden.Answer = new HiddenSpace(new ShadowStorage(Statement.Stated, 400, 1_000, 2_000), default);
        var page = _explore.Page();
        var tree = Drive(ExploreFixture.Folder(VolumeSpace.SystemVolumeInformation), ExploreFixture.File("file", 3_000));

        await _explore.ScanAsync(page, ExploreScan.Fast(tree));
        page.Hover(new ExploreHit(Child(tree, VolumeSpace.SystemVolumeInformation), 0));

        Assert.True(page.Volume.CountedSystemVolumeInformation);
        Assert.EndsWith(
            HiddenSpaceNote.For(tree, Child(tree, VolumeSpace.SystemVolumeInformation), page.Volume),
            page.Readout.Note);
        Assert.Contains(FreeSpace.Format(1_000), page.Readout.Note);
    });

    /// <summary>
    /// #257: pointing at a shape says its space on disk, and its length and why where those differ,
    /// so a large file drawn as nothing is explained where the reader is looking.
    /// </summary>
    [Fact]
    public void PointingAtAShapeSaysItsSpaceOnDiskAndWhyItIsNotItsLength() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\", totalBytes: 12_000, freeBytes: 6_000);
        var page = _explore.Page();
        var tree = Drive(
            new ExploreChild("film.mkv", IsDirectory: false, IsLink: false, Size: 0, Length: 5_000_000, Storage: FileStorage.CloudOnly),
            ExploreFixture.File("file", 3_000));

        await _explore.ScanAsync(page, ExploreScan.Fast(tree));
        page.Hover(new ExploreHit(Child(tree, "film.mkv"), 0));

        Assert.StartsWith(
            $"{FreeSpace.Format(0)} on disk, {FreeSpace.Format(5_000_000)} long, online-only, last written ",
            page.Readout.Figures);

        page.Hover(new ExploreHit(Child(tree, "file"), 3_000));

        Assert.StartsWith($"{FreeSpace.Format(3_000)} on disk, last written ", page.Readout.Figures);
    });

    /// <summary>
    /// The replacement is pointed where this page is pointed now, which is what the Scan button
    /// beside it would use. A relaunch the user declines says so and keeps this page running; one
    /// that starts tells the window to stand down.
    /// </summary>
    [Fact]
    public void ElevatingSendsWhereThePageIsPointed()
    {
        _explore.Volumes.With(@"C:\").With(@"D:\");
        var page = _explore.Page();
        var replaced = 0;

        page.Elevation.ReplacedByElevatedInstance += (_, _) => replaced++;
        page.Targeting.ScopeTo(@"D:\Photos");
        page.Elevation.ElevateAndRescanCommand.Execute(null);

        Assert.Equal([new ExploreRequest(@"D:\", @"D:\Photos")], _explore.Relaunches);
        Assert.StartsWith("Deguffer is still running without administrator rights", page.Status.Sentence);
        Assert.Equal(0, replaced);

        _explore.RelaunchStarts = true;
        page.Elevation.ElevateAndRescanCommand.Execute(null);

        Assert.Equal(1, replaced);
    }

    /// <summary>
    /// What the map tells a screen reader of a shape is the page's own answers: a folder with something
    /// in it opens and a file does not, a refusal is said with the policy's reason, and a tree the page
    /// did not scan is not described at all, because its numbers mean nothing here.
    /// </summary>
    [Fact]
    public void TheMapIsToldWhatThePageKnowsOfTheTreeItScanned() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\");
        _explore.Build = _ => Task.FromResult(_explore.Policy("Kept for a reason.", @"C:\kept"));

        var page = _explore.Page();
        var builder = new ExploreTreeBuilder(@"C:\");
        var kept = builder.AddChildren(ExploreTreeBuilder.RootNode, [ExploreFixture.Folder("kept"), ExploreFixture.File("loose.bin", 100)]);

        builder.AddChildren(kept, [ExploreFixture.File("inside.bin", 50)]);

        var tree = builder.Build(ExploreChildOrder.BySize);

        await _explore.ScanAsync(page, ExploreScan.Fast(tree));

        Assert.Same(tree, page.Tree);
        Assert.Equal(new MapShapeFacts("kept", "Folder", Opens: true, LowerBound: false), page.ShapeFacts(tree, Child(tree, "kept")));
        Assert.Equal(ExploreVerdict.Refuse("Kept for a reason."), page.ShapeRemoval(tree, Child(tree, "kept")));

        var loose = page.ShapeFacts(tree, Child(tree, "loose.bin"));

        Assert.NotNull(loose);
        Assert.Equal("File", loose.Kind);
        Assert.False(loose.Opens);
        Assert.True(page.ShapeRemoval(tree, Child(tree, "loose.bin"))?.IsAllowed);

        var other = Drive(ExploreFixture.Folder("kept"));

        Assert.Null(page.ShapeFacts(other, Child(tree, "kept")));
        Assert.Null(page.ShapeRemoval(other, Child(tree, "kept")));
    });

    /// <summary>
    /// A shape's facts ask the machine nothing. A search of the window names every shape on the map,
    /// and a verdict asks where each item's volume is mounted, so facts that carried one would ask the
    /// machine once a shape. Only what can be done with a shape asks it.
    /// </summary>
    [Fact]
    public void AShapesFactsAskTheMachineNothing() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\");
        _explore.Build = _ => Task.FromResult(_explore.Policy("Kept for a reason.", @"C:\kept"));

        var page = _explore.Page();
        var tree = Drive(ExploreFixture.Folder("kept"), ExploreFixture.File("loose.bin", 100));

        await _explore.ScanAsync(page, ExploreScan.Fast(tree));

        var asked = _explore.Volumes.MountPointQueries.Count;

        Assert.NotNull(page.ShapeFacts(tree, Child(tree, "kept")));
        Assert.NotNull(page.ShapeFacts(tree, Child(tree, "loose.bin")));
        Assert.Equal(asked, _explore.Volumes.MountPointQueries.Count);

        Assert.NotNull(page.ShapeRemoval(tree, Child(tree, "kept")));
        Assert.True(_explore.Volumes.MountPointQueries.Count > asked);
    });

    /// <summary>Each panel round the picture is what <see cref="ExploreDisplay"/> says of the page's facts.</summary>
    private static void Follows(ExploreViewModel page)
    {
        var display = new ExploreDisplay(
            page.Tree, page.SelectedView, page.SelectedColouring, page.Look, page.MapInContrast, page.Files.Listing, page.KeptScan.Tree);

        Assert.Equal(display.ShowsLegend, page.ShowsLegend);
        Assert.Equal(display.ShowsFileFilters, page.ShowsFileFilters);
        Assert.Equal(display.ShowsGrowth, page.ShowsGrowth);
        Assert.Equal(display.ShowsTypes, page.ShowsTypes);
        Assert.Equal(display.ShowsShortcutFolders, page.ShowsShortcutFolders);
        Assert.Equal(display.ShowsShortcutFolders, page.ShortcutFolders.IsActive);
        Assert.Equal(display.ShowsAppearance, page.DrawingOptions.ShowsAppearance);
        Assert.Equal(display.ShowsKept, page.ShowsKept);
        Assert.Equal(display.ShowsEmptyState, page.HasNoTree);
        Assert.Equal(display.Note is not null, page.HasViewNote);
        Assert.Equal(display.ListsRows, page.Listing.IsActive);
        Assert.Equal(display.ColouringHint, page.DrawingOptions.ColouringHint);
        Assert.Equal(display.Zooms, page.ShowsMapControls);
        Assert.Equal(display.Note, page.ViewNote);
        Assert.Equal(display.Scheme, page.SelectedScheme);
        Assert.Equal(display.SearchesFiles, page.Files.IsActive);
        Assert.Equal(display.MeasuresTypes, page.Types.IsActive);
        Assert.Equal(display.Legend.Select(band => band.Label), page.Legend.Select(band => band.Label));
    }

    private static ExploreTree Drive(params ExploreChild[] children)
    {
        var builder = new ExploreTreeBuilder(@"C:\");
        builder.AddChildren(ExploreTreeBuilder.RootNode, children);

        return builder.Build(ExploreChildOrder.BySize);
    }

    private static int Child(ExploreTree tree, string name)
    {
        foreach (var child in tree.ChildrenOf(tree.RootNode))
        {
            if (tree.NameOf(child) == name)
            {
                return child;
            }
        }

        throw new InvalidOperationException($"No child named {name}.");
    }
}
