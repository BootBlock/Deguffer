using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The build step that writes the third-party notices and About's component list (#1113, #1114), over
/// packages laid out as NuGet unpacks them. The licences ask for their text in each copy, so what is
/// held here is that a package with no known text stops the build, and is never left out in silence.
/// </summary>
public sealed class NoticeReaderTests : IDisposable
{
    private const string MitText = "The MIT License\r\n\r\nPermission is hereby granted, free\r\nof charge, to any person";
    private const string MicrosoftText = "MICROSOFT SOFTWARE LICENSE TERMS\nWINDOWS APP SDK";

    private static readonly LicencePhrase[] Licences =
    [
        new("MIT", "Permission is hereby granted, free of charge, to any person"),
        new("Microsoft Software License Terms", "MICROSOFT SOFTWARE LICENSE TERMS"),
    ];

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void AnUnnamedPackageIsCreditedUnderItsOwnId()
    {
        var component = Assert.Single(Reader().Read([Package("Some.New.Library", "<license type=\"expression\">MIT</license>", ("License.md", MitText))]));

        Assert.Equal("Some.New.Library", component.Name);
        Assert.Equal("MIT", component.Licence);
    }

    [Fact]
    public void APackageWithNoLicenceTextStopsTheBuild()
    {
        var bare = Package("Bare", "<license type=\"expression\">MIT</license>", ("THIRD-PARTY-NOTICES.TXT", "Someone else's notice"));

        var refused = Assert.Throws<InvalidDataException>(() => Reader().Read([bare]));

        Assert.Contains("Bare 1.2.3", refused.Message, StringComparison.Ordinal);
        Assert.Contains("\"MIT\"", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEmptyLicenceTextStopsTheBuild()
    {
        var blank = Package("Blank", "<license type=\"file\">license.txt</license>", ("license.txt", "\r\n"));

        Assert.Contains("Blank 1.2.3 is empty", Assert.Throws<InvalidDataException>(() => Reader().Read([blank])).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ALicenceTextOfNoKnownNameStopsTheBuild()
    {
        var odd = Package("Odd", "<license type=\"file\">license.txt</license>", ("license.txt", "You may do nothing."));

        Assert.Contains("Odd 1.2.3", Assert.Throws<InvalidDataException>(() => Reader().Read([odd])).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASupplementStandsForAPackageThatDeclaresTheLicenceItWasFoundFor()
    {
        var reader = Reader(supplements: [new("Bare", "http://example.com/terms", "the archive", File("terms.txt", MicrosoftText))]);

        var licence = Assert.Single(Assert.Single(reader.Read([Package("Bare", "<licenseUrl>http://example.com/terms</licenseUrl>")])).Licences);

        Assert.Equal(MicrosoftText, licence.Text);
        Assert.Equal("the archive", licence.Source);
    }

    /// <summary>A later version under other terms has a text nobody has read yet.</summary>
    [Fact]
    public void ASupplementDoesNotStandForAnotherLicence()
    {
        var reader = Reader(supplements: [new("Bare", "http://example.com/terms", "the archive", File("terms.txt", MicrosoftText))]);

        Assert.Throws<InvalidDataException>(() => reader.Read([Package("Bare", "<licenseUrl>http://example.com/new-terms</licenseUrl>")]));
    }

    [Fact]
    public void APackageThatOnlyBuildsTheAppIsNotCredited() =>
        Assert.Empty(Reader(buildOnly: ["Tools"]).Read([Package("Tools", "<licenseUrl>http://example.com/terms</licenseUrl>")]));

    /// <summary>A pack that was not resolved is a component that ships with no credit, so the build stops for it too.</summary>
    [Fact]
    public void ANameThatCoversNoPackageStopsTheBuild()
    {
        var reader = Reader(names: [new(".NET", ["Runtime.*"])]);

        Assert.Contains("\".NET\"", Assert.Throws<InvalidDataException>(() => reader.Read([])).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePartsOfAComponentAreCreditedOnceWithEachTextOnce()
    {
        const string Declares = "<license type=\"file\">license.txt</license>";
        var reader = Reader(names: [new("Windows App SDK", ["Sdk", "Sdk.*"])]);

        var component = Assert.Single(reader.Read(
        [
            Package("Sdk", Declares, ("license.txt", MicrosoftText), ("NOTICE.txt", "One")),
            Package("Sdk.Ui", Declares, ("license.txt", MicrosoftText), ("NOTICE.txt", "Two")),
        ]));

        Assert.Equal(["Sdk", "Sdk.Ui"], component.Packages.Select(package => package.Id));
        Assert.Equal(["Sdk", "Sdk.Ui"], Assert.Single(component.Licences).Packages);
        Assert.Equal(["One", "Two"], component.Notices.Select(notice => notice.Text));
    }

    [Fact]
    public void TheDocumentHasEachPackageAndEachTextAndNamesWhatTheMicrosoftTermsCover()
    {
        var document = NoticeText.Document(Reader().Read(
        [
            Package("Alpha", "<license type=\"file\">license.txt</license>", ("license.txt", MicrosoftText)),
            Package("Beta", "<license type=\"expression\">MIT</license>", ("License.md", MitText), ("NOTICE.txt", "Beta's own notice")),
        ]));

        Assert.Contains("The MIT licence covers the code of Deguffer.", document, StringComparison.Ordinal);
        Assert.Contains("used under the Microsoft terms in this file:\r\nAlpha.\r\n", document, StringComparison.Ordinal);
        Assert.Contains("\r\n  Alpha 1.2.3\r\n", document, StringComparison.Ordinal);
        Assert.Contains("\r\n  Beta 1.2.3\r\n", document, StringComparison.Ordinal);
        Assert.Contains("WINDOWS APP SDK", document, StringComparison.Ordinal);
        Assert.Contains(MitText, document, StringComparison.Ordinal);
        Assert.Contains("Beta's own notice", document, StringComparison.Ordinal);
    }

    [Fact]
    public void AboutsListNamesTheSameComponentsAndLicences()
    {
        var source = NoticeText.Source(Reader().Read(
            [Package("Alpha", "<license type=\"file\">license.txt</license>", ("license.txt", MicrosoftText))]));

        Assert.Contains("new(\"Alpha\", \"Microsoft Software License Terms\"),", source, StringComparison.Ordinal);
    }

    private static NoticeReader Reader(
        IEnumerable<string>? buildOnly = null,
        IEnumerable<NoticeName>? names = null,
        IEnumerable<LicenceSupplement>? supplements = null) =>
        new(buildOnly ?? [], names ?? [], Licences, supplements ?? []);

    private string File(string name, string text)
    {
        var path = Path.Combine(_temp.Path, name);
        System.IO.File.WriteAllText(path, text);
        return path;
    }

    private NoticePackage Package(string id, string declares, params (string Name, string Text)[] files)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_temp.Path, id)).FullName;

        System.IO.File.WriteAllText(
            Path.Combine(folder, $"{id}.nuspec"),
            $"<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><id>{id}</id>{declares}</metadata></package>");

        foreach (var (name, text) in files)
        {
            System.IO.File.WriteAllText(Path.Combine(folder, name), text);
        }

        return new(id, "1.2.3", folder);
    }
}
