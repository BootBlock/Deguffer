using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// Everything <c>ccache --get-config cache_dir</c> reads to say where ccache keeps its cache, for
/// <see cref="ToolAnswerMemory"/>: <c>Config::read</c> in
/// <a href="https://github.com/ccache/ccache/blob/master/src/ccache/config.cpp">config.cpp</a>.
///
/// <para><b>Configuration.</b> <c>CCACHE_CONFIGPATH</c> names the only file read. Without it ccache reads
/// the system-wide <c>%ALLUSERSPROFILE%\ccache\ccache.conf</c>, then the <c>ccache.conf</c> in the first
/// of <c>CCACHE_DIR</c>, the folder the system-wide file named, <c>~\.ccache</c>,
/// <c>%LOCALAPPDATA%\ccache</c> and <c>%APPDATA%\ccache</c>, then the nearest <c>ccache.conf</c> in the
/// folder it runs in or any above it.</para>
///
/// <para><b>State.</b> The cache itself is <c>~\.ccache</c> where that folder exists, so the folder is
/// stamped.</para>
/// </summary>
internal static class CcacheInputs
{
    /// <param name="ccache">The executable asked.</param>
    /// <param name="cache">The cache folder it named, which can hold the configuration that was read.</param>
    /// <param name="environment">The account whose profile holds ccache's configuration.</param>
    /// <param name="variables">Every variable ccache is started with.</param>
    public static ToolInputs Of(string ccache, string cache, IUserEnvironment environment, IReadOnlyDictionary<string, string> variables)
    {
        List<string> files =
        [
            .. ToolProgram.Files(ccache),
            .. ToolInputs.InEachFolderUp(ToolInputs.WorkingDirectory(environment), CcacheProvider.ConfigurationFile),
        ];

        foreach (var profile in ToolInputs.FoldersFor(environment.UserProfile, "USERPROFILE", environment, variables))
        {
            files.Add(Path.Combine(profile, ".ccache"));
            files.Add(Path.Combine(profile, ".ccache", CcacheProvider.ConfigurationFile));
        }

        IEnumerable<string> roots =
        [
            .. ToolInputs.FoldersFor(environment.LocalAppData, "LOCALAPPDATA", environment, variables),
            .. ToolInputs.FoldersFor(environment.RoamingAppData, "APPDATA", environment, variables),
            .. ToolInputs.Named("ALLUSERSPROFILE", environment, variables),
        ];

        files.AddRange(roots.Select(static root => Path.Combine(root, "ccache", CcacheProvider.ConfigurationFile)));

        files.AddRange(((IEnumerable<string>)[cache, .. ToolInputs.Named(CcacheProvider.CacheVariable, environment, variables)])
            .Select(static folder => Path.Combine(folder, CcacheProvider.ConfigurationFile)));

        files.AddRange(ToolInputs.Named("CCACHE_CONFIGPATH", environment, variables));

        return new ToolInputs { Files = files };
    }
}
