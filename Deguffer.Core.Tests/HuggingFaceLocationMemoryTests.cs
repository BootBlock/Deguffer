using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary><c>hf env</c>'s version and folders, which its interpreter's packages and the variables decide.</summary>
public sealed class HuggingFaceLocationMemoryTests : RowLocationMemoryTests
{
    private readonly string _interpreter;

    public HuggingFaceLocationMemoryTests()
        : base("hf")
    {
        _interpreter = Write(Path.Combine(Root, "Python312", "python.exe"), "Python 3.12");
        DistlibLaunchers.Write(Executable, _interpreter);
        Write(Path.Combine(SitePackages, "huggingface_hub-2.4.0.dist-info", "METADATA"), "Version: 2.4.0");
    }

    protected override int StartsPerAsk => 1;

    protected override bool PlanReadsTheMemory => true;

    private string SitePackages => Path.Combine(Root, "Python312", "Lib", "site-packages");

    private string Home => Path.Combine(Environment.UserProfile, ".cache", "huggingface");

    private string DefaultHub => Path.Combine(Home, "hub");

    protected override ICleanupProvider Create() => new HuggingFaceHubProvider(
        Environment, Runner, FakeProcessInspector.NothingRunning, system: System, liveTrees: FakeLiveTreeInspector.NothingLive, memory: Memory);

    protected override bool IsLocationQuery(string arguments) => arguments == HuggingFaceCommands.Environment;

    protected override CommandOutcome Reply(string arguments) => IsLocationQuery(arguments)
        ? Printed(
            "- huggingface_hub version: 2.4.0\n"
            + $"- HF_HUB_CACHE: {Reported ?? DefaultHub}\n"
            + $"- HF_ASSETS_CACHE: {Path.Combine(Home, "assets")}\n"
            + $"- HF_TOKEN_PATH: {Path.Combine(Home, "token")}\n"
            + $"- HF_STORED_TOKENS_PATH: {Path.Combine(Home, "stored_tokens")}\n")
        : Printed("[]");

    protected override void Upgrade(string program) =>
        DistlibLaunchers.Write(program, Write(Path.Combine(Root, "Python3130", "python.exe"), "Python 3.13"));

    [Theory]
    [InlineData(@"Python312\python.exe", Change.Write)]
    [InlineData(@"Python312\pyvenv.cfg", Change.Create)]
    [InlineData(@"Python312\Lib\site-packages\huggingface_hub-2.5.0.dist-info", Change.Create)]
    [InlineData(@"profile\AppData\Roaming\Python\Python312\site-packages\huggingface_hub-1.31.0.dist-info", Change.Create)]
    public Task ChangingADeclaredInputAsksAgain(string input, Change change) => AssertChangingAsksAgainAsync(input, change);

    /// <summary>What the cache holds is asked in every pass, however long the location is remembered.</summary>
    [Fact]
    public async Task TheListingIsAskedInEveryPass()
    {
        Directory.CreateDirectory(DefaultHub);
        var provider = await TrustAsync();

        for (var pass = 0; pass < 2; pass++)
        {
            provider.InvalidateCaches();
            await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        }

        Assert.Equal(0, Starts);
        Assert.Equal(2, Runner.Invocations.Count(run => run.Arguments == HuggingFaceCommands.List(DefaultHub)));
    }

    /// <summary>
    /// A program frozen into one executable names no interpreter, so what decides its version is unknown
    /// and its answer is used for the pass and never kept.
    /// </summary>
    [Fact]
    public async Task AnAnswerFromALauncherNamingNoInterpreterIsNotKept()
    {
        File.WriteAllText(Executable, "no archive");
        var provider = CreateProvider();

        await DeclaredAsync(provider);
        await DeclaredAsync(provider);
        await DeclaredAsync(provider);

        Assert.Equal(3, Starts);
    }
}
