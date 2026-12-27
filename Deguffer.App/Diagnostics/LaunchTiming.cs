using System.Diagnostics;
using System.Runtime;

namespace Deguffer.App.Diagnostics;

/// <summary>
/// Where the <c>Launch</c> pair a trace times begins: at the process's entry point, before the
/// application starts, and measured back from there to the moment Windows created the process.
///
/// <para>Not in <see cref="App.OnLaunched"/>: by then <see cref="App"/>'s type initialiser has read
/// the stores (<see cref="Core.Configuration.PreferenceStore"/> among them), which it does the first
/// time the application object touches a static, and that is a large part of a launch.</para>
/// </summary>
internal static class LaunchTiming
{
    /// <summary>
    /// Write the launch's start, then run <paramref name="application"/>, in that order, so the span
    /// holds everything the application does before its first frame.
    /// </summary>
    /// <param name="sinceProcessStart">
    /// How long ago Windows created this process. Asked only while a trace is recording, so a session
    /// with no trace does not open its own process to read it.
    /// </param>
    public static void Run(ShellEvents events, Func<TimeSpan> sinceProcessStart, Action application)
    {
        if (events.IsEnabled())
        {
            events.LaunchStart((int)Math.Round(sinceProcessStart().TotalMilliseconds));
        }

        application();
    }

    /// <summary>
    /// Mark that the launch has reached <paramref name="phase"/>, with what the runtime has compiled so
    /// far on every thread: compiling is a large part of a launch, and which phase it falls in is what a
    /// change to one is judged by. Read only while a trace is recording, so a session with no trace pays
    /// for the check of a flag.
    /// </summary>
    public static void Reached(LaunchPhase phase)
    {
        var events = ShellEvents.Log;

        if (events.IsEnabled())
        {
            events.LaunchReached(phase, (int)JitInfo.GetCompiledMethodCount(), (int)JitInfo.GetCompilationTime().TotalMilliseconds);
        }
    }

    /// <summary>How long ago Windows created this process, from the creation time it records.</summary>
    public static TimeSpan SinceProcessStart()
    {
        using var self = Process.GetCurrentProcess();

        // StartTime is local time, so it is compared with the local clock.
        return DateTime.Now - self.StartTime;
    }
}
