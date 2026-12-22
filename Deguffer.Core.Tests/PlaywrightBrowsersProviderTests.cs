using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// Playwright is the path-based Tier 2 case. The rules worth proving are §5.2's — that a versioned
/// name is recognised only when it is both a known browser and a revision, and that everything else
/// keeps Tier 4 — and §5.6's, that the registry Playwright uses for its own housekeeping survives.
/// </summary>
public sealed class PlaywrightBrowsersProviderTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;

    public PlaywrightBrowsersProviderTests() => _environment = new FakeUserEnvironment(_temp.Path);

    public void Dispose() => _temp.Dispose();

    private PlaywrightBrowsersProvider CreateProvider(ILiveTreeInspector? liveTrees = null) =>
        new(_environment, new FakeProcessRunner(), FakeProcessInspector.NothingRunning,
            liveTrees: liveTrees ?? FakeLiveTreeInspector.NothingLive);

    /// <summary>Create the default browser root with the given children, each holding a payload.</summary>
    private string CreateRoot(params string[] children)
    {
        var root = Path.Combine(_environment.LocalAppData, "ms-playwright");
        Directory.CreateDirectory(root);

        foreach (var child in children)
        {
            var path = Path.Combine(root, child);
            Directory.CreateDirectory(path);
            File.WriteAllBytes(Path.Combine(path, "payload.bin"), new byte[4096]);
        }

        return root;
    }

    /// <summary>
    /// The root is reached by name from an environment variable, and the enumeration below it never
    /// classifies the directory it is handed — so a linked root would hand back the far side's
    /// ordinary directories, target the ones matching a browser name, and pass every §5.6 assertion,
    /// because each survivor named here resolves through the same link.
    /// </summary>
    [Theory]
    [MemberData(nameof(DirectoryLink.Kinds), MemberType = typeof(DirectoryLink))]
    public async Task DeclinesARootThatIsItselfALink(DirectoryLinkKind kind)
    {
        var outside = Path.Combine(_temp.Path, "elsewhere");
        var stranger = Path.Combine(outside, "chromium-1228");
        Directory.CreateDirectory(stranger);
        File.WriteAllBytes(Path.Combine(stranger, "chrome.exe"), new byte[4096]);

        var linked = Path.Combine(_temp.Path, "linked-browsers");
        DirectoryLink.Create(kind, linked, outside);
        _environment.WithEnvironmentVariable(PlaywrightBrowsersProvider.LocationVariable, linked);

        var provider = CreateProvider();

        // The probe follows the link, so the row is present with nothing to reclaim — and without
        // the flag below the shell renders that as "Already clear", about gigabytes of browser
        // builds nobody looked at.
        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.True(Directory.Exists(stranger));
        Assert.Contains(plan.Notes, n => n.Message.Contains("link to somewhere else", StringComparison.Ordinal));

        // Not HasUnreadableRoot: Windows refused nothing here. Deguffer declined, and the two
        // states send the reader to different places.
        Assert.True(plan.WasNotExamined);
        Assert.False(plan.HasUnreadableRoot);
    }

    /// <summary>
    /// The same decline one level in, and with nothing left to offer. A browser build relocated by
    /// a link leaves a root that is present, measures zero, and says nothing about the gigabytes
    /// on the far side.
    /// </summary>
    [Theory]
    [MemberData(nameof(DirectoryLink.Kinds), MemberType = typeof(DirectoryLink))]
    public async Task ARootWhoseEveryBuildIsALinkIsNotCalledClear(DirectoryLinkKind kind)
    {
        var root = CreateRoot();

        var outside = Path.Combine(_temp.Path, "elsewhere");
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "chrome.exe"), new byte[65536]);

        var build = Path.Combine(root, "chromium-1228");
        DirectoryLink.Create(kind, build, outside);

        var provider = CreateProvider();

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.True(plan.WasNotExamined);
        Assert.False(plan.HasUnreadableRoot);

        // §5.6. A declined link is a spared child like any other.
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(build, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ReportsNotPresentWhenPlaywrightNeverDownloadedABrowser()
    {
        var provider = CreateProvider();

        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));
        Assert.True((await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).IsEmpty);
    }

    [Fact]
    public async Task TargetsRecognisedBrowserBuilds()
    {
        var root = CreateRoot("chromium-1228", "firefox-1532", "ffmpeg-1011");

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(3, plan.Steps.Count);
        Assert.Contains(Path.Combine(root, "chromium-1228"), plan.TargetedPaths);
        Assert.Contains(Path.Combine(root, "firefox-1532"), plan.TargetedPaths);
        Assert.Contains(Path.Combine(root, "ffmpeg-1011"), plan.TargetedPaths);
    }

    /// <summary>
    /// Builds are listed under their browser and told apart by revision. A browser's own name can hold
    /// underscores, which belong to the name and not the revision.
    /// </summary>
    [Fact]
    public async Task ListsEachBuildUnderItsBrowserWithItsRevision()
    {
        var root = CreateRoot("chromium-1228", "chromium_tip_of_tree-1229", "firefox-1532");

        var steps = (await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken)).Steps
            .OfType<DeleteStep>()
            .ToDictionary(step => step.Path, StringComparer.OrdinalIgnoreCase);

        var chromium = steps[Path.Combine(root, "chromium-1228")];
        Assert.Equal("chromium", chromium.Group);
        Assert.Equal([new ItemFacet("Revision", "1228")], chromium.Facets);

        var tipOfTree = steps[Path.Combine(root, "chromium_tip_of_tree-1229")];
        Assert.Equal("chromium_tip_of_tree", tipOfTree.Group);
        Assert.Equal([new ItemFacet("Revision", "1229")], tipOfTree.Facets);

        Assert.Equal("firefox", steps[Path.Combine(root, "firefox-1532")].Group);
    }

    /// <summary>
    /// Playwright writes each hyphen in a download's own name as an underscore, so the pre-release,
    /// headless and debugging builds carry underscores before the revision.
    /// </summary>
    [Theory]
    [InlineData("chromium_headless_shell-1228")]
    [InlineData("chromium_tip_of_tree-1229")]
    [InlineData("chromium_tip_of_tree_headless_shell-1229")]
    [InlineData("chromium_with_symbols-1228")]
    [InlineData("firefox_beta-1533")]
    [InlineData("firefox_asan-1532")]
    [InlineData("winldd-1007")]
    [InlineData("webkit-2210")]
    public async Task RecognisesTheAwkwardlyNamedBuilds(string name)
    {
        var root = CreateRoot(name);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(Path.Combine(root, name), plan.TargetedPaths);
    }

    /// <summary>
    /// §5.2's dangerous direction: a child this provider does not recognise must land in Tier 4 and
    /// stay out of the plan, however cache-like it looks.
    /// </summary>
    [Theory]
    [InlineData(".links")]                    // Playwright's own registry.
    [InlineData("chromium")]                  // A known name, but no revision.
    [InlineData("chromium-")]                 // Revision missing after the separator.
    [InlineData("chromium-abc")]              // Revision not numeric.
    [InlineData("chromium-1228-backup")]      // Something a person made, not Playwright.
    [InlineData("my-notes-2024")]             // Unrelated directory that happens to end in digits.
    [InlineData("Xchromium-1228")]            // Prefixed: must not match unanchored.
    [InlineData("chromium-tip-of-tree-1229")] // Hyphens inside the name, which Playwright never writes.
    [InlineData("firefox-beta-1533")]         // The same, for a second pre-release channel.
    public async Task LeavesUnrecognisedChildrenAloneAndSaysSo(string name)
    {
        CreateRoot("chromium-1228", name);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(
            plan.TargetedPaths,
            p => string.Equals(Path.GetFileName(p), name, StringComparison.Ordinal));

        Assert.Contains(plan.Notes, n => n.Message.Contains($"Leaving '{name}' alone", StringComparison.Ordinal));

        // §5.6. It is a sibling of a targeted build, which is what an over-broad rule takes along.
        Assert.Contains(plan.ProtectedPaths, p =>
            Path.GetFileName(p.Path) == name && p.PresenceBefore is PathPresence.Present);
    }

    /// <summary>
    /// §5.6. The root and the .links registry are the two things a reclaim must never take, and
    /// .links is the subtle one — it looks like cache and drives Playwright's own housekeeping.
    /// </summary>
    [Fact]
    public async Task NeverTargetsTheRootOrPlaywrightsOwnRegistry()
    {
        var root = CreateRoot("chromium-1228");
        var links = Path.Combine(root, ".links");
        Directory.CreateDirectory(links);
        File.WriteAllText(Path.Combine(links, "ccbdd79442b392e1537885a7c223b9749312fa2b"), "example");

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(root, plan.TargetedPaths);
        Assert.DoesNotContain(links, plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == root && p.PresenceBefore is PathPresence.Present);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == links && p.PresenceBefore is PathPresence.Present);
    }

    /// <summary>
    /// Tier 2, not Tier 1: nothing re-downloads these automatically, so the next test run fails
    /// until somebody reinstalls. That must never be pre-selected for the user.
    /// </summary>
    [Fact]
    public void IsTierTwoSoItIsOfferedButNeverPreSelected()
    {
        var provider = CreateProvider();

        Assert.Equal(SafetyTier.RegenerableWithCost, provider.Tier);
        Assert.True(provider.Tier.IsOfferable());
        Assert.False(provider.Tier.IsPreSelectedByDefault());
    }

    [Fact]
    public async Task HonoursTheEnvironmentVariableThatRelocatesTheBrowserCache()
    {
        var elsewhere = Path.Combine(_temp.Path, "browsers");
        Directory.CreateDirectory(Path.Combine(elsewhere, "chromium-1228"));
        File.WriteAllBytes(Path.Combine(elsewhere, "chromium-1228", "payload.bin"), new byte[4096]);

        _environment.WithEnvironmentVariable(PlaywrightBrowsersProvider.LocationVariable, elsewhere);

        var provider = CreateProvider();

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));
        Assert.Contains(Path.Combine(elsewhere, "chromium-1228"), (await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).TargetedPaths);
    }

    [Fact]
    public async Task CleanedPlacesCoverEveryBuildThePlanCleansInTheDefaultCache()
    {
        CreateRoot("chromium-1228", "firefox-1488", "ffmpeg-1011");

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider()));
    }

    [Fact]
    public async Task CleanedPlacesCoverEveryBuildThePlanCleansWhereTheVariableMovedTheCache()
    {
        var elsewhere = Path.Combine(_temp.Path, "browsers");
        Directory.CreateDirectory(Path.Combine(elsewhere, "chromium-1228"));
        File.WriteAllBytes(Path.Combine(elsewhere, "chromium-1228", "payload.bin"), new byte[4096]);

        _environment.WithEnvironmentVariable(PlaywrightBrowsersProvider.LocationVariable, elsewhere);

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider()));
    }

    /// <summary>
    /// "0" is Playwright's sentinel for per-project installs, not a directory. Treating it as a
    /// path would have the provider probe a folder literally named "0".
    /// </summary>
    [Fact]
    public async Task OffersNothingWhenBrowsersLiveInsideEachProject()
    {
        CreateRoot("chromium-1228");
        _environment.WithEnvironmentVariable(PlaywrightBrowsersProvider.LocationVariable, "0");

        var provider = CreateProvider();

        Assert.Null(provider.ResolveRoot());
        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        Assert.True(plan.IsEmpty);
        Assert.Empty(plan.TargetedPaths);
    }

    /// <summary>
    /// A relative value has no correct reading here: Playwright resolves it against the test
    /// process's directory, and Deguffer is not that process. Resolving it against Deguffer's own
    /// working directory would enumerate — and target — a directory nobody pointed at.
    /// </summary>
    [Theory]
    [InlineData("browsers")]
    [InlineData(@".\browsers")]
    [InlineData(@"..\browsers")]
    public async Task RefusesToGuessWhenTheConfiguredLocationIsNotAFullPath(string configured)
    {
        CreateRoot("chromium-1228");
        _environment.WithEnvironmentVariable(PlaywrightBrowsersProvider.LocationVariable, configured);

        var provider = CreateProvider();

        Assert.Null(provider.ResolveRoot());
        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        Assert.True(plan.IsEmpty);
        Assert.Empty(plan.TargetedPaths);

        // The default location must not be used as a silent fallback either: the user did set the
        // variable, so falling back would clean a folder they had pointed away from.
        Assert.DoesNotContain(plan.TargetedPaths, p => p.Contains("ms-playwright", StringComparison.Ordinal));
    }

    /// <summary>
    /// The root is found by name, and a listing right is separate from a traverse right — so a
    /// refusal here yields a plan with no steps, and used to carry no sentence about it either. The
    /// shell renders that as "Already clear", which is a claim about a folder nobody read.
    /// </summary>
    [Fact]
    public async Task ARootThatWillNotBeListedIsSaidSoRatherThanLeftLookingAlreadyClear()
    {
        var root = CreateRoot("chromium-1228");

        using var denied = new DeniedDirectory(root);

        var provider = CreateProvider();

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.HasUnreadableRoot);
        Assert.Contains(plan.Notes, n => n.Severity == PlanNoteSeverity.Warning && n.Message.Contains(root));
        Assert.Empty(plan.TargetedPaths);
    }

    /// <summary>
    /// The browsers root is whatever the environment variable points at, so a build under a deeply
    /// nested one must still be measured.
    ///
    /// Not a §6.3 assertion, and not merely a weak one on a machine with <c>LongPathsEnabled</c>
    /// set: .NET applies <c>\\?\</c> itself past 260 characters, so the measurement succeeds however
    /// Core handles the path. <see cref="LongPathTests.TheRuntimeStillReachesPastMaxPathWithoutOurPrefix"/>
    /// is the one test that would notice if that stopped being true.
    /// </summary>
    [Fact]
    public async Task MeasuresABrowserCacheRelocatedBeyondMaxPath()
    {
        var deep = _temp.Path;
        while (deep.Length < 300)
        {
            deep = Path.Combine(deep, new string('p', 40));
        }

        var browser = Path.Combine(deep, "chromium-1228");
        Assert.True(browser.Length > 260);

        Directory.CreateDirectory(LongPath.Extended(browser));
        File.WriteAllBytes(LongPath.Extended(Path.Combine(browser, "payload.bin")), new byte[4096]);

        _environment.WithEnvironmentVariable(PlaywrightBrowsersProvider.LocationVariable, deep);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(browser, plan.TargetedPaths);
        Assert.True(plan.EstimatedBytes > 0, "A browser build past MAX_PATH was measured as empty.");
    }

    /// <summary>
    /// A test suite's browser runs from inside its build as plain <c>chrome.exe</c>, a name no warning
    /// singles out, and removing the build under it fails part of the way through on the files it
    /// holds. The build is held back, named, and asserted to survive, and the builds beside it are
    /// still offered, each carrying the question to ask again at the clean.
    /// </summary>
    [Fact]
    public async Task HoldsBackABuildARunningBrowserIsUsing()
    {
        var root = CreateRoot("chromium-1228", "firefox-1532", "webkit-2210");
        var running = Path.Combine(root, "chromium-1228");

        var liveTrees = FakeLiveTreeInspector.NothingLive
            .WithProgram("chrome", executable: Path.Combine(running, "chrome-win", "chrome.exe"));

        var plan = await CreateProvider(liveTrees).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(
            [Path.Combine(root, "firefox-1532"), Path.Combine(root, "webkit-2210")],
            plan.TargetedPaths.Order(StringComparer.OrdinalIgnoreCase));
        Assert.All(plan.Steps.OfType<DeleteStep>(), step => Assert.NotNull(step.UseCheck));
        Assert.Contains(plan.ProtectedPaths, p => p.Path == running);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == root);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == Path.Combine(root, ".links"));
        Assert.Contains(plan.Notes, n => n.Severity == PlanNoteSeverity.Warning
            && n.Message.Contains("the build 'chromium-1228' (chrome", StringComparison.Ordinal));
    }

    /// <summary>
    /// The same question asked again at the clean. A test suite started between the preview and the
    /// clean keeps the build its browser runs from, the step says why, §5.6 proves it survived, and the
    /// build nothing took up is still removed.
    /// </summary>
    [Fact]
    public async Task ABuildABrowserStartsRunningFromAfterThePreviewSurvivesTheClean()
    {
        var root = CreateRoot("chromium-1228", "firefox-1532");
        var busy = Path.Combine(root, "chromium-1228");
        var idle = Path.Combine(root, "firefox-1532");

        var liveTrees = FakeLiveTreeInspector.NothingLive;
        var provider = CreateProvider(liveTrees);
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(busy, plan.TargetedPaths);
        Assert.Contains(idle, plan.TargetedPaths);

        liveTrees.WithProgram("chrome", Path.Combine(busy, "chrome-win", "chrome.exe"), _temp.Path).PassTheReadingLimit();

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(Directory.Exists(busy), "a build a browser started running from was removed");
        Assert.False(Directory.Exists(idle), "a build nothing took up was kept");
        Assert.Contains(result.Steps, step => step.Message == "Nothing was removed: chrome is running from inside it.");

        var check = Assert.Single(result.Verification!.Checks, c => c.Subject.Equals(busy, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(VerificationOutcome.Survived, check.Outcome);
        Assert.True(result.Verification.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// "Could not tell" is not permission. A build nothing could check is not offered, it is asserted
    /// to survive, and the plan says why the row is short rather than calling it clear.
    /// </summary>
    [Fact]
    public async Task OffersNoBuildWhenItCannotTellWhetherABuildIsInUse()
    {
        var build = Path.Combine(CreateRoot("chromium-1228"), "chromium-1228");

        var plan = await CreateProvider(FakeLiveTreeInspector.CannotTell).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.True(plan.WasNotExamined, "a row holding its only build back read as already clear");
        Assert.Contains(plan.ProtectedPaths, p => p.Path == build && p.Reason == LiveTreeVeto.UncheckedReason);
        Assert.Contains(plan.Notes, n => n.Severity == PlanNoteSeverity.Warning
            && n.Message.Contains("could not check whether anything is using one of these", StringComparison.Ordinal));
    }
}
