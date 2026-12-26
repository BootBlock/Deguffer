using Deguffer.Core.Safety;

namespace Deguffer.Core.InstalledApps;

/// <summary>
/// Finds the program an uninstall command names with no folder, such as <c>rundll32.exe</c> or
/// <c>winget</c>.
///
/// <para>Where Windows itself would look, without the current folder it looks in first: that is
/// whichever folder Deguffer was started from, and any program may be able to write to it. Windows' own
/// folders come before <c>PATH</c>, so a name of Windows' own is always Windows' own program.</para>
/// </summary>
internal static class BareProgramName
{
    /// <summary>The program's full path, or null where it is in none of those folders.</summary>
    /// <param name="exists">Asks whether a file is there, keeping a refusal apart from absence.</param>
    public static string? Find(string name, ISystemDirectories system, IUserEnvironment environment, Func<string, PathPresence> exists)
    {
        // A drive with no folder, as in C:setup.exe, is read against that drive's current folder.
        if (Path.GetFileName(name) != name)
        {
            return null;
        }

        // Windows adds .exe to a name without an extension.
        var file = Path.HasExtension(name) ? name : name + ".exe";

        foreach (var candidate in (ReadOnlySpan<string>)[NativeSystemTool.In(system, file), Path.Combine(system.WindowsDirectory, file)])
        {
            // One Windows will not describe may be the program, so it is not passed over for another.
            if (exists(candidate) is not PathPresence.Absent)
            {
                return candidate;
            }
        }

        // An entry on PATH that is not a full path is read against the current folder.
        return environment.FindExecutable(name) is { } found && Path.IsPathFullyQualified(found) ? found : null;
    }
}
