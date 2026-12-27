namespace Deguffer.App.Diagnostics;

/// <summary>
/// The points a launch passes on the UI thread, in the order it passes them, each marked as it is
/// reached. Its number is what a trace holds, so a new phase takes the next free number and an old one
/// keeps its own. <c>scripts/shell-trace.cs</c> names them again, because it reads a trace with no
/// reference to the app.
/// </summary>
internal enum LaunchPhase
{
    /// <summary>The framework has started, and the application object is about to be made.</summary>
    FrameworkStarted = 0,

    /// <summary><see cref="App"/>'s statics are made, the settings stores read among them.</summary>
    StoresRead = 1,

    /// <summary>The application's own resources are parsed.</summary>
    ResourcesParsed = 2,

    /// <summary>The main window's markup is parsed.</summary>
    WindowParsed = 3,

    /// <summary>The rail, the backdrop and the taskbar button are ready, and the first page is about to be built.</summary>
    ShellReady = 4,

    /// <summary>The Storage page has its providers.</summary>
    ProvidersBuilt = 5,

    /// <summary>The Storage page has its view-model.</summary>
    StorageModelBuilt = 6,

    /// <summary>The Storage page's markup is parsed.</summary>
    StoragePageParsed = 7,

    /// <summary>The first page is in the window.</summary>
    PageShown = 8,

    /// <summary>The window has been asked to show, and its first layout and frame are all that is left.</summary>
    Activated = 9,
}
