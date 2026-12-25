using System.Diagnostics;
using Deguffer.App.Shell;
using Deguffer.Core.Diagnostics;
using Deguffer.Testing;

namespace Deguffer.App.Tests;

/// <summary>
/// What the program's own files say it is, as this build made them. The release workflow holds each
/// published package to the same (scripts/check-identity.ps1).
/// </summary>
public sealed class PublishedIdentityTests
{
    private static readonly string Program = typeof(App).Assembly.Location;

    /// <summary>Windows shows the description of the file as the program's name.</summary>
    [Fact]
    public void WindowsNamesTheProgramAsItsWindowDoes() =>
        Assert.Equal(DestinationNames.Application, FileVersionInfo.GetVersionInfo(Program).FileDescription);

    /// <summary>The build has to stamp the commit and the date, or every report leaves them out without a word.</summary>
    [Fact]
    public void TheProgramKnowsItsCommitAndItsDate()
    {
        using var temp = new TempDirectory();

        var identity = BuildIdentity.Of(typeof(App).Assembly, new FakeUserEnvironment(temp.Path));

        Assert.Matches(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?\+[0-9a-f]{40}$", identity.FullVersion);
        Assert.NotNull(identity.BuildDate);
    }

    /// <summary>The symbols beside each assembly put the line on each frame of a crash.log entry.</summary>
    [Theory]
    [InlineData("Deguffer.App.pdb")]
    [InlineData("Deguffer.Core.pdb")]
    public void TheDebugSymbolsAreBesideTheProgram(string symbols) =>
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(Program)!, symbols)));
}
