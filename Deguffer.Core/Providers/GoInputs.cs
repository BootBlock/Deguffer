using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// Everything <c>go env</c> reads to say where Go keeps its caches and workspaces, for
/// <see cref="ToolAnswerMemory"/>: <c>initEnvCache</c> in
/// <a href="https://github.com/golang/go/blob/master/src/cmd/go/internal/cfg/cfg.go">cfg.go</a>.
///
/// <para><b>Configuration.</b> The file <c>go env -w</c> writes, which <c>GOENV</c> moves, and
/// <c>go.env</c> in Go's root. Go names both in its answer. Every variable is in the fingerprint.</para>
///
/// <para><b>Code.</b> The program, and the root's <c>VERSION</c>. A <c>go.mod</c> or <c>go.work</c> in
/// the folder Go runs in or any above it can choose another toolchain, which has a root of its own, so
/// both names are declared in each of them, and the installed root is declared beside the one that
/// answered.</para>
/// </summary>
internal static class GoInputs
{
    /// <param name="go">The executable asked.</param>
    /// <param name="located">Go's answer, which names the files it read.</param>
    /// <param name="environment">Whose working folder Go runs in.</param>
    public static ToolInputs Of(string go, GoLocations located, IUserEnvironment environment)
    {
        var programs = ToolProgram.Files(go);

        // go.exe is in the root's bin.
        var roots = programs
            .Select(static program => Path.GetDirectoryName(Path.GetDirectoryName(program)))
            .Append(located.GoRoot)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase);

        return new ToolInputs
        {
            Files =
            [
                .. programs,
                .. roots.SelectMany(static root => new[] { Path.Combine(root, "go.env"), Path.Combine(root, "VERSION") }),
                .. new[] { located.SettingsFile, located.WorkFile }
                    .OfType<string>()
                    .Select(file => ToolInputs.Opened(file, environment))
                    .OfType<string>(),
                .. ToolInputs.InEachFolderUp(ToolInputs.WorkingDirectory(environment), "go.mod", "go.work"),
            ],
        };
    }
}
