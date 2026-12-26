using Deguffer.App.Shell;
using Deguffer.App.ViewModels;
using Deguffer.Core.Configuration;
using Deguffer.Core.Execution;
using Deguffer.Core.InstalledApps;
using Deguffer.Core.Safety;
using Deguffer.Core.Viewing;
using Deguffer.Core.Working;
using Deguffer.Testing;

namespace Deguffer.App.Tests;

/// <summary>
/// How the Installed apps page wires Core's decisions (§7.3): rows follow a new reading in place, a
/// removal asks first and reads again after, the backup switch is remembered, and the elevated
/// reopen asks for this page. What is stale and what may be removed is proved in Core.
/// </summary>
public sealed class InstalledAppsViewModelTests : IDisposable
{
    private const string RegExe = @"C:\Windows\System32\reg.exe";

    private string AdministratorFolder => _temp.CreateDirectory("administrator");

    private readonly TempDirectory _temp = new();

    private readonly FakeUninstallRegistry _registry = new();

    private readonly FakeWindowsInstaller _installer = new();

    private readonly FakePathProbe _paths = new();

    /// <summary>A file the probe reports standing, named under the test's tree.</summary>
    private string StandingFile(string folder, string name)
    {
        var path = Path.Combine(_temp.Path, folder, name);
        _paths.File(path);
        return path;
    }

    private readonly FakeProcessRunner _runner = new();

    private readonly ScriptedInstalledAppsPrompt _prompt = new(answer: true);

    private readonly PreferenceService _preferences;

    private readonly List<ElevationRequest> _relaunches = [];

    private readonly RunningActions _running = new();

    private readonly BusyWork _work = new();

    private readonly FakeUninstallLauncher _launcher = new();

    public InstalledAppsViewModelTests() =>
        _preferences = new PreferenceService(new PreferenceStore(new FakeUserEnvironment(_temp.Path)));

    public void Dispose() => _temp.Dispose();

    /// <param name="listBackups">Lists the backups in place of the folder, or null to list the folder.</param>
    private InstalledAppsViewModel Page(bool relaunchStarts = false, Func<CancellationToken, IReadOnlyList<RegistryBackupFile>>? listBackups = null)
    {
        var reader = new InstalledAppsReader(_registry, _installer, _paths, FixedSystemDirectories.Standard, new FakePackageDependencies(), new FakeVolumeInventory(), _ => null);
        var backups = new RegistryBackups(_runner, Path.Combine(_temp.Path, "backups"), RegExe, AdministratorFolder, TimeProvider.System);

        return new InstalledAppsViewModel(
            reader.Read,
            new InstalledAppsActions(
                new EntryRemover(_registry, reader, backups),
                new BackupTools(
                    new BackupRestorer(_registry, backups),
                    new BackupDeleter(backups.Folder, WindowsFileSystem.Default),
                    backups.Folder,
                    listBackups ?? backups.List),
                new ProgramUninstaller(reader, _launcher, new UninstallMeans(@"C:\Windows\System32\msiexec.exe", StartsAsAnotherAccount: false, AsksForRights: true)),
                () => _prompt,
                _preferences,
                isElevated: false,
                _running,
                _work),
            isElevated: false,
            request =>
            {
                _relaunches.Add(request);
                return relaunchStarts;
            },
            _running,
            _work);
    }

    private UninstallKey Stale(string name) => _registry.With(UninstallScope.CurrentUser, name,
        ("DisplayName", name), ("UninstallString", $"\"{Path.Combine(_temp.Path, name, "unins000.exe")}\""));

    private UninstallKey Installed(string name) => _registry.With(UninstallScope.CurrentUser, name,
        ("DisplayName", name), ("UninstallString", $"\"{StandingFile(name, "unins000.exe")}\""));

    /// <summary>
    /// A read abandoned for a newer one is its own work, ended as the newer one is, so the taskbar is
    /// not left busy by the read nobody waits for.
    /// </summary>
    [Fact]
    public void EveryReadEndsItsWorkTheAbandonedOneIncluded() => UiThread.Run(async () =>
    {
        Installed("Tool");
        using var answering = new ManualResetEventSlim();
        _registry.WhileReading = () => answering.Wait(TimeSpan.FromSeconds(30));
        var page = Page();

        var first = page.RefreshAsync();
        var second = page.RefreshAsync();

        Assert.Equal(2, _work.Current.Count);

        answering.Set();
        await Task.WhenAll(first, second);

        Assert.True(_work.IsIdle);
        Assert.Equal(["Tool"], page.InstalledRows.Select(r => r.Name));
    });

    [Fact]
    public void AReadingFillsBothListsAndTheHeadline() => UiThread.Run(async () =>
    {
        Stale("Gone");
        Installed("Tool");
        var page = Page();

        await page.RefreshAsync();

        Assert.Equal(["Gone"], page.StaleRows.Select(r => r.Name));
        Assert.Equal(["Tool"], page.InstalledRows.Select(r => r.Name));
        Assert.StartsWith("1 stale entry and 1 installed program", page.Headline, StringComparison.Ordinal);
    });

    /// <summary>A live list is updated in place, never rebuilt: a row that stays keeps its identity.</summary>
    [Fact]
    public void ARowThatStaysKeepsItsIdentityAcrossReadings() => UiThread.Run(async () =>
    {
        Stale("A");
        var gone = Stale("B");
        var page = Page();
        await page.RefreshAsync();
        var kept = page.StaleRows[0];

        _registry.Remove(gone);
        await page.RefreshAsync();

        Assert.Same(kept, Assert.Single(page.StaleRows));
    });

    /// <summary>
    /// The stale list's empty state comes from Core once a reading has arrived. Before it, and while
    /// a filter typed before the first reading narrows nothing, the list is not said to be empty.
    /// </summary>
    [Fact]
    public void TheStaleEmptyStateFollowsTheReadingAndTheFilter() => UiThread.Run(async () =>
    {
        Stale("Gone");
        Installed("Tool");
        var page = Page();
        var raised = new List<string?>();
        page.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        page.Filter = "tool";

        Assert.False(page.HasNoStaleRows);

        await page.RefreshAsync();

        Assert.True(page.HasNoStaleRows);
        Assert.Equal(EmptyListCause.Filtered, page.StaleEmpty!.Cause);
        Assert.Equal("", page.StaleEmptyGlyph);
        Assert.Contains(nameof(page.HasNoStaleRows), raised);
        Assert.Contains(nameof(page.StaleEmptyGlyph), raised);

        page.Filter = string.Empty;

        Assert.False(page.HasNoStaleRows);
        Assert.Null(page.StaleEmpty);
    });

    /// <summary>
    /// The empty state's button lists what keeps the stale rows back: it clears the filter where the
    /// filter does, and shows the entries Windows hides where they do.
    /// </summary>
    [Fact]
    public void TheEmptyStatesButtonListsWhatItKeepsBack() => UiThread.Run(async () =>
    {
        Stale("Gone");
        _registry.With(UninstallScope.CurrentUser, "Hidden",
            ("DisplayName", "Hidden"), ("SystemComponent", 1), ("UninstallString", $"\"{Path.Combine(_temp.Path, "Hidden", "unins000.exe")}\""));
        Installed("Tool");
        var page = Page();
        await page.RefreshAsync();

        page.Filter = "tool";
        Assert.Equal("Clear the filter", page.StaleEmpty!.Remedy);

        page.ShowWhatTheStaleListKeepsBackCommand.Execute(null);

        Assert.Empty(page.Filter);
        Assert.Equal(["Gone"], page.StaleRows.Select(row => row.Name));

        page.Filter = "hidden";
        Assert.Equal(EmptyListCause.Hidden, page.StaleEmpty!.Cause);
        Assert.Equal("Show hidden entries", page.StaleEmpty.Remedy);

        page.ShowWhatTheStaleListKeepsBackCommand.Execute(null);

        Assert.True(page.ShowHidden);
        Assert.Equal("hidden", page.Filter);
        Assert.Equal(["Hidden"], page.StaleRows.Select(row => row.Name));
    });

    [Fact]
    public void TheFilterNarrowsTheListsWithoutReadingAgain() => UiThread.Run(async () =>
    {
        Installed("Alpha");
        Installed("Beta");
        var page = Page();
        await page.RefreshAsync();
        var reads = _registry.Reads[UninstallScope.CurrentUser];

        page.Filter = "alp";

        Assert.Equal(["Alpha"], page.InstalledRows.Select(r => r.Name));
        Assert.Equal(reads, _registry.Reads[UninstallScope.CurrentUser]);
    });

    [Fact]
    public void ARemovalAsksFirstThenReadsTheListAgain() => UiThread.Run(async () =>
    {
        var gone = Stale("Gone");
        var page = Page();
        await page.RefreshAsync();
        page.Actions.BackUpFirst = false;

        page.Actions.SelectStale([page.StaleRows[0].Entry]);
        await page.Actions.RemoveCommand.ExecuteAsync(null);
        await Eventually.HoldsAsync(() => page.StaleRows.Count == 0, "the removed entry leaving the list");

        Assert.Equal(1, _prompt.Asked);
        Assert.Equal([gone], _registry.Deleted);
        Assert.Equal(Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success, page.Actions.ReportSeverity);
    });

    /// <summary>
    /// Listing reads and parses every backup file the folder has gained, so it runs on the thread
    /// pool, and only its rows reach the UI thread.
    /// </summary>
    [Fact]
    public void TheBackupsAreListedOffTheUiThread() => UiThread.Run(async () =>
    {
        var window = Environment.CurrentManagedThreadId;
        var listedOn = new List<int>();
        var shownOn = new List<int>();
        var backup = Backup("Tool");
        var page = Page(listBackups: _ =>
        {
            listedOn.Add(Environment.CurrentManagedThreadId);
            return [backup];
        });
        page.Actions.Backups.Rows.CollectionChanged += (_, _) => shownOn.Add(Environment.CurrentManagedThreadId);

        await page.Actions.Backups.ShowAsync();

        Assert.NotEqual(window, Assert.Single(listedOn));
        Assert.Equal([window], shownOn);
        Assert.Same(backup, Assert.Single(page.Actions.Backups.Rows).File);
    });

    /// <summary>A listing that finishes after a newer one has shown its rows leaves those rows alone.</summary>
    [Fact]
    public void AListingOvertakenByANewerOneDoesNotReplaceItsRows() => UiThread.Run(async () =>
    {
        var older = Backup("Older");
        var newer = Backup("Newer");
        using var olderStarted = new ManualResetEventSlim();
        using var releaseOlder = new ManualResetEventSlim();
        var newerAsked = false;
        var page = Page(listBackups: _ =>
        {
            if (Volatile.Read(ref newerAsked))
            {
                return [newer];
            }

            olderStarted.Set();
            Assert.True(releaseOlder.Wait(TimeSpan.FromSeconds(10)), "the older listing was never released");
            return [older];
        });

        var first = page.Actions.Backups.ShowAsync();
        Assert.True(olderStarted.Wait(TimeSpan.FromSeconds(10)), "the older listing never started");
        Volatile.Write(ref newerAsked, true);
        await page.Actions.Backups.ShowAsync();
        releaseOlder.Set();
        await first;

        Assert.Same(newer, Assert.Single(page.Actions.Backups.Rows).File);
    });

    /// <summary>A removal can add backups, so the list is read again before the removal is done.</summary>
    [Fact]
    public void ARemovalListsTheBackupsAgain() => UiThread.Run(async () =>
    {
        Stale("Gone");
        IReadOnlyList<RegistryBackupFile> folder = [];
        var page = Page(listBackups: _ => folder);
        await page.RefreshAsync();
        await page.Actions.Backups.ShowAsync();
        var taken = Backup("Gone");
        folder = [taken];

        // The listing stands in for the folder, so no export needs to run for it to change.
        page.Actions.BackUpFirst = false;
        page.Actions.SelectStale([page.StaleRows[0].Entry]);
        await page.Actions.RemoveCommand.ExecuteAsync(null);

        Assert.Same(taken, Assert.Single(page.Actions.Backups.Rows).File);
    });

    private RegistryBackupFile Backup(string name)
    {
        var key = new UninstallKey(UninstallScope.CurrentUser, name);
        return new RegistryBackupFile(Path.Combine(_temp.Path, "backups", $"{name}.reg"), key.PhysicalPath, name, DateTimeOffset.UnixEpoch, IsConfined: true);
    }

    /// <summary>Write a backup of <paramref name="name"/>'s entry into the folder the page lists, as reg.exe would.</summary>
    private string WriteBackup(string name)
    {
        var key = new UninstallKey(UninstallScope.CurrentUser, name);
        var file = Path.Combine(_temp.CreateDirectory("backups"), $"{name}.reg");
        File.WriteAllLines(file, ["Windows Registry Editor Version 5.00", "", $"[{key.PhysicalPath}]", $"\"DisplayName\"=\"{name}\""], System.Text.Encoding.Unicode);
        return file;
    }

    /// <summary>
    /// The selected backups are deleted once the user confirms a question that names each file, the
    /// one left unselected stays, and the list is read again so the deleted one leaves it.
    /// </summary>
    [Fact]
    public void ConfirmedBackupsAreDeletedAndLeaveTheList() => UiThread.Run(async () =>
    {
        var gone = WriteBackup("Gone");
        var kept = WriteBackup("Kept");
        var page = Page();
        await page.Actions.Backups.ShowAsync();

        page.Actions.Backups.Select([.. page.Actions.Backups.Rows.Where(row => row.Title == "Gone")]);
        await page.Actions.Backups.DeleteCommand.ExecuteAsync(null);

        var asked = Assert.Single(_prompt.Prompts);
        Assert.Equal("Delete the backup of 'Gone' for good?", asked.Title);
        Assert.Equal([gone], asked.Items);
        Assert.False(File.Exists(gone));
        Assert.True(File.Exists(kept));
        Assert.Equal(["Kept"], page.Actions.Backups.Rows.Select(row => row.Title));
        Assert.StartsWith("Deleted 1 backup.", page.Actions.Report, StringComparison.Ordinal);
        Assert.Equal(Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success, page.Actions.ReportSeverity);
        Assert.True(_running.MayEndProcess);
    });

    [Fact]
    public void DecliningDeletesNoBackup() => UiThread.Run(async () =>
    {
        var file = WriteBackup("Tool");
        var page = Page();
        await page.Actions.Backups.ShowAsync();
        _prompt.Answer = false;

        page.Actions.Backups.Select([.. page.Actions.Backups.Rows]);
        await page.Actions.Backups.DeleteCommand.ExecuteAsync(null);

        Assert.True(File.Exists(file));
        Assert.Single(page.Actions.Backups.Rows);
        Assert.Equal("Nothing was deleted.", page.Actions.Report);
    });

    /// <summary>
    /// Several backups can be selected, which Delete takes and Restore does not: the note says Restore
    /// takes one, and pressing it imports nothing.
    /// </summary>
    [Fact]
    public void SeveralSelectedBackupsCanBeDeletedButNotRestored() => UiThread.Run(async () =>
    {
        WriteBackup("One");
        WriteBackup("Two");
        var page = Page();
        await page.Actions.Backups.ShowAsync();

        page.Actions.Backups.Select([.. page.Actions.Backups.Rows]);

        Assert.True(page.Actions.Backups.DeleteCommand.CanExecute(null));
        Assert.Contains("one backup at a time", page.Actions.Backups.RestoreNote, StringComparison.Ordinal);

        await page.Actions.Backups.RestoreCommand.ExecuteAsync(null);

        Assert.Empty(_prompt.Prompts);
        Assert.Empty(_runner.Invocations);

        page.Actions.Backups.Select([]);

        Assert.False(page.Actions.Backups.DeleteCommand.CanExecute(null));
        Assert.Empty(page.Actions.Backups.RestoreNote);
    });

    [Fact]
    public void DecliningRemovesNothing() => UiThread.Run(async () =>
    {
        Stale("Gone");
        var page = Page();
        await page.RefreshAsync();
        _prompt.Answer = false;

        page.Actions.SelectStale([page.StaleRows[0].Entry]);
        await page.Actions.RemoveCommand.ExecuteAsync(null);

        Assert.Empty(_registry.Deleted);
        Assert.Equal("Nothing was removed.", page.Actions.Report);
    });

    [Fact]
    public void ARestoredBackupSaysItsEntryIsBack() => UiThread.Run(async () =>
    {
        var key = new UninstallKey(UninstallScope.CurrentUser, "Tool");
        _runner.Replying(RegExe, _ =>
        {
            _registry.With(UninstallScope.CurrentUser, "Tool", ("DisplayName", "Tool"));
            return null;
        });
        var file = Path.Combine(_temp.CreateDirectory("backups"), "tool.reg");
        File.WriteAllLines(file, ["Windows Registry Editor Version 5.00", "", $"[{key.PhysicalPath}]", "\"DisplayName\"=\"Tool\""], System.Text.Encoding.Unicode);
        var page = Page();
        page.Actions.Backups.Select([BackupRow.For(new RegistryBackupFile(file, key.PhysicalPath, "Tool", DateTimeOffset.UnixEpoch, IsConfined: true))]);

        await page.Actions.Backups.RestoreCommand.ExecuteAsync(null);

        Assert.Equal("Restored. The entry is back in the list.", page.Actions.Report);
        Assert.Contains("already in the list", page.Actions.Backups.RestoreNote, StringComparison.Ordinal);
    });

    [Fact]
    public void TheBackupSwitchIsRemembered()
    {
        var page = Page();

        page.Actions.BackUpFirst = false;

        Assert.False(_preferences.Current.BackUpInstalledAppEntries);
        Assert.False(new PreferenceStore(new FakeUserEnvironment(_temp.Path)).Load().BackUpInstalledAppEntries);
    }

    [Fact]
    public void AMachineWideSelectionSaysWhyItWillBeLeft() => UiThread.Run(async () =>
    {
        _registry.With(UninstallScope.Machine64, "Gone", ("DisplayName", "Gone"),
            ("UninstallString", $"\"{Path.Combine(_temp.Path, "Gone", "unins000.exe")}\""));
        var page = Page();
        await page.RefreshAsync();

        page.Actions.SelectStale([page.StaleRows[0].Entry]);

        Assert.Contains("administrator", page.Actions.RemovalNote, StringComparison.Ordinal);
    });

    [Fact]
    public void RowsWearTheMarksCoreGivesThem() => UiThread.Run(async () =>
    {
        _registry.With(UninstallScope.Machine64, "Gone", ("DisplayName", "Gone"),
            ("UninstallString", $"\"{Path.Combine(_temp.Path, "Gone", "unins000.exe")}\""));
        _registry.With(UninstallScope.CurrentUser, "Tool", ("DisplayName", "Tool"), ("EstimatedSize", 2048),
            ("UninstallString", $"\"{StandingFile("Tool", "unins000.exe")}\""));
        var page = Page();

        await page.RefreshAsync();

        var stale = Assert.Single(page.StaleRows);
        Assert.True(stale.HasShield);
        Assert.Equal("Gone", stale.Standing);
        Assert.False(stale.HasSize);

        var installed = Assert.Single(page.InstalledRows);
        Assert.False(installed.HasShield);
        Assert.Equal("2.0 MB", installed.Size);
        Assert.Contains(installed.Reason, installed.Description, StringComparison.Ordinal);
    });

    [Fact]
    public void CheckedProgramsAreUninstalledInTurnThenTheListIsReadAgain() => UiThread.Run(async () =>
    {
        var a = Installed("A");
        var b = Installed("B");
        _launcher.WhileRunning = launch => _registry.Remove(launch.FileName.Contains($"{Path.DirectorySeparatorChar}A{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ? a : b);
        var page = Page();
        await page.RefreshAsync();

        page.Actions.SelectInstalled([.. page.InstalledRows.Select(r => r.Entry)]);
        await page.Actions.UninstallCommand.ExecuteAsync(null);
        await Eventually.HoldsAsync(() => page.InstalledRows.Count == 0, "the uninstalled programs leaving the list");

        Assert.Equal(["Uninstall 2 programs?", "Uninstall 'B' next?"], _prompt.Prompts.Select(p => p.Title));
        Assert.Equal(2, _launcher.Started.Count);
        Assert.Equal(Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success, page.Actions.ReportSeverity);
        Assert.False(page.Actions.IsWatching);
    });

    [Fact]
    public void DecliningTheUninstallRunsNothing() => UiThread.Run(async () =>
    {
        Installed("A");
        var page = Page();
        await page.RefreshAsync();
        _prompt.Answer = false;

        page.Actions.SelectInstalled([page.InstalledRows[0].Entry]);
        await page.Actions.UninstallCommand.ExecuteAsync(null);

        Assert.Empty(_launcher.Started);
        Assert.Equal("Nothing was run.", page.Actions.Report);
    });

    [Fact]
    public void CancelStopsWatchingAndStartsNoMore() => UiThread.Run(async () =>
    {
        Installed("A");
        Installed("B");
        var page = Page();
        await page.RefreshAsync();
        _launcher.RunsUntilCancelled = true;
        var window = SynchronizationContext.Current!;
        _launcher.WhileRunning = _ => UiThread.RunOn(window, () => page.Actions.StopWatchingCommand.Execute(null));

        page.Actions.SelectInstalled([.. page.InstalledRows.Select(r => r.Entry)]);
        await page.Actions.UninstallCommand.ExecuteAsync(null);

        Assert.Single(_launcher.Started);
        Assert.Contains("It may still be running.", page.Actions.Report, StringComparison.Ordinal);
        Assert.Contains("'B' was not started", page.Actions.Report, StringComparison.Ordinal);
        Assert.Equal(Microsoft.UI.Xaml.Controls.InfoBarSeverity.Informational, page.Actions.ReportSeverity);
    });

    [Fact]
    public void ElevatingAsksToReopenOnThisPage()
    {
        var page = Page(relaunchStarts: false);
        var replaced = 0;
        page.ReplacedByElevatedInstance += (_, _) => replaced++;

        page.ElevateCommand.Execute(null);

        Assert.IsType<InstalledAppsRequest>(Assert.Single(_relaunches));
        Assert.Equal(0, replaced);
    }

    [Fact]
    public void AnElevatedReplacementThatStartedClosesThisOne()
    {
        var page = Page(relaunchStarts: true);
        var replaced = 0;
        page.ReplacedByElevatedInstance += (_, _) => replaced++;

        page.ElevateCommand.Execute(null);

        Assert.Equal(1, replaced);
    }

    /// <summary>
    /// Elevating ends this process, and a clean still running on the Storage page would end with
    /// it, unverified and unreported. The button waits for it, and comes back when it ends.
    /// </summary>
    [Fact]
    public void ElevatingWaitsForAnActionRunningOnAnotherPage()
    {
        var page = Page();
        var raised = 0;
        page.ElevateCommand.CanExecuteChanged += (_, _) => raised++;

        var clean = _running.Begin(RunningAction.StorageClean);

        Assert.False(page.ElevateCommand.CanExecute(null));

        clean.Dispose();

        Assert.True(page.ElevateCommand.CanExecute(null));
        Assert.Equal(2, raised);
    }

    /// <summary>
    /// Each action on this page is recorded as running until its report is up, so neither the
    /// window nor an Elevate button ends the process under it.
    /// </summary>
    [Fact]
    public void ARemovalIsRecordedAsRunningUntilItHasReported() => UiThread.Run(async () =>
    {
        Stale("Gone");
        var page = Page();
        await page.RefreshAsync();
        page.Actions.BackUpFirst = false;
        page.Actions.SelectStale([page.StaleRows[0].Entry]);
        var seen = new List<IReadOnlyList<RunningAction>>();
        _running.Changed += (_, _) => seen.Add(_running.Current);
        var mayEndAsReported = new List<bool>();
        page.Actions.PropertyChanged += (_, changed) =>
        {
            if (changed.PropertyName == nameof(page.Actions.Report))
            {
                mayEndAsReported.Add(_running.MayEndProcess);
            }
        };

        await page.Actions.RemoveCommand.ExecuteAsync(null);

        Assert.Equal([[RunningAction.EntryRemoval], []], seen);
        Assert.Equal([false], mayEndAsReported);
        Assert.Equal(Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success, page.Actions.ReportSeverity);
    });

    [Fact]
    public void AnUninstallIsRecordedAsRunningWhileItsUninstallerRuns() => UiThread.Run(async () =>
    {
        var a = Installed("A");
        IReadOnlyList<RunningAction> whileRunning = [];
        _launcher.WhileRunning = _ =>
        {
            whileRunning = _running.Current;
            _registry.Remove(a);
        };
        var page = Page();
        await page.RefreshAsync();
        page.Actions.SelectInstalled([.. page.InstalledRows.Select(r => r.Entry)]);

        await page.Actions.UninstallCommand.ExecuteAsync(null);

        Assert.Equal([RunningAction.Uninstall], whileRunning);
        Assert.True(_running.MayEndProcess);
    });

    [Fact]
    public void ARestoreIsRecordedAsRunningUntilItHasReported() => UiThread.Run(async () =>
    {
        var key = new UninstallKey(UninstallScope.CurrentUser, "Tool");
        IReadOnlyList<RunningAction> whileRestoring = [];
        _runner.Replying(RegExe, _ =>
        {
            whileRestoring = _running.Current;
            _registry.With(UninstallScope.CurrentUser, "Tool", ("DisplayName", "Tool"));
            return null;
        });
        var file = Path.Combine(_temp.CreateDirectory("backups"), "tool.reg");
        File.WriteAllLines(file, ["Windows Registry Editor Version 5.00", "", $"[{key.PhysicalPath}]", "\"DisplayName\"=\"Tool\""], System.Text.Encoding.Unicode);
        var page = Page();
        page.Actions.Backups.Select([BackupRow.For(new RegistryBackupFile(file, key.PhysicalPath, "Tool", DateTimeOffset.UnixEpoch, IsConfined: true))]);

        await page.Actions.Backups.RestoreCommand.ExecuteAsync(null);

        Assert.Equal([RunningAction.BackupRestore], whileRestoring);
        Assert.True(_running.MayEndProcess);
        Assert.Equal("Restored. The entry is back in the list.", page.Actions.Report);
    });

    /// <summary>A removal is work under way until it has reported, and one that passed fails nothing.</summary>
    [Fact]
    public void ARemovalIsUnderWayUntilItHasReported() => UiThread.Run(async () =>
    {
        Stale("Gone");
        var page = Page();
        await page.RefreshAsync();
        page.Actions.BackUpFirst = false;
        page.Actions.SelectStale([page.StaleRows[0].Entry]);
        var underWay = false;
        _registry.AfterDelete = _ => underWay = !_work.IsIdle;
        var failures = 0;
        _work.Failed += (_, _) => failures++;

        await page.Actions.RemoveCommand.ExecuteAsync(null);

        Assert.True(underWay);
        Assert.Equal(0, failures);
        await Eventually.HoldsAsync(() => _work.IsIdle, "the list read after the removal ending");
    });

    /// <summary>§5.6: an entry beside the removed one went missing, which the taskbar shows as a failure.</summary>
    [Fact]
    public void ARemovalWhoseCheckFailsSaysItFailed() => UiThread.Run(async () =>
    {
        Stale("Gone");
        var neighbour = Stale("Neighbour");
        var page = Page();
        await page.RefreshAsync();
        page.Actions.BackUpFirst = false;
        page.Actions.SelectStale([page.StaleRows.Single(row => row.Name == "Gone").Entry]);
        _registry.AfterDelete = _ => _registry.Remove(neighbour);
        var failures = 0;
        _work.Failed += (_, _) => failures++;

        await page.Actions.RemoveCommand.ExecuteAsync(null);

        Assert.Equal(Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error, page.Actions.ReportSeverity);
        Assert.Equal(1, failures);
    });

    /// <summary>A queue of two says how far it has got, as the share of its uninstallers already finished.</summary>
    [Fact]
    public void AnUninstallQueueSaysHowFarItHasGot() => UiThread.Run(async () =>
    {
        var a = Installed("A");
        var b = Installed("B");
        var seen = new List<double?>();
        var window = SynchronizationContext.Current!;
        _launcher.WhileRunning = launch =>
        {
            UiThread.RunOn(window, () => seen.Add(Assert.Single(_work.Current).Fraction));
            _registry.Remove(launch.FileName.Contains($"{Path.DirectorySeparatorChar}A{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ? a : b);
        };
        var page = Page();
        await page.RefreshAsync();
        page.Actions.SelectInstalled([.. page.InstalledRows.Select(r => r.Entry)]);

        await page.Actions.UninstallCommand.ExecuteAsync(null);

        Assert.Equal([0, 0.5], seen);
        await Eventually.HoldsAsync(() => _work.IsIdle, "the list read after the uninstalls ending");
    });

    [Fact]
    public void ARestoreThatFailsSaysItFailed() => UiThread.Run(async () =>
    {
        var key = new UninstallKey(UninstallScope.CurrentUser, "Tool");
        _runner.Replying(RegExe, _ => new CommandOutcome(1, string.Empty, "ERROR: Access is denied."));
        var file = Path.Combine(_temp.CreateDirectory("backups"), "tool.reg");
        File.WriteAllLines(file, ["Windows Registry Editor Version 5.00", "", $"[{key.PhysicalPath}]", "\"DisplayName\"=\"Tool\""], System.Text.Encoding.Unicode);
        var page = Page();
        page.Actions.Backups.Select([BackupRow.For(new RegistryBackupFile(file, key.PhysicalPath, "Tool", DateTimeOffset.UnixEpoch, IsConfined: true))]);
        var failures = 0;
        _work.Failed += (_, _) => failures++;

        await page.Actions.Backups.RestoreCommand.ExecuteAsync(null);

        Assert.Equal(Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error, page.Actions.ReportSeverity);
        Assert.Equal(1, failures);
        await Eventually.HoldsAsync(() => _work.IsIdle, "the list read after the restore ending");
    });
}
