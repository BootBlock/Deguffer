using Deguffer.App.Shell;
using Deguffer.App.ViewModels;
using Deguffer.Core.Configuration;
using Deguffer.Core.Execution;
using Deguffer.Core.Execution.Sizes;
using Deguffer.Core.Execution.Timing;
using Deguffer.Core.Health;
using Deguffer.Core.Scanning;
using Deguffer.Core.Working;
using Deguffer.Testing;

namespace Deguffer.App.Tests;

/// <summary>
/// The Storage page's view-model as the page builds it, over a profile, a volume and a set of
/// providers that exist only for the test. Nothing here reads this machine's token, its disks or its
/// stored choices.
/// </summary>
internal sealed class StoragePage : IDisposable
{
    /// <summary>The build a run's diagnostic report names: an invented version on a machine it describes plainly.</summary>
    public static readonly BuildDetails StorageBuild = new(
        "0.0.0-test",
        new DateOnly(2026, 1, 1),
        System.Runtime.InteropServices.Architecture.X64,
        System.Runtime.InteropServices.Architecture.Arm64,
        new Version(10, 0, 26100, 0),
        IsElevated: false);

    public const long Capacity = 1_000_000;

    private readonly TempDirectory _temp = new();

    /// <summary>The page's thread during the command under way, for what a test does there from beside it.</summary>
    private SynchronizationContext? _window;

    /// <param name="storedKeepList">
    /// What the keep list file holds before the page starts, or null for none: a first run.
    /// </param>
    /// <param name="selectionStore">
    /// Where the remembered ticks are kept, given the page's own profile, or null for the store the app uses.
    /// </param>
    /// <param name="volumeName">
    /// The <c>\\?\Volume{GUID}\</c> name of the page's one volume, or null for none. A retrim is offered
    /// only on a volume Windows names.
    /// </param>
    /// <param name="narrowing">How Clean narrows the ticked rows, or null to ask the disk as the app does.</param>
    /// <param name="time">The clock the planner paces its status line by, or null for the system's.</param>
    public StoragePage(
        IReadOnlyList<FakeCleanupProvider> providers,
        bool isElevated = false,
        long freeBytes = 400_000,
        string? storedKeepList = null,
        Func<FakeUserEnvironment, ISelectionStore>? selectionStore = null,
        string? volumeName = null,
        PlanNarrowing? narrowing = null,
        TimeProvider? time = null)
    {
        Environment = new FakeUserEnvironment(_temp.Path);
        VolumeRoot = Path.TrimEndingDirectorySeparator(_temp.Path) + Path.DirectorySeparatorChar;
        Volumes = new FakeVolumeInventory().With(VolumeRoot, totalBytes: Capacity, freeBytes: freeBytes, volumeName: volumeName);
        ToolRoot = _temp.CreateDirectory("profile", "AppData", "Local", "Fake");

        if (storedKeepList is not null)
        {
            File.WriteAllText(Path.Combine(_temp.CreateDirectory("profile", "AppData", "Local", "Deguffer"), "keep.json"), storedKeepList);
        }

        Keeps = new KeepService(new KeepStore(Environment));
        Selections = new SelectionService(selectionStore?.Invoke(Environment) ?? new SelectionStore(Environment));
        Preferences = new PreferenceService(new PreferenceStore(Environment));
        Sizes = new ProviderSizeHistory(new ProviderSizeStore(Environment));
        SourceRoots = new SourceRootService(new SourceRootStore(Environment));

        var planner = new CleanupPlanner(providers, time: time);
        ViewModel = new CleanViewModel(
            planner,
            narrowing ?? new PlanNarrowing(ScanTuner.Shipped),
            Environment,
            Volumes,
            isElevated,
            request =>
            {
                Relaunches.Add(request);
                return true;
            },
            Selections,
            Keeps,
            Running,
            Work,
            () =>
            {
                PromptsBuilt++;
                return Prompt;
            },
            build: StorageBuild,
            new WhenCompleteViewModel(Preferences, Session),
            new RetrimViewModel(
                Volumes,
                Storage,
                Retrim,
                isElevated,
                request =>
                {
                    Relaunches.Add(request);
                    return RelaunchAccepted;
                },
                Running),
            new ScanChoiceViewModel(planner.Providers, Preferences),
            Sizes,
            DriveHealth,
            new SourceFolderAddition(SourceRoots, Volumes, () => SourceFolderPrompt));
    }

    public CleanViewModel ViewModel { get; }

    public FakeUserEnvironment Environment { get; }

    public FakeVolumeInventory Volumes { get; }

    public string VolumeRoot { get; }

    public KeepService Keeps { get; }

    public SelectionService Selections { get; }

    /// <summary>Each provider's figure at each scan, in this test's own profile.</summary>
    public ProviderSizeHistory Sizes { get; }

    /// <summary>How long each provider took to plan in the recent full scans, read afresh from this test's own profile.</summary>
    public PlanTimeHistory PlanTimes => new(new PlanTimeStore(Environment));

    /// <summary>What Health last read of each volume's drives, which a test writes as Health would.</summary>
    public HealthByVolume DriveHealth { get; } = new();

    /// <summary>The approved source folders, in this test's own profile.</summary>
    public SourceRootService SourceRoots { get; }

    /// <summary>The picker and the warning a row's request for a source folder asks through.</summary>
    public ScriptedSourceFolderPrompt SourceFolderPrompt { get; } = new();

    /// <summary>The stored settings, in this test's own profile.</summary>
    public PreferenceService Preferences { get; }

    /// <summary>The storage behind the page's volume, which decides whether a retrim is offered on it.</summary>
    public FakeStorageQueries Storage { get; } = new();

    /// <summary>Windows' retrim, which records what it is asked and retrims nothing.</summary>
    public FakeVolumeRetrim Retrim { get; } = new();

    /// <summary>Whether the user accepts Windows' prompt when the retrim offer restarts Deguffer as administrator.</summary>
    public bool RelaunchAccepted { get; set; } = true;

    /// <summary>The Windows session a finished clean may lock, log off, sleep or shut down.</summary>
    public FakeWindowsSession Session { get; } = new();

    /// <summary>What is running on every page, which a test can add to as another page would.</summary>
    public RunningActions Running { get; } = new();

    /// <summary>What is under way on every page, which the taskbar button shows.</summary>
    public BusyWork Work { get; } = new();

    public ScriptedPrompt Prompt { get; } = new();

    /// <summary>How many times the page built its confirmation dialog. It builds one only when it has something to ask.</summary>
    public int PromptsBuilt { get; private set; }

    /// <summary>The folder the fake tool keeps its caches in, which a clean must never take (§5.2).</summary>
    public string ToolRoot { get; }

    /// <summary>
    /// A cache folder inside <see cref="ToolRoot"/> holding one file, and the step that removes it.
    /// </summary>
    public DeleteDirectoryStep Cache(string name, long bytes, string? key = null)
    {
        var path = Path.Combine(ToolRoot, name);
        Directory.CreateDirectory(path);
        File.WriteAllBytes(Path.Combine(path, "entry.bin"), new byte[4]);

        return new DeleteDirectoryStep(path, name)
        {
            Estimated = ScanSize.FromLengths(bytes),
            Identity = key is null ? null : new ItemIdentity(key, name),
        };
    }

    /// <summary>What the volume says it has left from now on, as it would after something wrote to it or freed space on it.</summary>
    public void FreeSpaceBecomes(long freeBytes) =>
        Volumes.Without(VolumeRoot).With(VolumeRoot, totalBytes: Capacity, freeBytes: freeBytes);

    /// <summary>
    /// Make the next scan's providers finish in <paramref name="order"/>, each one held until the row
    /// of the one before it has landed on the page, so the rows land in that order however busy the
    /// machine is.
    /// </summary>
    public void FinishIn(params IReadOnlyList<FakeCleanupProvider> order)
    {
        var finishing = new FinishingOrder(order);

        ViewModel.Findings.CollectionChanged += (_, e) =>
        {
            foreach (var row in e.NewItems?.OfType<FindingViewModel>() ?? [])
            {
                finishing.Report(row.Finding);
            }
        };
    }

    public void Scan() => Run(() => ViewModel.PreviewCommand.ExecuteAsync(null));

    /// <summary>
    /// Press Cancel from the work under way, as a click lands: on the page's thread, once the press that
    /// started the work has returned. A press on the work's own thread can come before the command is
    /// recorded as running, and is then lost, which no click can be.
    /// </summary>
    public void PressCancel() => OnThePagesThread(() => ViewModel.CancelCommand.Execute(null));

    /// <summary>Do <paramref name="action"/> on the page's thread from the work under way, and wait for it.</summary>
    public void OnThePagesThread(Action action) =>
        UiThread.RunOn(_window ?? throw new InvalidOperationException("Nothing is under way on this page."), action);

    private void Run(Func<Task> command) => UiThread.Run(() =>
    {
        _window = SynchronizationContext.Current;

        return command();
    });

    /// <summary>Scan only the locations chosen in the Scan button's drop-down.</summary>
    public void ScanChosen() => Run(() => ViewModel.PreviewChosenCommand.ExecuteAsync(null));

    /// <summary>Every elevated relaunch the page asked for, in order. Each reports that it started.</summary>
    public List<ElevationRequest> Relaunches { get; } = [];

    public void Clean() => Run(() => ViewModel.CleanCommand.ExecuteAsync(null));

    /// <summary>Ask for a source folder from the rows waiting for one, through <see cref="SourceFolderPrompt"/>.</summary>
    public void AddSourceFolder() => Run(() => ViewModel.AddSourceFolderCommand.ExecuteAsync(null));

    public FindingViewModel Row(string providerId) =>
        ViewModel.Findings.Single(row => row.Finding.Provider.Id == providerId);

    public void Dispose()
    {
        // The last tick's write runs on a worker, and must not land in a folder being deleted.
        Selections.Flush();
        _temp.Dispose();
    }
}
