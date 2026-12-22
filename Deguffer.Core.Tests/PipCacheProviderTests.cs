using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// pip is a §5.1 provider, so what matters is that it asks pip where the cache is rather than
/// assuming, evicts with pip's own command, and leaves the configuration that sits above the cache
/// alone (§5.6).
/// </summary>
public sealed class PipCacheProviderTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly FakeSystemDirectories _system;

    public PipCacheProviderTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path);
        _system = new FakeSystemDirectories(_temp.Path);
    }

    public void Dispose() => _temp.Dispose();

    /// <summary>The pip the fake environment resolves, so a test names the program a step must run.</summary>
    private string Pip => _environment.FindExecutable("pip")!;

    private PipCacheProvider CreateProvider(FakeProcessRunner? runner = null) =>
        new(_environment, runner ?? new FakeProcessRunner(), FakeProcessInspector.NothingRunning, systemDirectories: _system);

    /// <summary>Create pip's default cache directory populated, and return its path.</summary>
    private string CreateCache(long bytes = 4096)
    {
        var cache = Path.Combine(_environment.LocalAppData, "pip", "Cache");
        Directory.CreateDirectory(cache);
        File.WriteAllBytes(Path.Combine(cache, "payload.bin"), new byte[bytes]);
        return cache;
    }

    [Fact]
    public async Task ReportsNotPresentWhenPipWasNeverInstalled()
    {
        var provider = CreateProvider();

        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        Assert.True(plan.IsEmpty);
        Assert.Equal(0, plan.EstimatedBytes);
    }

    /// <summary>#450: pip is asked where its cache is as the pass begins, and the plan awaits that answer.</summary>
    [Fact]
    public async Task AsksPipWhereItsCacheIsAsThePassBegins()
    {
        _environment.WithExecutable("pip");
        var runner = new FakeProcessRunner().Responding(Pip, "cache dir", string.Empty);

        await EarlyStartProof.StartsBeforeItPlansAsync(CreateProvider(runner), runner, "cache dir");
    }

    [Fact]
    public async Task StartsNothingAsThePassBeginsWhenPipIsNotInstalled()
    {
        var runner = new FakeProcessRunner();

        await EarlyStartProof.StartsNothingAsync(CreateProvider(runner), runner);
    }

    /// <summary>pip is installed as pip3 on plenty of machines, and that is still pip.</summary>
    [Fact]
    public async Task FindsPipUnderItsPip3Spelling()
    {
        _environment.WithExecutable("pip3");
        var pip3 = _environment.FindExecutable("pip3")!;
        CreateCache();

        Assert.True(await CreateProvider().IsPresentAsync(TestContext.Current.CancellationToken));

        var runner = new FakeProcessRunner().Responding(pip3, "cache dir", string.Empty);
        var plan = await CreateProvider(runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.False(plan.IsEmpty);
        Assert.Equal(pip3, Assert.Single(plan.Steps.OfType<RunCommandStep>()).FileName);
    }

    [Fact]
    public async Task AsksPipWhereItsCacheIsRatherThanAssuming()
    {
        _environment.WithExecutable("pip");
        var elsewhere = Path.Combine(_temp.Path, "relocated-cache");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllBytes(Path.Combine(elsewhere, "payload.bin"), new byte[2048]);

        var runner = new FakeProcessRunner().Responding(Pip, "cache dir", elsewhere);
        var plan = await CreateProvider(runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("cache dir", StringComparison.Ordinal));
        Assert.Contains(plan.Steps.OfType<RunCommandStep>(), s => s.MeasuredPaths.Contains(elsewhere));
    }

    [Fact]
    public async Task AsksPipNotToColouriseThePathItIsAboutToParse()
    {
        _environment.WithExecutable("pip");
        CreateCache();

        var runner = new FakeProcessRunner().Responding(Pip, "cache dir", string.Empty);
        await CreateProvider(runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        // Without this, pip emits ANSI escapes that would land inside the parsed path.
        Assert.Contains(runner.Invocations, i =>
            i.Arguments.Contains("--no-color", StringComparison.Ordinal));
    }

    /// <summary>
    /// A failed <c>pip cache dir</c> is no answer, whatever it printed. The reply here fails and still names
    /// a populated folder that is not the default, so a provider that read the output without the exit
    /// code would measure that folder and say pip reported it.
    /// </summary>
    [Fact]
    public async Task SaysTheCacheIsTheDefaultWhenPipDidNotAnswer()
    {
        _environment.WithExecutable("pip");
        var cache = CreateCache();
        var printed = _temp.CreateDirectory("printed-cache");
        _temp.CreateFile(2048, "printed-cache", "payload.bin");

        var runner = new FakeProcessRunner().Responding(Pip, "cache dir", printed, exitCode: 1);
        var plan = await CreateProvider(runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([cache], Assert.Single(plan.Steps.OfType<RunCommandStep>()).MeasuredPaths);
        Assert.DoesNotContain(plan.Notes, n => n.Message.Contains("pip reports", StringComparison.Ordinal));
        Assert.Contains(plan.Notes, n =>
            n.Message.Contains($"pip did not say where its cache directory is, so {cache} is the documented default", StringComparison.Ordinal)
            && n.Message.Contains("pip's own command clears wherever pip really keeps it", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SaysPipReportedTheCacheWhenItDid()
    {
        _environment.WithExecutable("pip");
        var elsewhere = _temp.CreateDirectory("relocated-cache");
        _temp.CreateFile(2048, "relocated-cache", "payload.bin");

        var runner = new FakeProcessRunner().Responding(Pip, "cache dir", elsewhere);
        var plan = await CreateProvider(runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.Notes, n => n.Message == $"pip reports its cache directory as {elsewhere}.");
        Assert.DoesNotContain(plan.Notes, n => n.Message.Contains("did not say", StringComparison.Ordinal));
    }

    /// <summary>A missing default says nothing about a cache pip keeps elsewhere.</summary>
    [Fact]
    public async Task SaysTheDefaultIsMissingRatherThanTheCacheWhenPipDidNotAnswer()
    {
        _environment.WithExecutable("pip");

        var runner = new FakeProcessRunner().Responding(Pip, "cache dir", string.Empty, exitCode: 1);
        var plan = await CreateProvider(runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.StartsWith(
            "pip did not say where its cache directory is, and the documented default",
            Assert.Single(plan.Notes).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task FallsBackToTheDocumentedLocationWhenPipCannotAnswer()
    {
        _environment.WithExecutable("pip");
        var cache = CreateCache();

        var runner = new FakeProcessRunner().Responding(Pip, "cache dir", string.Empty, exitCode: 1);
        var plan = await CreateProvider(runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.Steps.OfType<RunCommandStep>(), s => s.MeasuredPaths.Contains(cache));
    }

    [Fact]
    public async Task EvictsWithPipsOwnCommandRatherThanDeletingThePath()
    {
        _environment.WithExecutable("pip");
        CreateCache();

        var runner = new FakeProcessRunner().Responding(Pip, "cache dir", string.Empty);
        var plan = await CreateProvider(runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        // §5.1: nothing is targeted for deletion; the tool is asked to purge.
        Assert.Empty(plan.TargetedPaths);
        var step = Assert.Single(plan.Steps.OfType<RunCommandStep>());
        Assert.Equal(Pip, step.FileName);
        Assert.Contains("cache purge", step.Arguments, StringComparison.Ordinal);
    }

    /// <summary>
    /// §5.6. A careless reclaim of the cache would take the folder that contains it, so that folder is
    /// asserted to survive.
    /// </summary>
    [Fact]
    public async Task NeverTargetsThePipRootAndAssertsItSurvived()
    {
        _environment.WithExecutable("pip");
        CreateCache();

        var pipRoot = Path.Combine(_environment.LocalAppData, "pip");

        var runner = new FakeProcessRunner().Responding(Pip, "cache dir", string.Empty);
        var plan = await CreateProvider(runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(pipRoot, plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == pipRoot && p.PresenceBefore is PathPresence.Present);
    }

    /// <summary>
    /// §5.6. Each configuration file pip reads holds index URLs and may carry credentials for a
    /// private index, and any one of them may be the one this machine uses, so each is asserted to
    /// survive: the site-wide file, the legacy one in the profile, and the roaming one.
    /// </summary>
    [Fact]
    public async Task AssertsEveryConfigurationFilePipReadsSurvived()
    {
        _environment.WithExecutable("pip");
        CreateCache();

        string[] configuration =
        [
            Path.Combine(_system.ProgramData, "pip", "pip.ini"),
            Path.Combine(_environment.UserProfile, "pip", "pip.ini"),
            Path.Combine(_environment.RoamingAppData, "pip", "pip.ini"),
        ];

        foreach (var file in configuration)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "[global]\nindex-url = https://example.test/simple\n");
        }

        var runner = new FakeProcessRunner().Responding(Pip, "cache dir", string.Empty);
        var plan = await CreateProvider(runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        foreach (var file in configuration)
        {
            Assert.DoesNotContain(file, plan.TargetedPaths);
            Assert.Contains(plan.ProtectedPaths, p => p.Path == file && p.PresenceBefore is PathPresence.Present);
        }
    }

    /// <summary>
    /// §5.6 names only what pip reads: <c>%LOCALAPPDATA%\pip\pip.ini</c> is no configuration of pip's,
    /// so calling it one would assert a guarantee about a file pip never opens. The folder it is in is
    /// still asserted to survive.
    /// </summary>
    [Fact]
    public async Task DoesNotNameAFileInTheCacheFolderAsConfiguration()
    {
        _environment.WithExecutable("pip");
        CreateCache();

        var runner = new FakeProcessRunner().Responding(Pip, "cache dir", string.Empty);
        var plan = await CreateProvider(runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(plan.ProtectedPaths, p => p.Path == Path.Combine(_environment.LocalAppData, "pip", "pip.ini"));
    }

    /// <summary>
    /// §5.2 read from outside: the Explore page refuses each configuration file pip reads, because
    /// each sits in a folder no provider recognises and so would otherwise be the user's to remove.
    /// </summary>
    [Fact]
    public void DeclaresEveryConfigurationFilePipReadsAsARootOfItsOwn()
    {
        var roots = CreateProvider().ToolRoots.Select(root => root.Path).ToList();

        Assert.Contains(Path.Combine(_system.ProgramData, "pip", "pip.ini"), roots);
        Assert.Contains(Path.Combine(_environment.UserProfile, "pip", "pip.ini"), roots);
        Assert.Contains(Path.Combine(_environment.RoamingAppData, "pip", "pip.ini"), roots);
        Assert.DoesNotContain(Path.Combine(_environment.LocalAppData, "pip", "pip.ini"), roots);
    }

    [Fact]
    public async Task ReportsNothingToDoWhenPipIsInstalledButHasCachedNothing()
    {
        _environment.WithExecutable("pip");

        var runner = new FakeProcessRunner().Responding(Pip, "cache dir", string.Empty);
        var plan = await CreateProvider(runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
    }

    [Fact]
    public async Task IsATierOneCacheSoItMayBePreSelected()
    {
        Assert.Equal(SafetyTier.RegenerableCache, CreateProvider().Tier);
        Assert.True(CreateProvider().Tier.IsPreSelectedByDefault());
    }

    // PIP_CACHE_DIR can move the cache between one scan and the next, so the pass's memoised location
    // must not survive an invalidation; what outlives it, while pip's inputs read the same, is held by
    // PipCacheLocationMemoryTests. The pass's invariant is not asserted here: ProviderInvalidationTests
    // holds it reflectively over every provider in the assembly, which is the stronger test — a
    // hand-written version here has to resolve a location, invalidate, and resolve again on the same
    // instance, and the obvious way of writing it constructs a second provider whose field is null
    // to begin with, so it passes with the bug present.

    /// <summary>
    /// The cache location comes back from <c>pip cache dir</c>, so it can be anywhere the user put
    /// it: past <c>MAX_PATH</c> it must still be measured rather than silently skipped.
    ///
    /// Weaker than it looks, though not for the machine-specific reason once given here. The
    /// <c>LongPathsEnabled</c> registry value is beside the point: .NET prefixes a path of 260
    /// characters or more itself, which makes an outcome-based long-path assertion unfalsifiable on
    /// every machine. See <see cref="LongPathTests.TheRuntimeStillReachesPastMaxPathWithoutOurPrefix"/>.
    /// </summary>
    [Fact]
    public async Task MeasuresACacheRelocatedBeyondMaxPath()
    {
        _environment.WithExecutable("pip");

        var deep = _temp.Path;
        while (deep.Length < 300)
        {
            deep = Path.Combine(deep, new string('p', 40));
        }

        var cache = Path.Combine(deep, "pip-cache");
        Assert.True(cache.Length > 260);

        Directory.CreateDirectory(LongPath.Extended(cache));
        File.WriteAllBytes(LongPath.Extended(Path.Combine(cache, "payload.bin")), new byte[4096]);

        var runner = new FakeProcessRunner().Responding(Pip, "cache dir", cache);
        var plan = await CreateProvider(runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.Steps.OfType<RunCommandStep>(), s => s.MeasuredPaths.Contains(cache));
        Assert.True(plan.EstimatedBytes > 0, "A cache past MAX_PATH was measured as empty.");
    }

    [Fact]
    public async Task CleanedPlacesCoverTheDefaultCacheTheCommandIsSentTo()
    {
        _environment.WithExecutable("pip");
        CreateCache();

        var runner = new FakeProcessRunner().Responding(Pip, "cache dir", string.Empty);

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider(runner)));
    }

    [Fact]
    public async Task CleanedPlacesCoverTheCachePipReportsElsewhere()
    {
        _environment.WithExecutable("pip");
        var elsewhere = Path.Combine(_temp.Path, "relocated-cache");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllBytes(Path.Combine(elsewhere, "payload.bin"), new byte[2048]);

        var runner = new FakeProcessRunner().Responding(Pip, "cache dir", elsewhere);

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider(runner)));
    }
}
