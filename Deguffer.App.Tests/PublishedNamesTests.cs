using System.Text.RegularExpressions;
using Deguffer.App.Shell;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.App.Tests;

/// <summary>
/// The README and the issue forms are read beside the program, so they use the names that it shows:
/// <see cref="DestinationNames"/> for a page and <see cref="SafetyTierExtensions.ToDisplayName"/> for a tier.
/// </summary>
public sealed partial class PublishedNamesTests
{
    private static readonly string[] Pages = [.. Enum.GetValues<Destination>().Select(DestinationNames.Of)];

    [Theory]
    [InlineData("bug_report.yml")]
    [InlineData("feature_request.yml")]
    public void AFormListsEachPageInTheOrderOfTheRail(string form) =>
        Assert.Equal(Pages, Options(form).Intersect(Pages));

    /// <summary>Settings and About have no section of their own there.</summary>
    [Fact]
    public void TheReadmeDescribesEachPage()
    {
        var described = PageEntry().Matches(Read("README.md")).Select(match => match.Groups[1].Value);

        Assert.Equal(Pages.Except([DestinationNames.Of(Destination.Settings), DestinationNames.Of(Destination.About)]), described);
    }

    /// <summary>A form may add the name an earlier version showed, in brackets.</summary>
    [Fact]
    public void TheDeletionFormHasEachTierWithTheNameOnItsBadge()
    {
        var offered = Options("unexpected_deletion.yml").Where(option => option.StartsWith("Tier ", StringComparison.Ordinal));

        Assert.Equal(
            Enum.GetValues<SafetyTier>().Select(tier => $"Tier {(int)tier}: {tier.ToDisplayName()}"),
            offered.Select(option => option.Split(" (")[0]));
    }

    private static IEnumerable<string> Options(string form) =>
        FormOption().Matches(Read(".github", "ISSUE_TEMPLATE", form)).Select(match => match.Groups[1].Value);

    private static string Read(params string[] path) =>
        File.ReadAllText(Path.Combine([SourceTree.RepositoryRoot, .. path])).ReplaceLineEndings("\n");

    [GeneratedRegex(@"^ {8}- ""?([^""\n]+)""?$", RegexOptions.Multiline)]
    private static partial Regex FormOption();

    [GeneratedRegex(@"^- \[([^\]]+)\]\(#", RegexOptions.Multiline)]
    private static partial Regex PageEntry();
}
