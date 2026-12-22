using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>Bun's version and cache folder, as <see cref="BunInputs"/> declares what it read.</summary>
public sealed class BunLocationMemoryTests() : RowLocationMemoryTests("bun")
{
    protected override int StartsPerAsk => 2;

    protected override bool PlanReadsTheMemory => true;

    private string DefaultCache => Path.Combine(Environment.UserProfile, ".bun", "install", "cache");

    protected override ICleanupProvider Create() =>
        new BunInstallCacheProvider(Environment, Runner, FakeProcessInspector.NothingRunning, system: System, memory: Memory);

    protected override bool IsLocationQuery(string arguments) => arguments is "--version" or "pm cache";

    protected override CommandOutcome Reply(string arguments) =>
        Printed(arguments == "--version" ? "1.4.4\n" : Reported ?? DefaultCache);

    [Theory]
    [InlineData(@"profile\.bunfig.toml", Change.Create)]
    [InlineData(@"profile\.bunfig.toml", Change.Write)]
    [InlineData(@"profile\.bunfig.toml", Change.Delete)]
    [InlineData(@"profile\.npmrc", Change.Write)]
    [InlineData(@"profile\AppData\Local\Deguffer\tool-working-directory\bunfig.toml", Change.Create)]
    [InlineData(@"profile\AppData\Local\Deguffer\tool-working-directory\.env", Change.Create)]
    [InlineData(@"profile\AppData\Local\Deguffer\tool-working-directory\.env.local", Change.Write)]
    [InlineData(@"profile\AppData\Local\Deguffer\tool-working-directory\.env.development", Change.Create)]
    [InlineData(@"profile\AppData\Local\Deguffer\tool-working-directory\.env.development.local", Change.Create)]
    [InlineData(@"profile\AppData\Local\Deguffer\tool-working-directory\.env.production", Change.Create)]
    [InlineData(@"profile\AppData\Local\Deguffer\tool-working-directory\.env.production.local", Change.Create)]
    [InlineData(@"profile\AppData\Local\Deguffer\tool-working-directory\.env.test", Change.Create)]
    [InlineData(@"profile\AppData\Local\Deguffer\tool-working-directory\.env.test.local", Change.Create)]
    [InlineData(@"profile\package.json", Change.Create)]
    [InlineData("bunfig.toml", Change.Delete)]
    [InlineData(@"tools\bin\node_modules\bun\package.json", Change.Write)]
    [InlineData(@"tools\bin\node_modules\bun\bin\bun.exe", Change.Write)]
    public Task ChangingADeclaredInputAsksAgain(string input, Change change) => AssertChangingAsksAgainAsync(input, change);

    [Theory]
    [InlineData("XDG_CONFIG_HOME", ".bunfig.toml")]
    [InlineData("XDG_CONFIG_HOME", ".npmrc")]
    [InlineData("HOME", ".bunfig.toml")]
    [InlineData("HOME", ".npmrc")]
    [InlineData("USERPROFILE", ".bunfig.toml")]
    [InlineData("USERPROFILE", ".npmrc")]
    public Task ChangingTheConfigurationInAFolderAVariableNamesAsksAgain(string variable, string file)
    {
        Environment.WithToolEnvironmentVariable(variable, Path.Combine(Root, "named"));

        return AssertChangingAsksAgainAsync(Path.Combine("named", file), Change.Write);
    }

    [Fact]
    public Task AnUpgradeBehindAScoopShimAsksAgain() => AssertUpgradingBehindAScoopShimAsksAgainAsync();

    /// <summary>
    /// The prune names the folder the plan vetted, so a plan from the memory acts on that folder and no
    /// other when Bun has moved unseen, and protects what sits beside the packages there (§5.6).
    /// </summary>
    [Fact]
    public async Task APlanFromTheMemoryPrunesOnlyTheFolderItVetted()
    {
        Write(Path.Combine(DefaultCache, "left-pad@1.3.0@@@1", "package.json"), new string('x', 4096));
        var links = Path.GetDirectoryName(Write(Path.Combine(DefaultCache, "links", "store.txt"), "kept"))!;
        var provider = await TrustAsync();

        Reported = Moved;
        provider.InvalidateCaches();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(0, Starts);
        Assert.Contains($"--cache-dir \"{DefaultCache}\"", Assert.Single(plan.Steps.OfType<RunCommandStep>()).Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(plan.ProtectedPaths, path => path.Path.Equals(links, StringComparison.OrdinalIgnoreCase));
    }
}
