using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>Conan's home and package store, as <see cref="ConanAnswer"/> declares what it read.</summary>
public sealed class ConanLocationMemoryTests : RowLocationMemoryTests
{
    public ConanLocationMemoryTests()
        : base("conan")
    {
        DistlibLaunchers.Write(Executable, Write(Path.Combine(Root, "Python312", "python.exe"), "Python 3.12"));
        Directory.CreateDirectory(Path.Combine(Root, "Python312", "Lib", "site-packages"));
        Write(Path.Combine(Home, "global.conf"), "# nothing set");
    }

    protected override int StartsPerAsk => 2;

    protected override bool PlanReadsTheMemory => true;

    /// <summary>Conan answers from the same file Deguffer reads, so a moved store is a moved setting.</summary>
    protected override string? Reported
    {
        get => base.Reported;
        set
        {
            base.Reported = value;
            Configure(value ?? DefaultStore);
        }
    }

    /// <summary>A store Conan names that its configuration does not.</summary>
    private string? Misreported { get; set; }

    private string Home => Path.Combine(Environment.UserProfile, ".conan2");

    private string DefaultStore => Path.Combine(Home, "p");

    protected override ICleanupProvider Create() => new ConanCacheProvider(
        new ConanRcWalk(Root),
        Environment,
        Runner,
        FakeProcessInspector.NothingRunning,
        system: System,
        volumes: new FakeVolumeInventory(),
        memory: Memory);

    protected override bool IsLocationQuery(string arguments) => arguments.StartsWith("config ", StringComparison.Ordinal);

    protected override CommandOutcome Reply(string arguments) => arguments switch
    {
        ConanAnswer.HomeQuery => Printed(Home + "\r\n"),
        ConanAnswer.StoreQuery => Printed((Misreported ?? Reported) is { } store ? $"core.cache:storage_path: {store}\r\n" : string.Empty),
        _ => Printed(string.Empty),
    };

    protected override void Upgrade(string program)
    {
        DistlibLaunchers.Write(program, Write(Path.Combine(Root, "Python3130", "python.exe"), "Python 3.13"));
        Directory.CreateDirectory(Path.Combine(Root, "Python3130", "Lib", "site-packages"));
    }

    /// <summary>A store Conan's clean would take something from, so a plan with no step was declined.</summary>
    private void WriteCleanableStore(string store)
    {
        Write(Path.Combine(store, ConanStoreContents.Database), "database");
        Write(Path.Combine(store, "zlib0123456789abc", "e", "conanfile.py"), "recipe");
        Write(Path.Combine(store, "zlib0123456789abc", "s", "zlib.c"), new string('x', 4096));
    }

    private void Configure(string store) =>
        File.WriteAllText(Path.Combine(Home, "global.conf"), $"core.cache:storage_path = {store}");

    [Theory]
    [InlineData(@"profile\.conan2\global.conf", Change.Write)]
    [InlineData(@"profile\.conan2\global.conf", Change.Delete)]
    [InlineData(@"profile\.conan2\global_user.conf", Change.Create)]
    [InlineData(@"Python312\python.exe", Change.Write)]
    [InlineData(@"Python312\Lib\site-packages\conan-2.35.0.dist-info", Change.Create)]
    [InlineData(@"Python312\pyvenv.cfg", Change.Create)]
    [InlineData(@"profile\AppData\Roaming\Python\Python312\site-packages\conan-2.35.0.dist-info", Change.Create)]
    public Task ChangingADeclaredInputAsksAgain(string input, Change change) => AssertChangingAsksAgainAsync(input, change);

    /// <summary>A <c>.conanrc</c> that names the same home moves nothing, and is still something Conan read.</summary>
    [Theory]
    [InlineData(@"profile\AppData\Local\Deguffer\tool-working-directory\.conanrc")]
    [InlineData(@"profile\.conanrc")]
    public async Task CreatingAConanRcAsksAgain(string file)
    {
        var provider = await TrustAsync();

        Write(Path.Combine(Root, file), $"conan_home={Home}\n");
        await DeclaredAsync(provider);

        Assert.Equal(StartsPerAsk, Starts);
    }

    /// <summary>
    /// What is remembered is what Conan printed, so a trusted answer that names a store the configuration
    /// does not is still held to the configuration, and no clean is planned (§5.2).
    /// </summary>
    [Fact]
    public async Task ARememberedAnswerIsHeldToThisPassesOwnReading()
    {
        WriteCleanableStore(DefaultStore);
        WriteCleanableStore(Moved);
        Misreported = Moved;
        var provider = await TrustAsync();

        provider.InvalidateCaches();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.Equal(0, Starts);
        Assert.Contains(plan.Notes, note => note.Message.Contains(Moved, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The configuration is judged in every pass, as it is now. A store set to the profile is declined
    /// without starting Conan, which would make its database there, and no clean is planned (§5.2).
    /// </summary>
    [Fact]
    public async Task AStoreMovedOntoTheProfileIsDeclinedWithoutAskingConan()
    {
        WriteCleanableStore(DefaultStore);
        var provider = await TrustAsync();

        Configure(Environment.UserProfile);
        provider.InvalidateCaches();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.Equal(0, Starts);
        Assert.Contains(plan.Notes, note => note.Message.Contains(Environment.UserProfile, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A plan from the memory cleans the store and still protects the home around it (§5.6).</summary>
    [Fact]
    public async Task APlanFromTheMemoryStillProtectsTheHome()
    {
        WriteCleanableStore(DefaultStore);
        Write(Path.Combine(Home, "remotes.json"), "{}");
        var provider = await TrustAsync();

        provider.InvalidateCaches();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(0, Starts);
        Assert.Single(plan.Steps.OfType<RunCommandStep>());
        Assert.Contains(plan.ProtectedPaths, path => path.Path.Equals(Home, StringComparison.OrdinalIgnoreCase));
    }
}
