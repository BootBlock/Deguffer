using Deguffer.App.Diagnostics;
using Deguffer.Core.Starting;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Deguffer.App;

/// <summary>
/// The entry point, written here rather than generated from the XAML (the project defines
/// <c>DISABLE_XAML_GENERATED_MAIN</c>) so the launch a trace times starts before the application
/// object is made. Making it initialises <see cref="App"/>'s statics, which read the stores. See
/// <see cref="LaunchTiming"/>.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] arguments)
    {
        // Before anything of the window's: this process is there for one thing, and shows nothing.
        if (RelayRequest.From(arguments) is { } start)
        {
            return RelayedStart.Serve(start);
        }

        LaunchTiming.Run(ShellEvents.Log, LaunchTiming.SinceProcessStart, static () =>
        {
            // What the generated entry point does.
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(static _ =>
            {
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                LaunchTiming.Reached(LaunchPhase.FrameworkStarted);
                new App();
            });
        });

        return 0;
    }
}
