using Deguffer.Core.Configuration;
using Deguffer.Core.Execution;
using Deguffer.Core.Exploring.Acting;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// After Effects' disk cache, found only in the folder its own preferences name.
///
/// <para>Four things have to hold. Only the folder After Effects names for this computer is ever a
/// target, and what is beside it and above it survives a run, asserted by name and refused in Explore,
/// because the chosen folder is often one the user keeps other things in. A version whose
/// preferences name no folder is not guessed at. Nothing is offered or removed while After Effects
/// runs. And in the temporary folder, where After Effects caches by default, the cache is offered once,
/// on this row, and the temporary-files row's run and this one's both verify.</para>
/// </summary>
public sealed class AfterEffectsDiskCacheProviderTests : IDisposable
{
    private const string Version = "24.6";

    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly FakeSystemDirectories _system;

    public AfterEffectsDiskCacheProviderTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path);
        _system = new FakeSystemDirectories(_temp.Path);
    }

    public void Dispose() => _temp.Dispose();

    /// <summary>A folder on another drive the user chose for the cache, and keeps other things in.</summary>
    private string Chosen => Path.Combine(_temp.Path, "scratch-drive", "Media");

    private static string CacheName => AfterEffectsDiskCacheLayout.CacheName(FakeUserEnvironment.Machine);

    private AfterEffectsDiskCacheProvider CreateProvider(FakeProcessInspector? inspector = null, IVolumeInventory? volumes = null) =>
        new(
            _environment,
            new FakeProcessRunner(),
            inspector ?? FakeProcessInspector.NothingRunning,
            system: _system,
            volumes: volumes ?? new FakeVolumeInventory());

    private static string WriteFile(string path, int bytes = 4096)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    /// <summary>
    /// One version's preferences, in the shape After Effects writes them, naming
    /// <paramref name="folder"/> for the disk cache, or no folder at all where it is null.
    /// </summary>
    private string Preferences(string version, string? folder, string? fileName = null)
    {
        var path = Path.Combine(
            AfterEffectsDiskCacheLayout.PreferencesRoot(_environment.RoamingAppData),
            version,
            fileName ?? $"Adobe After Effects {version} Prefs.txt");

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Join("\n",
        [
            "# Text File Version 1.1",
            "# After Effects Preferences",
            "",
            "[\"Disk Cache Controls\"]",
            "\t\"Enabled 2\" = \"1\"",
            .. folder is null ? Array.Empty<string>() : [$"\t\"Folder 7\" = \"{folder}\""],
            "\t\"Max Size 3\" = \"23\"",
            "",
        ]));

        return path;
    }

    /// <summary>A version's cache below <paramref name="folder"/>, holding a rendered frame.</summary>
    private static string Cache(string folder, string version, string name)
    {
        var cache = Path.Combine(AfterEffectsDiskCacheLayout.VersionsUnder(folder), version, name);
        WriteFile(Path.Combine(cache, "0a", "frame-000123.bin"));
        return cache;
    }

    [Fact]
    public async Task ReportsNotPresentWhereAfterEffectsKeptNoPreferences()
    {
        Cache(Chosen, Version, CacheName);

        var provider = CreateProvider();

        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));
        Assert.True((await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).IsEmpty);
        Assert.Empty(await provider.DiscoverToolRootsAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void IsTierTwoAndItsPartsAreOneDecision()
    {
        var provider = CreateProvider();

        Assert.Equal(SafetyTier.RegenerableWithCost, provider.Tier);
        Assert.Equal(StepGrain.Parts, provider.Grain);
    }

    /// <summary>
    /// §5.2 and §5.6: each version's cache named for this computer is a target, and another computer's
    /// cache, anything beside the cache, and the user's own files in the chosen folder all survive the
    /// run, on the disk as in the report.
    /// </summary>
    [Fact]
    public async Task OffersOnlyThisComputersCachesAndEverythingAroundThemSurvives()
    {
        Preferences(Version, Chosen);
        Preferences("23.0", Chosen);

        var current = Cache(Chosen, Version, CacheName);
        var older = Cache(Chosen, "23.0", CacheName);
        var otherComputer = Cache(Chosen, Version, AfterEffectsDiskCacheLayout.CacheName("RENDERNODE"));
        var beside = WriteFile(Path.Combine(AfterEffectsDiskCacheLayout.VersionsUnder(Chosen), Version, "notes.txt"));
        var footage = WriteFile(Path.Combine(Chosen, "Footage", "A001_C002.mov"));
        var adobeOther = WriteFile(Path.Combine(Chosen, "Adobe", "Premiere Pro", "project.prproj"));

        var provider = CreateProvider();

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(
            new[] { current, older }.Order(StringComparer.OrdinalIgnoreCase),
            plan.TargetedPaths.Order(StringComparer.OrdinalIgnoreCase));

        foreach (var survivor in new[]
        {
            AfterEffectsDiskCacheLayout.VersionsUnder(Chosen),
            Path.GetDirectoryName(current)!,
            Path.GetDirectoryName(older)!,
            otherComputer,
            beside,
        })
        {
            Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(survivor, StringComparison.OrdinalIgnoreCase));
        }

        // The chosen folder is the user's, and naming it would refuse everything in it in Explore.
        Assert.DoesNotContain(plan.ProtectedPaths, p => p.Path.Equals(Chosen, StringComparison.OrdinalIgnoreCase));

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.False(Directory.Exists(current));
        Assert.False(Directory.Exists(older));

        foreach (var kept in new[] { Path.Combine(otherComputer, "0a", "frame-000123.bin"), beside, footage, adobeOther })
        {
            Assert.True(File.Exists(kept), $"'{kept}' did not survive the run");
        }

        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// §5.2 and §5.6: another computer's cache alone in its version's folder, as on a shared drive, is
    /// protected and refused in Explore with the folders above it, though nothing here is offered.
    /// </summary>
    [Fact]
    public async Task ProtectsAnotherComputersCacheWhereThisComputerHasNone()
    {
        Preferences(Version, Chosen);
        var otherComputer = Cache(Chosen, Version, AfterEffectsDiskCacheLayout.CacheName("RENDERNODE"));

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        await AssertProtectedAndRefusedAsync(provider, plan, otherComputer);
    }

    /// <summary>
    /// The same once a run has removed this computer's cache: the next scan finds another computer's
    /// alone, and it stays protected.
    /// </summary>
    [Fact]
    public async Task StillProtectsAnotherComputersCacheAfterThisComputersIsRemoved()
    {
        Preferences(Version, Chosen);
        var current = Cache(Chosen, Version, CacheName);
        var otherComputer = Cache(Chosen, Version, AfterEffectsDiskCacheLayout.CacheName("RENDERNODE"));

        var provider = CreateProvider();
        var result = await provider.ExecuteAsync(await provider.PlanAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken);

        Assert.True(result.Verification!.Passed, result.Verification.Summary);
        Assert.False(Directory.Exists(current));

        provider.InvalidateCaches();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        await AssertProtectedAndRefusedAsync(provider, plan, otherComputer);
    }

    /// <summary>Another computer's cache, its version's folder and <c>Adobe\After Effects</c> are each named and refused.</summary>
    private static async Task AssertProtectedAndRefusedAsync(AfterEffectsDiskCacheProvider provider, CleanupPlan plan, string otherComputer)
    {
        var version = Path.GetDirectoryName(otherComputer)!;
        var policy = new ExploreActionPolicy([], [], new FakeVolumeInventory(), probedRoots: await provider.DiscoverToolRootsAsync());

        foreach (var survivor in new[] { otherComputer, version, Path.GetDirectoryName(version)! })
        {
            Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(survivor, StringComparison.OrdinalIgnoreCase));
            Assert.False(policy.MayRemove(survivor).IsAllowed, $"Explore would remove '{survivor}'");
        }

        Assert.False(policy.MayRemove(Path.Combine(otherComputer, "0a")).IsAllowed);
    }

    /// <summary>
    /// The file's name is translated, so it is the section that identifies it: a Russian install names
    /// it <c>Установки</c>, and a Spanish one puts <c>Preferencias</c> first.
    /// </summary>
    [Theory]
    [InlineData("Adobe After Effects 24.6 Установки.txt")]
    [InlineData("Preferencias Adobe After Effects 24.6.txt")]
    public async Task ReadsATranslatedPreferencesFile(string fileName)
    {
        Preferences(Version, Chosen, fileName);
        var cache = Cache(Chosen, Version, CacheName);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([cache], plan.TargetedPaths);
    }

    /// <summary>
    /// Adobe publishes no default folder, so a version whose preferences name none is reported and
    /// not guessed at, even where a cache sits in the temporary folder After Effects often uses.
    /// </summary>
    [Fact]
    public async Task DoesNotGuessAFolderThePreferencesDoNotName()
    {
        Preferences(Version, folder: null);
        var guessed = Cache(_environment.TempPath, Version, CacheName);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.True(plan.WasNotExamined);
        Assert.Contains(plan.Notes, n => n.Message.Contains("name no disk cache folder", StringComparison.Ordinal));
        Assert.True(Directory.Exists(guessed));
    }

    /// <summary>
    /// A preferences file Deguffer could not read may name a folder, so the plan says so rather than
    /// reading as clear.
    /// </summary>
    [Fact]
    public async Task SaysSoWhereAPreferencesFileCouldNotBeRead()
    {
        var preferences = Preferences(Version, Chosen);
        File.WriteAllBytes(preferences, new byte[(4 * 1024 * 1024) + 1]);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.True(plan.HasUnreadableRoot);
        Assert.Contains(plan.Notes, n => n.Severity == PlanNoteSeverity.Warning && n.Message.Contains(preferences, StringComparison.Ordinal));
    }

    /// <summary>§5.3: while After Effects or its renderer runs, nothing is offered, and each cache is protected and refused in Explore.</summary>
    [Theory]
    [InlineData("AfterFX")]
    [InlineData("aerender")]
    public async Task LeavesEveryCacheAloneWhileAfterEffectsRuns(string process)
    {
        Preferences(Version, Chosen);
        var cache = Cache(Chosen, Version, CacheName);

        var provider = CreateProvider(new FakeProcessInspector(process));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.True(plan.WasNotExamined);
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(cache, StringComparison.OrdinalIgnoreCase));

        var root = Assert.Single(await provider.DiscoverToolRootsAsync(TestContext.Current.CancellationToken), r => r.Path == Path.GetDirectoryName(cache));
        Assert.False(root.RecognisesFolder(CacheName));
    }

    /// <summary>
    /// §7.1, asked of the policy rather than of each root: Explore may remove this computer's cache
    /// from a version's folder, and nothing else from <c>Adobe\After Effects</c> down. Every root that
    /// contains a path must allow it, so <c>Adobe\After Effects</c> has to recognise the way down.
    /// </summary>
    [Fact]
    public async Task ExploreRemovesOnlyThisComputersCache()
    {
        Preferences(Version, Chosen);
        var cache = Cache(Chosen, Version, CacheName);
        var otherComputer = Cache(Chosen, Version, AfterEffectsDiskCacheLayout.CacheName("RENDERNODE"));
        var beside = WriteFile(Path.Combine(Path.GetDirectoryName(cache)!, "notes.txt"));
        var otherVersion = Cache(Chosen, "23.0", AfterEffectsDiskCacheLayout.CacheName("RENDERNODE"));
        var versions = AfterEffectsDiskCacheLayout.VersionsUnder(Chosen);

        var roots = await CreateProvider().DiscoverToolRootsAsync(TestContext.Current.CancellationToken);
        var policy = new ExploreActionPolicy([], [], new FakeVolumeInventory(), probedRoots: roots);

        Assert.True(policy.MayRemove(cache).IsAllowed, policy.MayRemove(cache).Reason);
        Assert.True(policy.MayRemove(Path.Combine(cache, "0a")).IsAllowed);

        foreach (var refused in new[]
        {
            versions,
            Path.GetDirectoryName(cache)!,
            otherComputer,
            Path.Combine(otherComputer, "0a"),
            beside,
            Path.Combine(versions, "unrecognised.txt"),
            Path.GetDirectoryName(otherVersion)!,
            otherVersion,
        })
        {
            Assert.False(policy.MayRemove(refused).IsAllowed, $"Explore would remove '{refused}'");
        }

        Assert.DoesNotContain(roots, r => r.Path == Chosen);
    }

    /// <summary>§5.3 in Explore: while After Effects runs, this computer's cache is refused with the reason.</summary>
    [Fact]
    public async Task ExploreRefusesTheCacheWhileAfterEffectsRuns()
    {
        Preferences(Version, Chosen);
        var cache = Cache(Chosen, Version, CacheName);

        var roots = await CreateProvider(new FakeProcessInspector().WithRunning("AfterFX")).DiscoverToolRootsAsync(TestContext.Current.CancellationToken);
        var verdict = new ExploreActionPolicy([], [], new FakeVolumeInventory(), probedRoots: roots).MayRemove(cache);

        Assert.False(verdict.IsAllowed);
        Assert.Contains("After Effects is running", verdict.Reason, StringComparison.Ordinal);
    }

    /// <summary>§5.3 at the clean: After Effects started after the preview, so the cache is asked about again and kept.</summary>
    [Fact]
    public async Task AsksAgainAtTheCleanAndKeepsTheCacheIfAfterEffectsHasStarted()
    {
        Preferences(Version, Chosen);
        var cache = Cache(Chosen, Version, CacheName);
        var inspector = new FakeProcessInspector();

        var provider = CreateProvider(inspector);
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([cache], plan.TargetedPaths);

        inspector.WithRunning("AfterFX").PassTheReadingLimit();
        await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(File.Exists(Path.Combine(cache, "0a", "frame-000123.bin")), "the cache was removed while After Effects ran");
    }

    /// <summary>
    /// A folder value that is there but cannot be read is reported as unread, never as a version that
    /// names no folder, which would tell the user something untrue.
    /// </summary>
    [Fact]
    public async Task AFolderValueItCannotReadIsReportedAsUnread()
    {
        var preferences = Preferences(Version, "D:\\Jos\"C3\"");

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.HasUnreadableRoot);
        Assert.Contains(plan.Notes, n => n.Severity == PlanNoteSeverity.Warning && n.Message.Contains(preferences, StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Notes, n => n.Message.Contains("name no disk cache folder", StringComparison.Ordinal));
    }

    /// <summary>
    /// A link where After Effects' own folders were expected is named and never followed, so a cache on
    /// its far side is neither offered nor removed.
    /// </summary>
    [Fact]
    public async Task ALinkBelowTheChosenFolderIsNamedRatherThanFollowed()
    {
        Preferences(Version, Chosen);
        var outside = Path.Combine(_temp.Path, "elsewhere");
        var farCache = Cache(outside, Version, CacheName);

        Directory.CreateDirectory(Chosen);
        SymbolicLink.ToDirectory(Path.Combine(Chosen, "Adobe"), Path.Combine(outside, "Adobe"));

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.True(plan.WasNotExamined);
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(Path.Combine(Chosen, "Adobe"), StringComparison.OrdinalIgnoreCase));
        Assert.True(Directory.Exists(farCache));
    }

    /// <summary>The same rule at the cache itself.</summary>
    [Fact]
    public async Task ACacheThatIsALinkIsNamedRatherThanFollowed()
    {
        Preferences(Version, Chosen);
        var outside = WriteFile(Path.Combine(_temp.Path, "elsewhere", "irreplaceable.bin"));
        var link = Path.Combine(AfterEffectsDiskCacheLayout.VersionsUnder(Chosen), Version, CacheName);

        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        SymbolicLink.ToDirectory(link, Path.GetDirectoryName(outside)!);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(link, StringComparison.OrdinalIgnoreCase));
        Assert.True(File.Exists(outside));
    }

    /// <summary>
    /// Where the cache is in the temporary folder, it is claimed from the temporary-files row at its
    /// depth, and nothing else in that folder is named as this row's survivor. The machine's temporary
    /// folder too, which the temporary-files row also empties.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClaimsItsCacheFromTheTemporaryFolderAndNamesNothingElseThere(bool machineWide)
    {
        var folder = machineWide ? Path.Combine(_system.WindowsDirectory, "Temp") : _environment.TempPath;
        Directory.CreateDirectory(folder);
        Preferences(Version, folder);
        var cache = Cache(folder, Version, CacheName);
        WriteFile(Path.Combine(Path.GetDirectoryName(cache)!, "notes.txt"));

        var provider = CreateProvider();

        Assert.Equal([cache], await provider.ClaimedEntriesAsync([folder], TestContext.Current.CancellationToken));
        Assert.Empty(await provider.ClaimedEntriesAsync([Path.Combine(_temp.Path, "unrelated")], TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([cache], plan.TargetedPaths);
        Assert.DoesNotContain(plan.ProtectedPaths, p => LongPath.Contains(folder, p.Path));
    }

    /// <summary>
    /// The claim above where the preferences name the temporary folder through another mount of its
    /// volume: the cache is claimed from the temporary folder as that row names it, and nothing else
    /// reached that way is named as this row's survivor. A folder the cache is not in claims nothing
    /// (§5.6).
    /// </summary>
    [Fact]
    public async Task ClaimsItsCacheFromATemporaryFolderItsPreferencesNameThroughAnotherMountOfItsVolume()
    {
        var temp = _environment.TempPath;
        var mirror = Path.Combine(_temp.Path, "Mirror");
        var volumes = new FakeVolumeInventory().With(
            Path.GetDirectoryName(temp) + @"\", alsoMountedAt: [mirror + @"\"]);
        var named = Path.Combine(mirror, Path.GetFileName(temp));
        Directory.CreateDirectory(temp);
        Preferences(Version, named);
        var cache = Cache(named, Version, CacheName);
        WriteFile(Path.Combine(Path.GetDirectoryName(cache)!, "notes.txt"));

        var provider = CreateProvider(volumes: volumes);

        Assert.Equal(
            [Path.Combine(temp, Path.GetRelativePath(named, cache))],
            await provider.ClaimedEntriesAsync([temp], TestContext.Current.CancellationToken));
        Assert.Empty(await provider.ClaimedEntriesAsync([Path.Combine(_temp.Path, "unrelated")], TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([cache], plan.TargetedPaths);
        Assert.DoesNotContain(plan.ProtectedPaths, p => LongPath.Contains(named, p.Path));
    }

    /// <summary>
    /// The two rows in one run, in either order, as the planner runs them: each byte is taken once, by
    /// the row that recognises it, and both runs verify against the run's shared record of what was
    /// entered.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithTheTemporaryFilesRowBothRunsVerifyInEitherOrder(bool temporaryFirst)
    {
        Preferences(Version, _environment.TempPath);
        var cache = Cache(_environment.TempPath, Version, CacheName);

        // Old enough for the temporary-files row's own cut-off, so only the claim keeps it off that row.
        TempDirectory.Age(Path.Combine(cache, "0a", "frame-000123.bin"), TimeSpan.FromDays(30));
        var abandoned = TempDirectory.Age(
            WriteFile(Path.Combine(Path.GetDirectoryName(cache)!, "abandoned.tmp"), 1024),
            TimeSpan.FromDays(30));

        var afterEffects = CreateProvider();
        var temporary = new TempDirectoryProvider(
            _environment,
            new FakeProcessRunner(),
            FakeProcessInspector.NothingRunning,
            system: _system,
            liveTrees: FakeLiveTreeInspector.NothingLive,
            preferences: new FakePreferences(AppPreferences.Default),
            tenants: [afterEffects]);

        var cachePlan = await afterEffects.PlanAsync(ct: TestContext.Current.CancellationToken);
        var temporaryPlan = await temporary.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(4096, cachePlan.EstimatedBytes);
        Assert.Equal(1024, temporaryPlan.EstimatedBytes);

        var reach = RunReach.Of([cachePlan, temporaryPlan]);
        var residue = new RunResidue();
        var order = temporaryFirst
            ? new (ICleanupProvider Provider, CleanupPlan Plan)[] { (temporary, temporaryPlan), (afterEffects, cachePlan) }
            : [(afterEffects, cachePlan), (temporary, temporaryPlan)];

        foreach (var (provider, plan) in order)
        {
            var result = await provider.ExecuteAsync(plan, reach, residue, ct: TestContext.Current.CancellationToken);
            Assert.True(result.Verification!.Passed, $"{provider.Name}: {result.Verification.Summary}");
        }

        Assert.False(Directory.Exists(cache));
        Assert.False(File.Exists(abandoned));
        Assert.True(Directory.Exists(_environment.TempPath));
    }

    /// <summary>§7.4: the places named without planning hold the cache in the folder the preferences name.</summary>
    [Fact]
    public async Task CleanedPlacesCoverEveryPathThePlanCleans()
    {
        Preferences(Version, Chosen);
        Cache(Chosen, Version, CacheName);
        Cache(Chosen, Version, AfterEffectsDiskCacheLayout.CacheName("ANOTHER-PC"));

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider()));
    }
}
