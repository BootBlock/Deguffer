using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// Finds conda without assuming it is on <c>PATH</c>, because its installer does not put it there by
/// default. In order: <c>PATH</c>; <c>CONDA_EXE</c>, which conda's own shell integration sets and a user
/// can set globally; then the vendors' documented default install locations for the current user and for
/// all users.
///
/// <para><b>The all-users locations are in <c>C:\ProgramData</c>, where any account can create a
/// folder.</b> A conda found there is answered as the one to start only where
/// <see cref="MachineWideProgram"/> says no other account could have put it there or changed it. The
/// vendors' installers are built with conda's constructor, which leaves an all-users folder that way
/// (<c>setInstdirPermissions</c> in its <c>main.nsi.tmpl</c>, added for CVE-2022-26526). An older
/// installation can still have the access list the folder inherited, which lets any account add files
/// beside conda, and is not started.</para>
///
/// <para><b>What conda loads is judged with it.</b> <c>conda.exe</c> only starts the installation's
/// <c>python.exe</c> on a script beside it, so each folder Python and conda load from is judged, with
/// every entry directly in it: a file another account added while an older access list allowed it still
/// belongs to that account after the list is corrected. What is deeper inside a package is not read. It
/// inherits from a folder that passed, unless an administrator chose otherwise for it.</para>
///
/// <para>A candidate Windows will not describe is taken as found. Reading it as absent hid the row and
/// told the plan conda is not installed. Running it then fails, and the plan says conda did not describe
/// its caches.</para>
/// </summary>
internal sealed class CondaDiscovery(
    IUserEnvironment environment,
    ISystemDirectories system,
    MachineWideProgram machineWide)
{
    private static readonly string[] Products = ["anaconda3", "miniconda3", "miniforge3"];

    /// <summary>The folders in an installation that Python and conda load code from, each after the one holding it.</summary>
    private static readonly string[] CodeFolders =
    [
        "Scripts", "DLLs", "Library", @"Library\bin", "Lib", @"Lib\site-packages", @"Lib\site-packages\conda",
    ];

    /// <summary>Where the vendors' installers put conda for the current user and for all users.</summary>
    public IEnumerable<string> DefaultPrefixes() => [.. UserPrefixes(), .. AllUsersPrefixes()];

    public FoundConda Find()
    {
        var configured = LongPath.Configured(environment.GetEnvironmentVariable("CONDA_EXE"));

        var chosen = environment.FindExecutable("conda")
            ?? (configured is not null && LongPath.FileMayExistInDescribedDirectory(configured) ? configured : null)
            ?? In(UserPrefixes()).FirstOrDefault();

        if (chosen is not null)
        {
            return new FoundConda.Ready(chosen, StillKept: null);
        }

        string? notStarted = null;

        foreach (var conda in In(AllUsersPrefixes()))
        {
            if (IsKeptByAdministrators(conda))
            {
                return new FoundConda.Ready(conda, new CondaStillKept(IsKeptByAdministrators));
            }

            notStarted ??= conda;
        }

        return notStarted is null ? new FoundConda.Missing() : new FoundConda.NotStarted(notStarted);
    }

    private bool IsKeptByAdministrators(string conda)
    {
        if (!machineWide.OnlyAdministratorsCanChange(system.ProgramData, conda))
        {
            return false;
        }

        var prefix = Path.GetDirectoryName(Path.GetDirectoryName(conda))!;

        // Of the prefix itself only the files, python.exe and its libraries among them. Its folders hold
        // the package cache and the environments too, which an administrator may open to every account.
        return FolderEntries.Of(prefix) is { } beside
            && beside.OfType<FileInfo>().All(file => machineWide.OnlyAdministratorsCanChangeEntry(file.FullName))
            && CodeFolders.All(folder => IsKeptWithItsEntries(Path.Combine(prefix, folder)));
    }

    /// <summary>A folder that is not there passes, because the folder that would hold it has passed.</summary>
    private bool IsKeptWithItsEntries(string folder) =>
        LongPath.ProbeDirectory(folder) is PathPresence.Absent
        || (machineWide.OnlyAdministratorsCanChangeEntry(folder)
            && FolderEntries.Of(folder) is { } entries
            && entries.All(entry => machineWide.OnlyAdministratorsCanChangeEntry(entry.FullName)));

    private IEnumerable<string> UserPrefixes() => Prefixes(environment.UserProfile, environment.LocalAppData);

    private IEnumerable<string> AllUsersPrefixes() => Prefixes(system.ProgramData);

    private static IEnumerable<string> Prefixes(params string[] roots) =>
        roots.SelectMany(_ => Products, Path.Combine);

    private static IEnumerable<string> In(IEnumerable<string> prefixes) =>
        prefixes
            .Select(prefix => Path.Combine(prefix, "Scripts", "conda.exe"))
            .Where(LongPath.FileMayExistInDescribedDirectory);
}
