using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>Where Go keeps things, and for each cache whether Go itself is what said so.</summary>
/// <param name="BuildCache">
/// <c>GOCACHE</c>, or the documented default where <c>go env</c> did not run or gave nothing
/// usable on that line.
/// </param>
/// <param name="ModuleCache">
/// <c>GOMODCACHE</c>, or the documented one inside the first workspace on the same terms.
/// </param>
/// <param name="GoPaths">Every workspace <c>GOPATH</c> lists, in Go's order. Never empty.</param>
/// <param name="GoRoot"><c>GOROOT</c>, whose <c>go.env</c> holds settings of its own, or null where Go did not say.</param>
/// <param name="SettingsFile"><c>GOENV</c> as Go printed it, the file <c>go env -w</c> writes, or null where Go reads none.</param>
/// <param name="WorkFile"><c>GOWORK</c> as Go printed it, the <c>go.work</c> in use, or null where there is none.</param>
internal sealed record GoLocations(
    AskedLocation BuildCache,
    AskedLocation ModuleCache,
    IReadOnlyList<string> GoPaths,
    string? GoRoot,
    string? SettingsFile,
    string? WorkFile)
{
    /// <summary>
    /// The variables asked for in one <c>go env</c> invocation, in the order the answers come back. The
    /// first three are the locations. The rest name the files Go read to give them, so
    /// <see cref="GoInputs"/> declares the files Go used rather than ones worked out beside it.
    /// </summary>
    private static readonly string[] QueriedVariables = ["GOCACHE", "GOMODCACHE", "GOPATH", "GOROOT", "GOENV", "GOWORK"];

    /// <summary>The question, as Go's arguments.</summary>
    public static readonly string Query = "env " + string.Join(' ', QueriedVariables);

    /// <summary>
    /// Whether Go named both caches and its own root, so nothing here is a default and every file that
    /// decided the answer is known. Only such an answer is remembered.
    /// </summary>
    public bool Answered => BuildCache.Answered && ModuleCache.Answered && GoRoot is not null;

    /// <summary>
    /// Ask Go where it keeps things. <c>go env</c> given several names prints one value per line in
    /// the order it was asked, so the answers are read positionally — and a line that is not a
    /// rooted path is treated as no answer at all, which is what an unset or disabled value looks
    /// like.
    /// </summary>
    public static async Task<GoLocations> AskAsync(
        IProcessRunner runner, string go, string defaultBuildCache, string defaultGoPath, CancellationToken ct)
    {
        var outcome = await runner.RunAsync(go, Query, ToolRun.Query, ct).ConfigureAwait(false);

        var reported = outcome.Succeeded
            ? outcome.StandardOutput.Split('\n', StringSplitOptions.TrimEntries)
            : [];

        var workspaces = Workspaces(reported, defaultGoPath);

        return new GoLocations(
            AskedLocation.Of(Reported(reported, 0), defaultBuildCache),

            // Go's own default for a list: the module cache is pkg\mod in the first workspace.
            AskedLocation.Of(Reported(reported, 1), ModuleCacheIn(workspaces[0])),
            workspaces,
            Reported(reported, 3),
            FileNamed(reported, 4),
            FileNamed(reported, 5));
    }

    /// <summary>
    /// The workspaces <c>GOPATH</c> names, in Go's order.
    ///
    /// <para><b>A list, not a path.</b> On Windows <c>GOPATH</c> is separated by semicolons, and
    /// <c>go env</c> prints it as it was set, so a machine with two workspaces answers with one line
    /// that names no directory. Read whole, that line gave the plan a <c>bin</c> and a <c>src</c>
    /// that do not exist to assert, and gave Explore a workspace to refuse that matches nothing, so
    /// neither route protected either workspace.</para>
    ///
    /// <para>An entry that is not a rooted path is no answer, as a whole line is for the other
    /// variables, and a list with no usable entry falls back to the documented default.</para>
    /// </summary>
    private static string[] Workspaces(string[] lines, string defaultGoPath)
    {
        string[] listed = lines.Length > 2
            ?
            [
                .. lines[2]
                    .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(Path.IsPathRooted),
            ]
            : [];

        return listed.Length > 0 ? listed : [defaultGoPath];
    }

    /// <summary>Where Go puts the module cache in a workspace when <c>GOMODCACHE</c> is unset.</summary>
    public static string ModuleCacheIn(string workspace) => Path.Combine(workspace, "pkg", "mod");

    private static string? Reported(string[] lines, int index) =>
        index < lines.Length && Path.IsPathRooted(lines[index]) ? lines[index] : null;

    /// <summary>
    /// The file one line names, or null where Go reads none. A relative name is kept, because Go opens it
    /// from the folder it runs in: dropped, the file would decide the answer and nothing would watch it.
    /// </summary>
    private static string? FileNamed(string[] lines, int index) =>
        index < lines.Length && lines[index] is not ("" or "off") ? lines[index] : null;

    /// <summary>
    /// The workspaces are compared by content, which a record compares by reference.
    /// <see cref="ToolAnswerMemory"/> trusts an answer only once the next ask gives an equal one.
    /// </summary>
    public bool Equals(GoLocations? other) =>
        other is not null
        && BuildCache == other.BuildCache
        && ModuleCache == other.ModuleCache
        && GoRoot == other.GoRoot
        && SettingsFile == other.SettingsFile
        && WorkFile == other.WorkFile
        && GoPaths.SequenceEqual(other.GoPaths, StringComparer.Ordinal);

    public override int GetHashCode() => HashCode.Combine(BuildCache, ModuleCache, GoPaths.Count, GoRoot, SettingsFile, WorkFile);
}
