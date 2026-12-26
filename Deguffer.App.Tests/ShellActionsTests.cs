using Deguffer.App.Shell;
using Deguffer.Core.Starting;
using Deguffer.Testing;

namespace Deguffer.App.Tests;

/// <summary>What Explore and the Startup page hand to the shell, and what a reader is told when it is not opened.</summary>
public sealed class ShellActionsTests
{
    private const string Item = @"C:\Users\testuser\Documents\a plan.txt";

    private readonly FakeShellStarter _shell = new();

    private ShellActions Actions => new(_shell, FixedSystemDirectories.Standard);

    [Fact]
    public async Task AnItemOpensInItsOwnFolder()
    {
        Assert.Null(await Actions.OpenAsync(Item));

        Assert.Equal([new ShellStart(Item, string.Empty, @"C:\Users\testuser\Documents", AfterStart.LeftRunning)], _shell.Opened);
    }

    /// <summary>By its full path, because the shell looks for a bare name in the current folder first.</summary>
    [Fact]
    public async Task AnItemIsShownByWindowsOwnExplorer()
    {
        Assert.Null(await Actions.RevealAsync(Item, isDirectory: false));
        Assert.Null(await Actions.RevealAsync(@"C:\Users\testuser", isDirectory: true));

        Assert.All(_shell.Opened, start => Assert.Equal(@"C:\Windows\explorer.exe", start.File));
        Assert.Equal([$"/select,\"{Item}\"", "\"C:\\Users\\testuser\""], _shell.Opened.Select(start => start.Arguments));
    }

    [Fact]
    public async Task PropertiesAndAddressesGoThroughTheSameShell()
    {
        Assert.Null(await Actions.PropertiesAsync(Item));
        Assert.Null(await Actions.OpenAsync(new Uri("ms-settings:startupapps")));
        Assert.Null(await Actions.OpenAsync(new Uri("https://example.com/?tab=one")));

        Assert.Equal(
            [
                new ShellStart(Item, string.Empty, @"C:\Windows", AfterStart.LeftRunning) { Verb = ShellVerb.Properties },
                new ShellStart("ms-settings:startupapps", string.Empty, @"C:\Windows", AfterStart.LeftRunning),
                new ShellStart("https://example.com/?tab=one", string.Empty, @"C:\Windows", AfterStart.LeftRunning),
            ],
            _shell.Opened);
    }

    [Fact]
    public async Task ARefusalIsSaidInTheWordsItCameWith()
    {
        var actions = new ShellActions(new FakeShellStarter { Outcome = new ShellStartOutcome.Refused("Not there.") }, FixedSystemDirectories.Standard);

        Assert.Equal("Not there.", await actions.OpenAsync(Item));
    }

    [Fact]
    public async Task ADeclinedPromptIsSaid()
    {
        var actions = new ShellActions(new FakeShellStarter { Outcome = new ShellStartOutcome.Declined() }, FixedSystemDirectories.Standard);

        Assert.NotNull(await actions.OpenAsync(Item));
    }
}
