using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>ccache's answer about its cache, as <see cref="CcacheInputs"/> declares what it read.</summary>
public sealed class CcacheLocationMemoryTests() : RowLocationMemoryTests("ccache")
{
    protected override int StartsPerAsk => 1;

    protected override bool PlanReadsTheMemory => false;

    private string DefaultCache => Path.Combine(Environment.LocalAppData, "ccache");

    protected override ICleanupProvider Create() =>
        new CcacheProvider(Environment, Runner, FakeProcessInspector.NothingRunning, system: System, memory: Memory);

    protected override bool IsLocationQuery(string arguments) => arguments == "--get-config cache_dir";

    protected override CommandOutcome Reply(string arguments) => Printed((Reported ?? DefaultCache) + "\n");

    [Theory]
    [InlineData(@"profile\AppData\Roaming\ccache\ccache.conf", Change.Write)]
    [InlineData(@"profile\.ccache\ccache.conf", Change.Write)]
    [InlineData(@"profile\AppData\Local\Deguffer\tool-working-directory\ccache.conf", Change.Create)]
    [InlineData("ccache.conf", Change.Write)]
    public Task ChangingADeclaredInputAsksAgain(string input, Change change) => AssertChangingAsksAgainAsync(input, change);

    /// <summary>
    /// The account's own configuration, with the cache somewhere else, because the folder holding it is also
    /// the default cache and a cache's configuration is declared of itself.
    /// </summary>
    [Theory]
    [InlineData(Change.Create)]
    [InlineData(Change.Write)]
    [InlineData(Change.Delete)]
    public Task ChangingTheAccountsConfigurationAsksAgain(Change change)
    {
        Reported = Moved;

        return AssertChangingAsksAgainAsync(@"profile\AppData\Local\ccache\ccache.conf", change);
    }

    /// <summary>The configuration ccache keeps beside the cache it named.</summary>
    [Fact]
    public Task ChangingTheConfigurationInTheReportedCacheAsksAgain()
    {
        Reported = Moved;

        return AssertChangingAsksAgainAsync(Path.Combine(Moved, "ccache.conf"), Change.Write);
    }

    [Theory]
    [InlineData("ALLUSERSPROFILE", "program-data", @"program-data\ccache\ccache.conf")]
    [InlineData("CCACHE_DIR", "named-cache", @"named-cache\ccache.conf")]
    [InlineData("CCACHE_CONFIGPATH", "named.conf", "named.conf")]
    [InlineData("LOCALAPPDATA", "local", @"local\ccache\ccache.conf")]
    [InlineData("APPDATA", "roaming", @"roaming\ccache\ccache.conf")]
    [InlineData("USERPROFILE", "home", @"home\.ccache\ccache.conf")]
    public Task ChangingAConfigurationAVariableNamesAsksAgain(string variable, string value, string input)
    {
        Environment.WithToolEnvironmentVariable(variable, Path.Combine(Root, value));

        return AssertChangingAsksAgainAsync(input, Change.Write);
    }

    [Fact]
    public async Task CreatingTheLegacyFolderAsksAgain()
    {
        var provider = await TrustAsync();

        Directory.CreateDirectory(Path.Combine(Environment.UserProfile, ".ccache"));
        await DeclaredAsync(provider);

        Assert.Equal(1, Starts);
    }

    [Fact]
    public Task AnUpgradeBehindAScoopShimAsksAgain() => AssertUpgradingBehindAScoopShimAsksAgainAsync();

    /// <summary>An MSYS2 ccache reads its configuration by rules nothing here declares.</summary>
    [Fact]
    public async Task AnAnswerThatIsNoFullPathIsNotKept()
    {
        Reported = "/c/Users/testuser/.ccache";
        var provider = CreateProvider();

        await DeclaredAsync(provider);
        await DeclaredAsync(provider);
        await DeclaredAsync(provider);

        Assert.Equal(3, Starts);
    }

    /// <summary>
    /// <c>ccache --clear</c> empties whichever folder ccache is set to use, so the plan asks ccache even
    /// though the memory holds an answer whose inputs read the same. Here something no declared input
    /// records has set the cache to the profile: a plan from the memory would vet the old folder and
    /// send the clear to the profile (§5.2).
    /// </summary>
    [Fact]
    public async Task ThePlanDeclinesACacheMovedOntoTheProfileEvenWhenTheMemoryHoldsTheOldOne()
    {
        Write(Path.Combine(DefaultCache, "0", "entry"), new string('x', 4096));
        var provider = await TrustAsync();

        Reported = Environment.UserProfile;
        Assert.True(Names(await DeclaredAsync(provider), DefaultCache));
        Assert.Equal(0, Starts);
        provider.InvalidateCaches();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.Contains(plan.Notes, note => note.Message.Contains(Environment.UserProfile, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A clear planned after a move keeps the folder and the configuration in it (§5.6).</summary>
    [Fact]
    public async Task ThePlanFollowsAMoveTheMemoryMissedAndProtectsTheNewConfiguration()
    {
        Write(Path.Combine(DefaultCache, "0", "entry"), new string('x', 4096));
        Write(Path.Combine(Moved, "0", "entry"), new string('x', 4096));
        var configuration = Write(Path.Combine(Moved, "ccache.conf"), "max_size = 20G");
        var provider = await TrustAsync();

        Reported = Moved;
        provider.InvalidateCaches();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([Moved], Assert.Single(plan.Steps.OfType<RunCommandStep>()).MeasuredPaths);
        Assert.Contains(plan.ProtectedPaths, path => path.Path.Equals(Moved, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.ProtectedPaths, path => path.Path.Equals(configuration, StringComparison.OrdinalIgnoreCase));
    }
}
