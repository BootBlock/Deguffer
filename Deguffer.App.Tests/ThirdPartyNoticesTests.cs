using System.Text.Json;
using Deguffer.App.Shell;

namespace Deguffer.App.Tests;

/// <summary>
/// The app as this build made it: its notices file and About's list, held to the libraries that the
/// SDK's own deps.json says it includes, so a library the build step missed fails here (#1114).
/// The release workflow holds each published package to the same (scripts/check-notices.ps1).
/// </summary>
public sealed class ThirdPartyNoticesTests
{
    private static readonly string[] Notices = [.. File.ReadLines(ThirdPartyNotices.NoticesPath).Select(line => line.Trim())];

    [Fact]
    public void EveryLibraryTheAppIncludesIsInTheNotices()
    {
        var included = Included();

        Assert.NotEmpty(included);
        Assert.Empty(included.Except(Notices, StringComparer.Ordinal));
    }

    /// <summary>
    /// The SDK resolves the runtime packs of ASP.NET and Windows Forms too, which the app does not include.
    /// Held by component and not by package, because deps.json leaves out a package of native files alone.
    /// </summary>
    [Fact]
    public void EveryComponentInTheNoticesHasALibraryTheAppIncludes()
    {
        var included = Included();
        var components = Notices.Index()
            .Where(line => line.Item == "Packages:")
            .Select(line => Notices.Skip(line.Index + 1).TakeWhile(package => package.Length > 0).ToArray())
            .ToArray();

        Assert.Equal(ThirdPartyNotices.Components.Count, components.Length);
        Assert.All(components, packages => Assert.NotEmpty(packages.Intersect(included, StringComparer.Ordinal)));
    }

    [Fact]
    public void AboutListsTheComponentsOfTheNoticesAndNoOther() =>
        Assert.Equal(
            ThirdPartyNotices.Components.Select((component, index) => $"{index + 1}. {component.Name}: {component.Licence}"),
            Notices.SkipWhile(line => !line.StartsWith("1. ", StringComparison.Ordinal)).TakeWhile(line => line.Length > 0));

    /// <summary>
    /// The parts that ship under terms of their own: the runtime, which no project references, and what
    /// the Windows App SDK brings in (#1114).
    /// </summary>
    [Theory]
    [InlineData(".NET", "MIT")]
    [InlineData("WebView2", "BSD 3-Clause")]
    [InlineData("Win2D", "Microsoft Software License Terms")]
    [InlineData("Windows App SDK", "Microsoft Software License Terms")]
    [InlineData("Windows ML", "Microsoft Software License Terms")]
    [InlineData("Windows SDK", "Microsoft Software License Terms")]
    public void AComponentIsCreditedUnderItsOwnLicence(string name, string licence) =>
        Assert.Equal(licence, Assert.Single(ThirdPartyNotices.Components, component => component.Name == name).Licence);

    [Fact]
    public void DeguffersOwnLicenceShipsWithIt() =>
        Assert.StartsWith("MIT License", File.ReadAllText(ThirdPartyNotices.LicencePath), StringComparison.Ordinal);

    /// <summary>The packages deps.json names, as the notices write them.</summary>
    private static string[] Included()
    {
        using var dependencies = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Deguffer.App.deps.json")));

        // A project is Deguffer's own code. A reference is an assembly out of a package that is listed too.
        return [.. dependencies.RootElement.GetProperty("libraries").EnumerateObject()
            .Where(library => library.Value.GetProperty("type").GetString() is "package" or "runtimepack")
            .Select(library => library.Name.Replace("runtimepack.", "", StringComparison.Ordinal).Replace('/', ' '))];
    }
}
