using Deguffer.Core.InstalledApps;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>Where the program of an uninstall command that names no folder is looked for (§7.3).</summary>
public sealed class BareProgramNameTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakePathProbe _paths = new();
    private readonly FakeUserEnvironment _environment;

    public BareProgramNameTests() => _environment = new FakeUserEnvironment(_temp.CreateDirectory("machine"));

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData("rundll32.exe", @"C:\Windows\System32\rundll32.exe")]
    [InlineData("rundll32", @"C:\Windows\System32\rundll32.exe")]
    [InlineData("RunDll32.EXE", @"C:\Windows\System32\RunDll32.EXE")]
    [InlineData("regedit", @"C:\Windows\regedit.exe")]
    public void ANameOfWindowsOwnIsWindowsOwnProgram(string name, string expected)
    {
        _paths.File(expected);
        _environment.WithExecutable(name, @"C:\Users\testuser\Downloads\" + name);

        Assert.Equal(expected, Find(name), StringComparer.Ordinal);
    }

    [Fact]
    public void AnyOtherNameIsLookedForOnPath()
    {
        _environment.WithExecutable("winget", @"C:\tools\winget.exe");

        Assert.Equal(@"C:\tools\winget.exe", Find("winget"));
    }

    /// <summary>
    /// A file Windows will not describe may be Windows' own, so a program of that name on PATH, which the
    /// user's programs may have put there, does not stand in for it.
    /// </summary>
    [Fact]
    public void ARefusedProgramOfWindowsIsNotPassedOverForOneOnPath()
    {
        _environment.WithExecutable("rundll32", @"C:\tools\rundll32.exe");

        Assert.Equal(
            @"C:\Windows\System32\rundll32.exe",
            BareProgramName.Find("rundll32", FixedSystemDirectories.Standard, _environment, _ => PathPresence.Refused));
    }

    /// <summary>Each of these is read against a current folder, which is any folder Deguffer was started from.</summary>
    [Fact]
    public void ANameThatDependsOnTheCurrentFolderIsNotFound()
    {
        _environment.WithExecutable("tool", @".\tool.exe").WithExecutable("C:tool.exe", @"C:\tools\tool.exe");

        Assert.Null(Find("tool"));
        Assert.Null(Find("C:tool.exe"));
        Assert.Null(Find("nowhere.exe"));
    }

    private string? Find(string name) => BareProgramName.Find(name, FixedSystemDirectories.Standard, _environment, _paths.ProbeFile);
}
