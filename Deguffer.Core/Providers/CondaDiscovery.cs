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
            return new FoundConda(chosen, NotStarted: null);
        }

        string? notStarted = null;

        foreach (var conda in In(AllUsersPrefixes()))
        {
            if (machineWide.OnlyAdministratorsCanChange(system.ProgramData, conda))
            {
                return new FoundConda(conda, NotStarted: null);
            }

            notStarted ??= conda;
        }

        return new FoundConda(Program: null, notStarted);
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

/// <summary>What the search for conda found.</summary>
/// <param name="Program">The conda Deguffer starts, or null where there is none.</param>
/// <param name="NotStarted">
/// A conda that is there and is not started, because an account other than an administrator may have put it
/// there or changed it. Null where there is none, or where <paramref name="Program"/> is there to start.
/// </param>
internal sealed record FoundConda(string? Program, string? NotStarted);
