using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>Composer's global settings, as <see cref="ComposerInputs"/> declares what it read.</summary>
public sealed class ComposerLocationMemoryTests() : RowLocationMemoryTests("composer")
{
    protected override int StartsPerAsk => 7;

    protected override bool PlanReadsTheMemory => false;

    private string Home => Path.Combine(Environment.RoamingAppData, "Composer");

    /// <summary>The home as Composer prints it, where that is not <see cref="Home"/>.</summary>
    private string? PrintedHome { get; set; }

    private string DefaultCache => Path.Combine(Environment.LocalAppData, "Composer");

    protected override ICleanupProvider Create() =>
        new ComposerCacheProvider(Environment, Runner, FakeProcessInspector.NothingRunning, system: System, memory: Memory);

    protected override bool IsLocationQuery(string arguments) => arguments.StartsWith("config --global", StringComparison.Ordinal);

    protected override CommandOutcome Reply(string arguments)
    {
        var cache = Reported ?? DefaultCache;

        return Printed(arguments[(arguments.LastIndexOf(' ') + 1)..] switch
        {
            "home" => PrintedHome ?? Home,
            "data-dir" => Home,
            "cache-dir" => cache,
            "cache-files-dir" => Path.Combine(cache, "files"),
            "cache-repo-dir" => Path.Combine(cache, "repo"),
            "cache-vcs-dir" => Path.Combine(cache, "vcs"),
            _ => "false",
        } + "\n");
    }

    [Theory]
    [InlineData(@"profile\AppData\Roaming\Composer\config.json", Change.Create)]
    [InlineData(@"profile\AppData\Roaming\Composer\config.json", Change.Write)]
    [InlineData(@"profile\AppData\Roaming\Composer\config.json", Change.Delete)]
    [InlineData(@"profile\AppData\Roaming\Composer\auth.json", Change.Write)]
    [InlineData(@"profile\AppData\Local\Deguffer\tool-working-directory\composer.json", Change.Create)]
    [InlineData(@"tools\bin\composer.phar", Change.Write)]
    [InlineData(@"tools\composer\installed.json", Change.Write)]
    public Task ChangingADeclaredInputAsksAgain(string input, Change change) => AssertChangingAsksAgainAsync(input, change);

    [Theory]
    [InlineData(@"php\php.exe")]
    [InlineData(@"php\php.ini")]
    [InlineData(@"php\php-cli.ini")]
    public Task ChangingThePhpOnThePathAsksAgain(string input)
    {
        Environment.WithExecutable("php", Write(Path.Combine(Root, "php", "php.exe"), "PHP 8.4"));

        return AssertChangingAsksAgainAsync(input, Change.Write);
    }

    [Theory]
    [InlineData("PHPRC", @"named\php.ini", @"named\php.ini")]
    [InlineData("PHPRC", "named", @"named\php.ini")]
    [InlineData("PHPRC", "named", @"named\php-cli.ini")]
    [InlineData("PHP_INI_SCAN_DIR", "named", @"named\extra.ini")]
    public Task ChangingPhpConfigurationAVariableNamesAsksAgain(string variable, string value, string input)
    {
        Environment.WithToolEnvironmentVariable(variable, Path.Combine(Root, value));

        return AssertChangingAsksAgainAsync(input, Change.Write);
    }

    [Fact]
    public Task AnUpgradeBehindAScoopShimAsksAgain() => AssertUpgradingBehindAScoopShimAsksAgainAsync();

    /// <summary>Where a home that is no full path keeps its configuration is unknown, so nothing could watch it.</summary>
    [Fact]
    public async Task AnAnswerWhoseHomeIsNoFullPathIsNotKept()
    {
        PrintedHome = "composer-home";
        var provider = CreateProvider();

        await DeclaredAsync(provider);
        await DeclaredAsync(provider);
        await DeclaredAsync(provider);

        Assert.Equal(3 * StartsPerAsk, Starts);
    }

    /// <summary>
    /// <c>clear-cache</c> empties the folders Composer is set to use, so the plan asks Composer even though
    /// the memory holds an answer whose inputs read the same. Here something no declared input records
    /// has set the cache to Composer's home: a plan from the memory would vet the old folder and the
    /// clear would take the credentials and global packages (§5.2). The home and what it holds survive
    /// (§5.6).
    /// </summary>
    [Fact]
    public async Task ThePlanDeclinesACacheMovedOntoComposersHomeEvenWhenTheMemoryHoldsTheOldOne()
    {
        Write(Path.Combine(DefaultCache, "files", "package.zip"), new string('x', 4096));
        var credentials = Write(Path.Combine(Home, "auth.json"), "{}");
        var provider = await TrustAsync();

        Reported = Home;
        Assert.True(Names(await DeclaredAsync(provider), DefaultCache));
        Assert.Equal(0, Starts);
        provider.InvalidateCaches();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(StartsPerAsk, Starts);
        Assert.Empty(plan.Steps);
        Assert.True(File.Exists(credentials));
    }

    /// <summary>A plan made after a move measures the new folder and protects Composer's home (§5.6).</summary>
    [Fact]
    public async Task ThePlanFollowsAMoveTheMemoryMissedAndProtectsTheHome()
    {
        Write(Path.Combine(DefaultCache, "files", "package.zip"), new string('x', 4096));
        Write(Path.Combine(Moved, "files", "package.zip"), new string('x', 4096));
        Write(Path.Combine(Home, "auth.json"), "{}");
        var provider = await TrustAsync();

        Reported = Moved;
        provider.InvalidateCaches();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.NotEmpty(plan.Steps);
        Assert.All(
            plan.Steps.SelectMany(step => step.Reaches),
            path => Assert.StartsWith(Moved, path, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.ProtectedPaths, path => path.Path.Equals(Home, StringComparison.OrdinalIgnoreCase));
    }
}
