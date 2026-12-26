using System.Xml.Linq;
using Deguffer.Testing;

namespace Deguffer.App.Tests;

/// <summary>
/// The SDK lets a project reference the self-contained App only when it knows the project is a test
/// project. The test package says so after a restore, and Visual Studio evaluates the project before
/// one, so the project has to say it too. A command-line build restores first and cannot show the fault.
/// </summary>
public sealed class TestProjectDeclarationTests
{
    [Fact]
    public void ThisProjectSaysItIsATestProjectWithoutItsPackages()
    {
        var project = XDocument.Load(
            Path.Combine(SourceTree.RepositoryRoot, "Deguffer.App.Tests", "Deguffer.App.Tests.csproj"));

        var declaration = Assert.Single(project.Descendants("IsTestProject"));

        Assert.Equal("true", declaration.Value);
        Assert.DoesNotContain(declaration.AncestorsAndSelf(), element => element.Attribute("Condition") is not null);
    }
}
