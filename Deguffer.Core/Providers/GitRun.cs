using System.Collections.Frozen;
using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// How every git command Deguffer starts is run, so that how git's output is read, and which of the
/// variables Deguffer inherited git is given, are decided once.
///
/// <para><b>Git for Windows writes paths and configuration values in UTF-8, whatever the console's
/// code page.</b> Read in the console's code page, as a tool's output is by default, a non-ASCII path
/// <c>git ls-files</c> listed reached <see cref="TrackedFileCheck"/> in a code page such as 850 and
/// matched no candidate, so a directory holding tracked files under such a name read as holding none.
/// Only a process with a console reads that way: the app has none, while the benchmark and the test
/// host do.</para>
///
/// <para><b>git starts without the variables that tell it which repository, index and objects to
/// read.</b> git reads every one of these over <c>-C</c> and the repository it finds, and
/// <c>GIT_INDEX_FILE</c>, <c>GIT_OBJECT_DIRECTORY</c> and <c>GIT_COMMON_DIR</c> over
/// <c>--git-dir</c> and <c>--work-tree</c> as well, so a value Deguffer inherited from a script or a
/// tool that exported it for its own work sends the question to that work instead. Observed with git
/// 2.56 for Windows: an inherited <c>GIT_DIR</c> naming another repository, <c>GIT_WORK_TREE</c>
/// naming the folder above the repository, or <c>GIT_INDEX_FILE</c> naming a file that is not there,
/// made <c>ls-files</c> list nothing and exit 0, and a successful empty answer reads as "nothing tracked".
/// <c>GIT_COMMON_DIR</c> would hand Git LFS's prune another repository's refs to decide what to keep.</para>
///
/// <para>The list is the one git itself clears before it runs a command in another repository, as in
/// a submodule, and prints for <c>git rev-parse --local-env-vars</c>. It includes
/// <c>GIT_CONFIG_PARAMETERS</c> and <c>GIT_CONFIG_COUNT</c>, the settings a <c>git -c</c> further
/// up handed down, because those too were meant for that other work. The user's own configuration
/// files are read as ever.</para>
///
/// <para><b>git answers from its own files alone.</b> A repository's configuration can ask git to run a
/// file system monitor, and to check the signature of each commit it lists, and a partial clone
/// asks it to fetch what is missing. It can also ask git to show a change to a submodule as a comparison, for
/// which git starts a second git that follows the submodule's own settings, and to show a merge by merging again, for
/// which it starts the merge programs the settings name. Deguffer asks what git already
/// knows, so every command names all of them as off (<see cref="Settings"/>, <see cref="Set"/>), whatever
/// the repository or the user's own configuration says. git hands both on to the git-lfs it starts, and
/// to every git that starts in turn.</para>
/// </summary>
internal static class GitRun
{
    public const ToolOutputEncoding Output = ToolOutputEncoding.Utf8;

    /// <summary>The variables git starts without, as git 2.56 lists them.</summary>
    public static readonly FrozenSet<string> Unset = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "GIT_ALTERNATE_OBJECT_DIRECTORIES",
        "GIT_CONFIG",
        "GIT_CONFIG_PARAMETERS",
        "GIT_CONFIG_COUNT",
        "GIT_OBJECT_DIRECTORY",
        "GIT_DIR",
        "GIT_WORK_TREE",
        "GIT_IMPLICIT_WORK_TREE",
        "GIT_GRAFT_FILE",
        "GIT_INDEX_FILE",
        "GIT_NO_REPLACE_OBJECTS",
        "GIT_REPLACE_REF_BASE",
        "GIT_PREFIX",
        "GIT_SHALLOW_FILE",
        "GIT_COMMON_DIR");

    /// <summary>
    /// The settings every command is given before anything else, over the configuration git reads.
    ///
    /// <para>git has none for every submodule at once that Git LFS's own questions follow, so those are named one
    /// by one (<see cref="GitLfsSubmodules"/>).</para>
    ///
    /// <para>As arguments rather than through <c>GIT_CONFIG_COUNT</c>, which a git before 2.31 ignores in
    /// silence. <c>core.fsmonitor</c> is given empty rather than <c>false</c>, which a git before 2.36
    /// takes for the name of a monitor to run.</para>
    /// </summary>
    public const string Settings = "-c core.fsmonitor= -c log.showSignature=false -c diff.submodule=short -c log.diffMerges=separate";

    /// <summary>
    /// The variables every command starts with. <c>GIT_NO_LAZY_FETCH</c> is git's own switch for fetching
    /// what a partial clone lacks, and a git too old to know it is refused every protocol instead.
    /// </summary>
    public static readonly FrozenDictionary<string, string> Set = new Dictionary<string, string>
    {
        ["GIT_NO_LAZY_FETCH"] = "1",
        ["GIT_ALLOW_PROTOCOL"] = "none",
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Asks <paramref name="git"/> for <paramref name="command"/>. Every query Deguffer has for git is made
    /// here, so none is made without <see cref="Settings"/>.
    /// </summary>
    /// <param name="run"><see cref="Query"/>, or a query made from it.</param>
    public static Task<CommandOutcome> AskAsync(
        IProcessRunner runner,
        string git,
        string command,
        ToolRun run,
        CancellationToken ct) => runner.RunAsync(git, $"{Settings} {command}", run, ct);

    /// <summary>
    /// The argument that starts git in <paramref name="folder"/>. A drive's root ends in a <c>\</c>, which
    /// before the closing quote makes that quote part of the path, so git looks for a folder named after
    /// the rest of its own command line. It is named as the folder <c>.</c> there instead.
    /// </summary>
    public static string In(string folder) =>
        $"-C \"{folder}{(Path.EndsInDirectorySeparator(folder) ? "." : string.Empty)}\"";

    /// <summary>
    /// A read-only git query (<see cref="ToolRun.Query"/>) whose output is read as git writes it, and
    /// which starts without <see cref="Unset"/> and with <see cref="Set"/>.
    /// </summary>
    public static readonly ToolRun Query = ToolRun.Query.WritingIn(Output).Without(Unset).Setting(Set);
}
