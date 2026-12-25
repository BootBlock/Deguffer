using System.Reflection;
using Deguffer.Core.Diagnostics;
using Deguffer.Testing;
using RuntimeArchitecture = System.Runtime.InteropServices.Architecture;

namespace Deguffer.Core.Tests;

/// <summary>
/// Copy details puts what the version card shows on the clipboard for a bug report, which is pasted
/// into a public issue, so it carries every field the card shows and nothing that names the user or
/// the machine. That the button puts it on the clipboard is observed by driving the page.
/// </summary>
public sealed class BuildIdentityTests
{
    private static readonly BuildIdentity Native = InventedBuild.Identity;

    /// <summary>
    /// Every build of <c>main</c> between two releases has the version of the last one, so a report
    /// has to name the commit, and the page keeps the short version as its headline.
    /// </summary>
    [Fact]
    public void TheCardLeavesOutTheCommitThatTheCopiedTextGives()
    {
        Assert.Equal("1.2.3-beta", Native.Version);
        Assert.Contains("1.2.3-beta+0123456789abcdef0123456789abcdef01234567", Native.ToClipboardText(), StringComparison.Ordinal);
    }

    /// <summary>A build made outside a repository has no commit to leave out.</summary>
    [Fact]
    public void AVersionWithNoCommitIsShownWhole() =>
        Assert.Equal("1.2.3", (Native with { FullVersion = "1.2.3" }).Version);

    /// <summary>The version comes from the assembly the caller names, whole, and the rights from the environment.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheIdentityIsReadFromTheProgramAndTheProcess(bool elevated)
    {
        using var temp = new TempDirectory();
        var program = typeof(BuildIdentityTests).Assembly;

        var environment = new FakeUserEnvironment(temp.Path);

        if (elevated)
        {
            environment.AsAdministrator();
        }

        var identity = BuildIdentity.Of(program, environment);

        Assert.Equal(program.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion, identity.FullVersion);
        Assert.Equal(Environment.OSVersion.Version, identity.WindowsVersion);
        Assert.Equal(elevated, identity.IsElevated);
        Assert.Null(identity.BuildDate);
    }

    [Fact]
    public void TheCopiedTextCarriesEveryFieldTheCardShows()
    {
        var text = Native.ToClipboardText();

        Assert.Equal(
            string.Join(
                Environment.NewLine,
                "Deguffer 1.2.3-beta+0123456789abcdef0123456789abcdef01234567",
                "Built: 2026-11-24",
                "Architecture: x64",
                "Windows: Windows 11 (10.0.26100)",
                "Scanning: By walking each location, without administrator rights"),
            text);
        Assert.All(
            [Native.Version, Native.ArchitectureText, Native.WindowsText, Native.ScanModeText],
            field => Assert.Contains(field, text, StringComparison.Ordinal));
    }

    /// <summary>A build run under emulation says so, because that is what a slow report most needs.</summary>
    [Fact]
    public void AForeignBuildNamesTheMachinesProcessorToo() =>
        Assert.Contains(
            "Architecture: x64, on an ARM64 processor",
            (Native with { Machine = RuntimeArchitecture.Arm64 }).ToClipboardText(),
            StringComparison.Ordinal);

    [Fact]
    public void AnElevatedProcessSaysItReadsTheFileTable() =>
        Assert.Contains(
            "Scanning: From the volume's file table, as administrator",
            (Native with { IsElevated = true }).ToClipboardText(),
            StringComparison.Ordinal);

    [Fact]
    public void AnUnstampedBuildSaysItsDateIsNotKnown()
    {
        var unstamped = Native with { BuildDate = null };

        Assert.Contains("Built: not known", unstamped.ToClipboardText(), StringComparison.Ordinal);
        Assert.Equal("not known", unstamped.BuildDateText);
    }

    /// <summary>Windows 11 reports itself as version 10.0, so only its build number tells the two apart.</summary>
    [Theory]
    [InlineData(19045, "Windows 10 (10.0.19045)")]
    [InlineData(21999, "Windows 10 (10.0.21999)")]
    [InlineData(22000, "Windows 11 (10.0.22000)")]
    [InlineData(26100, "Windows 11 (10.0.26100)")]
    public void WindowsIsNamedFromItsBuild(int build, string named) =>
        Assert.Equal(named, (Native with { WindowsVersion = new Version(10, 0, build, 0) }).WindowsText);

    /// <summary>
    /// Every field is built from a version, a date, two processor families, a version number and
    /// whether the process is elevated, so nothing that names a folder can reach the text.
    /// </summary>
    [Fact]
    public void TheCopiedTextHoldsNoPath()
    {
        var text = (Native with { Machine = RuntimeArchitecture.Arm64, IsElevated = true }).ToClipboardText();

        Assert.DoesNotContain(@"\", text, StringComparison.Ordinal);
        Assert.DoesNotContain("/", text, StringComparison.Ordinal);
        Assert.DoesNotContain("%", text, StringComparison.Ordinal);
    }

    /// <summary>A report that names the platform once names it as the copied lines do.</summary>
    [Fact]
    public void ThePlatformLineNamesWindowsThenTheArchitecture() =>
        Assert.Equal(
            "Windows 11 (10.0.26100), x64, on an ARM64 processor",
            (Native with { Machine = RuntimeArchitecture.Arm64 }).PlatformText);
}
