using System.Reflection;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The notes in <c>docs/release-notes</c>, which <c>scripts/write-release-text.ps1</c> puts on the page of
/// each release. The release workflow stops for a version without notes. These hold what is written to
/// the rules of <c>docs/releasing.md</c> before a release is asked for.
/// </summary>
public sealed class ReleaseNotesTests
{
    private static readonly string Folder = Path.Combine(SourceTree.RepositoryRoot, "docs", "release-notes");

    private static readonly string[] Sections = ["Changed: read this first", "New", "Improved", "Corrected"];

    public static TheoryData<string> Files => [.. Directory.EnumerateFiles(Folder).Select(file => Path.GetFileName(file))];

    /// <summary>The file for a new version is added with the version, or before it.</summary>
    [Fact]
    public void TheDeclaredVersionOrALaterOneHasNotes()
    {
        var declared = typeof(SafetyTier).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        var newest = Files.Select(file => Numbers(file.Data)).Max();

        Assert.True(newest >= Numbers(declared), $"docs/release-notes has no notes for {declared} or a later version.");
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void TheSectionsAreTheOnesTheGuideNamesInItsOrder(string file)
    {
        Assert.Matches(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?\.md$", file);

        var headings = MarkdownGuide.At(Path.Combine(Folder, file)).Sections().Select(section => section.Heading).ToList();

        Assert.Equal(Sections[0], headings.FirstOrDefault());
        Assert.Equal(Sections.Where(headings.Contains), headings);
    }

    /// <summary>
    /// GitHub shows each line break of a release's text on its page, so an entry wrapped in the file is
    /// broken in the middle of a sentence there.
    /// </summary>
    [Theory]
    [MemberData(nameof(Files))]
    public void EachEntryIsOnOneLine(string file)
    {
        var lines = MarkdownGuide.At(Path.Combine(Folder, file)).Text.TrimEnd('\n').Split('\n');

        for (var i = 1; i < lines.Length; i++)
        {
            Assert.True(
                lines[i].Length == 0 || lines[i - 1].Length == 0 || lines[i].StartsWith("- ", StringComparison.Ordinal),
                $"{file} line {i + 1} continues the line above it: \"{lines[i]}\"");
        }
    }

    private static Version Numbers(string version) => Version.Parse(version.Replace(".md", "", StringComparison.Ordinal).Split('-', '+')[0]);
}
