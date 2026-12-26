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

    /// <param name="system">Where Windows is.</param>
    public AdministratorSurroundings(ISystemDirectories system)
    {
        Folder = NativeSystemTool.In(system, string.Empty).TrimEnd(Path.DirectorySeparatorChar);

        var windows = system.WindowsDirectory;
        TemporaryFolder = TemporaryFolderIn(windows);

        // The name the tool itself will find Windows' folder by, which is never the redirected one.
        var native = Path.Combine(windows, "System32");

        Variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ComSpec"] = Path.Combine(native, "cmd.exe"),
            ["OS"] = "Windows_NT",
            ["PATH"] = string.Join(Path.PathSeparator, native, windows, Path.Combine(native, "Wbem")),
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

    /// <summary>The folder Windows' tools are in, which is the folder one of them runs in.</summary>
    public string Folder { get; }

    /// <summary>
    /// Where the tool keeps its temporary files, and where Deguffer puts a file for it to read. Nobody but
    /// an administrator can move this folder or put another in its place.
    /// </summary>
    public string TemporaryFolder { get; }

    /// <summary>Every variable the tool starts with.</summary>
    public IReadOnlyDictionary<string, string> Variables { get; }

    /// <summary>Whether <paramref name="program"/> is directly in <see cref="Folder"/>.</summary>
    public bool Holds(string program) =>
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(program)), Folder, StringComparison.OrdinalIgnoreCase);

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
