namespace Deguffer.Core.Tests;

/// <summary>
/// A link opens through the shell starter, which gives the browser the rights the user's own programs
/// have. One that carries its own address is opened by Windows with the rights Deguffer has.
/// </summary>
public sealed class DesignLinkTests
{
    [Fact]
    public void NoLinkOpensItsOwnAddress()
    {
        var links = ShellMarkup.Files.SelectMany(file => file.Document.Descendants(), (file, element) => (file, element)).ToList();

        Assert.Contains(links, link => link.element.Attribute("Click")?.Value == "OnOpenLink");
        Assert.DoesNotContain(links, link => link.element.Attribute("NavigateUri") is not null);
    }
}
