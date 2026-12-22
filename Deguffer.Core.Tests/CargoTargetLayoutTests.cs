using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// What inside a Cargo <c>target</c> the two Rust rows offer, and what they leave standing.
///
/// <para>The layouts are the ones Cargo 1.98 was measured writing: a profile holds <c>.cargo-lock</c>
/// and <c>.fingerprint</c>, a target triple's folder holds Cargo's own tag and its profiles, and a
/// project's build scripts keep their own output beside them. No Rust toolchain runs for any of it.
/// The profile layout Cargo writes from 1.100 is in <see cref="CargoBuildUnitLayoutTests"/>.</para>
/// </summary>
public sealed class CargoTargetLayoutTests : IDisposable
{
    private readonly CargoTargetFixture _cargo = new();

    public void Dispose() => _cargo.Dispose();

    // ---- §5.2: recognised children only --------------------------------------------------------

    /// <summary>
    /// The case that made <c>target</c> a tool root. A build script's release archives, screenshots and
    /// downloaded toolchain sit beside Cargo's profiles; only the profiles go, and everything else is
    /// named as a survivor, is still there afterwards, and §5.6 says so.
    /// </summary>
    [Fact]
    public async Task WhatABuildScriptKeepsInTargetSurvivesTheClean()
    {
        var target = _cargo.CargoProject("app");
        var archives = Directory.CreateDirectory(Path.Combine(target, "dist-check")).FullName;
        File.WriteAllText(Path.Combine(archives, "app-1.0.0-x64.zip"), "release");
        var shots = Directory.CreateDirectory(Path.Combine(target, "shots")).FullName;
        File.WriteAllText(Path.Combine(shots, "window.png"), "png");
        var toolchain = Directory.CreateDirectory(Path.Combine(target, "toolchains", "zig-0.17.0")).FullName;
        File.WriteAllText(Path.Combine(toolchain, "zig.exe"), "zig");
        BuildDirectoryFixture.CreateCargoProfile(target, "release");

        var provider = _cargo.BuildOutput();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(
            [Path.Combine(target, "debug"), Path.Combine(target, "release")],
            plan.TargetedPaths.Order(StringComparer.OrdinalIgnoreCase));

        foreach (var kept in new[] { target, archives, shots, Path.Combine(target, "toolchains") })
        {
            Assert.Contains(plan.ProtectedPaths, p => p.Path == kept && p.PresenceBefore is PathPresence.Present);
        }

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
        Assert.False(Directory.Exists(Path.Combine(target, "debug")));
        Assert.False(Directory.Exists(Path.Combine(target, "release")));
        Assert.True(File.Exists(Path.Combine(archives, "app-1.0.0-x64.zip")));
        Assert.True(File.Exists(Path.Combine(shots, "window.png")));
        Assert.True(File.Exists(Path.Combine(toolchain, "zig.exe")));
        Assert.True(File.Exists(Path.Combine(target, "CACHEDIR.TAG")));
    }

    /// <summary>
    /// A profile is recognised by what Cargo writes into it, not by its name: a custom profile's folder
    /// is offered under whatever it is called, and a folder called <c>release</c> without the lock file
    /// and fingerprints is somebody's own.
    /// </summary>
    [Fact]
    public async Task AProfileIsRecognisedByWhatCargoWritesIntoItNotByItsName()
    {
        var target = _cargo.CargoProject("app");
        BuildDirectoryFixture.CreateCargoProfile(target, "profiling");
        var lookalike = Directory.CreateDirectory(Path.Combine(target, "release")).FullName;
        File.WriteAllText(Path.Combine(lookalike, ".cargo-lock"), string.Empty);
        var noLock = Directory.CreateDirectory(Path.Combine(target, "bench")).FullName;
        Directory.CreateDirectory(Path.Combine(noLock, ".fingerprint"));

        var plan = await _cargo.BuildOutput().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(
            [Path.Combine(target, "debug"), Path.Combine(target, "profiling")],
            plan.TargetedPaths.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Contains(plan.ProtectedPaths, p => p.Path == lookalike);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == noLock);
    }

    /// <summary>
    /// A target triple's folder is a target directory of its own, classified the same way: its profiles
    /// and its test scratch go, and what is not Cargo's inside it stays. Each step says which platform
    /// and profile it is, because a cross-compiled build is a choice the user makes separately.
    /// </summary>
    [Fact]
    public async Task ATargetTriplesFolderIsClassifiedLikeTheTargetItIsIn()
    {
        var target = _cargo.CargoProject("app");
        var triple = Directory.CreateDirectory(Path.Combine(target, "x86_64-pc-windows-msvc")).FullName;
        File.WriteAllText(Path.Combine(triple, "CACHEDIR.TAG"), CargoTargetFixture.CargoTag);
        var profile = BuildDirectoryFixture.CreateCargoProfile(triple, "release");
        var scratch = Directory.CreateDirectory(Path.Combine(triple, "tmp")).FullName;
        var stray = Directory.CreateDirectory(Path.Combine(triple, "installer")).FullName;

        var plan = await _cargo.BuildOutput().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(
            [Path.Combine(target, "debug"), profile, scratch],
            plan.TargetedPaths.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Contains(plan.Steps, s => s.Description.StartsWith("Rust build output (x86_64-pc-windows-msvc release) for app", StringComparison.Ordinal));
        Assert.Contains(plan.ProtectedPaths, p => p.Path == stray);
        Assert.DoesNotContain(plan.ProtectedPaths, p => p.Path == triple);
    }

    /// <summary>
    /// A folder inside <c>target</c> with a cache tag that is not Cargo's is not a target directory,
    /// however Cargo-like its contents look. A Zig cache keeps a <c>tmp</c> of its own, and reading the
    /// tag's header alone would offer it as Cargo's test scratch.
    /// </summary>
    [Fact]
    public async Task AFolderTaggedByAnotherToolIsNotLookedInside()
    {
        var target = _cargo.CargoProject("app");
        var cache = Directory.CreateDirectory(Path.Combine(target, "zig-cache")).FullName;
        File.WriteAllText(Path.Combine(cache, "CACHEDIR.TAG"), "Signature: 8a477f597d28d172789f06886806bc55\n");
        Directory.CreateDirectory(Path.Combine(cache, "tmp"));
        BuildDirectoryFixture.CreateCargoProfile(cache, "debug");

        var plan = await _cargo.BuildOutput().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([Path.Combine(target, "debug")], plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == cache);
    }

    /// <summary>
    /// <c>doc</c> is offered where rustdoc's index and Cargo's lock are in it, and <c>package</c> never
    /// is: it holds the archive <c>cargo publish</c> uploads.
    /// </summary>
    [Fact]
    public async Task DocumentationIsOfferedByItsEvidenceAndAPackagedCrateIsNot()
    {
        var target = _cargo.CargoProject("app");
        var doc = Directory.CreateDirectory(Path.Combine(target, "doc")).FullName;
        File.WriteAllText(Path.Combine(doc, ".lock"), string.Empty);
        File.WriteAllText(Path.Combine(doc, "crates.js"), "window.ALL_CRATES = [\"app\"];");
        var package = Directory.CreateDirectory(Path.Combine(target, "package")).FullName;
        File.WriteAllText(Path.Combine(package, "app-0.1.0.crate"), "crate");

        var plan = await _cargo.BuildOutput().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(
            [Path.Combine(target, "debug"), doc],
            plan.TargetedPaths.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Contains(plan.ProtectedPaths, p => p.Path == package);
    }

    [Fact]
    public async Task AFolderNamedDocWithoutRustdocsIndexIsLeftAlone()
    {
        var target = _cargo.CargoProject("app");
        var doc = Directory.CreateDirectory(Path.Combine(target, "doc")).FullName;
        File.WriteAllText(Path.Combine(doc, ".lock"), string.Empty);

        var plan = await _cargo.BuildOutput().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([Path.Combine(target, "debug")], plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == doc);
    }

    /// <summary>
    /// A link inside <c>target</c> is named and never looked through, even where it carries a
    /// profile's name and points at a real profile.
    /// </summary>
    [Fact]
    public async Task ALinkInsideTargetIsNamedAndNotFollowed()
    {
        var target = _cargo.CargoProject("app");
        var elsewhere = BuildDirectoryFixture.CreateCargoProfile(_cargo.Temp.CreateDirectory("elsewhere"), "release");
        var link = Path.Combine(target, "release");
        Junction.ToDirectory(link, elsewhere);

        var provider = _cargo.BuildOutput();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([Path.Combine(target, "debug")], plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == link && p.Reason.Contains("link", StringComparison.Ordinal));

        Assert.True((await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken)).Succeeded);
        Assert.True(File.Exists(Path.Combine(elsewhere, "example.exe")));
    }

    /// <summary>
    /// Target directories nest only so deep: a third level is left alone and named rather than
    /// examined.
    /// </summary>
    [Fact]
    public async Task ANestedTargetDirectoryPastTheLimitIsLeftAlone()
    {
        var target = _cargo.CargoProject("app");
        var directory = target;
        var names = new List<string>();

        for (var level = 0; level <= CargoTargetLayout.MaximumNesting; level++)
        {
            names.Add($"nested{level}");
            directory = Directory.CreateDirectory(Path.Combine(directory, $"nested{level}")).FullName;
            File.WriteAllText(Path.Combine(directory, "CACHEDIR.TAG"), CargoTargetFixture.CargoTag);
            BuildDirectoryFixture.CreateCargoProfile(directory, "debug");
        }

        var plan = await _cargo.BuildOutput().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(CargoTargetLayout.MaximumNesting + 1, plan.TargetedPaths.Count);
        Assert.DoesNotContain(Path.Combine(directory, "debug"), plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == directory);
    }

    /// <summary>
    /// A folder inside <c>target</c> that will not be listed is neither offered nor read as empty: the
    /// plan says it could not look, and what is readable beside it is still offered.
    /// </summary>
    [Fact]
    public async Task ANestedTargetDirectoryThatCannotBeListedIsSaidSo()
    {
        var target = _cargo.CargoProject("app");
        var triple = Directory.CreateDirectory(Path.Combine(target, "aarch64-pc-windows-msvc")).FullName;
        File.WriteAllText(Path.Combine(triple, "CACHEDIR.TAG"), CargoTargetFixture.CargoTag);
        BuildDirectoryFixture.CreateCargoProfile(triple, "release");

        using var denied = new DeniedDirectory(triple);

        var plan = await _cargo.BuildOutput().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([Path.Combine(target, "debug")], plan.TargetedPaths);
        Assert.True(plan.HasUnreadableRoot);
        Assert.Contains(plan.Notes, n => n.Message.Contains(triple, StringComparison.Ordinal));
    }

    /// <summary>
    /// The files at the top of a target directory are never removed, and are named so that §5.6
    /// asserts it: the cache tag that recognised the directory among them.
    /// </summary>
    [Fact]
    public async Task TheFilesBesideCargosBuildsAreNamedAsSurvivors()
    {
        var target = _cargo.CargoProject("app");
        var info = Path.Combine(target, ".rustc_info.json");
        File.WriteAllText(info, "{}");

        var provider = _cargo.BuildOutput();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.ProtectedPaths, p => p.Path == Path.Combine(target, "CACHEDIR.TAG") && p.PresenceBefore is PathPresence.Present);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == info && p.PresenceBefore is PathPresence.Present);

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Verification!.Passed, result.Verification.Summary);
        Assert.True(File.Exists(info));
    }

    // ---- the incremental row -------------------------------------------------------------------

    /// <summary>
    /// Whether a profile holds an incremental cache decides which row takes it, so a profile whose
    /// <c>incremental</c> Windows will not describe is offered by neither row rather than whole by one.
    /// </summary>
    [Fact]
    public async Task AProfileWhoseIncrementalCacheCannotBeDescribedIsOfferedByNeitherRow()
    {
        var target = _cargo.CargoProject("app", writeIncremental: true);
        var debug = Path.Combine(target, "debug");
        BuildDirectoryFixture.CreateCargoProfile(target, "release");

        using var denied = DeniedDirectory.WithUnreadableAttributes(Path.Combine(debug, "incremental"));

        var outputPlan = await _cargo.BuildOutput().PlanAsync(ct: TestContext.Current.CancellationToken);
        var incrementalPlan = await _cargo.Incremental().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([Path.Combine(target, "release")], outputPlan.TargetedPaths);
        Assert.Empty(incrementalPlan.TargetedPaths);
        Assert.Contains(outputPlan.ProtectedPaths, p => p.Path == debug && p.Reason.StartsWith("Windows would not say", StringComparison.Ordinal));
        Assert.Contains(incrementalPlan.ProtectedPaths, p => p.Path == debug);
    }

    /// <summary>
    /// Both rows divide one reading of each directory a pass. A profile that appears between the two
    /// rows' plans is seen by neither until the pass is over, so the build output row cannot have
    /// offered a profile whole whose incremental cache the other row then offers too.
    /// </summary>
    [Fact]
    public async Task BothRowsDivideOneReadingOfEachDirectoryAPass()
    {
        var target = _cargo.CargoProject("app", writeIncremental: true);
        var survey = new CargoTargetSurvey();
        var output = _cargo.BuildOutput(survey);
        var incremental = _cargo.Incremental(survey);

        output.InvalidateCaches();
        incremental.InvalidateCaches();

        Assert.Equal([Path.Combine(target, "debug")], (await output.PlanAsync(ct: TestContext.Current.CancellationToken)).TargetedPaths);

        var release = BuildDirectoryFixture.CreateCargoProfile(target, "release", writeIncremental: true);

        Assert.Equal([Path.Combine(target, "debug", "incremental")], (await incremental.PlanAsync(ct: TestContext.Current.CancellationToken)).TargetedPaths);

        incremental.InvalidateCaches();

        Assert.Equal(
            [Path.Combine(target, "debug", "incremental"), Path.Combine(release, "incremental")],
            (await incremental.PlanAsync(ct: TestContext.Current.CancellationToken)).TargetedPaths.Order(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// One folder on one row. The incremental row offers each profile's <c>incremental</c> and nothing
    /// else; the build output row empties each profile around it, neither taking nor counting it.
    /// </summary>
    [Fact]
    public async Task EachProfilesIncrementalCacheIsOfferedOnItsOwnRowAndOnlyThere()
    {
        var target = _cargo.CargoProject("app", writeIncremental: true);
        var debug = Path.Combine(target, "debug");
        var incremental = Path.Combine(debug, "incremental");

        var outputPlan = await _cargo.BuildOutput().PlanAsync(ct: TestContext.Current.CancellationToken);
        var incrementalPlan = await _cargo.Incremental().PlanAsync(ct: TestContext.Current.CancellationToken);

        var profileStep = Assert.IsType<ClearDirectoryStep>(Assert.Single(outputPlan.Steps));
        Assert.Equal(debug, profileStep.Path);
        Assert.Equal([incremental], profileStep.OwnedElsewhere);
        Assert.Equal(8192, outputPlan.EstimatedBytes);

        var cacheStep = Assert.IsType<DeleteDirectoryStep>(Assert.Single(incrementalPlan.Steps));
        Assert.Equal(incremental, cacheStep.Path);
        Assert.Equal(4096, incrementalPlan.EstimatedBytes);
        Assert.Equal(SafetyTier.RegenerableCache, incrementalPlan.Tier);

        Assert.DoesNotContain(outputPlan.ProtectedPaths, p => p.Path.StartsWith(incremental, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(incrementalPlan.ProtectedPaths, p => p.Path.StartsWith(debug, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The build output row alone leaves the incremental cache standing.</summary>
    [Fact]
    public async Task TheBuildOutputRowAloneLeavesTheIncrementalCache()
    {
        var target = _cargo.CargoProject("app", writeIncremental: true);
        var debug = Path.Combine(target, "debug");

        var provider = _cargo.BuildOutput();
        var result = await provider.ExecuteAsync(await provider.PlanAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken);

        Assert.True(result.Verification!.Passed, result.Verification.Summary);
        Assert.False(File.Exists(Path.Combine(debug, "example.exe")));
        Assert.False(Directory.Exists(Path.Combine(debug, "deps")));
        Assert.True(File.Exists(Path.Combine(debug, "incremental", "example-1abc", "query-cache.bin")));
    }

    /// <summary>The incremental row alone leaves every compiled dependency and binary standing.</summary>
    [Fact]
    public async Task TheIncrementalRowAloneLeavesTheBuild()
    {
        var target = _cargo.CargoProject("app", writeIncremental: true);
        var debug = Path.Combine(target, "debug");

        var provider = _cargo.Incremental();
        var result = await provider.ExecuteAsync(await provider.PlanAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken);

        Assert.True(result.Verification!.Passed, result.Verification.Summary);
        Assert.False(Directory.Exists(Path.Combine(debug, "incremental")));
        Assert.True(File.Exists(Path.Combine(debug, "example.exe")));
        Assert.True(File.Exists(Path.Combine(debug, "deps", "libdependency.rlib")));
    }

    /// <summary>
    /// Both rows in one run, in either order: neither one's §5.6 check reads the other's removal as a
    /// failure, and what neither offers is still there.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BothRowsInOneRunEachVerify(bool incrementalFirst)
    {
        var target = _cargo.CargoProject("app", writeIncremental: true);
        var archives = Directory.CreateDirectory(Path.Combine(target, "dist-check")).FullName;

        var output = _cargo.BuildOutput();
        var incremental = _cargo.Incremental();
        var outputPlan = await output.PlanAsync(ct: TestContext.Current.CancellationToken);
        var incrementalPlan = await incremental.PlanAsync(ct: TestContext.Current.CancellationToken);

        var reach = RunReach.Of([outputPlan, incrementalPlan]);
        var residue = new RunResidue();
        var order = incrementalFirst
            ? new (ICleanupProvider Provider, CleanupPlan Plan)[] { (incremental, incrementalPlan), (output, outputPlan) }
            : [(output, outputPlan), (incremental, incrementalPlan)];

        foreach (var (provider, plan) in order)
        {
            var result = await provider.ExecuteAsync(plan, reach, residue, ct: TestContext.Current.CancellationToken);
            Assert.True(result.Verification!.Passed, $"{provider.Name}: {result.Verification.Summary}");
        }

        Assert.False(Directory.Exists(Path.Combine(target, "debug", "incremental")));
        Assert.False(Directory.Exists(Path.Combine(target, "debug", "deps")));
        Assert.True(Directory.Exists(archives));
        Assert.True(File.Exists(Path.Combine(target, "CACHEDIR.TAG")));
    }

    /// <summary>
    /// An <c>incremental</c> that is a link is not offered: the row would remove what it points at. The
    /// profile it is in goes whole on the build output row, which takes the link and leaves what is
    /// behind it.
    /// </summary>
    [Fact]
    public async Task AnIncrementalCacheThatIsALinkIsNotOffered()
    {
        var target = _cargo.CargoProject("app");
        var debug = Path.Combine(target, "debug");
        var elsewhere = _cargo.Temp.CreateDirectory("moved-incremental");
        File.WriteAllText(Path.Combine(elsewhere, "query-cache.bin"), "state");
        Junction.ToDirectory(Path.Combine(debug, "incremental"), elsewhere);

        Assert.Empty((await _cargo.Incremental().PlanAsync(ct: TestContext.Current.CancellationToken)).Steps);

        var provider = _cargo.BuildOutput();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.IsType<DeleteDirectoryStep>(Assert.Single(plan.Steps));
        Assert.True((await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken)).Succeeded);
        Assert.False(Directory.Exists(debug));
        Assert.True(File.Exists(Path.Combine(elsewhere, "query-cache.bin")));
    }

    /// <summary>§7.4: the places named without planning cover every path the incremental row cleans.</summary>
    [Fact]
    public async Task CleanedPlacesCoverEveryPathTheIncrementalRowCleans()
    {
        _cargo.CargoProject("app", writeIncremental: true);

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(_cargo.Incremental()));
        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(_cargo.BuildOutput()));
    }
}
