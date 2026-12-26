using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// No test holds a real route that hands Windows a whole volume or a cloud account, except where it
/// asks something that cannot change the machine.
///
/// <para><b>Read from the source, because the danger is a test that compiles.</b> The providers and
/// the executor no longer default to these routes, so a test gets one only by naming it or by building
/// the app's own provider list through <c>CleanupPlanner.CreateDefault</c>. This catches the name, and
/// the name of the native call behind the Recycle Bin route, which a test could otherwise hand to the
/// emptier's own constructor, and the loader behind the Disk Cleanup host, which a test could hand to
/// the host's. The real Recycle Bin route empties the bin of whoever runs the suite, the real Disk
/// Cleanup host can delete the previous Windows installation, and the real System Protection route removes
/// restore points. Either would sit one broken guard away
/// from doing that.</para>
/// </summary>
public sealed partial class TestAssemblySeamTests
{
    /// <summary>
    /// Every use a test may make, with how many times the file makes it, so a new use in an allowed
    /// file fails as well as a use anywhere else.
    ///
    /// <list type="bullet">
    /// <item><c>WindowsServicingTests</c> asks the real Disk Cleanup host to run and to survey a handler
    /// Windows never registers, so a broken guard reaches a registry lookup that finds nothing, and to
    /// survey, never to run, the <c>DownloadsFolder</c> handler it refuses, so a broken guard measures
    /// and clears nothing.</item>
    /// <item><c>CloudFilesTests</c> acts only on a sync root it registers in its own scratch
    /// folder.</item>
    /// </list>
    /// </summary>
    private static readonly SortedDictionary<string, int> Allowed = new(StringComparer.Ordinal)
    {
        ["Deguffer.Core.Tests/CloudFilesTests.cs: CloudFiles.Default"] = 1,
        ["Deguffer.Core.Tests/WindowsServicingTests.cs: DiskCleanupHandlers.Default"] = 3,
    };

    [Fact]
    public void NoTestHoldsARealDestructiveRouteOutsideTheAllowedCases()
    {
        var found = new SortedDictionary<string, int>(StringComparer.Ordinal);

        foreach (var file in TestSources())
        {
            var name = Path.GetRelativePath(SourceTree.RepositoryRoot, file).Replace('\\', '/');

            foreach (Match use in RealRoute().Matches(File.ReadAllText(file)))
            {
                var key = $"{name}: {Whitespace().Replace(use.Value, string.Empty)}";
                found[key] = found.GetValueOrDefault(key) + 1;
            }
        }

        Assert.Equal(Allowed, found);
    }

    /// <summary>
    /// Every C# file in a test project and in the shared test library, found by name so a test project
    /// added later is covered the moment it exists. This file is left out, because its list of allowed
    /// uses names the routes it forbids.
    /// </summary>
    private static IEnumerable<string> TestSources() =>
        TestProjects.SourcesWithFixtures()
            .Where(file => !string.Equals(Path.GetFullPath(file), Path.GetFullPath(ThisFile()), StringComparison.OrdinalIgnoreCase));

    private static string ThisFile([CallerFilePath] string path = "") => path;

    [GeneratedRegex(@"\b(?:(?:ShellRecycleBinEmptier|DiskCleanupHandlers|CloudFiles|WindowsUninstallRegistry|ShellUninstallLauncher|ShellStarter|WindowsSystemProtection)\s*\.\s*Default|ShellNative\s*\.\s*SHEmptyRecycleBin|WindowsVolumeCacheLoader\s*\.\s*Default|RestorePointCalls\s*\.\s*Remove)\b")]
    private static partial Regex RealRoute();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
