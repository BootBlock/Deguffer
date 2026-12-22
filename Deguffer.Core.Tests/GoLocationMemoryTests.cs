using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>Go's answer about its caches and workspaces, as <see cref="GoInputs"/> declares what it read.</summary>
public sealed class GoLocationMemoryTests() : RowLocationMemoryTests("go")
{
    protected override int StartsPerAsk => 1;

    protected override bool PlanReadsTheMemory => true;

    private string BuildCache => Path.Combine(Environment.LocalAppData, "go-build");

    private string Workspace => Path.Combine(Environment.UserProfile, "go");

    private string GoRoot { get; set; } = "";

    private string DefaultSettingsFile => Path.Combine(Environment.RoamingAppData, "go", "env");

    private string? SettingsFile { get; set; }

    private string WorkFile => Path.Combine(Root, "named", "go.work");

    protected override ICleanupProvider Create() =>
        new GoCacheProvider(Environment, Runner, FakeProcessInspector.NothingRunning, memory: Memory);

    protected override bool IsLocationQuery(string arguments) => arguments.StartsWith("env ", StringComparison.Ordinal);

    protected override CommandOutcome Reply(string arguments) => Printed(string.Join(
        "\r\n",
        Reported ?? BuildCache,
        Path.Combine(Workspace, "pkg", "mod"),
        Workspace,
        GoRoot.Length > 0 ? GoRoot : Path.Combine(Root, "answering-root"),
        SettingsFile ?? DefaultSettingsFile,
        WorkFile) + "\r\n");

    [Theory]
    [InlineData(@"profile\AppData\Roaming\go\env", Change.Create)]
    [InlineData(@"profile\AppData\Roaming\go\env", Change.Write)]
    [InlineData(@"profile\AppData\Roaming\go\env", Change.Delete)]
    [InlineData(@"answering-root\go.env", Change.Write)]
    [InlineData(@"answering-root\VERSION", Change.Write)]
    [InlineData(@"tools\go.env", Change.Write)]
    [InlineData(@"tools\VERSION", Change.Write)]
    [InlineData(@"named\go.work", Change.Write)]
    [InlineData(@"profile\AppData\Local\Deguffer\tool-working-directory\go.mod", Change.Create)]
    [InlineData(@"profile\go.work", Change.Create)]
    [InlineData("go.mod", Change.Delete)]
    public Task ChangingADeclaredInputAsksAgain(string input, Change change) => AssertChangingAsksAgainAsync(input, change);

    [Fact]
    public Task AnUpgradeBehindAScoopShimAsksAgain() => AssertUpgradingBehindAScoopShimAsksAgainAsync();

    /// <summary>Go opens a relative <c>GOENV</c> from the folder it runs in.</summary>
    [Fact]
    public Task ChangingASettingsFileNamedByARelativePathAsksAgain()
    {
        SettingsFile = "go.settings";

        return AssertChangingAsksAgainAsync(Path.Combine(WorkingDirectory, "go.settings"), Change.Write);
    }

    /// <summary>
    /// A Go that does not say where its root is read settings nobody can name, so its answer is used for
    /// the pass and never kept.
    /// </summary>
    [Fact]
    public async Task AnAnswerWithoutGosRootIsNotKept()
    {
        GoRoot = "off";
        var provider = CreateProvider();

        await DeclaredAsync(provider);
        await DeclaredAsync(provider);
        await DeclaredAsync(provider);

        Assert.Equal(3, Starts);
    }

    /// <summary>
    /// The plan follows a cache <c>go env -w</c> moved between two passes: it measures the new folder, still
    /// sends Go's own commands, and holds every workspace to surviving them (§5.6).
    /// </summary>
    [Fact]
    public async Task ThePlanFollowsAMovedCacheAndStillProtectsTheWorkspace()
    {
        Write(Path.Combine(BuildCache, "00", "old"), new string('x', 4096));
        Write(Path.Combine(Moved, "00", "new"), new string('x', 8192));
        var source = Write(Path.Combine(Workspace, "src", "mine.go"), "package mine");
        var provider = await TrustAsync();

        Write(DefaultSettingsFile, $"GOCACHE={Moved}");
        Reported = Moved;
        provider.InvalidateCaches();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(plan.Steps.OfType<RunCommandStep>());
        Assert.Equal("clean -cache", step.Arguments);
        Assert.Equal([Moved], step.MeasuredPaths);
        Assert.Contains(plan.ProtectedPaths, path => path.Path.Equals(Path.GetDirectoryName(source), StringComparison.OrdinalIgnoreCase));
    }
}
