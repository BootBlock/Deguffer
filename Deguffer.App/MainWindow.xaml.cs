using Deguffer.App.Controls;
using Deguffer.App.Diagnostics;
using Deguffer.App.Shell;
using Deguffer.App.Views;
using Deguffer.Core.Configuration;
using Deguffer.Core.Execution;
using Deguffer.Core.Safety;
using Deguffer.Core.Startup;
using Deguffer.Core.Working;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace Deguffer.App;

public sealed partial class MainWindow : Window
{
    private readonly WindowBackdrop _backdrop;
    private readonly WindowCrossfade _crossfade;
    private readonly PageArrival _arrival = new(SystemMotion.Current);
    private readonly WindowSizing _sizing;
    private readonly CloseGuard _closeGuard = new(App.Running);
    private readonly TaskbarButton _taskbarButton;
    private readonly ToolWindowOpener _mapAppearance;
    private readonly RailFolding _rail;
    private readonly LinkHistory _history;

    /// <summary>The page each destination shows.</summary>
    private static readonly Dictionary<Destination, Type> Pages = new()
    {
        [Destination.Storage] = typeof(CleanPage),
        [Destination.Explore] = typeof(ExplorePage),
        [Destination.Duplicates] = typeof(DuplicatesPage),
        [Destination.Health] = typeof(HealthPage),
        [Destination.InstalledApps] = typeof(InstalledAppsPage),
        [Destination.Startup] = typeof(StartupPage),
        [Destination.Memory] = typeof(MemoryPage),
        [Destination.Settings] = typeof(SettingsPage),
        [Destination.About] = typeof(AboutPage),
    };

    /// <summary>
    /// The rail item for each destination, and the destination each item opens. Keyed by the item
    /// rather than by a string written on it, so an item with no page, or a page named wrong, cannot
    /// open Storage in silence as a fallback would.
    /// </summary>
    private readonly Dictionary<Destination, NavigationViewItem> _items;
    private readonly Dictionary<NavigationViewItem, Destination> _destinations;

    public MainWindow()
    {
        InitializeComponent();
        LaunchTiming.Reached(LaunchPhase.WindowParsed);

        _items = new Dictionary<Destination, NavigationViewItem>
        {
            [Destination.Storage] = StorageItem,
            [Destination.Explore] = ExploreItem,
            [Destination.Duplicates] = DuplicatesItem,
            [Destination.Health] = HealthItem,
            [Destination.InstalledApps] = InstalledAppsItem,
            [Destination.Startup] = StartupItem,
            [Destination.Memory] = MemoryItem,
            [Destination.Settings] = SettingsItem,
            [Destination.About] = AboutItem,
        };
        _destinations = _items.ToDictionary(pair => pair.Value, pair => pair.Key);

        // Each item's words come from the name the page's own header and the window title read, its
        // help text from the purpose About summarises the page with, and its tooltip leads with the
        // name before that purpose.
        foreach (var (destination, item) in _items)
        {
            item.Content = DestinationNames.Of(destination);
            AutomationProperties.SetHelpText(item, DestinationPurposes.Of(destination));
            ToolTipService.SetToolTip(item, DestinationNames.RailTooltip(destination));
        }

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        WindowIcon.Apply(this);

        _backdrop = new WindowBackdrop(this, Ground, SystemMotion.Current);
        _crossfade = new WindowCrossfade((FrameworkElement)Content, SystemMotion.Current);
        _sizing = new WindowSizing(this, new WindowPlacementStore<WindowMetrics>(UserEnvironment.Current, "window.json"));
        SystemMotion.Current.Follow(this);
        _taskbarButton = new TaskbarButton(this, new TaskbarIndicator(App.Work, TaskbarButton.UserIsHere));
        var mapAppearancePlacement = new WindowPlacementStore<ToolWindowMetrics>(UserEnvironment.Current, "map-appearance-window.json");
        _mapAppearance = new ToolWindowOpener(
            () => new MapAppearanceWindow(App.MapAppearance, this, mapAppearancePlacement),
            mapAppearancePlacement,
            RenderingClock.Current);

        // Where the window ends up is the user's, so it outlives the session that produced it. The map
        // appearance window is remembered as open here, before this window goes and takes it along.
        Closed += (_, _) =>
        {
            _sizing.Remember();
            _mapAppearance.Leave();
        };

        // Closing the window ends the process, and with it any clean or removal still running on a
        // page the user has left. That run's §5.6 verification and its report would go with it.
        AppWindow.Closing += OnClosing;

        // Queued rather than closed from inside the handler: it runs as an action ends, and the
        // pages still to hear about that ending would be updating controls in a closed window. Asked
        // again when it runs, because an action can begin in between, and then the close waits for
        // that one too.
        _closeGuard.ReadyToClose += (_, _) => DispatcherQueue.TryEnqueueGuarded(() =>
        {
            if (_closeGuard.MayClose)
            {
                Close();
            }
            else
            {
                _closeGuard.CloseWhenIdle();
            }
        });

        if (RunningAccount.Of(UserEnvironment.Current).Notice is { } notice)
        {
            AccountNotice.Message = notice;
            AccountNotice.IsOpen = true;
        }

        ContentFrame.Navigated += (_, e) =>
        {
            if (e.Content is Page page)
            {
                _arrival.Play(page);
            }
        };

        // The backdrop first: it follows theme changes, and one raised as the theme below is applied
        // would otherwise apply the backdrop before the user's choice of it was known.
        _backdrop.IsRequested = App.Preferences.Current.BackdropEnabled;
        ApplyTheme();
        App.Preferences.Changed += OnPreferencesChanged;

        // The property rather than PaneOpened and PaneClosed, because its callback runs inside the
        // assignment, so the rail is reported as it is now and never as it was some way into a move.
        _rail = new RailFolding(App.Preferences, open => Navigation.IsPaneOpen = open);
        Navigation.RegisterPropertyChangedCallback(
            NavigationView.IsPaneOpenProperty,
            (_, _) => _rail.Changed(Navigation.IsPaneOpen));
        Navigation.SizeChanged += (_, e) => _rail.Fit(e.NewSize.Width);
        Navigation.Loaded += (_, _) => _rail.Settle();

        var start = LaunchDestination();
        _history = new LinkHistory(start, destination => Move(destination));
        BackGestures.Answer((UIElement)Content, Navigation, _history.BackCommand);
        LaunchTiming.Reached(LaunchPhase.ShellReady);
        Move(start);
        LaunchTiming.Reached(LaunchPhase.PageShown);

        // Last, because restoring a maximised placement shows the window: the theme, the backdrop
        // and the first page all have to be in place before anything is on screen. Sizing alone
        // does not show it, so only that one path was ever exposed to this.
        _sizing.Apply();

        // From the placement just applied, before the first frame, so the window opens with the rail
        // already as wide as it will be rather than folding it in front of the reader.
        _rail.Fit(_sizing.ClientWidth);
    }

    /// <summary>
    /// Write the window's placement to disk without waiting for it to close. See
    /// <see cref="App.RememberWindowPlacement"/> for the one caller that needs that.
    /// </summary>
    public void RememberPlacement()
    {
        _sizing.Remember();
        _mapAppearance.Remember();
    }

    /// <summary>
    /// The application is going: take the windows it owns closing from here on as its own going, so
    /// one left open is open again at the next launch. See <see cref="ToolWindowOpener.Leave"/>.
    /// </summary>
    public void Leave() => _mapAppearance.Leave();

    /// <summary>Open the map appearance window, or bring forward the one already open.</summary>
    public void ShowMapAppearance() => _mapAppearance.Show();

    /// <summary>
    /// Open again the tool windows the last session closed with open. Once, as this window is first
    /// shown: each waits for this window's first frame. See <see cref="ToolWindowOpener.Reopen"/>.
    /// </summary>
    public void ReopenToolWindows() => _mapAppearance.Reopen();

    /// <summary>
    /// Close once nothing is running, through the same guard the close button goes through, so a
    /// close chosen ahead of time cannot end a run on another page that the close button would have
    /// held for.
    /// </summary>
    public void CloseWhenIdle() => _closeGuard.CloseWhenIdle();

    /// <summary>
    /// The destination this instance was started for: Storage ordinarily, and the page an elevated
    /// replacement was told to resume on otherwise.
    ///
    /// <para>An elevated instance always replaces one the user was already using, because §6.3 does
    /// not elevate at startup. Opening it at the default destination throws away where they were,
    /// and on Explore that includes a folder they chose through a dialog. See
    /// <see cref="ElevationRequest"/> for what survives the relaunch.</para>
    /// </summary>
    private static Destination LaunchDestination() => ElevatedRelaunch.Requested switch
    {
        ExploreRequest => Destination.Explore,
        DuplicatesRequest => Destination.Duplicates,
        InstalledAppsRequest => Destination.InstalledApps,
        HealthRequest => Destination.Health,
        StartupRequest => Destination.Startup,
        _ => Destination.Storage,
    };

    /// <summary>
    /// Show <paramref name="destination"/> and select it on the rail, for a move the window makes
    /// rather than one the reader made on the rail: the launch, a link and Back.
    ///
    /// <para>Two measurements shape how the rail is moved, and neither reports an error when it is
    /// got wrong. Setting <c>IsSelected</c> on the item from here does not move the rail at all: it
    /// settles its selection later, and the window opened on Storage regardless. And a markup
    /// <c>IsSelected</c> stays true on its item after the rail has moved elsewhere, so the rail then
    /// reported both items selected. Hence the rail's own property, assigned here, and no starting
    /// selection in the markup.</para>
    /// </summary>
    private void Move(Destination destination, object? parameter = null)
    {
        Go(destination, parameter);

        // The rail second. Assigning it raises OnDestinationChanged, which finds the frame already
        // where it is going and so takes it for no choice of the reader's. The selection is what the
        // user reads as "where am I", and a frame showing Explore under a rail highlighting Storage
        // is worse than either of them alone.
        Navigation.SelectedItem = _items[destination];
    }

    /// <summary>
    /// Applying what the user chose is the window's job: the preference service holds the values,
    /// and turning a theme into an <see cref="ElementTheme"/> or a flag into a system backdrop is
    /// something only whoever owns the window can do. A theme chosen while the window is on screen
    /// fades in from a still of the old one.
    /// </summary>
    private async void OnPreferencesChanged(object? sender, EventArgs e)
    {
        _backdrop.IsRequested = App.Preferences.Current.BackdropEnabled;

        if (((FrameworkElement)Content).RequestedTheme != ChosenTheme())
        {
            await _crossfade.Change(ApplyTheme);
        }
    }

    /// <summary>
    /// Put the theme chosen now on the window. Read when it is applied rather than when it was asked
    /// for, so of two choices made while a still is being taken the later one is what stays.
    /// </summary>
    private void ApplyTheme() => ((FrameworkElement)Content).RequestedTheme = ChosenTheme();

    private static ElementTheme ChosenTheme() => App.Preferences.Current.Theme switch
    {
        AppTheme.Light => ElementTheme.Light,
        AppTheme.Dark => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    /// <summary>
    /// Open Startup on <paramref name="entry"/>, for Memory's link to it (§7.5), with Back offered to
    /// return to where the link was.
    /// </summary>
    public void ShowStartupEntry(StartupKey entry)
    {
        _history.Follow(Destination.Startup);
        Move(Destination.Startup, entry);
    }

    /// <summary>
    /// Show <paramref name="destination"/>'s page with the entrance <see cref="PageArrival"/> plays, in
    /// place of the frame's own transition, which would slide the page in under it, and title the
    /// window after it. A cached page is handed <paramref name="parameter"/> again on every arrival.
    /// </summary>
    private void Go(Destination destination, object? parameter = null)
    {
        ContentFrame.Navigate(Pages[destination], parameter, new SuppressNavigationTransitionInfo());
        Title = DestinationNames.WindowTitle(destination);
    }

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closeGuard.MayClose)
        {
            return;
        }

        // Before the first await: the close is decided when this handler returns, not when it ends.
        args.Cancel = true;

        switch (await ContentDialogClosePrompt.AskAsync(ClosePrompt.For(App.Running.Current), (FrameworkElement)Content))
        {
            case true:
                _closeGuard.CloseWhenIdle();
                break;

            case false:
                _closeGuard.KeepOpen();
                break;

            // Another dialog is open, so nothing was asked, and an earlier choice to close stands.
            // The dialog on screen is the question to answer first.
            case null:
                break;
        }
    }

    private void OnDestinationChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        // A selection cleared to nothing leaves nowhere to go, and the page on screen stays.
        if (args.SelectedItem is not NavigationViewItem item)
        {
            return;
        }

        var destination = _destinations[item];

        // Navigating to the page already shown would rebuild it, and CleanPage holds a scan the
        // user may be part-way through acting on.
        if (ContentFrame.CurrentSourcePageType != Pages[destination])
        {
            _history.Choose(destination);
            Go(destination);
        }
    }
}
