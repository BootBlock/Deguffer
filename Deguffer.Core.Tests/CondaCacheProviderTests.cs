using Deguffer.Core.Execution;
using Deguffer.Core.Exploring.Acting;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// Conda is the provider whose estimate is not Deguffer's own measurement, so the property that
/// carries the class is that the two numbers stay apart: the figure offered to the user is conda's
/// dry run, which already discounts everything an environment hard-links, and the far larger
/// measurement of the same directories is kept only for the after-run delta.
///
/// Everything runs through <see cref="FakeProcessRunner"/>, so the rules are proved with no conda
/// installed.
/// </summary>
public sealed class CondaCacheProviderTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly FakeSystemDirectories _system;

    public CondaCacheProviderTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path).WithExecutable("conda");
        _system = new FakeSystemDirectories(_temp.Path);
    }

    public void Dispose() => _temp.Dispose();

    /// <summary>Where the fake environment puts conda on <c>PATH</c>.</summary>
    private string Conda => _environment.FindExecutable("conda")!;

    private string RootPrefix => Path.Combine(_environment.UserProfile, "miniconda3");

    private string PackageCache => Path.Combine(RootPrefix, "pkgs");

    private string Environments => Path.Combine(RootPrefix, "envs");

    private static string Quote(string path) => "\"" + path.Replace("\\", "\\\\") + "\"";

    private string InfoJson(params string[] packageCaches)
    {
        var caches = packageCaches.Length > 0 ? packageCaches : [PackageCache];

        return "{ \"root_prefix\": " + Quote(RootPrefix)
            + ", \"pkgs_dirs\": [" + string.Join(", ", caches.Select(Quote)) + "]"
            + ", \"envs_dirs\": [" + Quote(Environments) + "] }";
    }

    /// <summary>
    /// Conda's dry-run report. The trailing line is deliberate: a dry run finishes by raising its
    /// own exit exception, and versions have differed in what reaches stdout afterwards.
    /// </summary>
    private static string CleanJson(long tarballs, long packages) =>
        "{ \"success\": true"
        + ", \"tarballs\": { \"total_size\": " + tarballs + " }"
        + ", \"packages\": { \"total_size\": " + packages + " } }"
        + "\r\nDryRunExit: Dry run. Exiting.";

    /// <summary>
    /// Conda's two reports, answered only by <paramref name="conda"/> — the program the test expects
    /// the provider to have found, which is <see cref="Conda"/> unless the test finds it elsewhere.
    /// </summary>
    private FakeProcessRunner Reporting(
        string? info = null,
        string? clean = null,
        string? conda = null,
        params string[] packageCaches) =>
        new FakeProcessRunner()
            .Responding(conda ?? Conda, "info --json", info ?? InfoJson(packageCaches))
            .Responding(conda ?? Conda, "--dry-run", clean ?? CleanJson(tarballs: 1_000, packages: 9_000));

    private CondaCacheProvider CreateProvider(FakeProcessRunner? runner = null) =>
        new(_environment, runner ?? Reporting(), FakeProcessInspector.NothingRunning, systemDirectories: _system);

    private static string Populate(string directory, int bytes = 4096)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "payload.bin"), new byte[bytes]);
        return directory;
    }

    [Fact]
    public async Task ReportsNotPresentWhenCondaIsNotInstalled()
    {
        var provider = new CondaCacheProvider(
            new FakeUserEnvironment(_temp.Path),
            new FakeProcessRunner(),
            FakeProcessInspector.NothingRunning,
            systemDirectories: _system);

        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));
        Assert.True((await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).IsEmpty);
    }

    /// <summary>
    /// #450: conda is asked where its caches are and then what its clean would remove as the pass begins,
    /// and the plan awaits both answers.
    /// </summary>
    [Fact]
    public async Task AsksCondaWhereItsCachesAreAndWhatItsCleanWouldRemoveAsThePassBegins()
    {
        Populate(PackageCache);
        var runner = Reporting();

        var plan = await EarlyStartProof.StartsBeforeItPlansAsync(CreateProvider(runner), runner, "info --json", "--dry-run");

        Assert.Equal(10_000, plan.EstimatedBytes);
    }

    [Fact]
    public async Task StartsNothingAsThePassBeginsWhenCondaIsNotInstalled()
    {
        var runner = new FakeProcessRunner();
        var provider = new CondaCacheProvider(
            new FakeUserEnvironment(_temp.Path), runner, FakeProcessInspector.NothingRunning, systemDirectories: _system);

        await EarlyStartProof.StartsNothingAsync(provider, runner);
    }

    /// <summary>The dry run waits, as in the plan, on a package cache conda named being there.</summary>
    [Fact]
    public async Task StopsAfterWhereItsCachesAreAsThePassBeginsWhenCondaHasCachedNothing()
    {
        var runner = Reporting();

        await EarlyStartProof.StartsOnlyAsync(CreateProvider(runner), runner, "info --json");
    }

    /// <summary>
    /// §5.1, and the two flags this provider will not pass. <c>--all</c> would take conda's log
    /// files, which §3 places in Tier 3 rather than in this Tier 2 plan, and
    /// <c>--force-pkgs-dirs</c> removes every writable cache whole — conda's own help says it
    /// breaks environments that link by symlink.
    /// </summary>
    [Fact]
    public async Task PlansCondasOwnCommandWithNeitherAllNorForce()
    {
        Populate(PackageCache);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(plan.Steps.OfType<RunCommandStep>());
        Assert.Equal(Conda, step.FileName);
        Assert.Equal("clean --index-cache --packages --tarballs --tempfiles --yes", step.Arguments);
        Assert.DoesNotContain("--all", step.Arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("force-pkgs-dirs", step.Arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("--logfiles", step.Arguments, StringComparison.Ordinal);
        Assert.Empty(plan.TargetedPaths);
    }

    /// <summary>
    /// The central claim. The cache measures 64 KB here because an environment hard-links all of
    /// it; conda's own accounting says 10 KB is unused. Offering the measured figure would promise
    /// six times what the command can free, which is §5.4's over-report on a second subject.
    /// </summary>
    [Fact]
    public async Task TheEstimateIsCondasOwnFigureRatherThanTheMeasuredCache()
    {
        Populate(PackageCache, bytes: 65536);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(10_000, plan.EstimatedBytes);
        Assert.True(plan.Estimated.IsApproximate);
    }

    /// <summary>
    /// The index cache is listed by path in conda's report and never sized, so Deguffer measures
    /// that part itself and adds it. Nothing else in the estimate comes from the filesystem.
    /// </summary>
    [Fact]
    public async Task AddsItsOwnMeasureOfTheIndexCacheWhichCondaDoesNotSize()
    {
        Populate(PackageCache);
        // A whole 4 KB cluster, because this figure is the allocated one: on the file-table
        // route a 2048-byte file reports 4096 and the sum would depend on how Deguffer was
        // launched.
        Populate(Path.Combine(PackageCache, "cache"), bytes: 4096);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        // Logical, which is also the reclaimable figure. Allocated rounds to the volume's cluster
        // size, so an exact expectation on it would be a claim about the disk the test happens to
        // run on, and would differ between the two scan routes.
        Assert.Equal(10_000 + 4096, plan.Estimated.Logical);
    }

    /// <summary>
    /// The delta must subtract like from like. The estimate is conda's figure and the executor
    /// re-measures the caches, so without Deguffer's own plan-time probe of those same paths the
    /// reclaim would be computed from two different kinds of number.
    /// </summary>
    [Fact]
    public async Task CarriesDeguffersOwnProbeOfTheCachesForTheAfterRunDelta()
    {
        Populate(PackageCache, bytes: 65536);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(plan.Steps.OfType<RunCommandStep>());
        Assert.Equal(Conda, step.FileName);
        Assert.Equal(65536, step.MeasuredBefore?.Reclaimable);
        Assert.NotEqual(step.MeasuredBefore?.Reclaimable, step.EstimatedBytes);
    }

    /// <summary>
    /// The delta, driven end to end. The command clears the caches, so the run reclaimed every
    /// byte they held — not the smaller figure conda predicted, and not a negative number from
    /// subtracting a measurement from a prediction.
    /// </summary>
    [Fact]
    public async Task ReportsReclaimAgainstItsOwnProbeRatherThanCondasFigure()
    {
        Populate(PackageCache, bytes: 65536);
        Populate(Environments);
        var configuration = Path.Combine(_environment.UserProfile, ".condarc");
        File.WriteAllText(configuration, "channels: []");

        // Stands in for the command actually clearing the cache, so the executor's after-measure
        // has something to subtract. conda empties a package cache and leaves the folder, which
        // §5.6 asserts survived.
        var runner = Reporting().Replying(Conda, arguments =>
        {
            if (arguments.EndsWith("--yes", StringComparison.Ordinal))
            {
                File.Delete(Path.Combine(PackageCache, "payload.bin"));
                return new Safety.CommandOutcome(0, "done", string.Empty);
            }

            return null;
        });

        var provider = CreateProvider(runner);
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.Equal(65536, result.BytesReclaimed);
        Assert.DoesNotContain("grew", Assert.Single(result.Steps).Message, StringComparison.Ordinal);

        Assert.True(result.Verification!.Passed, result.Verification.Summary);
        Assert.True(Directory.Exists(RootPrefix));
        Assert.True(Directory.Exists(PackageCache));
        Assert.True(File.Exists(Path.Combine(Environments, "payload.bin")));
        Assert.True(File.Exists(configuration));
    }

    /// <summary>
    /// Where conda will not report, the only substitute figure is the wrong one, so the plan
    /// offers nothing and says why rather than falling back to measuring the caches.
    /// </summary>
    [Fact]
    public async Task OffersNothingWhenTheDryRunCannotBeRead()
    {
        Populate(PackageCache, bytes: 65536);

        foreach (var answer in new[] { "", "not json at all", "{ \"success\": false }", "{ \"success\":" })
        {
            var provider = CreateProvider(Reporting(clean: answer));

            // conda is installed, so the row is present with nothing to reclaim — and 64 KB of
            // cache sits behind a plan the shell would otherwise render as "Already clear".
            Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

            var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

            Assert.True(plan.IsEmpty);
            Assert.Contains(plan.Notes, n =>
                n.Message.Contains("would count the packages", StringComparison.Ordinal));
            Assert.True(plan.WasNotExamined);
        }
    }

    [Fact]
    public async Task OffersNothingWhenCondaDoesNotSayWhereItsCachesAre()
    {
        var provider = CreateProvider(Reporting(info: "not json"));

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.Contains(plan.Notes, n => n.Message.Contains("did not describe", StringComparison.Ordinal));

        // An admission rather than a clean bill of health: conda would not say where to look, so
        // nothing here was examined.
        Assert.True(plan.WasNotExamined);
        Assert.False(plan.HasUnreadableRoot);
    }

    [Fact]
    public async Task SaysSoWhenCondaHasCachedNothingYet()
    {
        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.Contains(plan.Notes, n => n.Message.Contains("cached nothing yet", StringComparison.Ordinal));

        // The other side of the boundary: the caches were located and are genuinely empty, so
        // "Already clear" is the true answer and must stay available.
        Assert.False(plan.WasNotExamined);
    }

    [Fact]
    public async Task SaysSoWhenCondaReportsNothingUnused()
    {
        Populate(PackageCache, bytes: 65536);

        var plan = await CreateProvider(Reporting(clean: CleanJson(tarballs: 0, packages: 0))).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.Contains(plan.Notes, n => n.Message.Contains("nothing unused", StringComparison.Ordinal));
        Assert.False(plan.WasNotExamined);
    }

    /// <summary>
    /// §5.6. What sits beside a package cache is everything conda installed: the base environment
    /// in the prefix, the user's environments whose packages link back into the cache being
    /// cleaned, and a configuration file that can carry channel tokens.
    /// </summary>
    [Fact]
    public async Task AssertsTheInstallationEnvironmentsAndConfigurationSurvive()
    {
        Populate(PackageCache);
        Populate(Environments);
        File.WriteAllText(Path.Combine(_environment.UserProfile, ".condarc"), "channels: []");

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        foreach (var path in (string[])
                 [RootPrefix, Environments, PackageCache, Path.Combine(_environment.UserProfile, ".condarc")])
        {
            Assert.Contains(plan.ProtectedPaths, p =>
                p.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && p.PresenceBefore is PathPresence.Present);
        }
    }

    [Fact]
    public async Task VerificationFailsLoudlyIfTheEnvironmentsVanished()
    {
        Populate(PackageCache);
        var environments = Populate(Environments);

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        // Simulate the over-broad command §5.6 exists to catch.
        Directory.Delete(environments, recursive: true);

        var verification = await provider.VerifyAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.False(verification.Passed);
        Assert.Contains(verification.Failures, c =>
            c.Subject.Equals(environments, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Conda reports several writable caches on a machine with more than one installation, and
    /// each is a location the command clears and a directory that must itself survive.
    /// </summary>
    [Fact]
    public async Task CoversEveryPackageCacheCondaReports()
    {
        var second = Path.Combine(_temp.Path, "shared-pkgs");
        Populate(PackageCache);
        Populate(second);

        var plan = await CreateProvider(Reporting(packageCaches: [PackageCache, second])).PlanAsync(ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(plan.Steps.OfType<RunCommandStep>());
        Assert.Equal(Conda, step.FileName);
        Assert.Equal([PackageCache, second], step.MeasuredPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(second, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CleanedPlacesCoverTheDefaultPackageCacheTheCommandIsSentTo()
    {
        Populate(PackageCache);

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider()));
    }

    [Fact]
    public async Task CleanedPlacesCoverAPackageCacheCondaReportsAwayFromTheDefaults()
    {
        var shared = Populate(Path.Combine(_temp.Path, "shared-pkgs"));

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider(Reporting(packageCaches: [shared]))));
    }

    /// <summary>
    /// A cache conda names but which is not on disk is neither measured nor cleared, so a stale
    /// entry in a configuration file does not produce a step that reclaims nothing.
    /// </summary>
    [Fact]
    public async Task IgnoresAReportedCacheThatIsNotThere()
    {
        Populate(PackageCache);

        var plan = await CreateProvider(
            Reporting(packageCaches: [PackageCache, Path.Combine(_temp.Path, "absent-pkgs")])).PlanAsync(ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(plan.Steps.OfType<RunCommandStep>());
        Assert.Equal(Conda, step.FileName);
        Assert.Equal([PackageCache], step.MeasuredPaths);
    }

    /// <summary>
    /// Conda's installer does not put it on <c>PATH</c> by default, so an environment variable and
    /// the documented install locations are how it is found on an ordinary machine.
    /// </summary>
    [Fact]
    public async Task FindsCondaThroughCondaExeWhenItIsNotOnPath()
    {
        var exe = Path.Combine(_temp.Path, "elsewhere", "Scripts", "conda.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllBytes(exe, []);

        var environment = new FakeUserEnvironment(_temp.Path).WithEnvironmentVariable("CONDA_EXE", exe);
        Populate(Path.Combine(environment.UserProfile, "miniconda3", "pkgs"));

        var provider = new CondaCacheProvider(
            environment, Reporting(conda: exe), FakeProcessInspector.NothingRunning, systemDirectories: _system);

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        // The step runs the conda CONDA_EXE names: found is only half of it if the clean ran another.
        var step = Assert.Single((await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).Steps.OfType<RunCommandStep>());
        Assert.Equal(exe, step.FileName);
    }

    /// <summary>
    /// A <c>conda.exe</c> Windows will not describe may be there, so it is found rather than read as
    /// absent. The absent reading hid the row and told the plan conda is not installed.
    /// </summary>
    [Fact]
    public async Task FindsCondaThroughCondaExeWhereWindowsWillNotDescribeIt()
    {
        var exe = Path.Combine(_temp.Path, "elsewhere", "Scripts", "conda.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllBytes(exe, []);

        var environment = new FakeUserEnvironment(_temp.Path).WithEnvironmentVariable("CONDA_EXE", exe);
        Populate(Path.Combine(environment.UserProfile, "miniconda3", "pkgs"));
        var runner = Reporting(conda: exe);

        var provider = new CondaCacheProvider(
            environment, runner, FakeProcessInspector.NothingRunning, systemDirectories: _system);

        using var denied = DeniedDirectory.WithUnreadableFile(exe);

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var step = Assert.Single((await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).Steps.OfType<RunCommandStep>());
        Assert.Equal(exe, step.FileName);
    }

    /// <summary>
    /// A refusal from a directory Windows will not describe says nothing about the name probed in it,
    /// so it does not shadow the installation that is there.
    /// </summary>
    [Fact]
    public async Task ACondaExeInADirectoryWindowsWillNotDescribeDoesNotShadowTheInstallation()
    {
        var scripts = Path.Combine(_temp.Path, "elsewhere", "Scripts");
        var refused = Path.Combine(scripts, "conda.exe");
        Directory.CreateDirectory(scripts);
        File.WriteAllBytes(refused, []);

        var environment = new FakeUserEnvironment(_temp.Path).WithEnvironmentVariable("CONDA_EXE", refused);
        var installed = Path.Combine(environment.UserProfile, "anaconda3", "Scripts", "conda.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(installed)!);
        File.WriteAllBytes(installed, []);

        // Registered with conda's empty answer, which leaves the plan unexamined: the test is about
        // which conda is asked, not what it says.
        var runner = new FakeProcessRunner().Responding(installed, "info --json", string.Empty);
        var provider = new CondaCacheProvider(
            environment, runner, FakeProcessInspector.NothingRunning, systemDirectories: _system);

        using var file = DeniedDirectory.WithUnreadableFile(refused);
        using var directory = DeniedDirectory.WithUnreadableAttributes(scripts);

        await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(runner.Invocations, call => call.FileName.Equals(installed, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(runner.Invocations, call => call.FileName.Equals(refused, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task FindsCondaAtItsDocumentedInstallLocationWhereWindowsWillNotDescribeIt()
    {
        var environment = new FakeUserEnvironment(_temp.Path);
        var exe = Path.Combine(environment.UserProfile, "anaconda3", "Scripts", "conda.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllBytes(exe, []);

        Populate(PackageCache);

        var provider = new CondaCacheProvider(
            environment, Reporting(conda: exe), FakeProcessInspector.NothingRunning, systemDirectories: _system);

        using var denied = DeniedDirectory.WithUnreadableFile(exe);

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var step = Assert.Single((await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).Steps.OfType<RunCommandStep>());
        Assert.Equal(exe, step.FileName);
    }

    [Fact]
    public async Task FindsCondaAtItsDocumentedInstallLocation()
    {
        var environment = new FakeUserEnvironment(_temp.Path);
        var exe = Path.Combine(environment.UserProfile, "anaconda3", "Scripts", "conda.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllBytes(exe, []);

        Populate(PackageCache);

        var provider = new CondaCacheProvider(
            environment, Reporting(conda: exe), FakeProcessInspector.NothingRunning, systemDirectories: _system);

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        // The step runs the conda found at the install location, so the location queries and the
        // clean all reach the same program.
        var step = Assert.Single((await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).Steps.OfType<RunCommandStep>());
        Assert.Equal(exe, step.FileName);
    }

    [Fact]
    public async Task AsksCondaWhereThingsAreOnceAndThenRemembers()
    {
        Populate(PackageCache);
        var runner = Reporting();
        var provider = CreateProvider(runner);

        await provider.IsPresentAsync(TestContext.Current.CancellationToken);
        await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Single(runner.Invocations, i => i.Arguments == "info --json");
    }

    /// <summary>
    /// A <c>.condarc</c> edit moves the package caches between scans, so a rescan asks again
    /// rather than measuring a directory conda has stopped using. With nothing changed, the rescan
    /// is answered from memory instead (<see cref="CondaLocationMemoryTests"/>).
    /// </summary>
    [Fact]
    public async Task AsksAgainAfterAnInvalidationOnceTheConfigurationChanged()
    {
        Populate(PackageCache);
        var runner = Reporting();
        var provider = CreateProvider(runner);

        await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        File.WriteAllText(Path.Combine(_environment.UserProfile, ".condarc"), @"pkgs_dirs: [D:\pkgs]");
        provider.InvalidateCaches();
        await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(2, runner.Invocations.Count(i => i.Arguments == "info --json"));
    }

    /// <summary>
    /// The dry run is asked again on every pass: what is unused changes whenever an environment does,
    /// so a figure kept past its pass would describe a machine that has moved on. Within a pass it is
    /// asked once, because the start of the pass and the plan await the one answer (#450).
    /// </summary>
    [Fact]
    public async Task AsksForTheDryRunAgainOnEveryPassBecauseTheFigureMoves()
    {
        Populate(PackageCache);
        var runner = Reporting();
        var provider = CreateProvider(runner);

        await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        provider.InvalidateCaches();
        await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(2, runner.Invocations.Count(i => i.Arguments.Contains("--dry-run", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task WarnsWhenCondaIsRunning()
    {
        Populate(PackageCache);

        var provider = new CondaCacheProvider(
            _environment, Reporting(), new FakeProcessInspector("conda"), systemDirectories: _system);

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.Notes, n => n.Severity == PlanNoteSeverity.Warning);
    }

    /// <summary>
    /// The plan reports a delta taken from a probe, so what matters here is that the probe counts a
    /// package directory nesting past <c>MAX_PATH</c> rather than stopping short of it: the shallow
    /// and the deep bytes both reach the figure.
    ///
    /// It says nothing about the <c>\\?\</c> prefix. The runtime supplies one at 260 characters
    /// whatever Core does — <see cref="LongPathTests.TheRuntimeStillReachesPastMaxPathWithoutOurPrefix"/>
    /// — so §6.3 is proved by the assertions on the form of a path, not by a measurement.
    /// </summary>
    [Fact]
    public async Task MeasuresACacheDeeperThanMaxPath()
    {
        var deep = Populate(PackageCache);
        while (deep.Length <= 260)
        {
            deep = Path.Combine(deep, new string('c', 40));
        }

        Directory.CreateDirectory(LongPath.Extended(deep));
        File.WriteAllBytes(LongPath.Extended(Path.Combine(deep, "payload.bin")), new byte[8192]);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(plan.Steps.OfType<RunCommandStep>());
        Assert.Equal(Conda, step.FileName);
        Assert.Equal(4096 + 8192, step.MeasuredBefore?.Reclaimable);
    }

    /// <summary>
    /// A failed <c>conda info --json</c> is no answer, whatever it printed. The reply here fails and
    /// still describes a populated package cache, so a provider that read the output without the exit
    /// code would offer to clean it.
    /// </summary>
    [Fact]
    public async Task OffersNothingWhenCondaFailsWhileDescribingItsCaches()
    {
        Populate(PackageCache);

        var runner = new FakeProcessRunner()
            .Responding(Conda, "info --json", InfoJson(), exitCode: 1)
            .Responding(Conda, "--dry-run", CleanJson(tarballs: 1_000, packages: 9_000));
        var plan = await CreateProvider(runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.True(plan.WasNotExamined);
        Assert.Contains(plan.Notes, n => n.Message.Contains("conda did not describe", StringComparison.Ordinal));
    }

    /// <summary>
    /// §7.1 over everything <c>conda info --json</c> reports: the installation prefix, the
    /// environment directories and the package cache. The plan asserts each survives and clears the
    /// cache with conda's own command, so none is removable by hand, and an environment directory
    /// outside the prefix is refused as surely as the one inside it.
    /// </summary>
    [Fact]
    public async Task ExploreRefusesThePrefixTheEnvironmentsAndThePackageCacheCondaReports()
    {
        var elsewhere = Path.Combine(_environment.UserProfile, "conda-envs");

        // A second package cache outside the prefix, because the prefix's own root already refuses
        // everything in pkgs. Only a cache it does not contain shows the cache declarations biting.
        var outsideCache = Path.Combine(_environment.UserProfile, "conda-pkgs");

        // A cache with something in it, or the plan has nothing to protect a survivor for.
        Populate(Path.Combine(PackageCache, "numpy-1.26.4-py312"));
        Populate(Path.Combine(outsideCache, "scipy-1.13.0-py312"));

        var info = "{ \"root_prefix\": " + Quote(RootPrefix)
            + ", \"pkgs_dirs\": [" + Quote(PackageCache) + ", " + Quote(outsideCache) + "]"
            + ", \"envs_dirs\": [" + Quote(Environments) + ", " + Quote(elsewhere) + "] }";

        var provider = CreateProvider(Reporting(info: info));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        var policy = await ExploreActionPolicy.ForAsync(_system, _environment, new FakeVolumeInventory(), [provider], TestContext.Current.CancellationToken);

        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(elsewhere, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(outsideCache, StringComparison.OrdinalIgnoreCase));

        Assert.False(policy.MayRemove(RootPrefix).IsAllowed);
        Assert.False(policy.MayRemove(Path.Combine(RootPrefix, "Lib")).IsAllowed);
        Assert.False(policy.MayRemove(PackageCache).IsAllowed);
        Assert.False(policy.MayRemove(Path.Combine(PackageCache, "numpy-1.26.4-py312")).IsAllowed);
        Assert.False(policy.MayRemove(outsideCache).IsAllowed);
        Assert.False(policy.MayRemove(Path.Combine(outsideCache, "scipy-1.13.0-py312")).IsAllowed);
        Assert.False(policy.MayRemove(Path.Combine(Environments, "science")).IsAllowed);
        Assert.False(policy.MayRemove(elsewhere).IsAllowed);
        Assert.False(policy.MayRemove(Path.Combine(elsewhere, "science")).IsAllowed);
    }

    /// <summary>
    /// A package cache conda names and Windows will not describe is reported as one Deguffer could
    /// not reach, and not as a cache that is not there yet. "Conda is installed but has cached
    /// nothing yet" was said about a cache holding 4 KB, because a filter through the two-state
    /// probe dropped it before anything asked why.
    /// </summary>
    [Fact]
    public async Task APackageCacheWindowsWillNotDescribeIsSaidToBeUnreachedRatherThanEmpty()
    {
        Populate(PackageCache);

        using var denied = DeniedDirectory.WithUnreadableAttributes(PackageCache);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.HasUnreadableRoot);
        Assert.Empty(plan.Steps);
        Assert.Contains(
            plan.Notes,
            n => n.Severity == PlanNoteSeverity.Warning && n.Message.Contains(PackageCache, StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Notes, n => n.Message.Contains("cached nothing", StringComparison.Ordinal));
    }

    /// <summary>
    /// Beside a cache that is there, one Windows will not describe is still named, and the row still
    /// carries the flag: conda's command runs as this account too, so its figure may not cover it.
    /// </summary>
    [Fact]
    public async Task ASecondPackageCacheWindowsWillNotDescribeIsNamedBesideTheCommand()
    {
        var refused = Populate(Path.Combine(_environment.LocalAppData, "conda", "pkgs"));
        Populate(PackageCache);

        using var denied = DeniedDirectory.WithUnreadableAttributes(refused);

        var plan = await CreateProvider(Reporting(packageCaches: [PackageCache, refused])).PlanAsync(ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(plan.Steps.OfType<RunCommandStep>());
        Assert.Equal(Conda, step.FileName);
        Assert.Equal([PackageCache], step.MeasuredPaths);
        Assert.True(plan.HasUnreadableRoot);
        Assert.Contains(
            plan.Notes,
            n => n.Severity == PlanNoteSeverity.Warning && n.Message.Contains(refused, StringComparison.Ordinal));
    }
    /// <summary>
    /// The index cache sits inside its package cache, so the package caches and the index caches are
    /// measured in one call, and the walk of each package cache reads its index cache's figure on the
    /// way rather than walking it again. The probe the executor subtracts from is the package caches
    /// alone, which already hold the index cache: adding the index cache to it would count it twice.
    /// </summary>
    [Fact]
    public async Task MeasuresTheIndexCacheInTheSameCallAndCountsItOnceInTheProbe()
    {
        Populate(PackageCache, bytes: 65536);
        Populate(Path.Combine(PackageCache, "cache"), bytes: 4096);
        var scanner = new FakeDirectoryScanner();

        var plan = await new CondaCacheProvider(
            _environment, Reporting(), FakeProcessInspector.NothingRunning, scanner, _system).PlanAsync(ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(plan.Steps.OfType<RunCommandStep>());
        Assert.Equal(1, scanner.MeasureManyCalls);
        Assert.Equal(65536 + 4096, step.MeasuredBefore?.Reclaimable);
        Assert.Equal(10_000 + 4096, step.Estimated.Logical);
    }
}
