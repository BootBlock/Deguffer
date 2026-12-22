using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// The code behind a Python console script such as <c>pip.exe</c>, <c>hf.exe</c> or <c>conan.exe</c>,
/// for a tool's <see cref="ToolInputs"/>: a different release of the package can answer differently.
///
/// <para>The launcher, the interpreter it names, the prefix's <c>site-packages</c> (an upgrade renames
/// the package's <c>dist-info</c> folder there) and the user site under <c>%APPDATA%\Python</c> (a
/// <c>pip install --user</c> there takes precedence).</para>
/// </summary>
/// <param name="Inputs">What is read to run the script.</param>
/// <param name="Prefix">The interpreter's <c>sys.prefix</c>, or null where the launcher names no interpreter.</param>
internal readonly record struct PythonProgramInputs(ToolInputs Inputs, string? Prefix)
{
    /// <summary>
    /// Where the launcher names no interpreter (a <c>.bat</c>, a program frozen into one executable, or a
    /// file Windows refused), the prefix is unknown, and so is the code that answers. A relative path is
    /// never read and always reads as refused (<see cref="InputStamp.Of(string)"/>), so naming one makes
    /// the fingerprint incomplete and the answer is never kept, which is what an unknown input must do.
    /// </summary>
    private const string UnknownPrefix = "sys.prefix of a launcher that names no interpreter";

    /// <summary>
    /// The user site's layout is <c>Python\PythonXY\site-packages\&lt;distribution&gt;</c>, so three
    /// levels reach the folder an install or an upgrade adds or renames.
    /// </summary>
    private const int UserSiteDepth = 3;

    /// <param name="launcher">The console script asked.</param>
    /// <param name="environment">The account whose roaming profile holds the user site.</param>
    public static PythonProgramInputs Of(string launcher, IUserEnvironment environment)
    {
        var userSite = new ListedFolder(Path.Combine(environment.RoamingAppData, "Python"), UserSiteDepth);

        if (DistlibLauncher.InterpreterOf(launcher) is not { } interpreter || Path.GetDirectoryName(interpreter) is not { } folder)
        {
            return new(new ToolInputs { Files = [launcher, UnknownPrefix], Folders = [userSite] }, Prefix: null);
        }

        // Python takes a pyvenv.cfg beside its folder's parent as a virtual environment rooted
        // there, so creating or removing that file moves the prefix itself. A marker Windows
        // refuses to describe leaves the prefix unknown; it is declared below, and its refused
        // stamp keeps the fingerprint incomplete, so whichever prefix is read here is never kept.
        var venvMarker = Path.Combine(Path.GetDirectoryName(folder) ?? folder, "pyvenv.cfg");
        var prefix = LongPath.ProbeFile(venvMarker) is PathPresence.Present ? Path.GetDirectoryName(folder) ?? folder : folder;

        return new(
            new ToolInputs
            {
                Files = [launcher, interpreter, venvMarker, Path.Combine(prefix, "pyvenv.cfg")],
                Folders = [userSite, new ListedFolder(Path.Combine(prefix, "Lib", "site-packages"))],
            },
            prefix);
    }
}
