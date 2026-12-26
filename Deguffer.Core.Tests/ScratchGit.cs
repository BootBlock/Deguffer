using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// Repositories made by the git on this machine, and what <see cref="TrackedFileCheck"/> says about the one
/// folder each has a committed file in. Git is required rather than skipped when absent, because a test
/// that passes when git could not be found has proved nothing.
/// </summary>
internal static class ScratchGit
{
    public static readonly string Git = UserEnvironment.Current.FindExecutable("git")
        ?? throw new InvalidOperationException("These tests run a real git, and none was found on PATH.");

    /// <summary>
    /// Settings that keep the machine's own git configuration out of the scratch repository: an
    /// identity to commit with, no signing, and no line-ending conversion.
    /// </summary>
    private const string Isolated =
        "-c user.name=test -c user.email=test@example.com -c commit.gpgsign=false -c core.autocrlf=false";

    private static readonly ToolRun Fixture = ToolRun.Query.WritingIn(GitRun.Output).Without(GitRun.Unset);

    public static async Task AssertTrackedAsync(string repository)
    {
        var candidate = Path.Combine(repository, "obj");
        var findings = await CheckAsync(candidate);

        Assert.Equal([candidate], findings.Tracked);
        Assert.Empty(findings.Unanswered);
    }

    public static async Task AssertDeclinedAsync(string repository)
    {
        var candidate = Path.Combine(repository, "obj");
        var findings = await CheckAsync(candidate);

        Assert.Equal([candidate], findings.Unanswered);
        Assert.Empty(findings.Tracked);
    }

    public static async Task AssertNothingTrackedAsync(string repository)
    {
        var findings = await CheckAsync(Path.Combine(repository, "obj"));

        Assert.Empty(findings.Unanswered);
        Assert.Empty(findings.Tracked);
        Assert.Empty(findings.Unasked);
    }

    private static Task<TrackedFileFindings> CheckAsync(string candidate) =>
        new TrackedFileCheck(new FakeUserEnvironment(Path.GetPathRoot(candidate)!).WithExecutable("git", Git), RealToolRunner.Default)
            .FindTrackedAsync([candidate], TestContext.Current.CancellationToken);

    /// <summary>Make <paramref name="root"/> a repository with one committed file in its <paramref name="folder"/>.</summary>
    public static async Task<string> RepositoryAsync(string root, string folder = "obj")
    {
        Directory.CreateDirectory(Path.Combine(root, folder));
        File.WriteAllText(Path.Combine(root, folder, "committed.props"), "<Project />");
        await RunAsync(root, "init --quiet --template=");
        await RunAsync(root, $"add --force {folder}");
        await RunAsync(root, "commit --quiet -m fixture");
        return root;
    }

    /// <summary>Run git in <paramref name="repository"/>, which must succeed.</summary>
    public static async Task RunAsync(string repository, string arguments)
    {
        var outcome = await AskAsync(repository, arguments);

        Assert.True(outcome.Succeeded, $"git {arguments} failed: {outcome.StandardError}");
    }

    /// <summary>
    /// What git answers in <paramref name="repository"/>, whether it succeeds or not. Run without
    /// <see cref="GitRun.Set"/>, which a fixture that clones cannot be made with.
    /// </summary>
    public static Task<CommandOutcome> AskAsync(string repository, string arguments) =>
        RealToolRunner.Default.RunAsync(Git, $"{Isolated} -C \"{repository}\" {arguments}", Fixture, TestContext.Current.CancellationToken);
}
