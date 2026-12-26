using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;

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
/// <c>python.exe</c> on a script beside it, and Python, OpenSSL and conda's plug-ins load from many folders
/// of the installation. So all of it is judged, file by file: a file another account added while an older
/// access list allowed it still belongs to that account after the list is corrected. Two folders are left
/// out, because conda runs nothing from them and an administrator may open them to every account: the
/// package cache, <c>pkgs</c>, and the environments, <c>envs</c>. conda hard-links files of the cache into
/// the installation, and every link to a file has the one access list, so an installation whose cached
/// files were themselves opened is rightly refused. Only an installation found in the shared
/// folder pays for the walk.</para>
///
/// <para>A candidate Windows will not describe is taken as found. Reading it as absent hid the row and
/// told the plan conda is not installed. Running it then fails, and the plan says conda did not describe
/// its caches.</para>
/// </summary>
internal sealed class CondaDiscovery(
    IUserEnvironment environment,
    ISystemDirectories system,
    MachineWideProgram machineWide,
    ScanTuner tuning)
{
    private static readonly string[] Products = ["anaconda3", "miniconda3", "miniforge3"];

    /// <summary>The folders of an installation that conda runs nothing from.</summary>
    private static readonly HashSet<string> DataFolders = new(["pkgs", "envs"], StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> NoFolders = [];

    /// <summary>Where the vendors' installers put conda for the current user and for all users.</summary>
    public IEnumerable<string> DefaultPrefixes() => [.. UserPrefixes(), .. AllUsersPrefixes()];

    /// <summary>
    /// The conda to start. Asked on a thread of the walks' own only where an installation in the shared folder
    /// has to be judged.
    /// </summary>
    public async Task<FoundConda> FindAsync(CancellationToken ct)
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
            if (await IsKeptByAdministratorsAsync(conda, ct).ConfigureAwait(false))
            {
                return new FoundConda.Ready(conda, new CondaStillKept(IsKeptByAdministratorsAsync));
            }

            notStarted ??= conda;
        }

        return notStarted is null ? new FoundConda.Missing() : new FoundConda.NotStarted(notStarted);
    }

    private Task<bool> IsKeptByAdministratorsAsync(string conda, CancellationToken ct) =>
        WorkerThreads.Shared.RunAsync(
            () => machineWide.OnlyAdministratorsCanChange(system.ProgramData, conda)
                && IsKeptThroughout(Path.GetDirectoryName(Path.GetDirectoryName(conda))!, ct),
            ct);

    /// <summary>
    /// Whether everything conda can run in <paramref name="prefix"/> is administrators' too. Level by level, so a
    /// folder is listed only after it passed, and nothing below it can then be replaced while it is read.
    /// </summary>
    private bool IsKeptThroughout(string prefix, CancellationToken ct)
    {
        IReadOnlyList<string> level = [prefix];

        while (level.Count > 0)
        {
            var judged = DiskBoundWork.Each(
                level,
                tuning,
                ListingBudget.Shared,
                folder => KeptFoldersIn(folder, ReferenceEquals(folder, prefix) ? DataFolders : NoFolders),
                ct);

            if (judged.Contains(null))
            {
                return false;
            }

            level = [.. judged.SelectMany(folders => folders!)];
        }

        return true;
    }

    /// <summary>
    /// The folders in one folder, less those <paramref name="leftOut"/>, or null where any entry in it is not
    /// administrators' or it will not be listed.
    /// </summary>
    private IReadOnlyList<string>? KeptFoldersIn(string folder, HashSet<string> leftOut)
    {
        if (FolderEntries.Of(folder) is not { } entries)
        {
            return null;
        }

        var folders = new List<string>();

        foreach (var entry in entries)
        {
            var isFolder = entry.Attributes.HasFlag(FileAttributes.Directory);

            if (isFolder && leftOut.Contains(entry.Name))
            {
                continue;
            }

            if (!machineWide.OnlyAdministratorsCanChangeEntry(entry.FullName))
            {
                return null;
            }

            if (isFolder)
            {
                folders.Add(entry.FullName);
            }
        }

        return folders;
    }

    private IEnumerable<string> UserPrefixes() => Prefixes(environment.UserProfile, environment.LocalAppData);

    private IEnumerable<string> AllUsersPrefixes() => Prefixes(system.ProgramData);

    private static IEnumerable<string> Prefixes(params string[] roots) =>
        roots.SelectMany(_ => Products, Path.Combine);

    private static IEnumerable<string> In(IEnumerable<string> prefixes) =>
        prefixes
            .Select(prefix => Path.Combine(prefix, "Scripts", "conda.exe"))
            .Where(LongPath.FileMayExistInDescribedDirectory);
}
