using System.Text.RegularExpressions;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// A test that starts a real tool does it through <see cref="RealToolRunner"/>, so that the suite gives
/// one answer whoever runs it. The app's own runner gives a tool other rights than an administrator's
/// test has, which nobody sees until the suite runs on a build agent.
/// </summary>
public sealed partial class RealToolRunnerTests
{
    /// <summary>
    /// The tests about the app's own runner, and the one place that makes a runner for the rest, with how
    /// many times each does.
    /// </summary>
    private static readonly SortedDictionary<string, int> Allowed = new(StringComparer.Ordinal)
    {
        ["Deguffer.Core.Tests/OrdinaryRightsTests.cs"] = 1,
        ["Deguffer.Core.Tests/ProcessRunnerTests.cs"] = 1,
        ["Deguffer.Core.Tests/ToolAnswerMemoryTests.cs"] = 1,
        ["Deguffer.Testing/RealToolRunner.cs"] = 1,
    };

    [Fact]
    public void NoOtherTestStartsAToolThroughTheAppsOwnRunner()
    {
        var found = new SortedDictionary<string, int>(StringComparer.Ordinal);

        foreach (var file in TestProjects.SourcesWithFixtures())
        {
            var uses = OwnRunner().Count(File.ReadAllText(file));
            var name = Path.GetRelativePath(SourceTree.RepositoryRoot, file).Replace('\\', '/');

            if (uses > 0 && name != "Deguffer.Core.Tests/RealToolRunnerTests.cs")
            {
                found[name] = uses;
            }
        }

        Assert.Equal(Allowed, found);
    }

    [GeneratedRegex(@"(?<!\w)ProcessRunner\s*\.\s*Default\b|\bnew\s+ProcessRunner\s*\(|\bProcessRunner\s+\w+\([^)]*\)\s*=>\s*new\s*\(")]
    private static partial Regex OwnRunner();
}
