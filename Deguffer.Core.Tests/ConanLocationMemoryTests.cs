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

    private string Home => Path.Combine(Environment.UserProfile, ".conan2");

    private string DefaultStore => Path.Combine(Home, "p");

    protected override ICleanupProvider Create()
    {
        // Conan answers from the same files Deguffer reads, so a moved store is a moved setting.
        if (Reported is not null)
        {
            SetStore(Reported);
        }

        return new ConanCacheProvider(
            new ConanRcWalk(Root),
            Environment,
            Runner,
            FakeProcessInspector.NothingRunning,
            system: System,
            volumes: new FakeVolumeInventory(),
            memory: Memory);
    }

    protected override bool IsLocationQuery(string arguments) => arguments.StartsWith("config ", StringComparison.Ordinal);

    protected override CommandOutcome Reply(string arguments) => arguments switch
    {
        ConanAnswer.HomeQuery => Printed(Home + "\r\n"),
        ConanAnswer.StoreQuery => Printed(StoreAnswer()),
        _ => Printed(string.Empty),
    };

    protected override void Upgrade(string program)
    {
        DistlibLaunchers.Write(program, Write(Path.Combine(Root, "Python3130", "python.exe"), "Python 3.13"));
        Directory.CreateDirectory(Path.Combine(Root, "Python3130", "Lib", "site-packages"));
    }

    private string StoreAnswer()
    {
        if (Reported is not null)
        {
            SetStore(Reported);
        }

        return Reported is null ? string.Empty : $"core.cache:storage_path: {Reported}\r\n";
    }

    private void SetStore(string store)
    {
        var configuration = Path.Combine(Home, "global.conf");
        var setting = $"core.cache:storage_path = {store}";

        if (File.ReadAllText(configuration) != setting)
        {
            File.WriteAllText(configuration, setting);
        }
    }

    [Theory]
    [InlineData(@"profile\.conan2\global.conf", Change.Write)]
    [InlineData(@"profile\.conan2\global.conf", Change.Delete)]
    [InlineData(@"profile\.conan2\global_user.conf", Change.Create)]
    [InlineData(@"Python312\python.exe", Change.Write)]
    [InlineData(@"Python312\Lib\site-packages\conan-2.35.0.dist-info", Change.Create)]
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
    /// The home, the store and the configuration are judged in every pass, from the files as they are now.
    /// A store set to the profile is declined before Conan's remembered answer is looked at, and no clean
    /// is planned (§5.2).
    /// </summary>
    [Fact]
    public async Task ARememberedAnswerIsHeldToThisPassesOwnReading()
    {
        Write(Path.Combine(DefaultStore, "t", "unfinished", "conanfile.py"), new string('x', 4096));
        var provider = await TrustAsync();

        SetStore(Environment.UserProfile);
        provider.InvalidateCaches();
        var plan = await provider.PlanAsync();

        Assert.Empty(plan.Steps);
        Assert.Equal(0, Starts);
        Assert.Contains(plan.Notes, note => note.Message.Contains(Environment.UserProfile, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A plan from the memory cleans the store and still protects the home around it (§5.6).</summary>
    [Fact]
    public async Task APlanFromTheMemoryStillProtectsTheHome()
    {
        Write(Path.Combine(DefaultStore, "cache.sqlite3"), "database");
        Write(Path.Combine(DefaultStore, "t", "unfinished", "conanfile.py"), new string('x', 4096));
        Write(Path.Combine(Home, "remotes.json"), "{}");
        var provider = await TrustAsync();

        provider.InvalidateCaches();
        var plan = await provider.PlanAsync();

        Assert.Equal(0, Starts);
        Assert.Single(plan.Steps.OfType<RunCommandStep>());
        Assert.Contains(plan.ProtectedPaths, path => path.Path.Equals(Home, StringComparison.OrdinalIgnoreCase));
    }
}
