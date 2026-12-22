using Deguffer.Core.Configuration;
using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The temporary-folder row walks nothing until every tenant's claim has answered, and NuGet's claim
/// asks <c>dotnet</c> afresh. So the row starts that ask as the pass begins, rather than when its own
/// turn comes near the end of the pass.
/// </summary>
public sealed class TempClaimEarlyStartTests : IDisposable
{
    private const string List = "locals all --list";

    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly FakeSystemDirectories _system;
    private readonly FakeProcessRunner _runner = new();

    public TempClaimEarlyStartTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path);
        _system = new FakeSystemDirectories(_temp.Path);
    }

    public void Dispose() => _temp.Dispose();

    private string UserTemp => _environment.TempPath;

    private NuGetCacheProvider NuGet() =>
        new(_environment, _runner, FakeProcessInspector.NothingRunning, volumes: new FakeVolumeInventory(), systemDirectories: _system);

    private TempDirectoryProvider TemporaryFiles(params ITemporaryFolderTenant[] tenants) =>
        new(
            _environment,
            new FakeProcessRunner(),
            FakeProcessInspector.NothingRunning,
            system: _system,
            liveTrees: FakeLiveTreeInspector.NothingLive,
            preferences: new FakePreferences(AppPreferences.Default),
            tenants: tenants,
            volumes: new FakeVolumeInventory());

    /// <summary>
    /// The ask runs once before the row plans, and the row's claim awaits that answer. What the claim
    /// spares does not change (§5.2): NuGet's scratch folder is left to NuGet's row, it survives the
    /// clean, and what is abandoned beside it is removed (§5.6).
    /// </summary>
    [Fact]
    public async Task NuGetIsAskedForItsClaimAsThePassBeginsAndTheRowAwaitsThatAnswer()
    {
        _environment.WithExecutable("dotnet");
        var scratch = _temp.CreateDirectory("temp", "NuGetScratch");
        var kept = TempDirectory.Age(_temp.CreateFile(4096, "temp", "NuGetScratch", "restore.tmp"), TimeSpan.FromDays(30));
        var abandoned = TempDirectory.Age(_temp.CreateFile(1024, "temp", "abandoned.tmp"), TimeSpan.FromDays(30));
        _runner.Responding(_environment.FindExecutable("dotnet")!, List, $"temp: {scratch}\\");

        var provider = TemporaryFiles(NuGet());
        var plan = await EarlyStartProof.StartsBeforeItPlansAsync(provider, _runner, List);

        var step = Assert.Single(plan.Steps.OfType<ClearDirectoryStep>(), s => s.Path == UserTemp);
        Assert.Equal([scratch], step.OwnedElsewhere);
        Assert.Equal(1024, step.EstimatedBytes);

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(File.Exists(kept), "the temporary-folder row took NuGet's scratch folder");
        Assert.False(File.Exists(abandoned));
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// A pass that begins NuGet's row and the temporary-folder row starts <c>dotnet</c> once: with no
    /// answer remembered, NuGet's plan awaits the ask the claim makes.
    /// </summary>
    [Fact]
    public async Task APassThatBeginsBothRowsStartsDotnetOnce()
    {
        _environment.WithExecutable("dotnet");
        _runner.Responding(_environment.FindExecutable("dotnet")!, List, string.Empty);
        var nuget = NuGet();
        var temporary = TemporaryFiles(nuget);

        nuget.InvalidateCaches();
        temporary.InvalidateCaches();

        using (var start = new PassStart(2, TestContext.Current.CancellationToken))
        {
            await Task.WhenAll(nuget.BeginPass(start), temporary.BeginPass(start)).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }

        await nuget.PlanAsync(ct: TestContext.Current.CancellationToken);
        await temporary.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Single(_runner.Invocations, run => run.Arguments.Contains(List, StringComparison.Ordinal));
    }

    [Fact]
    public async Task StartsNothingAsThePassBeginsWithoutTheDotnetSdk()
    {
        await EarlyStartProof.StartsNothingAsync(TemporaryFiles(NuGet()), _runner);
    }

    /// <summary>A tenant whose claim is a survey of the folders starts nothing, and the row's start still ends.</summary>
    [Fact]
    public async Task ATenantThatSurveysTheFoldersStartsNothing()
    {
        var tenant = new FakeTemporaryFolderTenant("Tool cache", "tool-cache");

        await EarlyStartProof.BeginPassAsync(TemporaryFiles(tenant));

        Assert.Empty(tenant.AskedAbout);
    }
}
