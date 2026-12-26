namespace Deguffer.Core.Safety;

/// <summary>
/// What a Windows tool started with administrator rights is given to work in: Windows' own folders and
/// variables, and nothing the user's programs may change.
///
/// <para>Deguffer's own environment holds the user's variables, its temporary folder is in the user's
/// profile, and so is the folder every other tool runs in. A program looks in all three for code to
/// load: DISM unpacks the libraries it runs into the temporary folder. The tool's rights are only as
/// safe as what it loads.</para>
/// </summary>
internal sealed class AdministratorSurroundings
{
    public static AdministratorSurroundings Current { get; } = new(SystemDirectories.Current);

    /// <summary>The folder Windows' tools are in, by the name this process reaches it by.</summary>
    private readonly string _tools;

    /// <param name="system">Where Windows is.</param>
    public AdministratorSurroundings(ISystemDirectories system)
    {
        _tools = NativeSystemTool.In(system, string.Empty).TrimEnd(Path.DirectorySeparatorChar);
        Folder = NativeSystemTool.StartFolder(system);

        var windows = system.WindowsDirectory;
        TemporaryFolder = TemporaryFolderIn(windows);

        Variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ComSpec"] = Path.Combine(Folder, "cmd.exe"),
            ["OS"] = "Windows_NT",
            ["PATH"] = string.Join(Path.PathSeparator, Folder, windows, Path.Combine(Folder, "Wbem")),
            ["PATHEXT"] = ".COM;.EXE",
            ["ProgramData"] = system.ProgramData,
            ["ProgramFiles"] = system.ProgramFiles,
            ["SystemDrive"] = system.SystemDrive.TrimEnd(Path.DirectorySeparatorChar),
            ["SystemRoot"] = windows,
            ["TEMP"] = TemporaryFolder,
            ["TMP"] = TemporaryFolder,
            ["windir"] = windows,
        };
    }

    /// <summary>The folder the tool runs in, which is the one Windows' tools are in.</summary>
    public string Folder { get; }

    /// <summary>
    /// Where the tool keeps its temporary files, and where Deguffer puts a file for it to read. Nobody but
    /// an administrator can move this folder or put another in its place.
    /// </summary>
    public string TemporaryFolder { get; }

    /// <summary>Every variable the tool starts with.</summary>
    public IReadOnlyDictionary<string, string> Variables { get; }

    /// <summary>Whether <paramref name="program"/> is one of the tools directly in Windows' system folder.</summary>
    public bool Holds(string program) =>
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(program)), _tools, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <c>SystemTemp</c>, which only the system and administrators can open. A Windows that does not have
    /// it yet gives its own services <c>Temp</c>.
    /// </summary>
    private static string TemporaryFolderIn(string windows)
    {
        var kept = Path.Combine(windows, "SystemTemp");

        return LongPath.ProbeDirectory(kept) is PathPresence.Absent ? Path.Combine(windows, "Temp") : kept;
    }
}
