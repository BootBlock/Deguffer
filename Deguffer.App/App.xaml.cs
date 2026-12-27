using Deguffer.App.Controls;
using Deguffer.App.Diagnostics;
using Deguffer.App.Shell;
using Deguffer.App.ViewModels;
using Deguffer.Core.Configuration;
using Deguffer.Core.Diagnostics;
using Deguffer.Core.Duplicates;
using Deguffer.Core.Execution;
using Deguffer.Core.Execution.Sizes;
using Deguffer.Core.Exploring.History;
using Deguffer.Core.Health;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Core.Scanning.Media;
using Deguffer.Core.Startup;
using Deguffer.Core.Working;
using Microsoft.UI.Xaml;

namespace Deguffer.App;

public partial class App : Application
{
    private static MainWindow? _shell;

    public App()
    {
        // Before InitializeComponent: XAML parsing runs framework callbacks of its own, and a
        // fault there is exactly the one with no other record.
        FaultReporting.Attach(this, Faults);
        LaunchTiming.Reached(LaunchPhase.StoresRead);

        InitializeComponent();
        LaunchTiming.Reached(LaunchPhase.ResourcesParsed);
    }

    /// <summary>
    /// Which build this is, shared by every report the app writes. Above <see cref="Faults"/>, which
    /// names it in each entry: these are made in the order they are written here.
    /// </summary>
    public static BuildIdentity Build { get; } = BuildIdentity.Of(typeof(App).Assembly, UserEnvironment.Current);

    /// <summary>Where an unhandled exception is recorded before the process ends.</summary>
    public static CrashLog Faults { get; } = new(UserEnvironment.Current, Build);

    /// <summary>
    /// Settings, read once at startup and shared by the window and every page. There is no
    /// container in this app and one type does not justify introducing one, but the pages do have
    /// to reach the same instance — constructing a second <see cref="PreferenceStore"/> per page
    /// would hand each one a copy that goes stale the moment anything changes.
    /// </summary>
    public static PreferenceService Preferences { get; } =
        new(new PreferenceStore(UserEnvironment.Current));

    /// <summary>
    /// How the maps look, shared by the Explore page, which draws from it, and the map appearance
    /// window, which changes it and can open before that page has been built. Declared after
    /// <see cref="Preferences"/>, which it is read from.
    /// </summary>
    public static MapAppearanceViewModel MapAppearance { get; } = new(Preferences);

    /// <summary>
    /// What each volume's disks are, asked of each device once for the life of the app, and shared
    /// by every page that asks: the scans' tuning, and the Duplicates page, whose search reads files
    /// in lanes by disk and whose keeping rule takes each drive as the search found it. Declared
    /// before <see cref="ScanTuning"/>, which is initialised from it.
    /// </summary>
    public static VolumeMediaCache Media { get; } = new(StorageQueries.Machine);

    /// <summary>
    /// The checksums duplicate searches read, kept from one search to the next, loaded the first time
    /// a search reads content and shared so a second search uses what the first read.
    /// </summary>
    public static ChecksumCache Checksums { get; } = new(UserEnvironment.Current, TimeProvider.System);

    /// <summary>
    /// What each scan runs with, shared by the Storage page, the Explore page, the Duplicates page and
    /// Settings. One instance, so Settings describes the values the scans will actually use.
    /// </summary>
    public static ScanTuner ScanTuning { get; } = new(Preferences, Media, VolumeInventory.Current);

    /// <summary>
    /// The approved source folders, shared for the same reason <see cref="Preferences"/> is: a
    /// second store per page would let the Settings list and the folder actually scanned drift apart.
    /// </summary>
    public static SourceRootService SourceRoots { get; } =
        new(new SourceRootStore(UserEnvironment.Current));

    /// <summary>
    /// The folders the user has said an emulator is installed in, shared for the reason
    /// <see cref="SourceRoots"/> is.
    /// </summary>
    public static EmulatorFolderService EmulatorFolders { get; } =
        new(new EmulatorFolderStore(UserEnvironment.Current));

    /// <summary>
    /// What the Storage rows were left ticked as, shared for the same reason the two above are: the
    /// page reads it as it builds each row and writes it back as the user clicks, so a second
    /// instance would hand out a copy that is stale by the first tick. Its file is read on a worker from
    /// here, so the window's first frame does not wait for it.
    /// </summary>
    public static SelectionService Selections { get; } =
        new(new SelectionStore(UserEnvironment.Current));

    /// <summary>
    /// What the user keeps, shared for the same reason: the Storage page builds its rows against it
    /// and Settings releases from it, and two instances would disagree about what is protected.
    /// </summary>
    public static KeepService Keeps { get; } =
        new(new KeepStore(UserEnvironment.Current));

    /// <summary>
    /// The summaries of earlier scans, shared by the Explore page, which compares with them and adds
    /// to them, and Settings, which removes them: two instances would disagree about what is kept.
    /// </summary>
    public static ScanHistory ScanHistory { get; } =
        new(new ScanHistoryStore(UserEnvironment.Current));

    /// <summary>
    /// Each Storage location's size at each scan, shared by the Storage page, which adds to it and
    /// states each row's change against it, and Settings, which removes it, for the same reason.
    /// </summary>
    public static ProviderSizeHistory ProviderSizes { get; } =
        new(new ProviderSizeStore(UserEnvironment.Current));

    /// <summary>
    /// What is changing the machine, on every page. Shared because each page is kept alive between
    /// visits, so an Elevate button on one page and the window's close button must both know about a
    /// clean or a removal still running on another.
    /// </summary>
    public static RunningActions Running { get; } = new();

    /// <summary>
    /// What is under way on every page, scans included, which the window's taskbar button shows.
    /// Shared for the reason <see cref="Running"/> is: a scan goes on running on a page the user has
    /// left.
    /// </summary>
    public static BusyWork Work { get; } = new();

    /// <summary>
    /// What Health last read of each volume's drives, which the pages that list volumes name a drive
    /// of concern from. Shared because Health writes it and Explore, Duplicates and Storage read it,
    /// each kept alive between visits.
    /// </summary>
    public static HealthByVolume DriveHealth { get; } = new();

    /// <summary>
    /// The shell window, for the Win32 interop a folder picker needs — a <see cref="Microsoft.UI.Xaml.Controls.Page"/> has no
    /// route to its own window, and a picker without an owner handle throws rather than opening.
    /// </summary>
    public static Window? MainWindow => _shell;

    /// <summary>
    /// Get the window's placement onto disk now rather than at the close that follows.
    ///
    /// <see cref="ElevatedRelaunch"/> calls this because the replacement process reads that file as
    /// it opens, and a write that waits for this instance to close is one the replacement may open
    /// too early to see.
    /// </summary>
    internal static void RememberWindowPlacement() => _shell?.RememberPlacement();

    /// <summary>
    /// Get the sizes measured so far onto disk now. A planning pass writes them as it ends, and one
    /// still under way when this process goes does not end in it: the window closing mid-preview, or
    /// <see cref="ElevatedRelaunch"/>, whose replacement opens on them as it starts.
    /// </summary>
    internal static void RememberScanEstimates() => ScanEstimateCache.For(UserEnvironment.Current).Save();

    /// <summary>
    /// Get what Deguffer read of where each Claude Code conversation was held onto disk now, once the write
    /// the last pass started has ended: the window closing, or <see cref="ElevatedRelaunch"/>, whose
    /// replacement would otherwise open every conversation again on its first scan.
    /// </summary>
    internal static void RememberConversationPlacements() => ClaudeCodeTranscriptAnswers.For(UserEnvironment.Current).Save();

    /// <summary>
    /// Get the checksums duplicate searches read onto disk now, once the write a search left running
    /// has ended, with the days values were last used, which no search writes alone: the window
    /// closing, or <see cref="ElevatedRelaunch"/>, whose replacement may search before this process
    /// has gone.
    /// </summary>
    internal static void RememberChecksums() => Checksums.Save();

    /// <summary>
    /// Get the Storage rows' ticks onto disk now, once the write the last tick started has ended: the
    /// window closing, or <see cref="ElevatedRelaunch"/>, whose replacement builds its rows from them.
    /// </summary>
    internal static void RememberSelections() => Selections.Flush();

    /// <summary>
    /// This instance has been replaced and is about to exit, so the windows closing with it are the
    /// application's going rather than the reader closing them. See
    /// <see cref="Deguffer.App.MainWindow.Leave"/>.
    /// </summary>
    internal static void Leaving() => _shell?.Leave();

    /// <summary>Open Startup on one entry, for the link Memory shows beside a program Windows starts at sign-in (§7.5).</summary>
    internal static void ShowStartupEntry(StartupKey entry) => _shell?.ShowStartupEntry(entry);

    /// <summary>Open the map appearance window, or bring forward the one already open.</summary>
    internal static void ShowMapAppearance() => _shell?.ShowMapAppearance();

    /// <summary>
    /// Close the window as its own close button does once nothing is running, without asking: the
    /// user has already chosen it. See <see cref="Deguffer.App.MainWindow.CloseWhenIdle"/>.
    /// </summary>
    internal static void CloseWhenIdle() => _shell?.CloseWhenIdle();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // The launch started in Program.Main, before this type's initialiser read the stores.
        var events = ShellEvents.Log;

        events.WindowStart();
        _shell = new MainWindow();
        events.WindowStop();

        // Closing the only window ends the session rather than leaving the process resident. This
        // is explicit because a dialog dismissed at the wrong moment has been enough to leave a
        // WinUI message loop running with no UI attached to it.
        _shell.Closed += (_, _) =>
        {
            RememberScanEstimates();
            RememberConversationPlacements();
            RememberChecksums();
            RememberSelections();
            Exit();
        };

        _shell.Activate();
        LaunchTiming.Reached(LaunchPhase.Activated);

        // The launch ends once the window's first frame has been handed to the compositor, which is
        // the first the reader can see. Waited for only while a trace is recording.
        if (events.IsEnabled())
        {
            AfterFirstFrame.Run(RenderingClock.Current, events.LaunchStop);
        }

        // After the main window, because a tool window opens beside it and stays above it. After the
        // launch's end is asked for too: both wait for the same frame, and are answered in this order.
        _shell.ReopenToolWindows();
    }
}
