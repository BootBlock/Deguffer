using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The variables every git Deguffer starts is started without, against the git on this machine, and the
/// folder it is started in.
///
/// <para>Git is required rather than skipped when absent, because a test that passes when git could
/// not be found has proved nothing.</para>
/// </summary>
public sealed class GitRunTests
{
    private static readonly string Git = UserEnvironment.Current.FindExecutable("git")
        ?? throw new InvalidOperationException("These tests run a real git, and none was found on PATH.");

    /// <summary>
    /// The list is the one git clears before it runs a command in another repository. A later git that
    /// adds a variable to it fails this test, rather than leaving Deguffer's git open to that variable.
    /// </summary>
    [Fact]
    public async Task UnsetsEveryVariableGitTreatsAsNamingARepository()
    {
        var outcome = await RealToolRunner.Default
            .RunAsync(Git, "rev-parse --local-env-vars", GitRun.Query, TestContext.Current.CancellationToken);

        Assert.True(outcome.Succeeded, outcome.Message);

        var listed = outcome.StandardOutput.Split(
            ["\r\n", "\n"],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Assert.Equal(listed.Order(StringComparer.Ordinal), GitRun.Unset.Order(StringComparer.Ordinal));
    }

    /// <summary>No <c>\</c> stands before the closing quote, where it would make the quote part of the path.</summary>
    [Theory]
    [InlineData(@"S:\", @"-C ""S:\.""")]
    [InlineData(@"C:\Source\repo", @"-C ""C:\Source\repo""")]
    public void NamesTheFolderSoThatADriveRootEndsAtItsQuote(string folder, string argument) =>
        Assert.Equal(argument, GitRun.In(folder));

    [Fact]
    public async Task AsksWhichRepositoryIsReadAtADriveRootWithoutLosingTheRestOfTheCommand()
    {
        var runner = new FakeProcessRunner().ReadingTheRepositoryAsked(Git);

        await GitRepositoryBound.HoldsAsync(runner, Git, @"S:\", @"S:\.git", GitRun.Query, TestContext.Current.CancellationToken);

        Assert.StartsWith(GitRun.Settings + @" -C ""S:\."" rev-parse ", Assert.Single(runner.Invocations).Arguments, StringComparison.Ordinal);
    }
}
