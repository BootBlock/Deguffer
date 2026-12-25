using System.Text.RegularExpressions;
using Deguffer.Core.Execution;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The README states what the program does to a reader who has not run it, so each figure and name in
/// it that the code also has is held to the code.
/// </summary>
public sealed partial class ReadmeTests
{
    private static readonly MarkdownGuide Readme = MarkdownGuide.AtRepositoryRoot("README.md");

    [Fact]
    public void EachNumberOfSourcesIsTheNumberThatShips()
    {
        using var temp = new TempDirectory();
        var shipped = CleanupPlanner.CreateDefault(
            liveTrees: FakeLiveTreeInspector.NothingLive,
            environment: new FakeUserEnvironment(temp.Path)).Providers.Count;

        var stated = SourceCount().Matches(Readme.Text).Select(match => int.Parse(match.Groups[1].ValueSpan)).ToList();

        Assert.NotEmpty(stated);
        Assert.All(stated, number => Assert.Equal(shipped, number));
    }

    [Fact]
    public void TheTierTableHasTheNameOnEachBadge()
    {
        var named = TierRow().Matches(Readme.Text).Select(match => match.Groups[1].Value);

        Assert.Equal(Enum.GetValues<SafetyTier>().Select(tier => $"{(int)tier}. {tier.ToDisplayName()}"), named);
    }

    [Fact]
    public void EachPictureIsInTheRepository()
    {
        var pictures = Picture().Matches(Readme.Text).Select(match => match.Groups[1].Value).ToList();

        Assert.NotEmpty(pictures);
        Assert.All(pictures, picture => Assert.True(File.Exists(Path.Combine(SourceTree.RepositoryRoot, picture)), $"{picture} does not exist."));
    }

    [GeneratedRegex(@"\b(\d+)\s+sources\b")]
    private static partial Regex SourceCount();

    [GeneratedRegex(@"^\| \*\*(\d\. [^*]+)\*\* \|", RegexOptions.Multiline)]
    private static partial Regex TierRow();

    [GeneratedRegex(@"!\[[^\]]*\]\(([^)]+)\)")]
    private static partial Regex Picture();
}
