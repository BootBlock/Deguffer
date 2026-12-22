using Deguffer.Core.Configuration;
using Deguffer.Core.Execution;
using Deguffer.Core.Exploring.Acting;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The first provider with no fixed location, so the questions here are different from every other
/// provider's: what is inside an approved root, what identity a candidate can prove, and what
/// happens when the fast route to finding them is unavailable.
/// </summary>
public sealed class DotNetObjProviderTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly SourceRootStore _roots;

    public DotNetObjProviderTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path);
        _roots = new SourceRootStore(_environment);
    }

    public void Dispose() => _temp.Dispose();

    /// <summary>
    /// Git, where the environment says it is once a test has installed it: the fake answers no other
    /// program, so the tracked-file check is held to the git the environment found.
    /// </summary>
    private string Git => _environment.FindExecutable("git")!;

    private string ApproveRoot(string name = "src")
    {
        var root = _temp.CreateDirectory(name);
        _roots.Save([new SourceRoot(root)]);
        return root;
    }

    /// <summary>
    /// An approved root inside the profile, for the tests that ask Explore. The scratch tree's
    /// default sits beside the profile, where the region table refuses everything as another
    /// account's, so a refusal asserted there holds with no declaration at all.
    /// </summary>
    private string ApproveRootInProfile()
    {
        var root = Path.Combine(_environment.UserProfile, "source");
        Directory.CreateDirectory(root);
        _roots.Save([new SourceRoot(root)]);
        return root;
    }

    private Task<ExploreActionPolicy> ExplorePolicy(ICleanupProvider provider) =>
        ExploreActionPolicy.ForAsync(new FakeSystemDirectories(_temp.Path), _environment, new FakeVolumeInventory(), [provider]);

    private DotNetObjProvider CreateProvider(
        IDirectoryScanner? scanner = null,
        FakeProcessRunner? runner = null,
        ILiveTreeInspector? liveTrees = null,
        IVolumeInventory? volumes = null)
    {
        scanner ??= new FakeDirectoryScanner();
        volumes ??= new FakeVolumeInventory();

        return new(
            _roots,
            OverVolumes(scanner, volumes),
            liveTrees ?? FakeLiveTreeInspector.NothingLive,
            _environment,
            runner ?? new FakeProcessRunner(),
            FakeProcessInspector.NothingRunning,
            scanner,
            volumes);
    }

    /// <summary>
    /// A discovery over volumes a test states rather than over the developer's own. An inventory
    /// reporting nothing is "nothing was measured", which is what every test here but one wants: the
    /// scratch tree is searched whatever the machine running the suite has mounted.
    /// </summary>
    private static SourceDirectoryDiscovery OverVolumes(IDirectoryScanner scanner, IVolumeInventory? volumes) =>
        new(scanner, volumes ?? new FakeVolumeInventory());

    /// <summary>
    /// The case the source-folder question exists for, and the only provider that shows it.
    ///
    /// This one is present whenever the SDK is, approved folders or not, so presence and having
    /// somewhere to look come apart here in a way they cannot for its four siblings, which are
    /// absent in the same situation. A shell reading absence alone therefore calls this row
    /// "already clear" — a claim about directories nobody ever enumerated.
    ///
    /// Deliberately not asserted against <see cref="DotNetObjProvider.IsPresentAsync"/>: that
    /// consults the real PATH, so a test pinning the pair would pass or fail on whether the machine
    /// running it has the SDK. What is asserted is the half that is knowable, and it is the half the
    /// shell reads.
    /// </summary>
    [Fact]
    public void SaysItHasNowhereToLookUntilAFolderIsApproved()
    {
        Assert.True(CreateProvider().IsAwaitingSourceFolders);

        ApproveRoot();

        Assert.False(CreateProvider().IsAwaitingSourceFolders);
    }

    /// <summary>
    /// A machine with no .NET and no approved folders has nothing to say, so the row is not shown
    /// at all rather than shown empty.
    /// </summary>
    [Fact]
    public async Task ReportsNotPresentWithoutTheSdkOrAnApprovedFolder()
    {
        Assert.False(await CreateProvider().IsPresentAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The guidance has to be reachable. A developer with the SDK installed and no folders approved
    /// is exactly who needs telling that approving one is what makes this work — and if presence
    /// were keyed on approved folders alone, the provider would be invisible to them and the
    /// sentence below could never appear in the window.
    /// </summary>
    [Fact]
    public async Task TellsAnSdkUserWithNoApprovedFolderHowToConfigureIt()
    {
        _environment.WithExecutable("dotnet");
        var provider = CreateProvider();

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.Contains(plan.Notes, n => n.Message.Contains("Settings", StringComparison.Ordinal));
    }

    /// <summary>
    /// Approved folders keep the provider present on their own: uninstalling the SDK should not
    /// silently orphan folders the user deliberately chose.
    /// </summary>
    [Fact]
    public async Task StaysPresentOnApprovedFoldersAloneWithoutTheSdk()
    {
        ApproveRoot();

        Assert.True(await CreateProvider().IsPresentAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PlansARecognisedProjectWithItsMeasuredSize()
    {
        var root = ApproveRoot();
        var obj = ProjectFixture.CreateProject(Path.Combine(root, "Example"), "Example");

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([obj], plan.TargetedPaths);
        Assert.True(plan.EstimatedBytes > 0);
        Assert.Equal(SafetyTier.RegenerableCache, plan.Tier);
        Assert.Contains(plan.Steps.OfType<DeleteDirectoryStep>(), s =>
            s.What.Contains("Example.csproj", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ListsTheProjectByNameUnderTheApprovedFolderItWasFoundIn()
    {
        var root = ApproveRoot();
        var obj = ProjectFixture.CreateProject(Path.Combine(root, "Example"), "Example");

        var step = Assert.Single((await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken)).Steps.OfType<DeleteStep>());

        Assert.Equal(obj, step.Path);
        Assert.Equal(root, step.Group);
        Assert.Equal([new ItemFacet("Project", "Example.csproj")], step.Facets);
    }

    /// <summary>
    /// §7.4 keeps no duplicate copy where the next clean could remove it, so every <c>obj</c> the plan
    /// removes is in a place the provider names. Two folders down, because the search finds one at any
    /// depth.
    /// </summary>
    [Fact]
    public async Task CleanedPlacesCoverEveryObjThePlanRemoves()
    {
        var root = ApproveRoot();
        ProjectFixture.CreateProject(Path.Combine(root, "team", "Example"), "Example");

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider()));
    }

    /// <summary>
    /// The consent model. The index knows every directory on the volume, and a cheap answer must
    /// not become permission — an <c>obj</c> outside every approved root is never offered, however
    /// plainly it is intermediate output.
    /// </summary>
    [Fact]
    public async Task NeverOffersAnObjFoundOutsideEveryApprovedRoot()
    {
        var root = ApproveRoot();
        var inside = ProjectFixture.CreateProject(Path.Combine(root, "Example"), "Example");
        var outside = ProjectFixture.CreateProject(
            _temp.CreateDirectory("elsewhere", "Unapproved"), "Unapproved");

        // The index offers both; narrowing to the approved root is what excludes the second.
        var plan = await CreateProvider(new FakeDirectoryScanner([inside, outside])).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([inside], plan.TargetedPaths);
        Assert.DoesNotContain(outside, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
        Assert.True(LongPath.DirectoryExists(outside));
    }

    /// <summary>
    /// §5.5's fallback must be observable. With no index, discovery still finds the project by
    /// walking the approved root — and the plan says that is what happened, so the user is told
    /// elevating would make it quick rather than left with an unexplained pause.
    /// </summary>
    [Fact]
    public async Task FindsCandidatesByWalkingWhenTheIndexIsUnavailableAndSaysSo()
    {
        var root = ApproveRoot();
        var obj = ProjectFixture.CreateProject(Path.Combine(root, "nested", "Example"), "Example");

        var scanner = new FakeDirectoryScanner(indexed: null);
        var plan = await CreateProvider(scanner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(1, scanner.FindCalls);
        Assert.Equal([obj], plan.TargetedPaths);
        Assert.Contains(plan.Notes, n => n.Message.Contains("administrator", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UsesTheIndexWithoutWalkingWhenItIsAvailable()
    {
        var root = ApproveRoot();
        var obj = ProjectFixture.CreateProject(Path.Combine(root, "Example"), "Example");

        var plan = await CreateProvider(new FakeDirectoryScanner([obj])).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([obj], plan.TargetedPaths);
        Assert.DoesNotContain(plan.Notes, n => n.Message.Contains("administrator", StringComparison.Ordinal));
    }

    /// <summary>
    /// §5.2's dangerous direction, end to end: the art-asset directory is inside an approved root
    /// and named <c>obj</c>, and the provider must decline it rather than treat an unknown thing as
    /// safe. It is also carried as a protected path, so execution verifies it survived.
    /// </summary>
    [Fact]
    public async Task LeavesArtAssetsAloneAndProtectsThem()
    {
        var root = ApproveRoot();
        ProjectFixture.CreateProject(Path.Combine(root, "Example"), "Example");
        var art = ProjectFixture.CreateArtAssets(Path.Combine(root, "game", "addons", "Assets"));

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(art, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(art, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.Notes, n => n.Message.Contains("could not be confirmed", StringComparison.Ordinal));
    }

    /// <summary>
    /// The declined count is a sentence the user reads, and it is the only place they are told
    /// something was passed over. Driving the real window turned up "Left 1 directory … because
    /// they could not be confirmed", so both forms are pinned rather than only the plural the
    /// developer happens to see on their own machine.
    /// </summary>
    [Theory]
    [InlineData(1, "Left 1 directory named 'obj' alone because it could not be confirmed")]
    [InlineData(3, "Left 3 directories named 'obj' alone because they could not be confirmed")]
    public async Task CountsTheDirectoriesItDeclinedWithAgreeingGrammar(int count, string expected)
    {
        var root = ApproveRoot();
        ProjectFixture.CreateProject(Path.Combine(root, "Example"), "Example");

        for (var i = 0; i < count; i++)
        {
            ProjectFixture.CreateArtAssets(Path.Combine(root, "game", $"pack{i}"));
        }

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.Notes, n => n.Message.StartsWith(expected, StringComparison.Ordinal));
    }

    /// <summary>
    /// §5.6. The three ways an over-broad rule could reach past the directory it recognised, each
    /// asserted as a protected path rather than merely happening to survive.
    /// </summary>
    [Fact]
    public async Task ProtectsTheProjectDirectoryTheProjectFileAndBin()
    {
        var root = ApproveRoot();
        var directory = Path.Combine(root, "Example");
        ProjectFixture.CreateProject(directory, "Example");
        Directory.CreateDirectory(Path.Combine(directory, "bin"));

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(directory, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.ProtectedPaths, p =>
            p.Path.Equals(Path.Combine(directory, "Example.csproj"), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.ProtectedPaths, p =>
            p.Path.Equals(Path.Combine(directory, "bin"), StringComparison.OrdinalIgnoreCase));

        Assert.Empty(plan.ProtectedPaths.Select(p => p.Path)
            .Intersect(plan.TargetedPaths, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The §5.6 negative after a real execution: the output goes, and everything around it is still
    /// standing — including the art assets, which is the failure this whole rule exists to prevent.
    /// </summary>
    [Fact]
    public async Task ExecutingRemovesTheOutputAndLeavesTheProjectAndArtAssetsStanding()
    {
        var root = ApproveRoot();
        var directory = Path.Combine(root, "Example");
        var obj = ProjectFixture.CreateProject(directory, "Example");
        var bin = Path.Combine(directory, "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllBytes(Path.Combine(bin, "native.dll"), new byte[2048]);

        var art = ProjectFixture.CreateArtAssets(Path.Combine(root, "game", "Assets"));

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.False(Directory.Exists(obj));

        Assert.True(Directory.Exists(directory));
        Assert.True(File.Exists(Path.Combine(directory, "Example.csproj")));
        Assert.True(File.Exists(Path.Combine(bin, "native.dll")));
        Assert.True(Directory.Exists(art));
        Assert.True(File.Exists(Path.Combine(art, "barrel.obj")));
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// §5.2 and §5.6 with many candidates recognised at once, as a large source root has them. Each
    /// way a directory is declined sits beside a recognised one, several times over: a tree copied for
    /// backup whose manifest names the original, imports named after another project, a link at the
    /// candidate, a link at its project, and art assets. Only the recognised go, every other one is
    /// protected and survives the run, and the count the user reads is the whole of them.
    ///
    /// <para>Every candidate comes from the index, so each reaches recognition, link or not.</para>
    /// </summary>
    [Fact]
    public async Task ManyCandidatesRecognisedAtOnceLeaveEveryDeclinedOneStanding()
    {
        const int Each = 6;

        var root = ApproveRoot();
        var recognised = new List<string>();
        var declined = new List<string>();

        for (var i = 0; i < Each; i++)
        {
            var original = Path.Combine(root, $"App{i}");
            recognised.Add(ProjectFixture.CreateProject(original, $"App{i}"));

            declined.Add(ProjectFixture.CreateProject(
                Path.Combine(root, "backup", $"App{i}"), $"App{i}",
                manifestProjectPath: Path.Combine(original, $"App{i}.csproj"),
                writeProjectFile: false));

            declined.Add(ProjectFixture.CreateProject(Path.Combine(root, $"Stem{i}"), $"Stem{i}", importStem: "Other.csproj"));

            // Output that would be recognised for the project holding the link, were it not a link.
            var linking = Path.Combine(root, $"Linking{i}");
            var outside = ProjectFixture.CreateProject(
                _temp.CreateDirectory($"outside{i}"), $"Linking{i}",
                manifestProjectPath: Path.Combine(linking, $"Linking{i}.csproj"));
            Directory.CreateDirectory(linking);
            File.Copy(Path.Combine(Path.GetDirectoryName(outside)!, $"Linking{i}.csproj"), Path.Combine(linking, $"Linking{i}.csproj"));
            Junction.ToDirectory(Path.Combine(linking, "obj"), outside);
            declined.Add(Path.Combine(linking, "obj"));

            // A project reached through a link, whose manifest names it by the linked path.
            var linked = Path.Combine(root, $"Linked{i}");
            ProjectFixture.CreateProject(
                _temp.CreateDirectory($"real{i}"), $"Linked{i}",
                manifestProjectPath: Path.Combine(linked, $"Linked{i}.csproj"));
            Junction.ToDirectory(linked, Path.Combine(_temp.Path, $"real{i}"));
            declined.Add(Path.Combine(linked, "obj"));

            declined.Add(ProjectFixture.CreateArtAssets(Path.Combine(root, "game", $"pack{i}")));
        }

        var provider = CreateProvider(new FakeDirectoryScanner([.. recognised, .. declined]));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(
            recognised.Order(StringComparer.OrdinalIgnoreCase),
            plan.TargetedPaths.Order(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);

        foreach (var path in declined)
        {
            Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        }

        Assert.Contains(plan.Notes, n => n.Message.StartsWith(
            $"Left {declined.Count} directories named 'obj' alone because they could not be confirmed",
            StringComparison.Ordinal));

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
        Assert.All(recognised, obj => Assert.False(Directory.Exists(obj)));
        Assert.All(declined, obj => Assert.True(Directory.Exists(obj), $"{obj} was removed."));
        Assert.All(declined, obj => Assert.NotEmpty(Directory.EnumerateFileSystemEntries(obj)));
    }

    /// <summary>
    /// An old-style project's <c>obj</c> is offered under its project's name, as an SDK-style one is,
    /// and its §5.6 negative holds after a real run: the project file, <c>packages.config</c>, the
    /// source, <c>bin</c> and an unrecognised <c>obj</c> beside it are all still standing.
    /// </summary>
    [Fact]
    public async Task OffersAnOldStyleProjectsObjAndLeavesEverythingAroundItStanding()
    {
        var root = ApproveRoot();
        var directory = Path.Combine(root, "Example");
        var obj = ProjectFixture.CreateLegacyProject(
            directory, "Example", built: ["Debug", Path.Combine("x86", "Release")], designTime: ["Release"]);
        var bin = Path.Combine(directory, "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllBytes(Path.Combine(bin, "native.dll"), new byte[2048]);

        var art = ProjectFixture.CreateArtAssets(Path.Combine(root, "Models"));

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(plan.Steps.OfType<DeleteStep>());
        Assert.Equal(obj, step.Path);
        Assert.Equal([new ItemFacet("Project", "Example.vbproj")], step.Facets);

        foreach (var survivor in new[] { "Example.vbproj", "packages.config" })
        {
            Assert.Contains(plan.ProtectedPaths, p =>
                p.Path.Equals(Path.Combine(directory, survivor), StringComparison.OrdinalIgnoreCase));
        }

        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(art, StringComparison.OrdinalIgnoreCase));

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.False(LongPath.DirectoryExists(obj));

        foreach (var file in new[] { "Example.vbproj", "packages.config", "Module1.vb", Path.Combine("bin", "native.dll") })
        {
            Assert.True(LongPath.FileExists(Path.Combine(directory, file)), file);
        }

        Assert.True(LongPath.FileExists(Path.Combine(art, "barrel.obj")));
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// The second opinions apply to an old-style <c>obj</c> unchanged: git holding a tracked file in
    /// it overrules recognition, and so does a program using the project.
    /// </summary>
    [Fact]
    public async Task HoldsBackAnOldStyleObjGitTracksOrSomethingIsUsing()
    {
        var root = ApproveRoot();
        var repository = Path.Combine(root, "repo");
        Directory.CreateDirectory(Path.Combine(repository, ".git"));

        var tracked = ProjectFixture.CreateLegacyProject(Path.Combine(repository, "Tracked"), "Tracked");
        var busy = ProjectFixture.CreateLegacyProject(Path.Combine(root, "Busy"), "Busy");
        var idle = ProjectFixture.CreateLegacyProject(Path.Combine(root, "Idle"), "Idle");

        _environment.WithExecutable("git");
        var runner = new FakeProcessRunner().ReadingTheRepositoryAsked(Git).Responding(Git, "ls-files", "Tracked/obj/Debug/committed.resources\0");

        var provider = CreateProvider(runner: runner, liveTrees: new FakeLiveTreeInspector(busy));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([idle], plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(tracked, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(busy, StringComparison.OrdinalIgnoreCase));

        Assert.True((await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken)).Succeeded);
        Assert.True(LongPath.DirectoryExists(tracked));
        Assert.True(LongPath.DirectoryExists(busy));
        Assert.False(LongPath.DirectoryExists(idle));
    }

    /// <summary>
    /// §5.6 when the developer runs a Clean of their own while the preview sits on screen. MSBuild's
    /// Clean deletes the output files it built and leaves <c>bin\Debug\&lt;framework&gt;</c> standing,
    /// so <c>bin</c> ends the run holding only empty folders. Deguffer never touched it, so the run is
    /// not reported as having emptied it.
    /// </summary>
    [Fact]
    public async Task AnOutsideCleanBetweenPreviewAndCleanIsNotReportedAsEmptyingBin()
    {
        var root = ApproveRoot();
        var directory = Path.Combine(root, "Example");
        var obj = ProjectFixture.CreateProject(directory, "Example");
        var bin = Path.Combine(directory, "bin");
        var output = Directory.CreateDirectory(Path.Combine(bin, "Debug", "net10.0")).FullName;
        File.WriteAllBytes(Path.Combine(output, "Example.dll"), new byte[2048]);

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.ProtectedPaths, p =>
            p.Path.Equals(bin, StringComparison.OrdinalIgnoreCase) && p.HeldContentBefore);

        // The Clean: the output file goes, and the folders that held it stay.
        File.Delete(Path.Combine(output, "Example.dll"));

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.False(Directory.Exists(obj));
        Assert.True(Directory.Exists(output));
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// §7's cross-check. A tracked file inside an <c>obj</c> means it is committed content whatever
    /// the manifest beside it claims, so recognition is overruled and the directory is protected.
    /// </summary>
    [Fact]
    public async Task LeavesARecognisedObjAloneWhenGitReportsItHoldsTrackedFiles()
    {
        var root = ApproveRoot();
        var repository = Path.Combine(root, "repo");
        Directory.CreateDirectory(Path.Combine(repository, ".git"));

        var obj = ProjectFixture.CreateProject(Path.Combine(repository, "Example"), "Example");

        _environment.WithExecutable("git");
        var runner = new FakeProcessRunner().ReadingTheRepositoryAsked(Git).Responding(Git, "ls-files", "Example/obj/committed.props\0");

        var plan = await CreateProvider(runner: runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(obj, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.Notes, n =>
            n.Severity == PlanNoteSeverity.Warning && n.Message.Contains("tracked in git", StringComparison.Ordinal));

        // Being tracked is its own sentence, and the only one. Recognition confirmed the directory,
        // so it must not be counted among the ones recognition could not confirm.
        Assert.DoesNotContain(plan.Notes, n =>
            n.Message.Contains("could not be confirmed", StringComparison.Ordinal));
    }

    /// <summary>
    /// The cross-check costs one listing per repository, not per directory, beside the one question of
    /// which repository git reads. A per-directory check would cost more than the walk it guards.
    /// </summary>
    [Fact]
    public async Task AsksGitOncePerRepositoryRatherThanOncePerDirectory()
    {
        var root = ApproveRoot();
        var repository = Path.Combine(root, "repo");
        Directory.CreateDirectory(Path.Combine(repository, ".git"));

        foreach (var name in new[] { "One", "Two", "Three" })
        {
            ProjectFixture.CreateProject(Path.Combine(repository, name), name);
        }

        _environment.WithExecutable("git");
        var runner = new FakeProcessRunner().ReadingTheRepositoryAsked(Git).Responding(Git, "ls-files", string.Empty);

        var plan = await CreateProvider(runner: runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(3, plan.TargetedPaths.Count);
        Assert.Equal(2, runner.Invocations.Count);
        Assert.Single(runner.Invocations, i => i.Arguments.Contains("ls-files", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Notes, n => n.Message.Contains("Git could not be found", StringComparison.Ordinal));
    }

    /// <summary>
    /// §7's second opinion has to fail closed. Git is installed, is asked, and errors — a broken
    /// index, a partial clone, a command line it could not be launched with. Nothing was learned
    /// about the directory, and "nothing learned" must not read as "safe to delete": it is declined
    /// and protected, exactly as an unrecognised one is.
    /// </summary>
    [Fact]
    public async Task DeclinesARecognisedObjWhenGitIsAskedAndCannotAnswer()
    {
        var root = ApproveRoot();
        var repository = Path.Combine(root, "repo");
        Directory.CreateDirectory(Path.Combine(repository, ".git"));

        var obj = ProjectFixture.CreateProject(Path.Combine(repository, "Example"), "Example");

        _environment.WithExecutable("git");
        var runner = new FakeProcessRunner().ReadingTheRepositoryAsked(Git).Responding(Git, "ls-files", string.Empty, exitCode: 128);

        var plan = await CreateProvider(runner: runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(obj, StringComparison.OrdinalIgnoreCase));
        Assert.True(LongPath.DirectoryExists(obj));
        Assert.Contains(plan.Notes, n =>
            n.Severity == PlanNoteSeverity.Warning
            && n.Message.Contains("could not be checked against git", StringComparison.Ordinal));

        // Recognition did confirm this directory — git is the reason it was left alone. Counting it
        // among the unconfirmed as well reports one directory as two, under a reason that is wrong
        // for it.
        Assert.DoesNotContain(plan.Notes, n =>
            n.Message.Contains("could not be confirmed", StringComparison.Ordinal));
    }

    /// <summary>
    /// The regression guard for the rule above over-reaching. Git absent is a deliberately different
    /// case from git failing: there is no second opinion to be had, the recognition rule governs
    /// alone, and that is the same protection every other provider relies on. A recognised project
    /// still plans, and the plan says the check did not run, so it does not read the same as one
    /// where git was asked and found nothing tracked.
    /// </summary>
    [Fact]
    public async Task StillPlansARecognisedObjWhenGitIsNotInstalledAtAll()
    {
        var root = ApproveRoot();
        var repository = Path.Combine(root, "repo");
        Directory.CreateDirectory(Path.Combine(repository, ".git"));

        var obj = ProjectFixture.CreateProject(Path.Combine(repository, "Example"), "Example");

        // No WithExecutable("git") — the check has nothing to ask.
        var runner = new FakeProcessRunner();

        var provider = CreateProvider(runner: runner);
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([obj], plan.TargetedPaths);
        Assert.Empty(runner.Invocations);
        Assert.DoesNotContain(plan.Notes, n =>
            n.Message.Contains("could not be checked against git", StringComparison.Ordinal));
        Assert.Contains(plan.Notes, n =>
            n.Severity == PlanNoteSeverity.Information
            && n.Message.StartsWith("Git could not be found, so 1 directory inside a repository was not checked", StringComparison.Ordinal));

        // §5.6: the project directory and its source survive the clean the plan still offers.
        var project = Path.GetDirectoryName(obj)!;
        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Verification!.Passed, result.Verification.Summary);
        Assert.False(LongPath.DirectoryExists(obj));
        Assert.True(LongPath.FileExists(Path.Combine(project, "Example.csproj")));
    }

    /// <summary>
    /// A project outside any repository has no tracked files to check for, so git being absent took
    /// nothing from its plan and the plan does not claim it did.
    /// </summary>
    [Fact]
    public async Task SaysNothingAboutGitForAProjectOutsideAnyRepository()
    {
        var root = ApproveRoot();
        var obj = ProjectFixture.CreateProject(Path.Combine(root, "Example"), "Example");

        var plan = await CreateProvider(runner: new FakeProcessRunner()).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([obj], plan.TargetedPaths);
        Assert.DoesNotContain(plan.Notes, n => n.Message.Contains("Git", StringComparison.Ordinal));
    }

    /// <summary>
    /// §7's age column: one row per project, so a project untouched for a year is distinguishable
    /// from this morning's.
    ///
    /// The output is aged a year and the directory holding it with it, then one file is rewritten a
    /// month ago — which is a rebuild that changed a file without changing the set of files, and
    /// which moves nothing but that file's own timestamp. The step must report the rebuild. See
    /// <see cref="DirectoryAgeTests"/> for the rule's other half, which this fixture's aged
    /// directory would otherwise hide.
    /// </summary>
    [Fact]
    public async Task DatesEachProjectByItsMostRecentBuildOutput()
    {
        var root = ApproveRoot();
        var obj = ProjectFixture.CreateProject(Path.Combine(root, "Example"), "Example");

        var stale = DateTime.UtcNow.AddDays(-400);
        foreach (var entry in new DirectoryInfo(obj).EnumerateFileSystemInfos())
        {
            EntryTime.Set(entry.FullName, stale);
        }

        EntryTime.Set(obj, stale);

        var rebuilt = DateTime.UtcNow.AddDays(-30);
        EntryTime.Set(Path.Combine(obj, "project.assets.json"), rebuilt);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);
        var step = Assert.Single(plan.Steps.OfType<DeleteDirectoryStep>());

        Assert.NotNull(step.LastWritten);
        Assert.Equal(rebuilt, step.LastWritten!.Value, TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// Intermediate output nests deeply by construction — <c>obj/Debug/&lt;tfm&gt;/</c> under an
    /// already-deep source tree — so this is an ordinary case rather than an edge one: the payload
    /// past the limit is measured, the <c>obj</c> directory goes, the project file stays, and the
    /// §5.6 verification passes.
    ///
    /// The depth buys reach, not proof of the prefix. The runtime applies one at 260 characters, as
    /// <see cref="LongPathTests.TheRuntimeStillReachesPastMaxPathWithoutOurPrefix"/> records, so
    /// §6.3 lives in the form assertions on the removal seams instead.
    /// </summary>
    [Fact]
    public async Task MeasuresAndRemovesOutputNestedPastMaxPath()
    {
        var root = ApproveRoot();

        var deep = root;
        while (deep.Length < 250)
        {
            deep = Path.Combine(deep, new string('d', 40));
        }

        var directory = Path.Combine(deep, "Example");
        var obj = ProjectFixture.CreateProject(directory, "Example", payloadBytes: 8192);

        // The payload is what has to be reached to be measured and removed, so it is the path that
        // has to be past the limit.
        var payload = Path.Combine(obj, "Debug", "net10.0", "Example.dll");
        Assert.True(payload.Length > 260, $"Path was only {payload.Length} characters.");

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([obj], plan.TargetedPaths);
        Assert.True(plan.EstimatedBytes >= 8192, $"Deep content was not measured: {plan.EstimatedBytes} bytes.");

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.False(LongPath.DirectoryExists(obj));
        Assert.True(LongPath.FileExists(Path.Combine(directory, "Example.csproj")));
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// §5.6 under per-item selection: deselecting one project must protect it, because after
    /// narrowing the kept and the dropped are directories of identical shape in the same tree.
    /// </summary>
    [Fact]
    public async Task NarrowingToOneProjectSparesTheOtherOnDisk()
    {
        var root = ApproveRoot();
        var chosen = ProjectFixture.CreateProject(Path.Combine(root, "Chosen"), "Chosen");
        var deselected = ProjectFixture.CreateProject(Path.Combine(root, "Deselected"), "Deselected");

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        var keep = plan.Steps.OfType<DeleteDirectoryStep>()
            .Where(s => s.Path.Equals(chosen, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var result = await provider.ExecuteAsync(await plan.NarrowedToAsync(keep), ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.False(Directory.Exists(chosen));
        Assert.True(Directory.Exists(deselected));
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// A root the user approved that is not currently attached finds nothing, rather than failing
    /// the pass or dropping the approval.
    /// </summary>
    [Fact]
    public async Task TreatsAMissingApprovedRootAsFindingNothing()
    {
        var root = ApproveRoot();
        ProjectFixture.CreateProject(Path.Combine(root, "Example"), "Example");
        _roots.Save([new SourceRoot(root), new SourceRoot(Path.Combine(_temp.Path, "not-attached"))]);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Single(plan.TargetedPaths);
    }

    [Fact]
    public async Task RereadsApprovedRootsAfterInvalidationSoASettingsChangeTakesEffect()
    {
        var provider = CreateProvider();
        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var root = ApproveRoot();
        ProjectFixture.CreateProject(Path.Combine(root, "Example"), "Example");

        provider.InvalidateCaches();

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));
        Assert.Single((await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).TargetedPaths);
    }

    /// <summary>
    /// §5.3, and this provider's version of it changed: the list of process names it used to warn
    /// about is gone, replaced by a per-directory veto. That was a change to what gets deleted, so it
    /// needs its own test rather than inheriting the one the newer providers have — the partitioning
    /// here is this class's own, not the shared helper's.
    ///
    /// Removing intermediate output under a live build breaks that build in flight, which is why the
    /// answer is a refusal rather than a warning beside a step that still runs.
    /// </summary>
    [Fact]
    public async Task AnObjDirectorySomethingIsUsingIsNotATargetAndSurvivesTheRun()
    {
        var root = ApproveRoot();
        var busy = ProjectFixture.CreateProject(Path.Combine(root, "Building"), "Building");
        var idle = ProjectFixture.CreateProject(Path.Combine(root, "Dormant"), "Dormant");

        var provider = CreateProvider(liveTrees: new FakeLiveTreeInspector(busy));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([idle], plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == busy);
        Assert.Contains(plan.Notes, n => n.Message.Contains("Close what is using", StringComparison.Ordinal));

        // §5.6's negative on the case that matters: the two are the same shape, in the same tree,
        // separated only by whether something is using them.
        Assert.True((await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken)).Succeeded);
        Assert.False(LongPath.DirectoryExists(idle));
        Assert.True(LongPath.DirectoryExists(busy));
        Assert.True((await provider.VerifyAsync(plan, ct: TestContext.Current.CancellationToken)).Passed);
    }

    /// <summary>
    /// "Could not tell" is not permission (§3 puts what cannot be proved idle in Tier 4). Where the
    /// check could not run, no <c>obj</c> is offered, each is asserted to survive, and the user is
    /// told why the row is short, for the same reason §5.5 makes the measurement fallback observable.
    /// </summary>
    [Fact]
    public async Task OffersNothingWhenItCouldNotCheckWhetherAProjectIsInUse()
    {
        var root = ApproveRoot();
        var obj = ProjectFixture.CreateProject(Path.Combine(root, "Example"), "Example");

        var plan = await CreateProvider(liveTrees: FakeLiveTreeInspector.CannotTell).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == obj && p.Reason == LiveTreeVeto.UncheckedReason);
        Assert.Contains(plan.Notes, n =>
            n.Severity == PlanNoteSeverity.Warning
            && n.Message.Contains("could not check whether anything is using one of these", StringComparison.Ordinal));
    }

    /// <summary>
    /// The question that could not be asked holds back its own project and no other. A lock file the
    /// Restart Manager refuses in one project says nothing about the next one, and a veto that read
    /// it as the whole answer failing would empty the row for one long path.
    /// </summary>
    [Fact]
    public async Task AProjectThatCouldNotBeCheckedSurvivesTheRunAndTheOthersAreCleaned()
    {
        var root = ApproveRoot();
        var unsure = ProjectFixture.CreateProject(Path.Combine(root, "Unsure"), "Unsure");
        var idle = ProjectFixture.CreateProject(Path.Combine(root, "Dormant"), "Dormant");

        var provider = CreateProvider(liveTrees: new FakeLiveTreeInspector().WithUnanswered(unsure));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([idle], plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == unsure && p.Reason == LiveTreeVeto.UncheckedReason);

        // §5.6's negative: the two are the same shape, in the same tree, separated only by whether
        // the question about them could be asked.
        Assert.True((await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken)).Succeeded);
        Assert.False(LongPath.DirectoryExists(idle));
        Assert.True(LongPath.DirectoryExists(unsure));
        Assert.True((await provider.VerifyAsync(plan, ct: TestContext.Current.CancellationToken)).Passed);
    }

    /// <summary>
    /// The reach reduction that came with sharing one discovery pass across every source-tree
    /// provider, pinned so it stays deliberate.
    ///
    /// The pass stops at any name it is looking for, because everything below a candidate belongs to
    /// that candidate — and the names now include <c>target</c>, <c>node_modules</c> and the virtual
    /// environments. So an <c>obj</c> below a directory merely <em>called</em> one of those is no
    /// longer offered, whether or not that directory turns out to be a recognised candidate. It errs
    /// toward finding less, which is the safe direction, and it is what keeps the walk and the volume
    /// index answering identically.
    /// </summary>
    [Fact]
    public async Task DoesNotReachAnObjBelowADirectoryNamedLikeAnotherProvidersCandidate()
    {
        var root = ApproveRoot();
        var reachable = ProjectFixture.CreateProject(Path.Combine(root, "Example"), "Example");
        var below = ProjectFixture.CreateProject(Path.Combine(root, "target", "Tooling"), "Tooling");

        var provider = new DotNetObjProvider(
            _roots,
            Discovery(["obj", "target"]),
            FakeLiveTreeInspector.NothingLive,
            _environment,
            new FakeProcessRunner(),
            FakeProcessInspector.NothingRunning,
            new FakeDirectoryScanner());

        Assert.Equal([reachable], (await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).TargetedPaths);
        Assert.True(LongPath.DirectoryExists(below));
    }

    // ---- An open solution above its projects -----------------------------------------------------

    /// <summary>
    /// Visual Studio open on a solution kept above its projects, the common layout. It works in the
    /// solution's folder, which is above <c>ProjectA</c>, so only the solution naming the project
    /// ties the two. <c>ProjectB</c> is below the same folder and not in the solution, so it is still
    /// offered, and §5.6 proves the held-back <c>obj</c> survived the run beside it.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnObjOfAProjectAnOpenSolutionNamesIsNotATargetAndSurvivesTheRun(bool xml)
    {
        var root = ApproveRoot();
        var solution = Path.Combine(root, "Solution");
        var named = ProjectFixture.CreateProject(Path.Combine(solution, "ProjectA"), "ProjectA");
        var unnamed = ProjectFixture.CreateProject(Path.Combine(solution, "ProjectB"), "ProjectB");
        ProjectFixture.CreateSolution(solution, "Solution", xml, Path.Combine(solution, "ProjectA", "ProjectA.csproj"));

        var provider = CreateProvider(
            liveTrees: new FakeLiveTreeInspector().WithProgram("devenv", workingDirectory: solution));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([unnamed], plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == named);
        Assert.Contains(plan.Notes, n => n.Message.Contains("devenv is working in Solution", StringComparison.Ordinal));

        Assert.True((await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken)).Succeeded);
        Assert.True(LongPath.DirectoryExists(named));
        Assert.False(LongPath.DirectoryExists(unnamed));
        Assert.True((await provider.VerifyAsync(plan, ct: TestContext.Current.CancellationToken)).Passed);
    }

    /// <summary>
    /// A shell working in one project, listed last in a table of a hundred programs, holds that
    /// project's <c>obj</c> back through the real inspector, which compares every project with programs
    /// it followed once for the whole row. The other projects' are removed, and §5.6 proves the held
    /// one survived the run.
    /// </summary>
    [Fact]
    public async Task AnObjOfAProjectTheLastProgramInTheTableIsWorkingInSurvivesTheRun()
    {
        var root = ApproveRoot();
        List<string> objs =
        [
            .. Enumerable.Range(0, 5).Select(i =>
                ProjectFixture.CreateProject(Path.Combine(root, $"Project{i}"), $"Project{i}")),
        ];
        var calls = new FakeProcessTableCalls().With(FakeProcessTableCalls.Own);

        for (var id = 5000; id < 5100; id++)
        {
            calls.With(new FakeListedProcess { Id = id, Name = $"tool{id}", ImagePath = $@"C:\Program Files\Tool{id}\tool.exe" });
        }

        calls.With(new FakeListedProcess
        {
            Id = 5100,
            Name = "pwsh",
            CommandLine = "pwsh.exe",
            Memory = FakeProcessMemory.Native(Path.Combine(root, "Project4") + @"\", "pwsh.exe"),
        });

        var provider = CreateProvider(liveTrees: new LiveTreeInspector(calls, new FakeVolumeInventory()));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(objs[..4].Order(StringComparer.OrdinalIgnoreCase), plan.TargetedPaths.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Contains(plan.ProtectedPaths, p => p.Path == objs[4]);
        Assert.Contains(plan.Notes, n => n.Message.Contains("pwsh is working in Project4", StringComparison.Ordinal));

        Assert.True((await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken)).Succeeded);
        Assert.True(LongPath.DirectoryExists(objs[4]));
        Assert.All(objs[..4], obj => Assert.False(LongPath.DirectoryExists(obj)));
        Assert.True((await provider.VerifyAsync(plan, ct: TestContext.Current.CancellationToken)).Passed);
    }

    /// <summary>
    /// A folder above a project is not evidence on its own. A terminal there, with no solution beside
    /// it, is where a shell at the root of a repository sits, and it is using none of the projects
    /// below.
    /// </summary>
    [Fact]
    public async Task AProgramAboveAProjectWithNoSolutionNamingItIsNotEvidence()
    {
        var root = ApproveRoot();
        var repository = Path.Combine(root, "Repository");
        var obj = ProjectFixture.CreateProject(Path.Combine(repository, "ProjectA"), "ProjectA");

        var plan = await CreateProvider(
            liveTrees: new FakeLiveTreeInspector().WithProgram("pwsh", workingDirectory: repository)).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([obj], plan.TargetedPaths);
    }

    /// <summary>
    /// Only the folder a program is in is read for solutions, never the folders above it. A build in
    /// one project of a solution is below the solution's folder, and it is using its own project, not
    /// its sibling. The inspector's own tests pin that a workspace counts only for a program working
    /// exactly there.
    /// </summary>
    [Fact]
    public async Task AProgramInOneProjectOfASolutionDoesNotHoldBackAnother()
    {
        var root = ApproveRoot();
        var solution = Path.Combine(root, "Solution");
        var building = Path.Combine(solution, "ProjectA");
        var busy = ProjectFixture.CreateProject(building, "ProjectA");
        var idle = ProjectFixture.CreateProject(Path.Combine(solution, "ProjectB"), "ProjectB");
        ProjectFixture.CreateSolution(
            solution,
            "Solution",
            xml: false,
            Path.Combine(building, "ProjectA.csproj"),
            Path.Combine(solution, "ProjectB", "ProjectB.csproj"));

        var plan = await CreateProvider(
            liveTrees: new FakeLiveTreeInspector().WithProgram("MSBuild", workingDirectory: building)).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([idle], plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == busy);
    }

    /// <summary>
    /// A solution that could not be read may name any project below it, so a program working beside
    /// it holds all of them back. A project outside its folder is still offered.
    /// </summary>
    [Fact]
    public async Task ASolutionThatCannotBeReadHoldsBackEveryProjectBelowIt()
    {
        var root = ApproveRoot();
        var solution = Path.Combine(root, "Solution");
        var first = ProjectFixture.CreateProject(Path.Combine(solution, "ProjectA"), "ProjectA");
        var second = ProjectFixture.CreateProject(Path.Combine(solution, "Nested", "ProjectB"), "ProjectB");
        var outside = ProjectFixture.CreateProject(Path.Combine(root, "Other"), "Other");
        File.WriteAllText(Path.Combine(solution, "Solution.sln"), "not a solution");

        var provider = CreateProvider(
            liveTrees: new FakeLiveTreeInspector().WithProgram("devenv", workingDirectory: solution));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([outside], plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == first);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == second);

        Assert.True((await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken)).Succeeded);
        Assert.True(LongPath.DirectoryExists(first));
        Assert.True(LongPath.DirectoryExists(second));
        Assert.True((await provider.VerifyAsync(plan, ct: TestContext.Current.CancellationToken)).Passed);
    }

    /// <summary>
    /// Consent bounds what is read as it bounds what is searched. A solution outside every approved
    /// root is not read, so a program working beside it holds back nothing inside one.
    /// </summary>
    [Fact]
    public async Task ReadsNoSolutionOutsideEveryApprovedRoot()
    {
        var solution = _temp.CreateDirectory("Solution");
        var project = Path.Combine(solution, "ProjectA");
        var obj = ProjectFixture.CreateProject(project, "ProjectA");
        ProjectFixture.CreateSolution(solution, "Solution", xml: false, Path.Combine(project, "ProjectA.csproj"));
        _roots.Save([new SourceRoot(project)]);

        var plan = await CreateProvider(
            liveTrees: new FakeLiveTreeInspector().WithProgram("devenv", workingDirectory: solution)).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([obj], plan.TargetedPaths);
    }

    // ---- §7.1: Explore refuses what the veto holds back ----------------------------------------

    /// <summary>
    /// §7.1 over an <c>obj</c> the plan holds back because a program is working in its project — a
    /// build in flight, or an editor with the project open. The plan protects it, so Explore refuses
    /// it and the project directory holding it, while an idle project beside it stays Explore's to
    /// offer.
    /// </summary>
    [Fact]
    public async Task ExploreRefusesAnObjAProgramIsWorkingInTheProjectOf()
    {
        var root = ApproveRootInProfile();
        var project = Path.Combine(root, "Building");
        var busy = ProjectFixture.CreateProject(project, "Building");
        var properties = Directory.CreateDirectory(Path.Combine(project, "Properties")).FullName;
        var idleProject = Path.Combine(root, "Dormant");
        var idle = ProjectFixture.CreateProject(idleProject, "Dormant");

        var provider = CreateProvider(
            liveTrees: new FakeLiveTreeInspector().WithProgram("dotnet", workingDirectory: properties));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        var policy = await ExplorePolicy(provider);

        // The premise: this is the directory the plan holds back, and the other is one it offers.
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(busy, StringComparison.OrdinalIgnoreCase));
        Assert.Equal([idle], plan.TargetedPaths);

        // What stays allowed first, so a declaration reaching wider than the directory in use is
        // reported as that, rather than as a refusal worded for something else.
        Assert.True(policy.MayRemove(idle).IsAllowed);
        Assert.True(policy.MayRemove(idleProject).IsAllowed);

        var refusal = policy.MayRemove(busy);

        Assert.False(refusal.IsAllowed);
        Assert.Contains("dotnet is working in Building", refusal.Reason, StringComparison.Ordinal);
        Assert.False(policy.MayRemove(Path.Combine(busy, "Debug")).IsAllowed);
        Assert.False(policy.MayRemove(project).IsAllowed);
    }

    /// <summary>
    /// §7.1 over an <c>obj</c> the plan holds back because Visual Studio has a solution open above its
    /// project. The editor works in the solution's folder, and walking up from there never reaches the
    /// project, so this route finds it by the solution. The project the solution does not name stays
    /// Explore's to offer.
    /// </summary>
    [Fact]
    public async Task ExploreRefusesAnObjOfAProjectAnOpenSolutionNames()
    {
        var root = ApproveRootInProfile();
        var solution = Path.Combine(root, "Solution");
        var project = Path.Combine(solution, "ProjectA");
        var named = ProjectFixture.CreateProject(project, "ProjectA");
        var unnamed = ProjectFixture.CreateProject(Path.Combine(solution, "ProjectB"), "ProjectB");
        ProjectFixture.CreateSolution(solution, "Solution", xml: true, Path.Combine(project, "ProjectA.csproj"));

        var provider = CreateProvider(
            liveTrees: new FakeLiveTreeInspector().WithProgram("devenv", workingDirectory: solution));

        var policy = await ExplorePolicy(provider);

        Assert.True(policy.MayRemove(unnamed).IsAllowed);

        var refusal = policy.MayRemove(named);

        Assert.False(refusal.IsAllowed);
        Assert.Contains("devenv is working in Solution", refusal.Reason, StringComparison.Ordinal);
        Assert.False(policy.MayRemove(project).IsAllowed);
    }

    /// <summary>
    /// Visual Studio open on a solution through <c>S:</c>, a letter <c>subst</c> made for the approved
    /// root, is working in the solution's folder below the root. The plan holds back the <c>obj</c> of
    /// the project the solution names, and §5.6 proves it survived the run. The project beside it that
    /// the solution does not name is still offered.
    /// </summary>
    [Fact]
    public async Task AnObjOfAProjectASolutionOpenThroughASubstitutedLetterNamesIsNotATargetAndSurvivesTheRun()
    {
        var root = ApproveRoot();
        var solution = Path.Combine(root, "Solution");
        var named = ProjectFixture.CreateProject(Path.Combine(solution, "ProjectA"), "ProjectA");
        var unnamed = ProjectFixture.CreateProject(Path.Combine(solution, "ProjectB"), "ProjectB");
        ProjectFixture.CreateSolution(solution, "Solution", xml: false, Path.Combine(solution, "ProjectA", "ProjectA.csproj"));

        var volumes = new FakeVolumeInventory().Substituting(@"S:\", root);
        var provider = CreateProvider(
            liveTrees: new FakeLiveTreeInspector().WithVolumes(volumes).WithProgram("devenv", workingDirectory: @"S:\Solution\"),
            volumes: volumes);
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([unnamed], plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == named);
        Assert.Contains(plan.Notes, n => n.Message.Contains("devenv is working in Solution", StringComparison.Ordinal));

        Assert.True((await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken)).Succeeded);
        Assert.True(LongPath.DirectoryExists(named));
        Assert.False(LongPath.DirectoryExists(unnamed));
        Assert.True((await provider.VerifyAsync(plan, ct: TestContext.Current.CancellationToken)).Passed);
    }

    /// <summary>
    /// §7.1 through an alias. A solution open through <c>S:</c>, a letter standing for the approved
    /// root, and a build working in another project through the same letter, each make Explore refuse
    /// the <c>obj</c> the plan holds back. The project neither is using stays Explore's to offer.
    /// </summary>
    [Fact]
    public async Task ExploreRefusesAnObjAProgramIsUsingThroughASubstitutedLetter()
    {
        var root = ApproveRootInProfile();
        var solution = Path.Combine(root, "Solution");
        var named = ProjectFixture.CreateProject(Path.Combine(solution, "ProjectA"), "ProjectA");
        var building = ProjectFixture.CreateProject(Path.Combine(root, "Building"), "Building");
        var idle = ProjectFixture.CreateProject(Path.Combine(solution, "ProjectB"), "ProjectB");
        ProjectFixture.CreateSolution(solution, "Solution", xml: true, Path.Combine(solution, "ProjectA", "ProjectA.csproj"));

        var volumes = new FakeVolumeInventory().Substituting(@"S:\", root);
        var provider = CreateProvider(
            liveTrees: new FakeLiveTreeInspector()
                .WithVolumes(volumes)
                .WithProgram("devenv", workingDirectory: @"S:\Solution\")
                .WithProgram("dotnet", workingDirectory: @"S:\Building\"),
            volumes: volumes);

        var policy = await ExplorePolicy(provider);

        Assert.True(policy.MayRemove(idle).IsAllowed);

        var solutionRefusal = policy.MayRemove(named);

        Assert.False(solutionRefusal.IsAllowed);
        Assert.Contains("devenv is working in Solution", solutionRefusal.Reason, StringComparison.Ordinal);

        var buildRefusal = policy.MayRemove(building);

        Assert.False(buildRefusal.IsAllowed);
        Assert.Contains("dotnet is working in Building", buildRefusal.Reason, StringComparison.Ordinal);
    }

    /// <summary>
    /// A solution may name a project outside its own folder, and outside every approved root. The
    /// plan never finds that project, so Explore must not refuse it either: this route refuses only
    /// what the plan holds back.
    /// </summary>
    [Fact]
    public async Task ExploreDeclaresNoObjASolutionNamesOutsideEveryApprovedRoot()
    {
        var root = ApproveRootInProfile();
        var solution = Path.Combine(root, "Solution");
        var project = Path.Combine(_environment.UserProfile, "elsewhere", "Shared");
        var outside = ProjectFixture.CreateProject(project, "Shared");
        ProjectFixture.CreateSolution(solution, "Solution", xml: false, Path.Combine(project, "Shared.csproj"));

        var provider = CreateProvider(
            liveTrees: new FakeLiveTreeInspector().WithProgram("devenv", workingDirectory: solution));

        Assert.True((await ExplorePolicy(provider)).MayRemove(outside).IsAllowed);
    }

    /// <summary>
    /// Consent bounds this route as it bounds the plan: an <c>obj</c> a program is using outside
    /// every approved root was never looked at, so Explore is not told about it. The project is
    /// inside the profile, where only a declaration could refuse it.
    /// </summary>
    [Fact]
    public async Task ExploreDeclaresNoObjOutsideEveryApprovedRoot()
    {
        ApproveRootInProfile();
        var project = Path.Combine(_environment.UserProfile, "elsewhere", "Unapproved");
        var outside = ProjectFixture.CreateProject(project, "Unapproved");

        var provider = CreateProvider(
            liveTrees: new FakeLiveTreeInspector().WithProgram("dotnet", workingDirectory: project));

        Assert.True((await ExplorePolicy(provider)).MayRemove(outside).IsAllowed);
    }

    /// <summary>
    /// §5.2 on this route. The art-asset <c>obj</c> is not build output, so the plan declines it
    /// rather than holding it back as in use, and a program working beside it declares nothing.
    /// </summary>
    [Fact]
    public async Task ExploreDeclaresNothingForAnObjThatIsNotBuildOutput()
    {
        var root = ApproveRootInProfile();
        var pack = Path.Combine(root, "AssetPack");
        var art = ProjectFixture.CreateArtAssets(pack);

        var provider = CreateProvider(
            liveTrees: new FakeLiveTreeInspector().WithProgram("modeller", workingDirectory: pack));

        Assert.Empty((await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).TargetedPaths);
        Assert.True((await ExplorePolicy(provider)).MayRemove(art).IsAllowed);
    }

    /// <summary>
    /// This route stops where discovery stops. An <c>obj</c> below a directory named like another
    /// provider's candidate is one the plan never reaches (see
    /// <see cref="DoesNotReachAnObjBelowADirectoryNamedLikeAnotherProvidersCandidate"/>), so a program
    /// working in its project does not make it a path the plan protects.
    /// </summary>
    [Fact]
    public async Task ExploreDeclaresNoObjBelowWhereDiscoveryStops()
    {
        var root = ApproveRootInProfile();
        var project = Path.Combine(root, "target", "Tooling");
        var below = ProjectFixture.CreateProject(project, "Tooling");

        var provider = new DotNetObjProvider(
            _roots,
            Discovery(["obj", "target"]),
            new FakeLiveTreeInspector().WithProgram("dotnet", workingDirectory: project),
            _environment,
            new FakeProcessRunner(),
            FakeProcessInspector.NothingRunning,
            new FakeDirectoryScanner());

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(plan.ProtectedPaths, p => p.Path.Equals(below, StringComparison.OrdinalIgnoreCase));
        Assert.True((await ExplorePolicy(provider)).MayRemove(below).IsAllowed);
    }

    private static SourceDirectoryDiscovery Discovery(IReadOnlyList<string> names)
    {
        var discovery = new SourceDirectoryDiscovery(new FakeDirectoryScanner(), new FakeVolumeInventory());
        discovery.Include(names);
        return discovery;
    }
}
