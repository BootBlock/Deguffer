using Deguffer.Core.Safety;

namespace Deguffer.Core.InstalledApps;

/// <summary>What Deguffer starts to uninstall a program: a file, and the arguments it is given.</summary>
public sealed record UninstallLaunch(string FileName, string Arguments)
{
    /// <summary>The command as the confirmation shows it.</summary>
    public string Display => Arguments.Length == 0 ? $"\"{FileName}\"" : $"\"{FileName}\" {Arguments}";
}

/// <summary>What the machine and the account add to an entry when Deguffer decides how to uninstall it.</summary>
/// <param name="Msiexec">Windows Installer's own <c>msiexec.exe</c>, as <see cref="NativeSystemTool"/> names it.</param>
/// <param name="FindProgram">Finds a program a command names with no folder, or null where it is nowhere Windows keeps one.</param>
/// <param name="StartsAsAnotherAccount">
/// Whether an uninstaller starts as another account than the one whose entries were read, which it does
/// where Deguffer runs as an administrator who is not the user signed in to Windows.
/// </param>
public sealed record UninstallMeans(string Msiexec, Func<string, string?> FindProgram, bool StartsAsAnotherAccount)
{
    public static UninstallMeans Of(ISystemDirectories system, IUserEnvironment environment, OrdinaryRights ordinary) => new(
        NativeSystemTool.In(system, "msiexec.exe"),
        name => BareProgramName.Find(name, system, environment, LongPath.ProbeFile),
        ordinary.AreLess && !RunningAccount.Of(environment).IsSignedInUser);
}

/// <summary>
/// Which installed program may be uninstalled, and with what (§7.3). Decided when an entry is
/// selected and again by <see cref="ProgramUninstaller"/> immediately before the uninstaller starts.
/// </summary>
public static class UninstallPolicy
{
    /// <returns>The verdict, and the launch where it allows one.</returns>
    public static (ActionVerdict Verdict, UninstallLaunch? Launch) MayUninstall(InstalledEntry entry, UninstallMeans means)
    {
        if (entry.Standing.Standing is EntryStanding.OtherAccount)
        {
            return Refuse("This program was installed for another account, and only that account can uninstall it.");
        }

        if (entry.IsStale)
        {
            return Refuse($"The program is already gone, so there is nothing to uninstall. Remove the entry instead. {entry.Standing.Reason}");
        }

        if (entry.NoRemove)
        {
            return Refuse("The entry says it cannot be uninstalled, and Windows offers no uninstall button for it either.");
        }

        if (means.StartsAsAnotherAccount && entry.Key.Scope is UninstallScope.CurrentUser)
        {
            return Refuse(
                "This program is installed only for the administrator account that Deguffer runs as. Deguffer starts an "
                + "uninstaller as the account that is signed in to Windows. Sign in as the administrator to uninstall it.");
        }

        // A Windows Installer product is removed by its code: /I opens a maintenance dialog, and
        // Windows itself drives such an entry through Windows Installer rather than its command.
        if (StaleRule.ProductCodeOf(new UninstallRecord(entry.Key, entry.Values), entry.Command) is { } code)
        {
            return Allow(new UninstallLaunch(means.Msiexec, $"/x {code:B}"));
        }

        return entry.Command switch
        {
            ProgramCommand { Presence: PathPresence.Present } program => Allow(new UninstallLaunch(program.Executable, program.Arguments)),
            ProgramCommand { Presence: PathPresence.Absent } program => Refuse(
                $"The uninstaller {program.Executable} is not there, so it cannot be run. {entry.Standing.Reason}"),
            ProgramCommand program => Refuse(
                $"Windows would not say whether the uninstaller {program.Executable} is there, so Deguffer will not run it."),
            NamedCommand named when means.FindProgram(named.Name) is { } found => Allow(new UninstallLaunch(found, named.Arguments)),
            NamedCommand named => Refuse(
                $"The uninstall command does not say which folder {named.Name} is in. Deguffer did not find it in the Windows "
                + "folders or on your PATH, so it cannot be run."),
            UnparsedCommand => Refuse("Deguffer cannot read an uninstaller from this entry's uninstall command."),
            _ => Refuse("This entry has no uninstall command."),
        };

        static (ActionVerdict, UninstallLaunch?) Refuse(string reason) => (ActionVerdict.Refuse(reason), null);

        static (ActionVerdict, UninstallLaunch?) Allow(UninstallLaunch launch) =>
            (ActionVerdict.Allow($"Runs {launch.Display}."), launch);
    }
}
