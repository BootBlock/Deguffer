using Deguffer.Core.Exploring.Acting;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// What every row that asks one tool where it keeps things must do with <see cref="ToolAnswerMemory"/>
/// (#1106): start nothing while everything the tool read is unchanged, and ask again the moment any of
/// it changes. A derived class names the row, its tool's replies and its declared inputs, and inherits
/// these cases.
///
/// <para>Every provider of a test shares one memory whose clock runs a minute ahead of the files the
/// fixture writes, as a real ask starts long after a configuration file was saved. Each "asks again" case
/// starts from trusted answers (<see cref="TrustAsync"/>), so only the change it names can explain the
/// ask.</para>
/// </summary>
public abstract class RowLocationMemoryTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly ManualTimeProvider _clock = new();
    private int _since;

    protected RowLocationMemoryTests(string command)
    {
        Executable = Write(Path.Combine(Root, "tools", "bin", command + ".exe"), "the first release");
        Environment = new FakeUserEnvironment(Root).WithExecutable(command, Executable);
        System = new FakeSystemDirectories(Path.Combine(Root, "system"));
        Memory = new ToolAnswerMemory(_clock);
        Runner.Replying(Executable, arguments => Failing && IsLocationQuery(arguments)
            ? new CommandOutcome(1, string.Empty, "failed")
            : Reply(arguments));
    }

    public enum Change
    {
        Create,
        Write,
        Delete,
    }

    protected string Root => _temp.Path;

    protected string Executable { get; }

    protected FakeUserEnvironment Environment { get; }

    protected FakeSystemDirectories System { get; }

    protected ToolAnswerMemory Memory { get; }

    protected FakeProcessRunner Runner { get; } = new();

    protected string WorkingDirectory => ToolInputs.WorkingDirectory(Environment);

    /// <summary>The folder the tool reports, which the row then leaves to it.</summary>
    protected virtual string? Reported { get; set; }

    /// <summary>Whether the tool fails every location query.</summary>
    protected bool Failing { get; set; }

    /// <summary>Another folder the tool can be set to, which the row accepts as the tool's own.</summary>
    protected string Moved => Path.Combine(Root, "moved-cache");

    /// <summary>How many times one unremembered answer starts the tool.</summary>
    protected abstract int StartsPerAsk { get; }

    /// <summary>Whether the plan trusts the memory, or asks the tool in every pass (§5.2).</summary>
    protected abstract bool PlanReadsTheMemory { get; }

    /// <summary>How many times the tool was asked where it keeps things since its answers were last trusted.</summary>
    protected int Starts => Runner.Invocations.Skip(_since).Count(invocation => IsLocationQuery(invocation.Arguments));

    protected abstract ICleanupProvider Create();

    protected abstract bool IsLocationQuery(string arguments);

    protected abstract CommandOutcome Reply(string arguments);

    public void Dispose()
    {
        _temp.Dispose();
        GC.SuppressFinalize(this);
    }

    protected static CommandOutcome Printed(string text) => new(0, text, string.Empty);

    protected static string Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>A provider whose asks start a minute after everything written so far.</summary>
    protected ICleanupProvider CreateProvider()
    {
        _clock.Advance(DateTimeOffset.UtcNow - _clock.GetUtcNow() + TimeSpan.FromMinutes(1));

        return Create();
    }

    /// <summary>Asks for both declarations Explore and a duplicate search read.</summary>
    protected static async Task<IReadOnlyList<CleanedPlace>> DeclaredAsync(ICleanupProvider provider)
    {
        provider.InvalidateCaches();
        await provider.DiscoverToolRootsAsync();
        return await provider.CleanedPlacesAsync();
    }

    /// <summary>
    /// Passes until the answer is trusted: the first holds it, the second confirms it, and a third with
    /// nothing changed must start nothing. The count then starts again.
    /// </summary>
    protected async Task<ICleanupProvider> TrustAsync()
    {
        var provider = CreateProvider();

        await DeclaredAsync(provider);
        await DeclaredAsync(provider);
        Assert.Equal(2 * StartsPerAsk, Starts);

        await DeclaredAsync(provider);
        Assert.Equal(2 * StartsPerAsk, Starts);

        _since = Runner.Invocations.Count;
        return provider;
    }

    /// <param name="path">A declared input, in full or relative to <see cref="Root"/>.</param>
    protected async Task AssertChangingAsksAgainAsync(string path, Change change)
    {
        path = Path.Combine(Root, path);

        if (change is Change.Create)
        {
            Assert.False(File.Exists(path), $"{path} is there already, so nothing would be created.");
        }
        else
        {
            Write(path, "before");
        }

        var provider = await TrustAsync();

        if (change is Change.Delete)
        {
            File.Delete(path);
        }
        else
        {
            Write(path, "changed, and longer");
        }

        await DeclaredAsync(provider);

        Assert.Equal(StartsPerAsk, Starts);
    }

    protected static bool Names(IEnumerable<CleanedPlace> places, string folder) =>
        places.Any(place => place.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Explore builds a fresh set of providers for each policy, and a duplicate search does the same, so a
    /// build after a trusted answer is answered by the memory other providers filled.
    /// </summary>
    [Fact]
    public async Task AnExploreBuildOnceTheAnswerIsTrustedStartsNothingAndDecidesTheSame()
    {
        Reported = Moved;
        var before = await ExploreActionPolicy.ForAsync(System, Environment, new FakeVolumeInventory(), [CreateProvider()], TestContext.Current.CancellationToken);
        await TrustAsync();

        var after = await ExploreActionPolicy.ForAsync(System, Environment, new FakeVolumeInventory(), [CreateProvider()], TestContext.Current.CancellationToken);
        var places = await CreateProvider().CleanedPlacesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, Starts);
        Assert.Equal(before.MayRemove(Moved).IsAllowed, after.MayRemove(Moved).IsAllowed);
        Assert.True(Names(places, Moved));
    }

    /// <summary>
    /// A planning pass reads the row's declarations as well as its plan, and the two share what the pass
    /// learned: a row whose plan asks afresh asks once, and any other asks nothing.
    /// </summary>
    [Fact]
    public async Task APassOnceTheAnswerIsTrustedAsksOnlyWhatThePlanMustAskAfresh()
    {
        var provider = await TrustAsync();

        provider.InvalidateCaches();
        await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        await provider.DiscoverToolRootsAsync(TestContext.Current.CancellationToken);
        await provider.CleanedPlacesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(PlanReadsTheMemory ? 0 : StartsPerAsk, Starts);
    }

    /// <summary>
    /// The first pass has no trusted answer to fall back on, so its declarations must read what the plan
    /// asked rather than start the tool again.
    /// </summary>
    [Fact]
    public async Task AFirstPassAsksOnce()
    {
        var provider = CreateProvider();

        await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        await provider.DiscoverToolRootsAsync(TestContext.Current.CancellationToken);
        await provider.CleanedPlacesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(StartsPerAsk, Starts);
    }

    [Fact]
    public async Task AVariableSetInTheToolEnvironmentAsksAgain()
    {
        SetVariable("DEGUFFER_TEST", "before");
        var provider = await TrustAsync();

        SetVariable("DEGUFFER_TEST", "after");
        await DeclaredAsync(provider);

        Assert.Equal(StartsPerAsk, Starts);
    }

    [Fact]
    public Task AnUpgradeOfTheProgramAsksAgain() => AssertUpgradingAsksAgainAsync(Executable);

    /// <summary>
    /// The failure comes after a trusted answer, from an ask an input change forced, and nothing changes
    /// before the tool recovers. Two passes fail alike, so a failure kept as an answer would be trusted by
    /// then and served to the pass that follows.
    /// </summary>
    [Fact]
    public async Task AFailedQueryIsNotKept()
    {
        var provider = await TrustAsync();

        Upgrade(Executable);
        Failing = true;
        await DeclaredAsync(provider);
        await DeclaredAsync(provider);
        Failing = false;
        var failed = Starts;
        await DeclaredAsync(provider);

        Assert.Equal(StartsPerAsk, Starts - failed);
    }

    protected async Task AssertUpgradingAsksAgainAsync(string program)
    {
        var provider = await TrustAsync();

        Upgrade(program);
        await DeclaredAsync(provider);

        Assert.Equal(StartsPerAsk, Starts);
    }

    /// <summary>Sets a variable the tool is started with, which the machine has since dropped.</summary>
    protected virtual void SetVariable(string name, string value) => Environment.WithToolEnvironmentVariable(name, value);

    /// <summary>Replaces a program with another release of itself, as an installer does.</summary>
    protected virtual void Upgrade(string program) => File.WriteAllText(program, "the second release, which is longer");

    /// <summary>
    /// Scoop's shim never changes, so the program its <c>.shim</c> file names is what an update replaces.
    /// </summary>
    protected async Task AssertUpgradingBehindAScoopShimAsksAgainAsync()
    {
        var program = Write(Path.Combine(Root, "scoop", "apps", "tool", "current", "tool.exe"), "the first release");
        Write(Path.ChangeExtension(Executable, ".shim"), $"path = \"{program}\"\r\nargs = \r\n");

        await AssertUpgradingAsksAgainAsync(program);
    }
}
