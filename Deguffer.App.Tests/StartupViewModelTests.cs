using System.Collections.Specialized;
using Deguffer.App.Shell;
using Deguffer.App.ViewModels;
using Deguffer.Core.Execution;
using Deguffer.Core.Memory;
using Deguffer.Core.Safety;
using Deguffer.Core.Startup;
using Deguffer.Core.Working;
using Deguffer.Testing;
using Microsoft.UI.Xaml.Controls;

namespace Deguffer.App.Tests;

/// <summary>
/// How the Startup page wires Core's decisions (§7.5): rows follow a reading in place with what each
/// program holds, nothing is picked for the user, a change goes through the switcher and reads again
/// after, a refusal is a sentence, and a link from Memory picks its entry. What may change and what a
/// change writes is proved in Core.
/// </summary>
public sealed class StartupViewModelTests : IDisposable
{
    private const string Tool = @"C:\Program Files\Tool\tool.exe";

    /// <summary>The state Task Manager writes to disable an entry (§7.5).</summary>
    private const uint DisabledState = 3;

    /// <summary>Segoe Fluent Icons' Accept and Blocked, by code point.</summary>
    private const string AcceptGlyph = "\uE8FB";
    private const string BlockedGlyph = "\uE733";

    private readonly TempDirectory _temp = new();
    private readonly FakeStartupRegistry _registry = new();
    private readonly FakeProgramFiles _programs = new FakeProgramFiles().With(Tool, description: "Tool Tray", company: "Contoso");
    private readonly RunningActions _running = new();
    private readonly BusyWork _work = new();
    private readonly List<ElevationRequest> _relaunches = [];
    private readonly List<string> _handed = [];
    private readonly FakeUserEnvironment _user;
    private readonly FakeSystemDirectories _system;
    private ProcessMemoryTable _processes = new([], ProcessFigures.Checked, Complete: true);
    private int _switches;

    /// <summary>Run on the reading thread before each reading, for a test that holds one open.</summary>
    private Action? _whileReading;

    public StartupViewModelTests()
    {
        _user = new FakeUserEnvironment(_temp.CreateDirectory("user"));
        _system = new FakeSystemDirectories(_temp.CreateDirectory("system"));
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void AReadingFillsTheRowsWithWhatEachProgramHoldsAndPicksNothing() => UiThread.Run(async () =>
    {
        _registry.WithRun(StartupSource.UserRun, "ToolTray", Tool);
        _processes = new ProcessMemoryTable(
            [new ProcessMemory(10, 4, "tool.exe", 1, 3L << 20, 3L << 20, 1)], ProcessFigures.Checked, Complete: true);
        var page = Page();

        await page.RefreshAsync();

        var row = Assert.Single(page.Rows);
        Assert.Equal("Tool Tray", row.Title);
        Assert.Equal("ToolTray · Contoso · Registry, this user", row.Detail);
        Assert.Equal("Enabled", row.State);
        Assert.Equal("3.0 MB", row.Memory);
        Assert.True(row.HasMemory);
        Assert.False(row.IsNotRunning);
        Assert.StartsWith("1 entry: 1 is enabled and 0 are disabled.", page.Headline, StringComparison.Ordinal);

        // §7.5: nothing is picked for the user, and the note says where the change comes from.
        Assert.Null(page.SelectedRow);
        Assert.Equal("Select an entry to disable or enable it.", page.Note);
        Assert.False(page.ChangeCommand.CanExecute(null));
    });

    /// <summary>A live list is updated in place, never rebuilt: the picked row stays picked across the reading a change ends with.</summary>
    [Fact]
    public void AChangeGoesThroughTheSwitcherAndTheRowFollowsInPlace() => UiThread.Run(async () =>
    {
        _registry.WithRun(StartupSource.UserRun, "ToolTray", Tool);
        var page = Page();
        await page.RefreshAsync();
        var row = page.Rows[0];
        page.SelectedRow = row;

        Assert.Equal("Disable", page.ChangeLabel);

        await page.ChangeCommand.ExecuteAsync(null);

        Assert.Equal(1, _switches);
        Assert.Equal(InfoBarSeverity.Success, page.ReportSeverity);
        Assert.True(page.HasReportChecks);
        Assert.Contains(page.ReportChecks, c => c.Outcome is VerificationOutcome.Sent);
        Assert.Same(row, Assert.Single(page.Rows));
        Assert.Equal("Disabled", row.State);
        Assert.Equal("Enable", page.ChangeLabel);
        Assert.StartsWith("Enable records", page.Note, StringComparison.Ordinal);
        Assert.True(_work.IsIdle);
        Assert.True(_running.MayEndProcess);
    });

    /// <summary>A refusal is a sentence, never a disabled button, and nothing reaches the switcher.</summary>
    [Fact]
    public void ARefusedChangeSaysWhyAndChangesNothing() => UiThread.Run(async () =>
    {
        _registry.WithRun(StartupSource.MachineRun, "ToolTray", Tool);
        var page = Page();
        await page.RefreshAsync();
        page.SelectedRow = page.Rows[0];

        Assert.True(page.ChangeCommand.CanExecute(null));
        Assert.Contains("administrator", page.Note, StringComparison.Ordinal);
        Assert.True(page.Rows[0].HasShield);

        await page.ChangeCommand.ExecuteAsync(null);

        Assert.Equal(0, _switches);
        Assert.Empty(_registry.Writes);
        Assert.Equal(InfoBarSeverity.Informational, page.ReportSeverity);
    });

    /// <summary>
    /// The chosen order places the rows of every reading, and a new order moves the rows already
    /// listed in place, so the picked row stays picked. A live list is updated in place, never rebuilt.
    /// </summary>
    [Fact]
    public void TheChosenOrderPlacesTheRowsAndMovesThemInPlace() => UiThread.Run(async () =>
    {
        // Programs nothing describes, so each row's title is its entry's name.
        _registry
            .WithRun(StartupSource.UserRun, "Alpha", @"C:\Program Files\Alpha\alpha.exe")
            .WithRun(StartupSource.UserRun, "Bravo", @"C:\Program Files\Bravo\bravo.exe")
            .WithRun(StartupSource.UserRun, "Charlie", @"C:\Program Files\Charlie\charlie.exe")
            .WithApproval(StartupSource.UserRun, "Alpha", DisabledState)
            .WithApproval(StartupSource.UserRun, "Charlie", DisabledState);
        var page = Page();
        page.Order = StartupOrder.State;
        page.Direction = StartupOrderDirection.Descending;

        await page.RefreshAsync();

        Assert.Equal(["Alpha", "Charlie", "Bravo"], page.Rows.Select(r => r.Key.Name));

        var bravo = page.Rows[2];
        page.SelectedRow = bravo;

        // Counted by what the list was told: a list cleared and refilled ends up holding the same rows.
        var changes = new List<NotifyCollectionChangedAction>();
        page.Rows.CollectionChanged += (_, e) => changes.Add(e.Action);

        page.Order = StartupOrder.Name;

        Assert.Equal(["Charlie", "Bravo", "Alpha"], page.Rows.Select(r => r.Key.Name));
        Assert.Same(bravo, page.Rows[1]);
        Assert.Same(bravo, page.SelectedRow);

        page.Direction = StartupOrderDirection.Ascending;

        Assert.Equal(["Alpha", "Bravo", "Charlie"], page.Rows.Select(r => r.Key.Name));
        Assert.Same(bravo, page.SelectedRow);
        Assert.NotEmpty(changes);
        Assert.All(changes, action => Assert.Equal(NotifyCollectionChangedAction.Move, action));
    });

    /// <summary>The change button's word and icon name the same change.</summary>
    [Fact]
    public void TheChangeButtonsIconFollowsItsWord() => UiThread.Run(async () =>
    {
        _registry
            .WithRun(StartupSource.UserRun, "Alpha", @"C:\Program Files\Alpha\alpha.exe")
            .WithRun(StartupSource.UserRun, "Bravo", @"C:\Program Files\Bravo\bravo.exe")
            .WithApproval(StartupSource.UserRun, "Bravo", DisabledState);
        var page = Page();
        await page.RefreshAsync();

        page.SelectedRow = page.Rows[0];
        Assert.Equal("Disable", page.ChangeLabel);
        Assert.Equal(BlockedGlyph, page.ChangeGlyph);

        page.SelectedRow = page.Rows[1];
        Assert.Equal("Enable", page.ChangeLabel);
        Assert.Equal(AcceptGlyph, page.ChangeGlyph);
    });

    [Fact]
    public void ALinkFromMemoryPicksItsEntryOnceAReadingHoldsIt() => UiThread.Run(async () =>
    {
        _registry.WithRun(StartupSource.UserRun, "ToolTray", Tool).WithRun(StartupSource.UserRun, "Other", Tool);
        using var answering = new ManualResetEventSlim();
        _whileReading = () => answering.Wait(TimeSpan.FromSeconds(30));
        var page = Page();

        page.Reveal(new StartupKey(StartupSource.UserRun, "Other"));
        Assert.Null(page.SelectedRow);

        answering.Set();
        await page.RefreshAsync();

        Assert.Equal("Other", page.SelectedRow?.Key.Name);
    });

    /// <summary>
    /// A link that has not landed must never move a pick the user made by hand afterwards (§7.5), even
    /// when a later reading holds the entry it named.
    /// </summary>
    [Fact]
    public void APickByHandEndsALinksWait() => UiThread.Run(async () =>
    {
        _registry.WithRun(StartupSource.UserRun, "ToolTray", Tool);
        var page = Page();
        await page.RefreshAsync();

        page.Reveal(new StartupKey(StartupSource.UserRun, "Later"));
        await Eventually.HoldsAsync(() => !page.IsReading, "the read the link asked for");
        page.SelectedRow = page.Rows[0];
        _registry.WithRun(StartupSource.UserRun, "Later", Tool);

        await page.RefreshAsync();

        Assert.Equal("ToolTray", page.SelectedRow?.Key.Name);
    });

    /// <summary>A link from a newer reading than the page's reads the list again, so an entry added since is found.</summary>
    [Fact]
    public void ALinkToAnEntryTheListLacksReadsTheListAgain() => UiThread.Run(async () =>
    {
        _registry.WithRun(StartupSource.UserRun, "ToolTray", Tool);
        var page = Page();
        await page.RefreshAsync();
        _registry.WithRun(StartupSource.UserRun, "Later", Tool);

        page.Reveal(new StartupKey(StartupSource.UserRun, "Later"));
        await Eventually.HoldsAsync(() => page.SelectedRow is not null, "the entry picked");

        Assert.Equal("Later", page.SelectedRow!.Key.Name);
    });

    [Fact]
    public void ALinkToAnEntryAlreadyListedPicksItAtOnce() => UiThread.Run(async () =>
    {
        _registry.WithRun(StartupSource.UserRun, "ToolTray", Tool);
        var page = Page();
        await page.RefreshAsync();

        page.Reveal(new StartupKey(StartupSource.UserRun, "TOOLTRAY"));

        Assert.Same(page.Rows[0], page.SelectedRow);
    });

    /// <summary>
    /// The row menu acts on the row the user picked and on no other, finds a Startup folder item where
    /// the page's own folder reader says the folder is, and puts a refusal on the page's report.
    /// </summary>
    [Fact]
    public void TheRowMenuFollowsThePickAndReportsOnThePage() => UiThread.Run(async () =>
    {
        var folder = Directory.CreateDirectory(_user.StartupFolder!).FullName;
        File.WriteAllText(Path.Combine(folder, "Notes.cmd"), "@echo off");
        _registry.WithRun(StartupSource.UserRun, "Gone", @"C:\Program Files\Gone\gone.exe");
        _programs.With(@"C:\Program Files\Gone\gone.exe", presence: PathPresence.Absent);
        var page = Page();
        page.Order = StartupOrder.Source;
        await page.RefreshAsync();
        var (gone, notes) = (page.Rows[0], page.Rows[1]);

        Assert.Null(page.Menu.Row);

        page.SelectedRow = notes;
        Assert.Same(notes, page.Menu.Row);
        Assert.True(page.Menu.HasItem);
        page.Menu.RevealItemCommand.Execute(null);
        Assert.Equal([Path.Combine(folder, "Notes.cmd")], _handed);

        page.SelectedRow = gone;
        page.Menu.RevealProgramCommand.Execute(null);

        Assert.Single(_handed);
        Assert.True(page.HasReport);
        Assert.Equal(@"Windows says C:\Program Files\Gone\gone.exe is not there, so there is no file to show.", page.Report);
        Assert.Equal(InfoBarSeverity.Informational, page.ReportSeverity);
    });

    /// <summary>
    /// The offer follows each reading (§7.5): nothing before the first, none for a list of this
    /// account's own entries, and the offer once a machine-wide entry is listed.
    /// </summary>
    [Fact]
    public void TheOfferToReopenElevatedFollowsTheReading() => UiThread.Run(async () =>
    {
        _registry.WithRun(StartupSource.UserRun, "ToolTray", Tool);
        var page = Page();

        Assert.False(page.CanElevate);

        await page.RefreshAsync();

        Assert.False(page.CanElevate);
        Assert.False(page.ElevateCommand.CanExecute(null));

        _registry.WithRun(StartupSource.MachineRun, "Shared", Tool);
        await page.RefreshAsync();

        Assert.True(page.CanElevate);
        Assert.True(page.ElevateCommand.CanExecute(null));
    });

    [Fact]
    public void ReopeningElevatedAsksForThisPage() => UiThread.Run(async () =>
    {
        _registry.WithRun(StartupSource.MachineRun, "ToolTray", Tool);
        var page = Page();
        await page.RefreshAsync();

        page.ElevateCommand.Execute(null);

        Assert.Equal([ElevationRequest.Startup], _relaunches);
    });

    private StartupViewModel Page()
    {
        var folders = new StartupFolderReader(_user, _system);
        var reader = new StartupReader(_registry, folders, new FakeShortcutReader(), _programs, FakePackagedStartupTasks.None);
        var switcher = new StartupSwitcher(_registry, folders, new ManualTimeProvider());

        return new StartupViewModel(
            ct =>
            {
                _whileReading?.Invoke();
                return StartupView.Read(reader, new TableSource(_processes), new Images(Tool), ct);
            },
            entry =>
            {
                _switches++;
                return switcher.Switch(entry, isElevated: false);
            },
            isElevated: false,
            request =>
            {
                _relaunches.Add(request);
                return false;
            },
            () => Task.FromResult(true),
            _running,
            _work,
            folders.FolderOf,
            new ShellHandoff(
                path => Task.FromResult(Hand(path)),
                path => Task.FromResult(Hand(path)),
                (text, _) => Task.FromResult(Hand(text))));
    }

    private string? Hand(string value)
    {
        _handed.Add(value);
        return null;
    }

    /// <summary>A process table a test wrote, with the rest of the snapshot the fake source gives.</summary>
    private sealed class TableSource(ProcessMemoryTable table) : IMemorySource
    {
        public MemorySnapshot Read(CancellationToken ct) => FakeMemorySource.Snapshot with { Processes = table };
    }

    /// <summary>Every process asked about runs <paramref name="image"/>.</summary>
    private sealed class Images(string image) : IProcessImages
    {
        public ProcessImage ImageOf(int processId, long creationTime) => ProcessImage.Of(image);
    }
}
