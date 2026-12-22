using System.Text.Json;
using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>The Arduino CLI's folders, as <see cref="ArduinoInputs"/> declares what it read.</summary>
public sealed class ArduinoLocationMemoryTests() : RowLocationMemoryTests("arduino-cli")
{
    private const string ShellFolders = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";

    protected override int StartsPerAsk => 4;

    protected override bool PlanReadsTheMemory => false;

    private string Data => Path.Combine(Environment.LocalAppData, "Arduino15");

    private string DefaultDownloads => Path.Combine(Data, "staging");

    private string BuildCache { get; set; } = "";

    private string DefaultBuildCache => Path.Combine(Environment.LocalAppData, "arduino");

    protected override ICleanupProvider Create() =>
        new ArduinoCacheProvider(Environment, Runner, FakeProcessInspector.NothingRunning, system: System, memory: Memory);

    protected override bool IsLocationQuery(string arguments) => arguments.StartsWith("config get ", StringComparison.Ordinal);

    protected override CommandOutcome Reply(string arguments) => Printed(JsonSerializer.Serialize(arguments.Split(' ')[2] switch
    {
        "directories.data" => Data,
        "directories.downloads" => Reported ?? string.Empty,
        "build_cache.path" => BuildCache.Length > 0 ? BuildCache : DefaultBuildCache,
        _ => Path.Combine(Environment.UserProfile, "Documents", "Arduino"),
    }) + "\n");

    /// <summary>
    /// Set on the machine as well, because a variable only a started CLI sees makes the row ask a second
    /// time, with the machine's own variables.
    /// </summary>
    protected override void SetVariable(string name, string value) => Environment.WithEnvironmentVariable(name, value);

    [Theory]
    [InlineData(@"profile\AppData\Local\Arduino15\arduino-cli.yaml", Change.Create)]
    [InlineData(@"profile\AppData\Local\Arduino15\arduino-cli.yaml", Change.Write)]
    [InlineData(@"profile\AppData\Local\Arduino15\arduino-cli.yaml", Change.Delete)]
    [InlineData(@"profile\AppData\Local\Deguffer\tool-working-directory\arduino-cli.yaml", Change.Create)]
    [InlineData("arduino-cli.yaml", Change.Write)]
    public Task ChangingADeclaredInputAsksAgain(string input, Change change) => AssertChangingAsksAgainAsync(input, change);

    [Fact]
    public Task AnUpgradeBehindAScoopShimAsksAgain() => AssertUpgradingBehindAScoopShimAsksAgainAsync();

    [Theory]
    [InlineData("ARDUINO_CONFIG_FILE", @"named\settings.yaml", @"named\settings.yaml")]
    [InlineData("ARDUINO_DIRECTORIES_DATA", "named", @"named\arduino-cli.yaml")]
    public Task ChangingAConfigurationAVariableNamesAsksAgain(string variable, string value, string input)
    {
        SetVariable(variable, Path.Combine(Root, value));

        return AssertChangingAsksAgainAsync(input, Change.Write);
    }

    /// <summary>Which file a relative setting names is unknown, so nothing could watch it.</summary>
    [Fact]
    public async Task AnAnswerFromAConfigurationNamedByNoFullPathIsNotKept()
    {
        SetVariable("ARDUINO_CONFIG_FILE", "settings.yaml");
        var provider = CreateProvider();

        await DeclaredAsync(provider);
        await DeclaredAsync(provider);
        await DeclaredAsync(provider);

        Assert.Equal(3 * StartsPerAsk, Starts);
    }

    /// <summary>
    /// The CLI's default folders follow two Windows known folders, which only the registry records.
    /// </summary>
    [Theory]
    [InlineData("Personal")]
    [InlineData("Local AppData")]
    public async Task MovingAKnownFolderAsksAgain(string folder)
    {
        var provider = await TrustAsync();

        Environment.WithRegistryValue(ShellFolders, folder, Path.Combine(Root, "moved-known-folder"));
        await DeclaredAsync(provider);

        Assert.Equal(StartsPerAsk, Starts);
    }

    /// <summary>
    /// The IDE's configuration is a question of its own, so a change to it asks about that one again and
    /// leaves the other's answer in the memory.
    /// </summary>
    [Fact]
    public async Task ChangingTheIdesConfigurationAsksOnlyAboutTheIde()
    {
        var ide = Write(Path.Combine(Environment.UserProfile, ".arduinoIDE", "arduino-cli.yaml"), "before");
        var provider = CreateProvider();
        await DeclaredAsync(provider);
        await DeclaredAsync(provider);
        await DeclaredAsync(provider);
        var trusted = Runner.Invocations.Count;
        Assert.Equal(4 * StartsPerAsk, trusted);

        Write(ide, "changed, and longer");
        await DeclaredAsync(provider);

        Assert.Equal(StartsPerAsk, Runner.Invocations.Count - trusted);
        Assert.All(Runner.Invocations.Skip(trusted), run => Assert.Contains("--config-file", run.Arguments, StringComparison.Ordinal));
    }

    /// <summary>
    /// The plan deletes build-cache entries by path, so it asks the CLI even though the memory holds an
    /// answer whose inputs read the same. Here something no declared input records has moved the build
    /// cache and the downloads: nothing in the folders the CLI has left may be planned (§5.2), and the
    /// data folder is still protected (§5.6).
    /// </summary>
    [Fact]
    public async Task ThePlanFollowsAMoveTheMemoryMissed()
    {
        Write(Path.Combine(DefaultBuildCache, "cores", "old", "core.a"), new string('x', 4096));
        Write(Path.Combine(DefaultDownloads, "packages", "old.zip"), new string('x', 4096));
        var movedBuilds = Path.Combine(Root, "moved-builds");
        Write(Path.Combine(movedBuilds, "cores", "new", "core.a"), new string('x', 4096));
        Write(Path.Combine(Moved, "packages", "new.zip"), new string('x', 4096));
        Write(Path.Combine(Data, "inventory.yaml"), "board: kept");
        var provider = await TrustAsync();

        Reported = Moved;
        BuildCache = movedBuilds;
        Assert.False(Names(await DeclaredAsync(provider), Moved));
        Assert.Equal(0, Starts);
        provider.InvalidateCaches();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(StartsPerAsk, Starts);
        var measured = plan.Steps.SelectMany(step => step.Reaches).ToList();
        Assert.NotEmpty(measured);
        Assert.DoesNotContain(measured, path => path.StartsWith(DefaultBuildCache + @"\", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(measured, path => path.StartsWith(DefaultDownloads, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.ProtectedPaths, path => path.Path.StartsWith(Data, StringComparison.OrdinalIgnoreCase));
    }
}
