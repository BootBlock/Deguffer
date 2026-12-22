using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// Everything <c>bun --version</c> and <c>bun pm cache</c> read to say which Bun this is and where its
/// install cache is, for <see cref="ToolAnswerMemory"/>.
///
/// <para><b>Configuration.</b> <c>.bunfig.toml</c> in <c>%XDG_CONFIG_HOME%</c> or the profile
/// (<a href="https://bun.com/docs/runtime/bunfig">bunfig.toml</a>), and <c>.npmrc</c> in the profile. A
/// <c>bun pm</c> command moves to the folder holding the nearest <c>package.json</c>, so that file,
/// <c>bunfig.toml</c>, <c>.npmrc</c> and the <c>.env</c> files Bun loads variables from
/// (<a href="https://bun.com/docs/runtime/env">.env</a>) are declared in the folder it runs in and every
/// one above it. <c>BUN_INSTALL_CACHE_DIR</c>, <c>BUN_INSTALL</c> and the rest are in the fingerprint
/// with every other variable.</para>
///
/// <para><b>Code.</b> The program, and the Bun an npm-installed shim starts from the
/// <c>node_modules</c> beside it. The version decides whether anything is offered, so an upgrade must
/// ask again.</para>
/// </summary>
internal static class BunInputs
{
    private static readonly string[] ProjectFiles =
    [
        "package.json", "bunfig.toml", ".npmrc",
        ".env", ".env.local",
        ".env.development", ".env.development.local",
        ".env.production", ".env.production.local",
        ".env.test", ".env.test.local",
    ];

    /// <param name="bun">The executable asked.</param>
    /// <param name="environment">The account whose profile holds Bun's configuration.</param>
    /// <param name="variables">Every variable Bun is started with.</param>
    public static ToolInputs Of(string bun, IUserEnvironment environment, IReadOnlyDictionary<string, string> variables)
    {
        List<string> files =
        [
            .. ToolProgram.Files(bun),
            .. ToolInputs.InEachFolderUp(ToolInputs.WorkingDirectory(environment), ProjectFiles),
        ];

        if (Path.GetDirectoryName(bun) is { } beside)
        {
            var package = Path.Combine(beside, "node_modules", "bun");
            files.Add(Path.Combine(package, "package.json"));
            files.Add(Path.Combine(package, "bin", "bun.exe"));
        }

        foreach (var home in (IEnumerable<string>)
                 [
                     .. ToolInputs.FoldersFor(environment.UserProfile, "USERPROFILE", environment, variables),
                     .. ToolInputs.Named("HOME", environment, variables),
                     .. ToolInputs.Named("XDG_CONFIG_HOME", environment, variables),
                 ])
        {
            files.Add(Path.Combine(home, ".bunfig.toml"));
            files.Add(Path.Combine(home, ".npmrc"));
        }

        return new ToolInputs { Files = files };
    }
}
