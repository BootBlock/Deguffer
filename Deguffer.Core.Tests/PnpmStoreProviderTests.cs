using Deguffer.Core.Safety;
using Deguffer.Core.Execution;
using Deguffer.Core.Exploring.Acting;
using Deguffer.Core.Providers;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// pnpm is a §5.1 provider whose estimate is the first link-aware one, so two negatives carry the
/// class: no path is ever a target, and a file some project still hard-links is never counted.
/// The link fixtures are real — a hard link costs nothing to create unelevated — so the central
/// claim is observed on every run rather than stubbed.
/// </summary>
public sealed class PnpmStoreProviderTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;

    public PnpmStoreProviderTests() =>
        _environment = new FakeUserEnvironment(_temp.Path).WithExecutable("pnpm");

    public void Dispose() => _temp.Dispose();

    private string Home => Path.Combine(_environment.LocalAppData, "pnpm");

    private string Store => Path.Combine(Home, "store", "v10");

    /// <summary>The pnpm the fake environment resolves, so a test names the program a step must run.</summary>
    private string Pnpm => _environment.FindExecutable("pnpm")!;

    private string GlobalConfig => Path.Combine(_environment.RoamingAppData, "npm", "etc", "npmrc");

    private FakeProcessRunner Reporting(string store) =>
        new FakeProcessRunner()
            .Responding(Pnpm, "store path", store + "\r\n")
            .Responding(Pnpm, "config get globalconfig", GlobalConfig + "\r\n");

    private PnpmStoreProvider CreateProvider(FakeProcessRunner? runner = null, ToolAnswerMemory? memory = null) =>
        new(_environment, runner ?? Reporting(Store), FakeProcessInspector.NothingRunning, memory: memory);

    private string Populate(string directory, int bytes = 4096)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "payload.bin"), new byte[bytes]);
        return directory;
    }

    /// <summary>One store file, hard-linked into a "project" outside the store.</summary>
    private void LinkIntoProject(string storeFile)
    {
        HardLink.To(storeFile, Path.Combine(_temp.Path, "project", "node_modules", Path.GetFileName(storeFile)));
    }

    [Fact]
    public async Task ReportsNotPresentWhenPnpmIsNotInstalled()
    {
        var provider = new PnpmStoreProvider(
            new FakeUserEnvironment(_temp.Path), new FakeProcessRunner(), FakeProcessInspector.NothingRunning);

        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));
        Assert.True((await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).IsEmpty);
    }

    /// <summary>
    /// §5.1 and the deliberate absence together: the one step is <c>store prune</c> with no
    /// <c>--force</c>, because pnpm's force means "also remove alien files" — directories the
    /// package manager did not create, which is precisely what §5.2 refuses to name as targets.
    /// </summary>
    /// <summary>#450: pnpm is asked where its store is as the pass begins, and the plan awaits that answer.</summary>
    [Fact]
    public async Task AsksPnpmWhereItsStoreIsAsThePassBegins()
    {
        Populate(Store);
        var runner = Reporting(Store);

        await EarlyStartProof.StartsBeforeItPlansAsync(CreateProvider(runner), runner, "store path");
    }

    [Fact]
    public async Task StartsNothingAsThePassBeginsWhenPnpmIsNotInstalled()
    {
        var runner = new FakeProcessRunner();
        var provider = new PnpmStoreProvider(new FakeUserEnvironment(_temp.Path), runner, FakeProcessInspector.NothingRunning);

        await EarlyStartProof.StartsNothingAsync(provider, runner);
    }

    [Fact]
    public async Task PlansPruneAloneAndNeverForce()
    {
        Populate(Store);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(plan.Steps.OfType<RunCommandStep>());
        Assert.Equal(Pnpm, step.FileName);
        Assert.Equal("store prune", step.Arguments);
        Assert.Equal([Store], step.MeasuredPaths);
        Assert.Empty(plan.TargetedPaths);
    }

    /// <summary>
    /// The figure counts only files no project links, so removing a project's <c>node_modules</c>
    /// changes it without touching the store. The plan says so, because the re-plan after a clean
    /// has no path to find that connection by. See <see cref="RunChanges"/>.
    /// </summary>
    [Fact]
    public async Task SaysItsFigureDependsOnLinksFromOutsideTheStore()
    {
        Populate(Store);

        Assert.True((await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken)).CountsLinksFromElsewhere);
    }

    /// <summary>
    /// The number this provider waited a phase for. Summing file lengths would count the linked
    /// file and promise 68 KB; pruning would free 4 KB; the §5.4 rule is that the smaller, true
    /// figure is the one shown.
    /// </summary>
    [Fact]
    public async Task TheEstimateExcludesFilesProjectsStillLink()
    {
        Populate(Store);
        var shared = Path.Combine(Store, "shared.bin");
        File.WriteAllBytes(shared, new byte[65536]);
        LinkIntoProject(shared);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        // Logical, which is also the reclaimable figure. Allocated rounds to the volume's cluster
        // size and would make this a claim about the disk the test runs on.
        Assert.Equal(4096, plan.Estimated.Logical);
        Assert.True(plan.Estimated.IsApproximate);
    }

    /// <summary>
    /// A failed <c>store path</c> is no answer, whatever it printed. The reply here fails and still
    /// names a populated store, so a provider that read the output without the exit code would offer
    /// to prune it.
    /// </summary>
    [Fact]
    public async Task OffersNothingWhenPnpmFailsWhilePrintingAStore()
    {
        Populate(Store);

        var plan = await CreateProvider(new FakeProcessRunner().Responding(Pnpm, "store path", Store, exitCode: 1)).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.True(plan.WasNotExamined);
        Assert.Contains(plan.Notes, n => n.Message.Contains("did not say where", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OffersNothingWhenPnpmDoesNotSayWhereItsStoreIs()
    {
        foreach (var answer in new[] { "", "not-a-path", "relative\\store" })
        {
            var provider = CreateProvider(new FakeProcessRunner().Responding(Pnpm, "store path", answer));

            // pnpm is on the machine, so the row is present with nothing to reclaim — and the
            // store behind it, wherever it is, would be reported as "Already clear".
            Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

            var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

            Assert.True(plan.IsEmpty);
            Assert.Contains(plan.Notes, n => n.Message.Contains("did not say where", StringComparison.Ordinal));

            // An admission rather than a clean bill of health. Not HasUnreadableRoot: nothing
            // refused Deguffer anything, it was never told where to look.
            Assert.True(plan.WasNotExamined);
            Assert.False(plan.HasUnreadableRoot);
        }
    }

    /// <summary>
    /// A volume root has no containing directory to protect and is a store no pnpm writes, so an
    /// answer naming one is treated as no answer rather than measured.
    /// </summary>
    [Fact]
    public async Task OffersNothingForAStoreAtAVolumeRoot()
    {
        var plan = await CreateProvider(new FakeProcessRunner().Responding(Pnpm, "store path", @"C:\")).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.True(plan.WasNotExamined);
    }

    [Fact]
    public async Task SaysSoWhenTheStoreDoesNotExistYet()
    {
        var provider = CreateProvider();

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.Contains(plan.Notes, n => n.Message.Contains("does not exist yet", StringComparison.Ordinal));

        // The other side of the boundary: pnpm said where its store is and it is not there yet, so
        // "Already clear" is the true answer and must stay available.
        Assert.False(plan.WasNotExamined);
    }

    /// <summary>
    /// §5.6, and the store heads the list. `pnpm store prune` works inside the store, so a command
    /// that took the whole directory would destroy every package on the machine — and a plan that
    /// named only the store's neighbours would report that run as a success.
    /// </summary>
    [Fact]
    public async Task AssertsTheStoreItselfAndItsNeighboursSurvive()
    {
        Populate(Store);
        Populate(Path.Combine(Home, "global"));

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        foreach (var path in (string[])[Store, Path.Combine(Home, "store"), Home, Path.Combine(Home, "global")])
        {
            Assert.Contains(plan.ProtectedPaths, p =>
                p.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && p.PresenceBefore is PathPresence.Present);
        }
    }

    /// <summary>
    /// The §5.6 negative for the store itself. Every other check on this plan passes while the
    /// store is gone, which is exactly why the store has to be one of them.
    /// </summary>
    [Fact]
    public async Task VerificationFailsLoudlyIfThePruneTookTheWholeStore()
    {
        Populate(Store);
        Populate(Path.Combine(Home, "global"));

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Directory.Delete(Store, recursive: true);

        var verification = await provider.VerifyAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.False(verification.Passed);
        Assert.Contains(verification.Failures, c => c.Subject.Equals(Store, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task HonoursPnpmHomeWhenItHasBeenMoved()
    {
        var moved = Path.Combine(_temp.Path, "moved-pnpm-home");
        _environment.WithEnvironmentVariable("PNPM_HOME", moved);
        Populate(Store);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(moved, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task VerificationFailsLoudlyIfTheGlobalPackagesVanished()
    {
        Populate(Store);
        var global = Populate(Path.Combine(Home, "global"));

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        // Simulate the over-broad command §5.6 exists to catch.
        Directory.Delete(global, recursive: true);

        var verification = await provider.VerifyAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.False(verification.Passed);
        Assert.Contains(verification.Failures, c => c.Subject.Equals(global, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AsksPnpmForTheStoreOnceAndThenRemembers()
    {
        Populate(Store);
        var runner = Reporting(Store);
        var provider = CreateProvider(runner);

        await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        // The store and the global configuration it depends on, asked together and once each.
        Assert.Equal(
            ["config get globalconfig", "store path"],
            runner.Invocations.Select(i => i.Arguments).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// <c>store-dir</c> configuration moves the store between scans, so a rescan after a settings
    /// file changed has to ask again rather than measure a store pnpm has stopped using. With
    /// nothing changed it is answered from memory (<see cref="PnpmStoreProviderMemoryTests"/>).
    /// </summary>
    [Fact]
    public async Task AsksAgainAfterAnInvalidationOnceASettingsFileChanged()
    {
        Populate(Store);
        var clock = new ManualTimeProvider();
        clock.Advance(DateTimeOffset.UtcNow - clock.GetUtcNow() + TimeSpan.FromHours(1));
        var runner = Reporting(Store);
        var provider = CreateProvider(runner, new ToolAnswerMemory(clock));

        await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        File.WriteAllText(Path.Combine(_environment.UserProfile, ".npmrc"), @"store-dir=D:\pnpm-store");
        provider.InvalidateCaches();
        await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(2, runner.Invocations.Count(i => i.Arguments == "store path"));
    }

    [Fact]
    public async Task WarnsWhenNodeIsRunning()
    {
        Populate(Store);

        var provider = new PnpmStoreProvider(_environment, Reporting(Store), new FakeProcessInspector("node"));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.Notes, n => n.Severity == PlanNoteSeverity.Warning);
    }

    /// <summary>
    /// §7.1 over a store outside pnpm's home, which is where one <c>store-dir</c> moved, or one on a
    /// second drive, sits. Every project on the machine links into it, and removing the folder that
    /// holds it removes the store too, so both are refused.
    /// </summary>
    [Fact]
    public async Task ExploreRefusesAStoreOutsidePnpmsHomeAndTheFolderHoldingIt()
    {
        var holder = Path.Combine(_environment.UserProfile, ".pnpm-store");
        var store = Populate(Path.Combine(holder, "v10"));

        var provider = CreateProvider(Reporting(store));
        var policy = await ExploreActionPolicy.ForAsync(
            new FakeSystemDirectories(_temp.Path), _environment, new FakeVolumeInventory(), [provider], TestContext.Current.CancellationToken);

        Assert.False(store.StartsWith(provider.HomeDirectory, StringComparison.OrdinalIgnoreCase));

        Assert.False(policy.MayRemove(store).IsAllowed);
        Assert.False(policy.MayRemove(Path.Combine(store, "files")).IsAllowed);
        Assert.False(policy.MayRemove(holder).IsAllowed);
    }

    [Fact]
    public async Task CleanedPlacesCoverTheDefaultStoreThePruneIsSentTo()
    {
        Populate(Store);

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider()));
    }

    [Fact]
    public async Task CleanedPlacesCoverAStorePnpmReportsOutsideItsHome()
    {
        var store = Populate(Path.Combine(_environment.UserProfile, ".pnpm-store", "v10"));

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider(Reporting(store))));
    }
}
