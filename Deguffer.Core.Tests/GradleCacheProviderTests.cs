using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// Gradle is the path-based provider, so it carries the load for §5.2. These are mostly negative
/// tests: what must never appear in a plan matters more than what does.
/// </summary>
public sealed class GradleCacheProviderTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly FakeSystemDirectories _system;

    public GradleCacheProviderTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path);
        _system = new FakeSystemDirectories(Path.Combine(_temp.Path, "system"));
    }

    public void Dispose() => _temp.Dispose();

    private GradleCacheProvider CreateProvider() =>
        new(_environment, new FakeProcessRunner(), FakeProcessInspector.NothingRunning, system: _system);

    /// <summary>A Gradle user home somewhere other than the profile, named by the variable.</summary>
    private string MoveGradleHome()
    {
        var moved = Path.Combine(_temp.Path, "drive-d", "gradle");
        Directory.CreateDirectory(moved);
        _environment.WithEnvironmentVariable(GradleCacheProvider.HomeVariable, moved);
        return moved;
    }

    private string CreateGradleHome()
    {
        var root = Path.Combine(_environment.UserProfile, ".gradle");
        Directory.CreateDirectory(root);
        return root;
    }

    [Fact]
    public async Task ReportsNotPresentWhenGradleWasNeverInstalled()
    {
        var provider = CreateProvider();

        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        Assert.True(plan.IsEmpty);
        Assert.Equal(0, plan.EstimatedBytes);
    }

    [Fact]
    public async Task PlansCachesAndWrapperWithTheirMeasuredSizes()
    {
        var root = CreateGradleHome();
        CreateAt(root, "caches", 4096);
        CreateAt(root, "wrapper", 2048);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(
            [Path.Combine(root, "caches"), Path.Combine(root, "wrapper")],
            plan.TargetedPaths.Order(StringComparer.OrdinalIgnoreCase));
        Assert.True(plan.EstimatedBytes > 0);
    }

    [Fact]
    public async Task NeverTargetsTheGradleRootDirectory()
    {
        CreateGradleHome();
        var provider = CreateProvider();
        CreateAt(provider.ResolveHome()!, "caches", 1024);

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(provider.ResolveHome()!, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
        Assert.All(plan.TargetedPaths, path => Assert.NotEqual(
            provider.ResolveHome()!.TrimEnd(Path.DirectorySeparatorChar),
            path.TrimEnd(Path.DirectorySeparatorChar),
            StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task NeverPlansGradlePropertiesBecauseItMayHoldSigningKeys()
    {
        var root = CreateGradleHome();
        CreateAt(root, "caches", 1024);
        var properties = Path.Combine(root, "gradle.properties");
        File.WriteAllText(properties, "signing.keyId=DEADBEEF");

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(properties, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
        Assert.All(plan.TargetedPaths, path =>
            Assert.False(IsAtOrUnder(properties, path), $"{path} would have taken gradle.properties with it."));

        // It is not merely absent from the plan — it is asserted to survive (§5.6).
        Assert.Contains(plan.ProtectedPaths, p =>
            p.Path.Equals(properties, StringComparison.OrdinalIgnoreCase) && p.PresenceBefore is PathPresence.Present);
    }

    [Fact]
    public async Task UnrecognisedChildIsClassifiedTier4AndLeftAlone()
    {
        var root = CreateGradleHome();
        CreateAt(root, "caches", 1024);
        var unknown = CreateAt(root, "daemon", 8192);

        Assert.Equal(SafetyTier.DoNotTouch, GradleCacheProvider.DisposableChildren.Classify("daemon").Tier);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(unknown, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(plan.Notes, n => n.Message.Contains("daemon", StringComparison.Ordinal));

        // §5.6. A sibling of a targeted cache is what an over-broad rule takes along, so the run
        // has to prove it survived rather than only say it was left alone.
        Assert.Contains(plan.ProtectedPaths, p =>
            p.Path.Equals(unknown, StringComparison.OrdinalIgnoreCase) && p.PresenceBefore is PathPresence.Present);
    }

    /// <summary>
    /// The boundary the widened <see cref="CleanupPlan.WasNotExamined"/> must not cross. An
    /// unrecognised child is read, classified and ruled out, so a root holding only those was
    /// examined in full and its zero is the whole story. "Already clear" is the true answer here,
    /// and a rule that fired on "nothing to offer" alone would take it away from every honestly
    /// empty row on the machine.
    /// </summary>
    [Fact]
    public async Task ARootHoldingOnlyUnrecognisedChildrenIsStillCalledClear()
    {
        var root = CreateGradleHome();
        CreateAt(root, "daemon", 8192);

        var provider = CreateProvider();

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.False(plan.WasNotExamined);
        Assert.False(plan.HasUnreadableRoot);
    }

    /// <summary>
    /// Moving <c>.gradle</c> onto another drive with a junction is common, and the enumeration
    /// never classifies the directory it is handed — so a linked root would hand back the far
    /// side's ordinary children, target the recognised ones, and pass every §5.6 assertion, because
    /// each survivor named here resolves through the same link.
    ///
    /// <para>What the decline leaves behind is a row the shell must not call clear. The probe
    /// follows the link, so the row is present with nothing to reclaim, and the caches on the far
    /// side are routinely the largest thing Deguffer would have found on the machine.</para>
    /// </summary>
    [Theory]
    [MemberData(nameof(DirectoryLink.Kinds), MemberType = typeof(DirectoryLink))]
    public async Task DeclinesARootThatIsItselfALink(DirectoryLinkKind kind)
    {
        var outside = Path.Combine(_temp.Path, "elsewhere");
        var stranger = CreateAt(outside, "caches", 4096);
        DirectoryLink.Create(kind, Path.Combine(_environment.UserProfile, ".gradle"), outside);

        var provider = CreateProvider();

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
    /// The same decline one level in, and with nothing left to offer. Every recognised child having
    /// been relocated by junction is how a developer moves a Gradle cache onto another drive without
    /// moving the rest of <c>.gradle</c>, and the plan it produces is present, empty and about
    /// nothing that was looked at.
    /// </summary>
    [Theory]
    [MemberData(nameof(DirectoryLink.Kinds), MemberType = typeof(DirectoryLink))]
    public async Task ARootWhoseEveryRecognisedChildIsALinkIsNotCalledClear(DirectoryLinkKind kind)
    {
        var root = CreateGradleHome();

        var outside = Path.Combine(_temp.Path, "elsewhere");
        var stranger = CreateAt(outside, "payload", 65536);

        var caches = Path.Combine(root, "caches");
        var wrapper = Path.Combine(root, "wrapper");

        DirectoryLink.Create(kind, caches, outside);
        DirectoryLink.Create(kind, wrapper, outside);

        var provider = CreateProvider();

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.True(Directory.Exists(stranger));
        Assert.True(plan.WasNotExamined);
        Assert.False(plan.HasUnreadableRoot);

        // §5.6. A declined link is a spared child like any other.
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(caches, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(wrapper, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task WarnsWhenAGradleProcessIsHoldingTheCacheOpen()
    {
        var root = CreateGradleHome();
        CreateAt(root, "caches", 1024);

        var provider = new GradleCacheProvider(_environment, new FakeProcessRunner(), new FakeProcessInspector("java"));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.Notes, n => n.Severity == PlanNoteSeverity.Warning);
    }

    [Fact]
    public async Task VerificationFailsLoudlyIfAProtectedPathVanished()
    {
        var root = CreateGradleHome();
        CreateAt(root, "caches", 1024);
        var properties = Path.Combine(root, "gradle.properties");
        File.WriteAllText(properties, "org.gradle.jvmargs=-Xmx2g");

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        // Simulate the over-broad rule §5.6 exists to catch.
        File.Delete(properties);

        var verification = await provider.VerifyAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.False(verification.Passed);
        Assert.Contains(verification.Failures, c => c.Subject.Equals(properties, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ExecutingRemovesTheCachesAndLeavesConfigStanding()
    {
        var root = CreateGradleHome();
        CreateAt(root, "caches", 4096);
        CreateAt(root, "wrapper", 4096);
        var properties = Path.Combine(root, "gradle.properties");
        File.WriteAllText(properties, "org.gradle.caching=true");

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.ProtectedPaths, p =>
            p.Path.Equals(root, StringComparison.OrdinalIgnoreCase) && p.PresenceBefore is PathPresence.Present);

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.True(result.BytesReclaimed > 0);
        Assert.False(Directory.Exists(Path.Combine(root, "caches")));
        Assert.False(Directory.Exists(Path.Combine(root, "wrapper")));

        Assert.True(Directory.Exists(root));
        Assert.True(File.Exists(properties));
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// §5.6 for each piece of user configuration beside the caches. A child classification sees only
    /// directories, so a file in the home is asserted only because it is named. <c>init.d</c> would
    /// survive as an unrecognised child even unnamed, and is asserted under its own reason so the
    /// user is told what it is rather than only that Deguffer does not recognise it.
    /// </summary>
    [Theory]
    [InlineData("init.d", true, "User init scripts.")]
    [InlineData("init.gradle", false, "A user init script, which Gradle runs before every build.")]
    [InlineData("init.gradle.kts", false, "A user init script, which Gradle runs before every build.")]
    [InlineData("gradle.encrypted.properties", false, "Encrypted user configuration.")]
    public async Task ExecutingLeavesEachPieceOfUserConfigurationStanding(string name, bool isDirectory, string reason)
    {
        var root = CreateGradleHome();
        CreateAt(root, "caches", 4096);
        var path = Path.Combine(root, name);

        if (isDirectory)
        {
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "mirror.gradle"), "// the user's own init script");
        }
        else
        {
            File.WriteAllText(path, "// the user's own configuration");
        }

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.All(plan.TargetedPaths, target =>
            Assert.False(IsAtOrUnder(path, target), $"{target} would have taken {name} with it."));
        Assert.Contains(plan.ProtectedPaths, p =>
            p.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && p.PresenceBefore is PathPresence.Present
            && p.Reason == reason);

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.False(Directory.Exists(Path.Combine(root, "caches")));
        Assert.True(isDirectory ? Directory.Exists(path) : File.Exists(path), $"{name} was removed with the caches.");
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// The root is found by name, and a listing right is separate from a traverse right — so a
    /// refusal here yields a plan with no steps, and used to carry no sentence about it either. The
    /// shell renders that as "Already clear", which is a claim about a folder nobody read.
    /// </summary>
    [Fact]
    public async Task ARootThatWillNotBeListedIsSaidSoRatherThanLeftLookingAlreadyClear()
    {
        var root = CreateGradleHome();
        CreateAt(root, "caches", 4096);

        using var denied = new DeniedDirectory(root);

        var provider = CreateProvider();

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.HasUnreadableRoot);
        Assert.Contains(plan.Notes, n => n.Severity == PlanNoteSeverity.Warning && n.Message.Contains(root));
        Assert.Empty(plan.TargetedPaths);

        // The other half of the pair, kept apart: Windows refused this listing, so the answer the
        // user needs is permissions. The sibling test above is Deguffer's own decision, where there
        // are no permissions to check.
        Assert.False(plan.WasNotExamined);
    }

    /// <summary>
    /// A root whose attributes Windows will not read is reported as one Deguffer could not reach,
    /// and is neither called a link nor called absent. Gradle stands for the eleven providers that
    /// share this shape.
    ///
    /// <para><b>Absent was the answer before, and it was a claim about somebody's disk.</b> "Gradle
    /// is not installed for this user" was asserted about a directory that is on disk with a 4 KB
    /// cache inside it, and <see cref="ICleanupProvider.IsPresentAsync"/> denied it on the same
    /// evidence — so the row was not drawn at all and nothing downstream could correct it. That is
    /// what <see cref="LongPath.ProbeDirectory"/>'s third answer ended.</para>
    ///
    /// <para><b>A link is the other wrong sentence, and it stays unreachable.</b>
    /// <see cref="LongPath.IsReparsePoint"/> fails closed, which is right for a predicate guarding a
    /// deletion and would be wrong to render: every provider here turns a true into "it is a link to
    /// somewhere else", a specific claim about the machine where the truth is that Deguffer could
    /// not tell. The probe meets the same refusal first and reports it as a refusal, so nothing asks
    /// the predicate. It is asserted below to be lying, so that the argument stays observed rather
    /// than reasoned about.</para>
    /// </summary>
    [Fact]
    public async Task ARootWhoseAttributesCannotBeReadIsSaidToBeUnreachableRatherThanAbsent()
    {
        var root = CreateGradleHome();
        CreateAt(root, "caches", 4096);

        using var denied = DeniedDirectory.WithUnreadableAttributes(root);

        var provider = CreateProvider();

        // The directory is there with content in it, and the attribute read is refused — so the
        // fail-closed predicate would answer "link" if anything asked it.
        Assert.True(Directory.Exists(Path.Combine(root, "caches")));
        Assert.True(LongPath.IsReparsePoint(root));

        // The row appears. Everything else here is a sentence the user only reaches through it.
        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.HasUnreadableRoot);
        Assert.Empty(plan.TargetedPaths);
        Assert.Contains(plan.Notes, n => n.Severity == PlanNoteSeverity.Warning && n.Message.Contains(root));
        Assert.DoesNotContain(
            plan.Notes,
            n => n.Message.Contains("is a link to somewhere else", StringComparison.Ordinal));
        Assert.DoesNotContain(
            plan.Notes,
            n => n.Message.Contains("not installed", StringComparison.OrdinalIgnoreCase));

        // Not "could not list", which would assert the folder is there. Nothing established that.
        Assert.DoesNotContain(plan.Notes, n => n.Message.Contains("could not list", StringComparison.Ordinal));
    }

    /// <summary>
    /// The variable moves the whole home, so the moved caches are what Gradle uses. A <c>.gradle</c>
    /// left in the profile is no longer Gradle's home and is not offered in its place.
    /// </summary>
    [Fact]
    public async Task PlansTheCachesWhereTheVariableMovedTheHome()
    {
        var stale = CreateAt(CreateGradleHome(), "caches", 4096);
        var moved = MoveGradleHome();
        CreateAt(moved, "caches", 4096);
        CreateAt(moved, "wrapper", 4096);

        var provider = CreateProvider();
        Assert.Equal(moved, provider.ResolveHome());
        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(
            [Path.Combine(moved, "caches"), Path.Combine(moved, "wrapper")],
            plan.TargetedPaths.Order(StringComparer.OrdinalIgnoreCase));
        Assert.DoesNotContain(stale, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CleanedPlacesCoverEveryPathThePlanCleansInTheDefaultHome()
    {
        var root = CreateGradleHome();
        CreateAt(root, "caches", 4096);
        CreateAt(root, "wrapper", 2048);

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider()));
    }

    [Fact]
    public async Task CleanedPlacesCoverEveryPathThePlanCleansWhereTheVariableMovedTheHome()
    {
        var moved = MoveGradleHome();
        CreateAt(moved, "caches", 4096);
        CreateAt(moved, "wrapper", 4096);

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider()));
    }

    /// <summary>The variable naming a home that is not there yet is Gradle not having run, not the default.</summary>
    [Fact]
    public async Task AMovedHomeThatIsNotThereIsNotPresentEvenWithTheDefaultOnDisk()
    {
        CreateAt(CreateGradleHome(), "caches", 4096);
        _environment.WithEnvironmentVariable(GradleCacheProvider.HomeVariable, Path.Combine(_temp.Path, "drive-d", "gradle"));

        var provider = CreateProvider();

        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));
        Assert.True((await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).IsEmpty);
    }

    /// <summary>
    /// Both homes are declared, because a <c>gradle.properties</c> written before the move is still in
    /// the profile, and the moved one is the one Gradle reads now.
    /// </summary>
    [Fact]
    public void DeclaresTheMovedHomeAndTheDefaultHomeAsToolRoots()
    {
        var moved = MoveGradleHome();
        var provider = CreateProvider();

        Assert.Equal(
            [moved, provider.DefaultHome],
            provider.ToolRoots.Select(root => root.Path));
    }

    [Fact]
    public void DeclaresTheDefaultHomeOnceWhereTheVariableNamesIt()
    {
        _environment.WithEnvironmentVariable(GradleCacheProvider.HomeVariable, CreateGradleHome() + Path.DirectorySeparatorChar);

        var provider = CreateProvider();

        Assert.Equal([provider.DefaultHome], provider.ToolRoots.Select(root => root.Path));
    }

    /// <summary>
    /// §5.6 in the moved home. The configuration moves with the caches, so it is what the run has to
    /// prove survived there.
    /// </summary>
    [Fact]
    public async Task ExecutingInAMovedHomeLeavesItsConfigStanding()
    {
        var moved = MoveGradleHome();
        CreateAt(moved, "caches", 4096);
        var unknown = CreateAt(moved, "jdks", 4096);
        var properties = Path.Combine(moved, "gradle.properties");
        File.WriteAllText(properties, "signing.keyId=DEADBEEF");

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(properties, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(moved, StringComparison.OrdinalIgnoreCase));

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.False(Directory.Exists(Path.Combine(moved, "caches")));
        Assert.True(File.Exists(properties));
        Assert.True(Directory.Exists(unknown));
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// Gradle resolves a relative value against the build's working directory, which Deguffer is not,
    /// and the default home is not what the user asked for either. The default is still declared,
    /// because what it holds is still Gradle's configuration.
    /// </summary>
    [Fact]
    public async Task OffersNothingWhenTheVariableIsRelative()
    {
        var stale = CreateAt(CreateGradleHome(), "caches", 4096);
        _environment.WithEnvironmentVariable(GradleCacheProvider.HomeVariable, @"..\gradle-home");

        var provider = CreateProvider();

        Assert.Null(provider.ResolveHome());
        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));
        Assert.Equal([provider.DefaultHome], provider.ToolRoots.Select(root => root.Path));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.DoesNotContain(stale, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(plan.Notes, n => n.Message.Contains("not a full path", StringComparison.Ordinal));
    }

    /// <summary>
    /// <c>caches</c> and <c>wrapper</c> are names anything may use, so a drive root is never read as
    /// Gradle's home. Explore's side of the same decision is in <c>ExploreActionPolicyTests</c>.
    /// </summary>
    [Fact]
    public async Task WillNotTreatADriveRootAsGradlesHome()
    {
        _environment.WithEnvironmentVariable(GradleCacheProvider.HomeVariable, @"Q:\");

        var provider = CreateProvider();

        Assert.Null(provider.ResolveHome());
        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.Contains(plan.Notes, n => n.Message.Contains("root of a drive", StringComparison.Ordinal));
    }

    /// <summary>
    /// The variable naming one of the account's own folders would offer the user's own folder called
    /// <c>caches</c>, so the folder is declined whole and nothing in it is planned.
    /// </summary>
    [Fact]
    public async Task WillNotTreatTheAccountsDocumentsAsGradlesHome()
    {
        var documents = _environment.Documents!;
        var theirs = CreateAt(documents, "caches", 4096);
        _environment.WithEnvironmentVariable(GradleCacheProvider.HomeVariable, documents);

        var provider = CreateProvider();

        Assert.Null(provider.ResolveHome());
        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.DoesNotContain(theirs, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(plan.Notes, n => n.Message.Contains("will not treat that as Gradle's folder", StringComparison.Ordinal));
    }

    /// <summary>Create <paramref name="child"/> under the root holding one file of the given size.</summary>
    private static string CreateAt(string root, string child, int bytes)
    {
        var directory = Path.Combine(root, child);
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "payload.bin"), new byte[bytes]);
        return directory;
    }

    private static bool IsAtOrUnder(string candidate, string ancestor) =>
        candidate.Equals(ancestor, StringComparison.OrdinalIgnoreCase) ||
        candidate.StartsWith(ancestor + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
