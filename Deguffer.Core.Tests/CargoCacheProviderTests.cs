using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// Cargo is the first provider to classify children at three levels of one root, so §5.2 has to
/// hold at every one of them. These are mostly negative tests: the Cargo home holds registry
/// credentials, the user's configuration and every binary <c>cargo install</c> ever put on their
/// <c>PATH</c>, so what must never appear in a plan matters more than what does.
///
/// Everything runs against a synthetic profile through <see cref="FakeUserEnvironment"/>. No Rust
/// toolchain is installed on the machine these were written on, which is the point rather than a
/// limitation: a rule that could only be proved where Cargo is present would not be a rule.
/// </summary>
public sealed class CargoCacheProviderTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly FakeSystemDirectories _system;

    public CargoCacheProviderTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path);
        _system = new FakeSystemDirectories(Path.Combine(_temp.Path, "system"));
    }

    public void Dispose() => _temp.Dispose();

    private CargoCacheProvider CreateProvider() =>
        new(_environment, new FakeProcessRunner(), FakeProcessInspector.NothingRunning, system: _system);

    private string Home => Path.Combine(_environment.UserProfile, ".cargo");

    /// <summary>
    /// Every path the provider's presence probe asks about, by the declaration it asks through — so
    /// the refusal the test builds and the question the provider puts cannot drift apart.
    /// </summary>
    private IReadOnlyList<string> RecognisedCachePaths() =>
    [
        .. CargoCacheProvider.Levels.SelectMany(level => level.Children.DisposableNames
            .Select(name => Path.Combine(level.Resolve(Home), name))),
    ];

    /// <summary>
    /// The layout was observed on a real Cargo home, so the row may start ticked like any other
    /// observed Tier 1 row rather than waiting for the user to vouch for it.
    /// </summary>
    [Fact]
    public void TheRowRestsOnAnObservedLayoutAndMayStartTicked()
    {
        var provider = CreateProvider();

        Assert.Equal(ProviderBasis.Observed, provider.Basis);
        Assert.True(provider.Basis.PermitsPreSelection());
        Assert.Equal(SafetyTier.RegenerableCache, provider.Tier);
    }

    /// <summary>A directory holding one file, so it measures above zero and is selectable.</summary>
    private static string Populate(string directory, int bytes = 4096)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "payload.bin"), new byte[bytes]);
        return directory;
    }

    /// <summary>
    /// The files in the home root that no child classification can see. Cargo still reads the
    /// extensionless spellings that predate <c>.toml</c>, so an older <c>credentials</c> holds a
    /// registry token as surely as the newer one does.
    /// </summary>
    private static readonly string[] RootFiles =
        ["credentials.toml", "credentials", "config.toml", "config", ".crates.toml", ".crates2.json"];

    private string CreateFullHome()
    {
        Populate(Path.Combine(Home, "registry", "cache"));
        Populate(Path.Combine(Home, "registry", "src"));
        Populate(Path.Combine(Home, "registry", "index"));
        Populate(Path.Combine(Home, "git", "checkouts"));
        Populate(Path.Combine(Home, "git", "db"));
        Populate(Path.Combine(Home, "bin"));

        File.WriteAllText(Path.Combine(Home, "credentials.toml"), "[registry]\ntoken = \"redacted\"\n");
        File.WriteAllText(Path.Combine(Home, "credentials"), "[registry]\ntoken = \"redacted\"\n");
        File.WriteAllText(Path.Combine(Home, "config.toml"), "[net]\ngit-fetch-with-cli = true\n");
        File.WriteAllText(Path.Combine(Home, "config"), "[net]\ngit-fetch-with-cli = true\n");
        File.WriteAllText(Path.Combine(Home, ".crates.toml"), "[v1]\n");
        File.WriteAllText(Path.Combine(Home, ".crates2.json"), "{\"installs\":{}}");

        return Home;
    }

    [Fact]
    public async Task ReportsNotPresentWhenCargoWasNeverInstalled()
    {
        var provider = CreateProvider();

        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        Assert.True(plan.IsEmpty);
        Assert.Equal(0, plan.EstimatedBytes);
    }

    /// <summary>
    /// rustup creates the home with nothing in it but <c>bin</c>, so the home existing must not read
    /// as presence — that would offer a row the plan then has nothing to say about. The same rule
    /// the shader caches needed for a vendor directory.
    /// </summary>
    [Fact]
    public async Task AHomeHoldingOnlyInstalledBinariesIsNotPresence()
    {
        Populate(Path.Combine(Home, "bin"));

        Assert.False(await CreateProvider().IsPresentAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PlansTheArchivesTheirUnpackedSourcesAndTheGitCheckouts()
    {
        CreateFullHome();

        var provider = CreateProvider();
        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                Path.Combine(Home, "git", "checkouts"),
                Path.Combine(Home, "registry", "cache"),
                Path.Combine(Home, "registry", "src"),
            ],
            plan.TargetedPaths.Order(StringComparer.OrdinalIgnoreCase));
        Assert.True(plan.EstimatedBytes > 0);
    }

    /// <summary>
    /// §5.2. Three directories are enumerated here, and not one of them may be a target: the home
    /// holds the credentials, and <c>registry</c> and <c>git</c> each hold something that stays
    /// beside something that goes.
    /// </summary>
    [Fact]
    public async Task NeverTargetsTheHomeOrEitherContainingDirectory()
    {
        CreateFullHome();

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        foreach (var directory in (string[])[Home, Path.Combine(Home, "registry"), Path.Combine(Home, "git")])
        {
            Assert.DoesNotContain(directory, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
            Assert.All(plan.TargetedPaths, path => Assert.False(
                IsAtOrUnder(directory, path),
                $"{path} would have taken {directory} with it."));
        }
    }

    /// <summary>
    /// The §5.2 trap the survey names. A child classification only ever sees directories, so every
    /// file in the home root is invisible to it and are asserted by name — the lesson NVIDIA's <c>accounts</c>
    /// taught, in a directory with a registry token in it.
    /// </summary>
    [Fact]
    public async Task NeverPlansTheRegistryTokenOrTheUserConfiguration()
    {
        CreateFullHome();

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        foreach (var name in RootFiles)
        {
            var file = Path.Combine(Home, name);

            Assert.DoesNotContain(file, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
            Assert.All(plan.TargetedPaths, path => Assert.False(
                IsAtOrUnder(file, path), $"{path} would have taken {name} with it."));

            // Not merely absent from the plan — asserted to survive (§5.6).
            Assert.Contains(plan.ProtectedPaths, p =>
                p.Path.Equals(file, StringComparison.OrdinalIgnoreCase) && p.PresenceBefore is PathPresence.Present);
        }
    }

    /// <summary>
    /// §5.2's dangerous direction: a child nobody declared must land in Tier 4 rather than being
    /// treated as safe. Asserted at two levels, because a level that classified nothing would still
    /// pass a test that only looked at the root.
    /// </summary>
    [Theory]
    [InlineData("", "telemetry")]
    [InlineData("registry", "future-thing")]
    [InlineData("git", "future-thing")]
    public async Task AnUndeclaredChildIsTier4AndLeftAlone(string container, string name)
    {
        CreateFullHome();
        var unknown = Populate(Path.Combine(Home, container, name));

        var level = CargoCacheProvider.Levels.Single(l => l.ContainerName == container);
        Assert.Equal(SafetyTier.DoNotTouch, level.Children.Classify(name).Tier);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(unknown, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(plan.Notes, n => n.Message.Contains(name, StringComparison.Ordinal));
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(unknown, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The two the survey listed as disposable and this provider does not target. They are declared
    /// rather than merely unrecognised, so the note the user reads says why they stay instead of
    /// saying nothing was recognised.
    /// </summary>
    [Theory]
    [InlineData("registry", "index")]
    [InlineData("git", "db")]
    public async Task TheOriginalsTheTargetsAreDerivedFromAreDeclaredAndLeftAlone(string container, string name)
    {
        CreateFullHome();
        var kept = Path.Combine(Home, container, name);

        var level = CargoCacheProvider.Levels.Single(l => l.ContainerName == container);
        var classification = level.Children.Classify(name);

        Assert.Equal(SafetyTier.DoNotTouch, classification.Tier);
        Assert.DoesNotContain("Not a recognised", classification.Reason, StringComparison.Ordinal);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(kept, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(plan.Notes, n => n.Message.Contains(classification.Reason, StringComparison.Ordinal));
    }

    /// <summary>
    /// Every child this provider offers has to be the tier the provider claims, or the plan's single
    /// tier would be a claim about something it does not cover.
    /// </summary>
    [Fact]
    public void EveryDeclaredDisposableChildIsTheTierTheProviderClaims()
    {
        var provider = CreateProvider();

        foreach (var level in CargoCacheProvider.Levels)
        {
            foreach (var name in level.Children.DisposableNames)
            {
                Assert.Equal(provider.Tier, level.Children.Classify(name).Tier);
            }
        }
    }

    [Fact]
    public async Task LeavesALinkedChildAloneAndSaysSo()
    {
        CreateFullHome();

        var outside = Populate(Path.Combine(_temp.Path, "elsewhere"));
        var link = Path.Combine(Home, "registry", "linked");
        SymbolicLink.ToDirectory(link, outside);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(link, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(plan.Notes, n => n.Message.Contains("linked", StringComparison.Ordinal));

        // The boundary on CleanupPlan.WasNotExamined: a decline beside real targets leaves a row
        // with a size, which reads "Ready to clean" and states nothing about the link.
        Assert.False(plan.WasNotExamined);
    }

    /// <summary>
    /// A linked container hands back the far side's ordinary directories, and a recognised name
    /// among them would be targeted while every survivor named for this home resolves through the
    /// link and passes — §5.6's negative made vacuous. So the level itself is checked, not only its
    /// children.
    /// </summary>
    [Theory]
    [MemberData(nameof(DirectoryLink.Kinds), MemberType = typeof(DirectoryLink))]
    public async Task DeclinesAContainerThatIsItselfALink(DirectoryLinkKind kind)
    {
        Populate(Path.Combine(Home, "registry", "cache"));

        var outside = Path.Combine(_temp.Path, "elsewhere");
        var stranger = Populate(Path.Combine(outside, "checkouts"));
        DirectoryLink.Create(kind, Path.Combine(Home, "git"), outside);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(stranger, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
        Assert.Equal([Path.Combine(Home, "registry", "cache")], plan.TargetedPaths);
        Assert.Equal(
            1,
            plan.Notes.Count(n => n.Message.StartsWith("Leaving 'git' alone: A link", StringComparison.Ordinal)));

        Assert.False(plan.WasNotExamined);
    }

    /// <summary>
    /// The same decline with nothing else to offer, which is the state the shell gets wrong. The
    /// probe resolves <c>git\checkouts</c> through the link, so the row is present, and every
    /// candidate this home had was declined — a figure of zero that excludes the whole of it.
    /// </summary>
    [Theory]
    [MemberData(nameof(DirectoryLink.Kinds), MemberType = typeof(DirectoryLink))]
    public async Task ADeclinedContainerWithNothingElseToOfferIsNotCalledClear(DirectoryLinkKind kind)
    {
        Directory.CreateDirectory(Home);

        var outside = Path.Combine(_temp.Path, "elsewhere");
        Populate(Path.Combine(outside, "checkouts"));
        DirectoryLink.Create(kind, Path.Combine(Home, "git"), outside);

        var provider = CreateProvider();

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.True(plan.WasNotExamined);
        Assert.False(plan.HasUnreadableRoot);
    }

    /// <summary>
    /// A home whose caches Windows will not describe keeps the row on screen, instead of reporting
    /// Rust as not installed.
    ///
    /// <para>This is the shape reported from a Windows 11 workstation at 26100.9445, where the
    /// account's own directory symbolic links could be created and read but not followed: Windows
    /// answered <c>ERROR_UNTRUSTED_MOUNT_POINT</c> for every path through one. Presence here is
    /// every recognised cache path, each built by joining names onto the home, so a home that was
    /// itself such a link made all six read as absent — and Deguffer drew nothing at all about a
    /// cache its own documentation calls "routinely the largest thing this tool would have
    /// found".</para>
    ///
    /// <para><b>The refusal is arranged with access rules on each cache rather than with a link,
    /// and that is not a weaker reproduction of the same thing.</b> A link Windows declines to
    /// follow needs machine-wide symbolic link policy, which a test may not set and which would
    /// make this pass or fail on the machine rather than on the code. Denying traversal is no
    /// substitute: every account holds "Bypass traverse checking" by default, so a Deny/Traverse
    /// rule is measured to have no effect at all. What both real conditions have in common is the
    /// only thing this provider sees — <see cref="LongPath.ProbeDirectory"/> answering
    /// <see cref="PathPresence.Refused"/> for every recognised cache — and that is what is built
    /// here.</para>
    /// </summary>
    [Fact]
    public async Task AHomeWhoseCachesWindowsWillNotDescribeIsNotReportedAsNoRustAtAll()
    {
        CreateFullHome();

        // Built inside the try, one at a time. DeniedDirectory writes each rule to disk before it
        // returns, so a throw part-way through a list comprehension would leave earlier denials
        // standing with nothing to dispose them — and a Deny/ListDirectory on the scratch tree
        // defeats TempDirectory's own delete, which forgives the failure silently.
        var denials = new List<DeniedDirectory>();

        try
        {
            foreach (var path in RecognisedCachePaths())
            {
                denials.Add(DeniedDirectory.WithUnreadableAttributes(path));
            }

            Assert.All(
                RecognisedCachePaths(),
                path => Assert.Equal(PathPresence.Refused, LongPath.ProbeDirectory(path)));

            // The whole of the defect. Without this the shell never draws the row, and no sentence
            // the plan carries can be read.
            Assert.True(await CreateProvider().IsPresentAsync(TestContext.Current.CancellationToken));
        }
        finally
        {
            denials.ForEach(d => d.Dispose());
        }
    }

    /// <summary>
    /// A home Windows will not describe is said to be unreachable rather than missing.
    ///
    /// <para>The caches are asserted to be on the disk <em>before</em> the plan is built, as a
    /// precondition rather than as §5.6: planning removes nothing, so the same assertion after it
    /// would hold whatever the provider did.</para>
    /// </summary>
    [Fact]
    public async Task AHomeWindowsWillNotDescribeIsSaidSoRatherThanReportedAsNotInstalled()
    {
        CreateFullHome();

        Assert.True(Directory.Exists(Path.Combine(Home, "registry", "cache")));
        Assert.True(Directory.Exists(Path.Combine(Home, "git", "checkouts")));

        using var denied = DeniedDirectory.WithUnreadableAttributes(Home);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.HasUnreadableRoot);
        Assert.Empty(plan.TargetedPaths);
        Assert.Contains(plan.Notes, n => n.Severity == PlanNoteSeverity.Warning && n.Message.Contains(Home));
        Assert.DoesNotContain(
            plan.Notes,
            n => n.Message.Contains("not installed", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The home is reached by name, so nothing has classified it, and the level walk cannot catch
    /// this on its own: it declines the level it is looking at and returns, while the next level
    /// resolves its own path through the very link that was declined. Everything on the far side
    /// would then be targeted, and every survivor named for this home would resolve through the same
    /// link and pass.
    /// </summary>
    [Fact]
    public async Task DeclinesAHomeThatIsItselfALink()
    {
        var outside = Path.Combine(_temp.Path, "elsewhere");
        var stranger = Populate(Path.Combine(outside, "registry", "cache"));
        Populate(Path.Combine(outside, "git", "checkouts"));
        SymbolicLink.ToDirectory(Home, outside);

        var provider = CreateProvider();

        // The probe follows the link, so the row is present with nothing to reclaim — and without
        // the flag below the shell renders that as "Already clear", about a home nobody looked in.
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
    /// A configured home is normalised before anything is derived from it. A trailing separator
    /// would otherwise leave the home with no name of its own to put in a note, and a value spelled
    /// with forward slashes would not match what the enumeration returns — which is the comparison
    /// that stops one directory being reported twice.
    /// </summary>
    [Fact]
    public async Task NormalisesAConfiguredHomeBeforeDerivingAnythingFromIt()
    {
        var moved = Path.Combine(_temp.Path, "elsewhere", ".cargo");
        Populate(Path.Combine(moved, "registry", "cache"));
        Populate(Path.Combine(moved, "bin"));

        _environment.WithEnvironmentVariable(
            CargoCacheProvider.HomeVariable,
            moved.Replace(Path.DirectorySeparatorChar, '/') + "/");

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([Path.Combine(moved, "registry", "cache")], plan.TargetedPaths);
        Assert.Contains(plan.Notes, n => n.Message.StartsWith("Leaving 'bin' alone", StringComparison.Ordinal));
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(moved, StringComparison.Ordinal));
    }

    [Fact]
    public async Task HonoursCargoHomeWhenItIsSetToAFullPath()
    {
        var moved = Path.Combine(_temp.Path, "elsewhere", ".cargo");
        Populate(Path.Combine(moved, "registry", "cache"));
        _environment.WithEnvironmentVariable(CargoCacheProvider.HomeVariable, moved);

        var provider = CreateProvider();
        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([Path.Combine(moved, "registry", "cache")], plan.TargetedPaths);
    }

    [Fact]
    public async Task CleanedPlacesCoverEveryPathThePlanCleansInTheDefaultHome()
    {
        CreateFullHome();

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider()));
    }

    [Fact]
    public async Task CleanedPlacesCoverEveryPathThePlanCleansWhereCargoHomeMovedIt()
    {
        var moved = Path.Combine(_temp.Path, "elsewhere", ".cargo");
        Populate(Path.Combine(moved, "registry", "cache"));
        Populate(Path.Combine(moved, "registry", "src"));
        Populate(Path.Combine(moved, "git", "checkouts"));
        _environment.WithEnvironmentVariable(CargoCacheProvider.HomeVariable, moved);

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider()));
    }

    /// <summary>
    /// Cargo resolves a relative value against the invoking shell's working directory, which
    /// Deguffer is not. There is no correct interpretation available, so nothing is offered.
    /// </summary>
    [Fact]
    public async Task OffersNothingWhenCargoHomeIsRelative()
    {
        Populate(Path.Combine(Home, "registry", "cache"));
        _environment.WithEnvironmentVariable(CargoCacheProvider.HomeVariable, @"..\shared\.cargo");

        var provider = CreateProvider();

        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        Assert.True(plan.IsEmpty);
        Assert.Contains(plan.Notes, n => n.Message.Contains("not a full path", StringComparison.Ordinal));
    }

    /// <summary>
    /// <c>registry</c> and <c>git</c> are names anything may use. The variable naming the profile would
    /// offer the user's own folder of that name and assert everything else in the profile as Cargo's
    /// survivor. Explore's side of the same decision is in <c>ExploreActionPolicyTests</c>.
    /// </summary>
    [Fact]
    public async Task WillNotTreatTheProfileAsCargosHome()
    {
        var theirs = Populate(Path.Combine(_environment.UserProfile, "registry", "cache"));
        _environment.WithEnvironmentVariable(CargoCacheProvider.HomeVariable, _environment.UserProfile);

        var provider = CreateProvider();

        Assert.Null(provider.ResolveHome());
        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.DoesNotContain(theirs, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(plan.Notes, n => n.Message.Contains("will not treat that as Cargo's folder", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WillNotTreatADriveRootAsCargosHome()
    {
        _environment.WithEnvironmentVariable(CargoCacheProvider.HomeVariable, @"Q:\");

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.Contains(plan.Notes, n => n.Message.Contains("root of a drive", StringComparison.Ordinal));
    }

    /// <summary>
    /// A <c>.cargo</c> left in the profile after the variable moved the home still holds whatever
    /// <c>credentials.toml</c> was written before the move, so Explore refuses it there too.
    /// </summary>
    [Fact]
    public void DeclaresTheDefaultHomeAsWellAsTheMovedOne()
    {
        var moved = Path.Combine(_temp.Path, "elsewhere", ".cargo");
        _environment.WithEnvironmentVariable(CargoCacheProvider.HomeVariable, moved);

        var roots = CreateProvider().ToolRoots.Select(root => root.Path).ToList();

        Assert.Contains(moved, roots);
        Assert.Contains(Home, roots);
    }

    [Fact]
    public async Task WarnsWhenCargoIsHoldingTheCacheOpen()
    {
        Populate(Path.Combine(Home, "registry", "cache"));

        var provider = new CargoCacheProvider(
            _environment, new FakeProcessRunner(), new FakeProcessInspector("cargo"));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.Notes, n => n.Severity == PlanNoteSeverity.Warning);
    }

    /// <summary>
    /// A crate unpacked into <c>registry\src</c> nests deeply enough to pass <c>MAX_PATH</c> on its
    /// own, so the whole round trip is worth running over one: the source tree is measured, and then
    /// reclaimed in full.
    ///
    /// The outcome is not evidence about the prefix. .NET applies <c>\\?\</c> itself at 260
    /// characters, so this holds with <see cref="LongPath.Extended"/> gone —
    /// <see cref="LongPathTests.TheRuntimeStillReachesPastMaxPathWithoutOurPrefix"/> is where that
    /// is pinned, and the form assertions on the removal seams are what carry §6.3.
    /// </summary>
    [Fact]
    public async Task ReachesACrateSourceTreeBeyondMaxPath()
    {
        var source = Path.Combine(Home, "registry", "src");
        Directory.CreateDirectory(source);

        var deep = source;
        while (deep.Length < 400)
        {
            deep = Path.Combine(deep, new string('c', 40));
        }

        Directory.CreateDirectory(LongPath.Extended(deep));
        File.WriteAllBytes(LongPath.Extended(Path.Combine(deep, "lib.rs")), new byte[8192]);

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(8192, plan.EstimatedBytes);

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(8192, result.BytesReclaimed);
        Assert.False(Directory.Exists(LongPath.Extended(deep)));
    }

    /// <summary>
    /// §5.6, executed rather than asserted on paper. What the run has to establish is not only that
    /// the caches went, but that the credentials, the configuration, the installed binaries and both
    /// of the originals the targets were derived from are all still there afterwards.
    /// </summary>
    [Fact]
    public async Task ExecutingRemovesTheCachesAndLeavesEverythingElseStanding()
    {
        CreateFullHome();

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.True(result.BytesReclaimed > 0);

        Assert.False(Directory.Exists(Path.Combine(Home, "registry", "cache")));
        Assert.False(Directory.Exists(Path.Combine(Home, "registry", "src")));
        Assert.False(Directory.Exists(Path.Combine(Home, "git", "checkouts")));

        Assert.True(Directory.Exists(Home));
        Assert.True(Directory.Exists(Path.Combine(Home, "registry")));
        Assert.True(Directory.Exists(Path.Combine(Home, "registry", "index")));
        Assert.True(Directory.Exists(Path.Combine(Home, "git")));
        Assert.True(Directory.Exists(Path.Combine(Home, "git", "db")));
        Assert.True(Directory.Exists(Path.Combine(Home, "bin")));
        Assert.All(RootFiles, name => Assert.True(File.Exists(Path.Combine(Home, name)), name));

        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    [Fact]
    public async Task VerificationFailsLoudlyIfTheRegistryTokenVanished()
    {
        CreateFullHome();

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        // Simulate the over-broad rule §5.6 exists to catch.
        var credentials = Path.Combine(Home, "credentials.toml");
        File.Delete(credentials);

        var verification = await provider.VerifyAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.False(verification.Passed);
        Assert.Contains(verification.Failures, c => c.Subject.Equals(credentials, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Presence is decided by probing a cache path <em>by full name</em>, and a full path still
    /// resolves through a directory the account may not list — listing and traversing are separate
    /// rights. So the level walk can be refused inside <c>registry</c>, come back with no children
    /// at all, and leave the plan saying Cargo has downloaded nothing into a home whose crate
    /// archives this same pass had already found on disk.
    /// </summary>
    [Fact]
    public async Task ALevelThatWillNotBeListedIsSaidSoRatherThanReportedAsAnEmptyHome()
    {
        var registry = Path.Combine(Home, "registry");
        Populate(Path.Combine(registry, "cache"));

        using var denied = new DeniedDirectory(registry);

        var provider = CreateProvider();

        // The premise: the by-name probe still reaches the archives through the refused container.
        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.HasUnreadableRoot);
        Assert.Contains(plan.Notes, n => n.Severity == PlanNoteSeverity.Warning && n.Message.Contains(registry));
        Assert.DoesNotContain(plan.Notes, n => n.Message.Contains("Cargo has downloaded nothing"));
        Assert.Empty(plan.TargetedPaths);
    }

    private static bool IsAtOrUnder(string candidate, string ancestor) =>
        candidate.Equals(ancestor, StringComparison.OrdinalIgnoreCase) ||
        candidate.StartsWith(ancestor + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
