using Deguffer.Core.Configuration;
using Deguffer.Core.Execution;
using Deguffer.Core.Exploring.Acting;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The providers that remove a whole build directory out of a user's own source folder.
///
/// What they have in common is where the risk is. Every other provider deletes inside a directory a
/// toolchain owns; these delete inside the developer's project, one folder away from work that
/// exists nowhere else. So the questions are always the same three: does the evidence actually prove
/// what the directory is, does the source beside it survive, and is anybody using it right now.
///
/// Everything here runs through the fakes and a scratch tree. No Unity, Unreal, Cargo, Node or Python is
/// installed for any of it, which is the point — a rule that could only be proved on a machine with
/// the toolchain would not be proving the safety rule at all.
/// </summary>
public sealed class BuildDirectoryProviderTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly SourceRootStore _roots;

    public BuildDirectoryProviderTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path);
        _roots = new SourceRootStore(_environment);
    }

    public void Dispose() => _temp.Dispose();

    // ---- recognition -------------------------------------------------------------------------

    [Fact]
    public async Task PlansAUnityLibraryWithItsMeasuredSize()
    {
        var root = ApproveRoot();
        var library = BuildDirectoryFixture.CreateUnityProject(Path.Combine(root, "Game"));

        var plan = await PlanWith(Unity);

        Assert.Equal([library], plan.TargetedPaths);
        Assert.True(plan.EstimatedBytes > 0);
        Assert.Equal(SafetyTier.RegenerableWithCost, plan.Tier);
    }

    [Fact]
    public async Task PlansACargoTargetWithItsMeasuredSize()
    {
        var root = ApproveRoot();
        var target = BuildDirectoryFixture.CreateCargoProject(Path.Combine(root, "crate"));

        var plan = await PlanWith(Cargo);

        Assert.Equal([Path.Combine(target, "debug")], plan.TargetedPaths);
        Assert.True(plan.EstimatedBytes > 0);
        Assert.Equal(SafetyTier.RegenerableWithCost, plan.Tier);
    }

    [Fact]
    public async Task PlansANodeModulesWithItsMeasuredSize()
    {
        var root = ApproveRoot();
        var modules = BuildDirectoryFixture.CreateNodeProject(Path.Combine(root, "app"));

        Assert.Equal([modules], (await PlanWith(Node)).TargetedPaths);
    }

    /// <summary>
    /// A project is listed under the approved folder it was found in and named in a column of its own,
    /// because a list of hundreds of build directory paths cannot otherwise be read down.
    /// </summary>
    [Fact]
    public async Task ListsEachProjectUnderTheApprovedFolderItWasFoundIn()
    {
        var work = _temp.CreateDirectory("work");
        var personal = _temp.CreateDirectory("personal");
        _roots.Save([new SourceRoot(work), new SourceRoot(personal)]);

        var billing = BuildDirectoryFixture.CreateNodeProject(Path.Combine(work, "billing"));
        var blog = BuildDirectoryFixture.CreateNodeProject(Path.Combine(personal, "blog"));

        var steps = (await PlanWith(Node)).Steps
            .OfType<DeleteStep>()
            .ToDictionary(step => step.Path, StringComparer.OrdinalIgnoreCase);

        Assert.Equal(work, steps[billing].Group);
        Assert.Equal([new ItemFacet("Project", "billing")], steps[billing].Facets);
        Assert.Equal(personal, steps[blog].Group);
    }

    /// <summary>
    /// One approved folder inside another. The project reads under the nearer one, which is the folder
    /// the user approved with it in mind, whichever order the two were approved in.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AProjectInsideTwoApprovedFoldersIsListedUnderTheNearerOne(bool nearerApprovedFirst)
    {
        var src = _temp.CreateDirectory("src");
        var client = Path.Combine(src, "client");
        Directory.CreateDirectory(client);

        SourceRoot[] approved = nearerApprovedFirst
            ? [new SourceRoot(client), new SourceRoot(src)]
            : [new SourceRoot(src), new SourceRoot(client)];
        _roots.Save(approved);

        var app = BuildDirectoryFixture.CreateNodeProject(Path.Combine(client, "app"));

        var step = Assert.Single((await PlanWith(Node)).Steps.OfType<DeleteStep>());

        Assert.Equal(app, step.Path);
        Assert.Equal(client, step.Group);
    }

    [Theory]
    [InlineData(".venv")]
    [InlineData("venv")]
    public async Task PlansAPythonEnvironmentUnderEitherOfItsUsualNames(string name)
    {
        var root = ApproveRoot();
        var environment = BuildDirectoryFixture.CreatePythonProject(
            Path.Combine(root, "tool"), directoryName: name);

        var plan = await PlanWith(Python);
        Assert.Equal([environment], plan.TargetedPaths);
    }

    // ---- §5.2: unrecognised is left alone ----------------------------------------------------

    /// <summary>
    /// §5.2's dangerous direction is treating an unknown thing as safe, and outside a tool's own
    /// root a directory's name is the whole of what a careless rule would go on. Each case here is a
    /// directory of exactly the right name with one piece of evidence missing, which is what a real
    /// mistake looks like — a photographer's <c>Library</c>, a hand-made <c>target</c>, a
    /// <c>node_modules</c> in a project with no lock file to restore it from.
    /// </summary>
    [Fact]
    public async Task ADirectoryOfTheRightNameWithoutTheEvidenceIsNeverATarget()
    {
        var root = ApproveRoot();

        var noAssets = BuildDirectoryFixture.CreateUnityProject(
            Path.Combine(root, "photos"), writeAssets: false);
        var noPackages = BuildDirectoryFixture.CreateUnityProject(
            Path.Combine(root, "music"), writePackages: false);
        var noSettings = BuildDirectoryFixture.CreateUnityProject(
            Path.Combine(root, "samples"), writeProjectSettings: false);

        var plan = await PlanWith(Unity);

        Assert.Empty(plan.TargetedPaths);
        Assert.True(LongPath.DirectoryExists(noAssets));
        Assert.True(LongPath.DirectoryExists(noPackages));
        Assert.True(LongPath.DirectoryExists(noSettings));
        Assert.Contains(plan.Notes, n => n.Message.Contains("could not be confirmed", StringComparison.Ordinal));
        Assert.Contains(plan.ProtectedPaths, p => p.Path == noAssets);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == noPackages);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == noSettings);
    }

    /// <summary>
    /// Cargo's manifest alone is not enough. <c>CACHEDIR.TAG</c> is written by Cargo itself, so it
    /// is the part that says this directory is Cargo's rather than merely that a Rust project is
    /// nearby — a hand-made <c>target</c> beside a <c>Cargo.toml</c> is somebody's own folder.
    /// </summary>
    [Fact]
    public async Task ACargoTargetWithoutTheToolsOwnMarkerIsNotRecognised()
    {
        var root = ApproveRoot();
        var target = BuildDirectoryFixture.CreateCargoProject(
            Path.Combine(root, "crate"), writeCacheTag: false);

        var plan = await PlanWith(Cargo);

        Assert.Empty(plan.TargetedPaths);
        Assert.True(LongPath.DirectoryExists(target));
    }

    /// <summary>
    /// The marker is read, not only found. A file called <c>CACHEDIR.TAG</c> whose first 43 bytes are
    /// not the specification's header says nothing marked the directory as a cache, so a
    /// <c>target</c> holding one beside a manifest is still somebody's own folder.
    /// </summary>
    [Theory]
    [InlineData("Signature: 8a477f597d28d172789f06886806bc56")]
    [InlineData("signature: 8a477f597d28d172789f06886806bc55")]
    [InlineData("\uFEFFSignature: 8a477f597d28d172789f06886806bc55")]
    [InlineData("")]
    public async Task ACargoTargetWhoseTagHasTheWrongHeaderIsNotRecognised(string tag)
    {
        var root = ApproveRoot();
        var target = BuildDirectoryFixture.CreateCargoProject(Path.Combine(root, "crate"));
        File.WriteAllText(Path.Combine(target, "CACHEDIR.TAG"), tag, new System.Text.UTF8Encoding(false));

        var plan = await PlanWith(Cargo);

        Assert.Empty(plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == target);
        Assert.True(LongPath.DirectoryExists(target));
    }

    /// <summary>
    /// Cargo's own tag, as Cargo writes it, is still recognised: the header, then its comment lines.
    /// </summary>
    [Fact]
    public async Task ACargoTargetWithCargosOwnTagIsRecognised()
    {
        var root = ApproveRoot();
        var target = BuildDirectoryFixture.CreateCargoProject(Path.Combine(root, "crate"));
        File.WriteAllText(
            Path.Combine(target, "CACHEDIR.TAG"),
            "Signature: 8a477f597d28d172789f06886806bc55\n# This file is a cache directory tag created by cargo.\n"
            + "# For information about cache directory tags see https://bford.info/cachedir/\n");

        Assert.Equal([Path.Combine(target, "debug")], (await PlanWith(Cargo)).TargetedPaths);
    }

    /// <summary>
    /// The other direction: the tool's own marker without the manifest beside it. Either half alone
    /// is a coincidence, and it is the conjunction that identifies the directory.
    /// </summary>
    [Fact]
    public async Task ABuildDirectoryWithNoProjectManifestBesideItIsNotRecognised()
    {
        var root = ApproveRoot();
        var target = BuildDirectoryFixture.CreateCargoProject(
            Path.Combine(root, "crate"), writeManifest: false);
        var modules = BuildDirectoryFixture.CreateNodeProject(
            Path.Combine(root, "app"), writeManifest: false);

        Assert.Empty((await PlanWith(Cargo)).TargetedPaths);
        Assert.Empty((await PlanWith(Node)).TargetedPaths);
        Assert.True(LongPath.DirectoryExists(target));
        Assert.True(LongPath.DirectoryExists(modules));
    }

    /// <summary>
    /// Without a lock file the dependency tree is not reproducible, so "regenerable" is not true of
    /// it and Tier 2 would be a false claim. Leaving the space unreclaimed is the safe direction.
    /// </summary>
    [Fact]
    public async Task ANodeModulesWithNoLockFileIsNotRecognised()
    {
        var root = ApproveRoot();
        var modules = BuildDirectoryFixture.CreateNodeProject(Path.Combine(root, "app"), lockFile: null);

        Assert.Empty((await PlanWith(Node)).TargetedPaths);
        Assert.True(LongPath.DirectoryExists(modules));
    }

    /// <summary>
    /// A virtual environment with no manifest beside it is the only copy of what was installed into
    /// it. Removing that destroys information rather than freeing space, which is Tier 3's own
    /// definition arriving inside a Tier 2 subject.
    /// </summary>
    [Fact]
    public async Task APythonEnvironmentWithNoManifestIsNotRecognised()
    {
        var root = ApproveRoot();
        var environment = BuildDirectoryFixture.CreatePythonProject(
            Path.Combine(root, "scratch"), manifest: null);

        Assert.Empty((await PlanWith(Python)).TargetedPaths);
        Assert.True(LongPath.DirectoryExists(environment));
    }

    /// <summary>
    /// A directory called <c>venv</c> that is not one. <c>pyvenv.cfg</c> is what PEP 405 makes an
    /// environment, and the manifest beside it proves nothing about the folder itself.
    /// </summary>
    [Fact]
    public async Task ADirectoryCalledVenvThatIsNotOneIsNotRecognised()
    {
        var root = ApproveRoot();
        var notAnEnvironment = BuildDirectoryFixture.CreatePythonProject(
            Path.Combine(root, "scratch"), writeConfig: false);

        Assert.Empty((await PlanWith(Python)).TargetedPaths);
        Assert.True(LongPath.DirectoryExists(notAnEnvironment));
    }

    // ---- §5.6: the negative --------------------------------------------------------------------

    /// <summary>
    /// §5.6, and here the protected path is the user's own source. Asserting the build directory
    /// went is half a test: the half that matters is that the project folder and every file the
    /// regeneration reads are still standing, because those are what an over-broad rule would take
    /// and what no rebuild would bring back.
    /// </summary>
    [Fact]
    public async Task TheProjectAndItsSourceAreAssertedToSurviveAndDo()
    {
        var root = ApproveRoot();
        var project = Path.Combine(root, "Game");
        var library = BuildDirectoryFixture.CreateUnityProject(project);
        var source = Path.Combine(project, "Assets", "Player.cs");

        var provider = Unity();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.ProtectedPaths, p => p.Path == project && p.PresenceBefore is PathPresence.Present);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == Path.Combine(project, "Assets"));
        Assert.Contains(plan.ProtectedPaths, p => p.Path == Path.Combine(project, "ProjectSettings"));

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.False(LongPath.DirectoryExists(library));

        // The negative, checked against the disk rather than only against the report.
        Assert.True(LongPath.DirectoryExists(project));
        Assert.True(LongPath.FileExists(source));
        Assert.True((await provider.VerifyAsync(plan, ct: TestContext.Current.CancellationToken)).Passed);
    }

    /// <summary>
    /// The same negative for a project whose source sits directly beside the target. Cargo's
    /// <c>src</c> and its manifest are one directory level away from a five-gigabyte deletion.
    /// </summary>
    [Fact]
    public async Task ACargoProjectsSourceSurvivesTheDeletion()
    {
        var root = ApproveRoot();
        var project = Path.Combine(root, "crate");
        var target = BuildDirectoryFixture.CreateCargoProject(project);

        var provider = Cargo();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        // Named as survivors in the plan, not merely left standing by luck. Neither identifies the
        // directory being removed, so neither would be here if §5.6's question were "what did
        // recognition read" rather than "what would an over-broad rule take".
        Assert.Contains(plan.ProtectedPaths, p => p.Path == Path.Combine(project, "src") && p.PresenceBefore is PathPresence.Present);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == Path.Combine(project, "Cargo.lock") && p.PresenceBefore is PathPresence.Present);

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.False(LongPath.DirectoryExists(Path.Combine(target, "debug")));
        Assert.True(LongPath.DirectoryExists(target));
        Assert.True(LongPath.FileExists(Path.Combine(project, "Cargo.toml")));
        Assert.True(LongPath.FileExists(Path.Combine(project, "Cargo.lock")));
        Assert.True(LongPath.FileExists(Path.Combine(project, "src", "main.rs")));
        Assert.True((await provider.VerifyAsync(plan, ct: TestContext.Current.CancellationToken)).Passed);
    }

    /// <summary>
    /// The lock file is what makes <c>node_modules</c> reproducible, which is the whole of the claim
    /// that deleting it costs only a reinstall. Recognition accepts any one of several, so each is
    /// named as a survivor in its own right rather than left standing by luck.
    /// </summary>
    [Theory]
    [InlineData("package-lock.json")]
    [InlineData("npm-shrinkwrap.json")]
    [InlineData("pnpm-lock.yaml")]
    [InlineData("yarn.lock")]
    [InlineData("bun.lockb")]
    public async Task ANodeProjectsLockFileIsAssertedToSurviveAndDoes(string lockFile)
    {
        var root = ApproveRoot();
        var project = Path.Combine(root, "app");
        var modules = BuildDirectoryFixture.CreateNodeProject(project, lockFile: lockFile);

        await AssertTheManifestSurvives(Node(), project, modules, lockFile);
    }

    /// <summary>
    /// The same negative for a virtual environment, whose manifest is the only record of what was
    /// installed into it.
    /// </summary>
    [Theory]
    [InlineData("requirements.txt")]
    [InlineData("pyproject.toml")]
    [InlineData("Pipfile")]
    [InlineData("setup.py")]
    [InlineData("environment.yml")]
    public async Task APythonProjectsManifestIsAssertedToSurviveAndDoes(string manifest)
    {
        var root = ApproveRoot();
        var project = Path.Combine(root, "tool");
        var environment = BuildDirectoryFixture.CreatePythonProject(project, manifest: manifest);

        await AssertTheManifestSurvives(Python(), project, environment, manifest);
    }

    private static async Task AssertTheManifestSurvives(
        BuildDirectoryProvider provider, string project, string target, string manifest)
    {
        var path = Path.Combine(project, manifest);
        var plan = await provider.PlanAsync();

        Assert.Equal([target], plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == path && p.PresenceBefore is PathPresence.Present);

        var result = await provider.ExecuteAsync(plan);

        Assert.True(result.Succeeded);
        Assert.False(LongPath.DirectoryExists(target));
        Assert.True(LongPath.FileExists(path));
        Assert.True(result.Verification!.Passed);
    }

    // ---- consent ------------------------------------------------------------------------------

    /// <summary>
    /// The consent model, and it is the same one <c>obj</c> has: the index knows every directory on
    /// the volume, and a cheap answer must not become permission. A Unity project outside every
    /// approved root is never offered, however plainly its <c>Library</c> is regenerable.
    /// </summary>
    [Fact]
    public async Task NeverOffersAProjectFoundOutsideEveryApprovedRoot()
    {
        var root = ApproveRoot();
        var inside = BuildDirectoryFixture.CreateUnityProject(Path.Combine(root, "Game"));
        var outside = BuildDirectoryFixture.CreateUnityProject(
            _temp.CreateDirectory("elsewhere", "Other"));

        var plan = await PlanWith(Unity, new FakeDirectoryScanner([inside, outside]));

        Assert.Equal([inside], plan.TargetedPaths);
        Assert.True(LongPath.DirectoryExists(outside));
    }

    /// <summary>
    /// A provider that searches the user's source trees says when it has nowhere approved to search,
    /// and stops saying it once a folder is approved. A cache provider never says it: it knows where
    /// its own cache lives and needs no permission to look there.
    ///
    /// The distinction is the difference between hiding a row and hiding the largest thing Deguffer
    /// could reclaim.
    /// </summary>
    [Fact]
    public void SaysWhenItHasNowhereApprovedToLook()
    {
        Assert.True(Unity().IsAwaitingSourceFolders);
        Assert.True(Node().IsAwaitingSourceFolders);

        Assert.False(new NpmCacheProvider(_environment).IsAwaitingSourceFolders);

        ApproveRoot();
        Assert.False(Unity().IsAwaitingSourceFolders);
    }

    /// <summary>
    /// With nothing approved the provider is absent, not empty, and it says what approving a folder
    /// would make it look for.
    ///
    /// Absent here is not the same absence a cache provider reports, which is why the provider
    /// declares <see cref="ICleanupProvider.IsAwaitingSourceFolders"/> alongside it. The test above
    /// covers that; without it a shell reading presence alone drops this row and calls it "not
    /// installed", which names the wrong problem and offers no way out of it.
    /// </summary>
    [Fact]
    public async Task IsAbsentUntilAFolderIsApprovedAndSaysWhatItWouldLookFor()
    {
        var provider = Unity();

        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.Contains(plan.Notes, n => n.Message.Contains("Settings", StringComparison.Ordinal));
        Assert.Contains(plan.Notes, n => n.Message.Contains("Unity", StringComparison.Ordinal));
    }

    /// <summary>
    /// The largest virtual environment on a machine is the one nobody thinks to declare. A
    /// machine-learning or image-generation application builds one inside its own install folder,
    /// which is not source and never gets added, so a search bounded by the approved roots cannot
    /// reach it. Widening that boundary is what §5.2 forbids, which leaves saying so as the fix.
    ///
    /// The state that matters is the second half of this test, not the first. A user who has
    /// approved nothing sees the guidance; a user with several gigabytes hidden from a perfectly
    /// well-configured scan sees only the row's own explanation, and that is the reader this
    /// sentence exists for.
    /// </summary>
    [Fact]
    public async Task ThePythonRowSaysWhereTheLargestEnvironmentsHide()
    {
        var awaiting = await PlanWith(Python);

        Assert.Contains(awaiting.Notes, n => NamesTheUndeclaredInstallFolder(n.Message));

        ApproveRoot();
        var approved = Python();

        Assert.False(approved.IsAwaitingSourceFolders);
        Assert.True(NamesTheUndeclaredInstallFolder(approved.Description.Recommendation));

        // Said by the provider whose environments are measured in gigabytes, not by the base class.
        // A node_modules row claiming the same thing would be describing somebody else's directory.
        Assert.False(NamesTheUndeclaredInstallFolder(Node().Description.Recommendation));
    }

    /// <summary>
    /// Two tokens rather than the whole sentence: what has to survive a rewording is that the
    /// reader is told which kind of application to look for, and that its own folder is the thing
    /// to add. A test holding the full paragraph would fail on a comma.
    /// </summary>
    private static bool NamesTheUndeclaredInstallFolder(string message) =>
        message.Contains("machine-learning", StringComparison.Ordinal)
        && message.Contains("own folder", StringComparison.Ordinal);

    // ---- the live-tree veto --------------------------------------------------------------------

    /// <summary>
    /// A directory something is using is never a target. It is not a warning beside one: a build
    /// directory removed under a live editor breaks the work in progress, so the step does not exist
    /// at all, the path is asserted to survive, and the plan says why it is missing.
    /// </summary>
    [Fact]
    public async Task ALiveProjectIsNotATargetAtAll()
    {
        var root = ApproveRoot();
        var busy = BuildDirectoryFixture.CreateUnityProject(Path.Combine(root, "Open"));
        var idle = BuildDirectoryFixture.CreateUnityProject(Path.Combine(root, "Dormant"));

        var provider = Unity(live: new FakeLiveTreeInspector(busy));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([idle], plan.TargetedPaths);
        Assert.DoesNotContain(busy, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == busy);

        // Named, and named singly: the note has to say which project and what is holding it, or the
        // user cannot act on it. Both grammatical forms are covered, because one project held back
        // is the ordinary case and the sentence reads wrong on a developer's machine otherwise.
        var note = Assert.Single(plan.Notes, n => n.Message.StartsWith("Left Library in Open", StringComparison.Ordinal));

        Assert.Contains("Close what is using it and scan again", note.Message, StringComparison.Ordinal);

        // §5.6's negative, on the case it exists for: two directories of the same name in the same
        // tree, separated only by evidence. Asserting the target went proves nothing about the one
        // beside it, and an over-broad rule takes both.
        Assert.True((await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken)).Succeeded);
        Assert.False(LongPath.DirectoryExists(idle));
        Assert.True(LongPath.DirectoryExists(busy));
        Assert.True((await provider.VerifyAsync(plan, ct: TestContext.Current.CancellationToken)).Passed);
    }

    /// <summary>
    /// Two projects held back are named separately, each with what is holding it. One project's
    /// holders attributed to all of them would be a wrong answer on the one sentence the user acts
    /// on to decide what to close.
    /// </summary>
    [Fact]
    public async Task EachHeldBackProjectIsNamedWithWhatIsHoldingIt()
    {
        var root = ApproveRoot();
        var first = BuildDirectoryFixture.CreateUnityProject(Path.Combine(root, "Open"));
        var second = BuildDirectoryFixture.CreateUnityProject(Path.Combine(root, "AlsoOpen"));

        var plan = await PlanWith(Unity, liveTrees: new FakeLiveTreeInspector(first, second));

        Assert.Empty(plan.TargetedPaths);

        var note = Assert.Single(plan.Notes, n => n.Message.StartsWith("Left Library in", StringComparison.Ordinal));

        Assert.Contains("Library in Open", note.Message, StringComparison.Ordinal);
        Assert.Contains("Library in AlsoOpen", note.Message, StringComparison.Ordinal);
        Assert.Contains("Close what is using each one and scan again", note.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The same negative for a directory held back because its evidence did not hold, rather than
    /// because something is using it. Both land in the same protected list, and both sit beside a
    /// directory that is about to be removed.
    /// </summary>
    [Fact]
    public async Task ADeclinedDirectoryBesideARemovedOneSurvivesTheRemoval()
    {
        var root = ApproveRoot();
        var target = BuildDirectoryFixture.CreateUnityProject(Path.Combine(root, "Game"));
        var declined = BuildDirectoryFixture.CreateUnityProject(
            Path.Combine(root, "photos"), writePackages: false);

        var provider = Unity();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([target], plan.TargetedPaths);
        Assert.True((await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken)).Succeeded);

        Assert.False(LongPath.DirectoryExists(target));
        Assert.True(LongPath.DirectoryExists(declined));
        Assert.True((await provider.VerifyAsync(plan, ct: TestContext.Current.CancellationToken)).Passed);
    }

    /// <summary>
    /// The provider asks about the project folder, not only the build directory. The strongest
    /// signal sits beside the target rather than inside it — a build, a shell and an open editor all
    /// work in the project — so passing the wrong path would make the veto answer for nothing.
    /// </summary>
    [Fact]
    public async Task TheVetoIsAskedAboutTheProjectFolderAndTheToolsOwnLockFile()
    {
        var root = ApproveRoot();
        var project = Path.Combine(root, "Game");
        var library = BuildDirectoryFixture.CreateUnityProject(project);

        var inspector = FakeLiveTreeInspector.NothingLive;
        await PlanWith(Unity, liveTrees: inspector);

        var asked = Assert.Single(inspector.Asked);

        Assert.Equal(library, asked.Directory);
        Assert.Equal(project, asked.Project);
        Assert.Equal(["UnityLockfile"], asked.LockFileNames);
    }

    /// <summary>
    /// "Nothing is using this" and "we could not tell" are different answers, and only the first is
    /// permission. A veto that could not run offers nothing, asserts what it held back, and says so,
    /// for the same reason §5.5 makes the measurement fallback observable — a safeguard that could
    /// not run must not look like one that found nothing.
    /// </summary>
    [Fact]
    public async Task AVetoThatCouldNotRunOffersNothingAndSaysSo()
    {
        var root = ApproveRoot();
        var library = BuildDirectoryFixture.CreateUnityProject(Path.Combine(root, "Game"));

        var plan = await PlanWith(Unity, liveTrees: FakeLiveTreeInspector.CannotTell);

        Assert.Empty(plan.Steps);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == library && p.Reason == LiveTreeVeto.UncheckedReason);
        Assert.Contains(plan.Notes, n =>
            n.Severity == PlanNoteSeverity.Warning
            && n.Message.Contains("could not check whether anything is using one of these", StringComparison.Ordinal));
    }

    // ---- §7.1: Explore refuses what the veto holds back ----------------------------------------

    /// <summary>
    /// The toolchains whose build directories are held back while in use, for the tests that ask
    /// each of them the same question. Named rather than passed as a provider, because a theory's
    /// data has to be something the runner can print.
    /// </summary>
    public enum Toolchain
    {
        Unity,
        Cargo,
        Node,
        Python,
        Unreal,
        Godot,
    }

    /// <summary>
    /// §7.1 over a build directory the plan holds back because a program is working in its project.
    /// The plan protects it under §5.6, which makes it a path Explore refuses, and the folder
    /// holding it is refused with it while it is on disk. No tool root covers a source folder, so
    /// only a declaration that asks what is running keeps Explore from offering both.
    ///
    /// <para>The approved root is inside the profile, where a developer's source folders are. The
    /// scratch tree's default sits beside the profile, where the region table refuses everything as
    /// another account's, and this test would pass with no declaration at all.</para>
    ///
    /// <para>The program works in a subfolder rather than at the top of the project, because an
    /// editor or a shell is as often in <c>docs</c> or <c>src</c> as in the project itself.</para>
    /// </summary>
    [Theory]
    [InlineData(Toolchain.Unity)]
    [InlineData(Toolchain.Cargo)]
    [InlineData(Toolchain.Node)]
    [InlineData(Toolchain.Python)]
    [InlineData(Toolchain.Unreal)]
    [InlineData(Toolchain.Godot)]
    public async Task ExploreRefusesABuildDirectoryAProgramIsWorkingInTheProjectOf(Toolchain toolchain)
    {
        var root = ApproveRootInProfile();
        var project = Path.Combine(root, "Busy");
        var busy = CreateRecognised(toolchain, project);
        var notes = Directory.CreateDirectory(Path.Combine(project, "docs", "notes")).FullName;
        var idleProject = Path.Combine(root, "Idle");
        var idle = CreateRecognised(toolchain, idleProject);

        var provider = ProviderFor(
            toolchain,
            new FakeLiveTreeInspector().WithProgram("editor", Path.Combine(_temp.Path, "tools", "editor.exe"), notes));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        var policy = await ExplorePolicy(provider);

        // The premise: this is the directory the plan holds back, and the other is one it offers.
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(busy, StringComparison.OrdinalIgnoreCase));
        Assert.Equal([Offered(toolchain, idle)], plan.TargetedPaths);

        // What stays allowed first, so a declaration reaching wider than the directory in use is
        // reported as that, rather than as a refusal worded for something else.
        Assert.True(policy.MayRemove(idle).IsAllowed);
        Assert.True(policy.MayRemove(idleProject).IsAllowed);

        var refusal = policy.MayRemove(busy);

        Assert.False(refusal.IsAllowed);
        Assert.Contains("editor is working in Busy", refusal.Reason, StringComparison.Ordinal);
        Assert.False(policy.MayRemove(Directory.EnumerateFileSystemEntries(busy).First()).IsAllowed);
        Assert.False(policy.MayRemove(project).IsAllowed);
    }

    /// <summary>
    /// §7.1 over a build directory the plan withholds because the question about it could not be
    /// asked. A program started from the project's own <c>tools</c> folder and working elsewhere makes
    /// it a candidate without making it live, so the same machine with the question answered allows
    /// it: that is the premise that the refusal below is the withholding and nothing else.
    /// </summary>
    [Fact]
    public async Task ExploreRefusesABuildDirectoryThePlanCouldNotCheck()
    {
        var root = ApproveRootInProfile();
        var project = Path.Combine(root, "Game");
        var library = BuildDirectoryFixture.CreateUnityProject(project);
        var tools = Directory.CreateDirectory(Path.Combine(project, "tools")).FullName;

        FakeLiveTreeInspector Machine() =>
            new FakeLiveTreeInspector().WithProgram("helper", Path.Combine(tools, "helper.exe"), _temp.Path);

        Assert.Empty(await Unity(live: Machine()).DiscoverToolRootsAsync(TestContext.Current.CancellationToken));

        var provider = Unity(live: Machine().WithUnanswered(library));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == library && p.Reason == LiveTreeVeto.UncheckedReason);

        var refusal = (await ExplorePolicy(provider)).MayRemove(library);

        Assert.False(refusal.IsAllowed);
        Assert.Contains("could not tell whether a running program is using this", refusal.Reason, StringComparison.Ordinal);
    }

    /// <summary>
    /// A build directory Windows will not describe, in a project a program is working in, can be
    /// neither recognised nor checked for use. Read as absent, it was not declared and Explore allowed
    /// it. The same machine with the directory readable declares it as in use, which is the premise
    /// that the refusal below is this rule and not a fixture that declares it either way.
    /// </summary>
    [Fact]
    public async Task ExploreRefusesABuildDirectoryWindowsWillNotDescribeBesideAWorkingProgram()
    {
        var root = ApproveRootInProfile();
        var project = Path.Combine(root, "Busy");
        var busy = BuildDirectoryFixture.CreateUnityProject(project);
        var notes = Directory.CreateDirectory(Path.Combine(project, "docs", "notes")).FullName;

        var live = new FakeLiveTreeInspector()
            .WithProgram("editor", Path.Combine(_temp.Path, "tools", "editor.exe"), notes);

        Assert.Equal([busy], [.. (await Unity(live: live).DiscoverToolRootsAsync(TestContext.Current.CancellationToken)).Select(declared => declared.Path)]);

        using var denied = DeniedDirectory.WithUnreadableAttributes(busy);

        var provider = Unity(live: live);
        var declared = Assert.Single(await provider.DiscoverToolRootsAsync(TestContext.Current.CancellationToken));

        Assert.Equal(busy, declared.Path);
        Assert.StartsWith("Windows would not say what is here", declared.Reason, StringComparison.Ordinal);

        var refusal = (await ExplorePolicy(provider)).MayRemove(busy);

        Assert.False(refusal.IsAllowed);
        Assert.Contains("Windows would not say what is here", refusal.Reason, StringComparison.Ordinal);
    }

    /// <summary>
    /// The veto's other evidence: a program started from inside the build directory, working
    /// somewhere else entirely — a binary run out of <c>target\debug</c>, or an environment's own
    /// interpreter. Walking up from where the program is reaches the project, and the build
    /// directory in it.
    /// </summary>
    [Theory]
    [InlineData(Toolchain.Unity)]
    [InlineData(Toolchain.Cargo)]
    [InlineData(Toolchain.Node)]
    [InlineData(Toolchain.Python)]
    [InlineData(Toolchain.Unreal)]
    [InlineData(Toolchain.Godot)]
    public async Task ExploreRefusesABuildDirectoryAProgramIsRunningFromInside(Toolchain toolchain)
    {
        var root = ApproveRootInProfile();
        var busy = CreateRecognised(toolchain, Path.Combine(root, "Running"));
        var executable = Path.Combine(Directory.EnumerateDirectories(busy).First(), "app.exe");

        var provider = ProviderFor(toolchain, new FakeLiveTreeInspector().WithProgram("app", executable, _temp.Path));
        var refusal = (await ExplorePolicy(provider)).MayRemove(busy);

        Assert.False(refusal.IsAllowed);
        Assert.Contains("app is running from inside it", refusal.Reason, StringComparison.Ordinal);
    }

    /// <summary>
    /// Being below a project is not using it. A program started from the project's own
    /// <c>tools</c> folder and working elsewhere uses neither the project nor its build output, and
    /// the plan offers that build output. The walk up from the program reaches the build directory
    /// all the same, so it is the veto's verdict that keeps Explore from refusing what the Storage
    /// page allows.
    /// </summary>
    [Theory]
    [InlineData(Toolchain.Unity)]
    [InlineData(Toolchain.Cargo)]
    [InlineData(Toolchain.Node)]
    [InlineData(Toolchain.Python)]
    [InlineData(Toolchain.Unreal)]
    [InlineData(Toolchain.Godot)]
    public async Task ExploreAllowsABuildDirectoryAProgramIsOnlyBelowTheProjectOf(Toolchain toolchain)
    {
        var root = ApproveRootInProfile();
        var project = Path.Combine(root, "Tooling");
        var build = CreateRecognised(toolchain, project);
        var helper = Path.Combine(Directory.CreateDirectory(Path.Combine(project, "tools")).FullName, "helper.exe");

        var provider = ProviderFor(toolchain, new FakeLiveTreeInspector().WithProgram("helper", helper, _temp.Path));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        var policy = await ExplorePolicy(provider);

        Assert.Equal([Offered(toolchain, build)], plan.TargetedPaths);
        Assert.True(policy.MayRemove(build).IsAllowed);
    }

    /// <summary>
    /// Consent bounds this route as it bounds the plan. A program working in a project outside every
    /// approved root makes that project's build directory live by the veto's rule, but the plan
    /// never looked there, so Explore is not told about it. The project is inside the profile, where
    /// the region table allows it and only a declaration could refuse it.
    /// </summary>
    [Theory]
    [InlineData(Toolchain.Unity)]
    [InlineData(Toolchain.Cargo)]
    [InlineData(Toolchain.Node)]
    [InlineData(Toolchain.Python)]
    [InlineData(Toolchain.Unreal)]
    [InlineData(Toolchain.Godot)]
    public async Task ExploreDeclaresNothingOutsideEveryApprovedRoot(Toolchain toolchain)
    {
        ApproveRootInProfile();
        var project = Path.Combine(_environment.UserProfile, "elsewhere", "Unapproved");
        var outside = CreateRecognised(toolchain, project);

        var provider = ProviderFor(toolchain, new FakeLiveTreeInspector().WithProgram("editor", workingDirectory: project));

        Assert.True((await ExplorePolicy(provider)).MayRemove(outside).IsAllowed);
    }

    /// <summary>
    /// §5.2 on this route. A directory of the right name that the recogniser rejects is not build
    /// output, so the plan declines it rather than holding it back as in use, and nothing is declared
    /// about it however busy its project is.
    /// </summary>
    [Theory]
    [InlineData(Toolchain.Unity)]
    [InlineData(Toolchain.Cargo)]
    [InlineData(Toolchain.Node)]
    [InlineData(Toolchain.Python)]
    [InlineData(Toolchain.Unreal)]
    [InlineData(Toolchain.Godot)]
    public async Task ExploreDeclaresNothingTheRecogniserRejects(Toolchain toolchain)
    {
        var root = ApproveRootInProfile();
        var project = Path.Combine(root, "Lookalike");
        var lookalike = CreateUnrecognised(toolchain, project);

        var provider = ProviderFor(toolchain, new FakeLiveTreeInspector().WithProgram("editor", workingDirectory: project));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.True((await ExplorePolicy(provider)).MayRemove(lookalike).IsAllowed);
    }

    // ---- §6.3, §7 and discovery ----------------------------------------------------------------

    /// <summary>
    /// A Cargo project buried four long segments below an approved root is still discovered,
    /// measured and removed, with its sources left standing. That is worth covering, because
    /// discovery here walks a tree the user nominated rather than a location the provider knows.
    ///
    /// It is not the §6.3 proof its shape suggests. .NET prepends <c>\\?\</c> itself to any path of
    /// 260 characters or more before it calls Win32, so this passes with Core's prefixing deleted
    /// outright — see <see cref="LongPathTests.TheRuntimeStillReachesPastMaxPathWithoutOurPrefix"/>.
    /// What discriminates is the form of the path, asserted in
    /// <see cref="DirectoryRemoverTests.HandsEveryPathToTheFilesystemInExtendedLengthForm"/>.
    /// </summary>
    [Fact]
    public async Task FindsAndRemovesAProjectPastMaxPath()
    {
        var root = ApproveRoot();
        var deep = Path.Combine(root, string.Join('\\', Enumerable.Repeat(new string('p', 60), 4)));
        var target = BuildDirectoryFixture.CreateCargoProject(deep);

        Assert.True(target.Length > 260, "the fixture is not long enough to test anything");

        var provider = Cargo();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([Path.Combine(target, "debug")], plan.TargetedPaths);
        Assert.True(plan.EstimatedBytes > 0);

        Assert.True((await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken)).Succeeded);
        Assert.False(LongPath.DirectoryExists(Path.Combine(target, "debug")));
        Assert.True(LongPath.FileExists(Path.Combine(deep, "src", "main.rs")));
    }

    /// <summary>
    /// §7's age column. A build directory's own timestamp moves only when its top-level entries
    /// change, so the age is read from the newest entry inside it — and a step with no age would
    /// render as "Unknown", which is the one thing that must not happen to a project the user is
    /// being asked to judge by how long ago they touched it.
    /// </summary>
    [Fact]
    public async Task EveryStepCarriesAnAgeForSection7sColumn()
    {
        var root = ApproveRoot();
        BuildDirectoryFixture.CreateUnityProject(Path.Combine(root, "Game"));

        var step = Assert.Single((await PlanWith(Unity)).Steps);

        Assert.NotNull(step.LastWritten);
        Assert.NotEqual("Unknown", RelativeAge.Describe(step.LastWritten, DateTime.UtcNow));
    }

    /// <summary>
    /// <c>node_modules</c> is the directory <see cref="SourceDirectoryDiscovery"/> otherwise refuses
    /// to walk into, and the two rules have to agree: a search stops at a name it is looking for, so
    /// the top-level one is found without the tree beneath it being enumerated, and one nested
    /// inside another belongs to its parent rather than being offered as a second step.
    /// </summary>
    [Fact]
    public async Task ANestedNodeModulesBelongsToItsParentAndIsNotOfferedSeparately()
    {
        var root = ApproveRoot();
        var outer = BuildDirectoryFixture.CreateNodeProject(Path.Combine(root, "app"));
        BuildDirectoryFixture.CreateNodeProject(Path.Combine(outer, "nested-package"));

        Assert.Equal([outer], (await PlanWith(Node)).TargetedPaths);
    }

    /// <summary>
    /// The same rule for a name the boundary knows nothing about. <c>node_modules</c> is protected
    /// twice over — the search stops at it and would refuse to enter it anyway — so it cannot show
    /// whether the stop is doing any work. A vendored crate inside a <c>target</c> can: nothing but
    /// "everything below a candidate belongs to that candidate" keeps the inner one out of the plan,
    /// and offering both would make two steps where one deletes the other's parent.
    /// </summary>
    [Fact]
    public async Task ACandidateNestedInsideAnotherOfTheSameKindIsNotOfferedSeparately()
    {
        var root = ApproveRoot();
        var outer = BuildDirectoryFixture.CreateCargoProject(Path.Combine(root, "crate"));
        var inner = BuildDirectoryFixture.CreateCargoProject(Path.Combine(outer, "vendored"));

        Assert.True(LongPath.DirectoryExists(inner), "the fixture did not build the nested case");
        Assert.Equal([Path.Combine(outer, "debug")], (await PlanWith(Cargo)).TargetedPaths);
    }

    /// <summary>
    /// The same agreement on the indexed route, which stops its own descent at a candidate — and if
    /// the two disagreed, whether a directory was offered would depend on whether the user happened
    /// to run Deguffer as administrator.
    /// </summary>
    [Fact]
    public async Task TheIndexedRouteAgreesAboutACandidateNestedInsideAnother()
    {
        var root = ApproveRoot();
        var outer = BuildDirectoryFixture.CreateCargoProject(Path.Combine(root, "crate"));
        var inner = BuildDirectoryFixture.CreateCargoProject(Path.Combine(outer, "vendored"));

        var plan = await PlanWith(Cargo, new FakeDirectoryScanner([outer, inner]));

        Assert.Equal([Path.Combine(outer, "debug")], plan.TargetedPaths);
    }

    /// <summary>
    /// The indexed route's answer for the pair above, where the boundary would have covered it
    /// anyway. Kept because <c>node_modules</c> is the collision this phase had to resolve: the
    /// search now stops at a directory it also refuses to enter, and the two must not disagree.
    /// </summary>
    [Fact]
    public async Task TheIndexedRouteAgreesAboutANestedNodeModules()
    {
        var root = ApproveRoot();
        var outer = BuildDirectoryFixture.CreateNodeProject(Path.Combine(root, "app"));
        var nested = BuildDirectoryFixture.CreateNodeProject(Path.Combine(outer, "nested-package"));

        var plan = await PlanWith(Node, new FakeDirectoryScanner([outer, nested]));

        Assert.Equal([outer], plan.TargetedPaths);
    }

    /// <summary>
    /// A link of either kind is refused. A recognised marker behind a link would let a deletion leave the
    /// directory that was examined and land in whatever the link points at.
    /// </summary>
    [Theory]
    [MemberData(nameof(DirectoryLink.Kinds), MemberType = typeof(DirectoryLink))]
    public void ALinkedBuildDirectoryIsNotRecognised(DirectoryLinkKind kind)
    {
        var project = _temp.CreateDirectory("crate");
        var real = BuildDirectoryFixture.CreateCargoProject(_temp.CreateDirectory("real"));
        var link = Path.Combine(project, "target");

        File.WriteAllText(Path.Combine(project, "Cargo.toml"), "[package]");
        DirectoryLink.Create(kind, link, real);

        Assert.Null(BuildDirectorySignature.TryRecognise(
            new BuildDirectoryKind
            {
                DirectoryNames = ["target"],
                RequiredSiblings = ["Cargo.toml"],
                RequiredContents = ["CACHEDIR.TAG"],
            },
            link, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The walk is the only route that can meet a refusal: the index reads the volume table rather
    /// than descending, so a directory it may not list costs it nothing. A directory the walk cannot
    /// descend into leaves part of a root the user approved unsearched, and every other sentence in
    /// the plan describes a sweep of the whole root.
    /// </summary>
    [Fact]
    public async Task ADirectoryTheWalkCouldNotDescendIntoIsNamedRatherThanPassedOverInSilence()
    {
        var root = ApproveRoot();
        var library = BuildDirectoryFixture.CreateUnityProject(Path.Combine(root, "Game"));
        var refused = Path.Combine(root, "Archive");
        Directory.CreateDirectory(refused);

        using var denied = new DeniedDirectory(refused);

        // A FakeDirectoryScanner with no index answers null, which is the contract that sends
        // discovery down the walk — so the Library was found by descending, not from a table.
        var plan = await PlanWith(Unity, new FakeDirectoryScanner());

        Assert.Equal([library], plan.TargetedPaths);
        Assert.True(plan.HasUnreadableRoot);
        Assert.Contains(plan.Notes, n => n.Severity == PlanNoteSeverity.Warning && n.Message.Contains(refused));
    }

    /// <summary>
    /// An approved folder on a cloud client's mount is left alone, and the plan says so.
    ///
    /// <para>The §5.6 negative for this change: the project, its build directory and the source beside
    /// it all survive a plan that would otherwise have offered the build directory, because nothing in
    /// the folder was targeted at all. Enumerating the folder is itself the harm here — it downloads
    /// what is in it — so what has to be proved is that the pass never opened it, and an empty target
    /// list over a folder holding a recognisable project is what shows that.</para>
    /// </summary>
    [Fact]
    public async Task AnApprovedFolderOnACloudMountIsLeftAloneAndSaidSo()
    {
        var root = ApproveRoot();
        var library = BuildDirectoryFixture.CreateUnityProject(Path.Combine(root, "Game"));

        var plan = await Unity(volumes: CloudMountHolding(root)).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.True(plan.WasNotExamined);
        Assert.Contains(
            plan.Notes,
            n => n.Severity == PlanNoteSeverity.Warning && n.Message.Contains(root) && n.Message.Contains("cloud"));

        Assert.True(Directory.Exists(library));
        Assert.True(File.Exists(Path.Combine(root, "Game", "Packages", "manifest.json")));
    }

    /// <summary>
    /// The same folder, with the answer the user gave in Settings. Storing the approval is only worth
    /// anything if the plan honours it, and this is the pair that shows the refusal is the default
    /// rather than the only behaviour.
    /// </summary>
    [Fact]
    public async Task AnApprovedFolderOnACloudMountIsSearchedWhereTheUserSaidSo()
    {
        var root = _temp.CreateDirectory("src");
        _roots.Save([new SourceRoot(root, RemoteStorageApproved: true)]);

        var library = BuildDirectoryFixture.CreateUnityProject(Path.Combine(root, "Game"));

        var plan = await Unity(volumes: CloudMountHolding(root)).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([library], plan.TargetedPaths);
        Assert.False(plan.WasNotExamined);
    }

    /// <summary>
    /// The declaration Explore reads (§7.1) applies the same refusal the plan does.
    ///
    /// <para>It reaches a refused root by a second route: <see cref="InUseBuildDirectories"/> also
    /// works down from the process table, which the gate in the plan's search does not cover. The
    /// pair is what proves the gate bites — the same live program under the
    /// same project declares the directory on an ordinary disk and declares nothing on a cloud
    /// mount.</para>
    /// </summary>
    [Fact]
    public async Task NothingIsDeclaredFromAnApprovedFolderOnACloudMount()
    {
        var root = ApproveRootInProfile();
        var project = Path.Combine(root, "Busy");
        var busy = BuildDirectoryFixture.CreateUnityProject(project);
        var working = Directory.CreateDirectory(Path.Combine(project, "docs", "notes")).FullName;

        var live = new FakeLiveTreeInspector()
            .WithProgram("editor", Path.Combine(_temp.Path, "tools", "editor.exe"), working);

        // The premise: this program and this project do produce a declaration when the folder is on
        // an ordinary disk, so the empty answer below is the refusal rather than a fixture that
        // declares nothing either way.
        var declared = await Unity(live: live).DiscoverToolRootsAsync(TestContext.Current.CancellationToken);

        Assert.Equal([busy], [.. declared.Select(root => root.Path)]);

        Assert.Empty(await Unity(live: live, volumes: CloudMountHolding(root)).DiscoverToolRootsAsync(TestContext.Current.CancellationToken));
    }

    // ---- §7.4: what the clean can reach --------------------------------------------------------

    /// <summary>
    /// §7.4 keeps no duplicate copy where the next clean could remove it, so each toolchain names
    /// every build directory its plan removes. The project sits two folders down, because the search
    /// finds one at any depth and a place that reached only the approved folder's children would miss
    /// it.
    /// </summary>
    [Theory]
    [InlineData(Toolchain.Unity)]
    [InlineData(Toolchain.Cargo)]
    [InlineData(Toolchain.Node)]
    [InlineData(Toolchain.Python)]
    [InlineData(Toolchain.Unreal)]
    [InlineData(Toolchain.Godot)]
    public async Task CleanedPlacesCoverEveryBuildDirectoryThePlanRemoves(Toolchain toolchain)
    {
        var root = ApproveRoot();
        CreateRecognised(toolchain, Path.Combine(root, "team", "Project"));

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(ProviderFor(toolchain, FakeLiveTreeInspector.NothingLive)));
    }

    // ---- helpers --------------------------------------------------------------------------------

    /// <summary>
    /// A machine whose one volume is the one <paramref name="path"/> is on, reporting the flag word
    /// measured on a Google Drive mount. See <see cref="LocalVolume.StoresContentRemotely"/>.
    /// </summary>
    private static FakeVolumeInventory CloudMountHolding(string path) =>
        new FakeVolumeInventory().With(Path.GetPathRoot(path)!, features: (VolumeFeatures)0x0000_0106);

    private string ApproveRoot(string name = "src")
    {
        var root = _temp.CreateDirectory(name);
        _roots.Save([new SourceRoot(root)]);
        return root;
    }

    /// <summary>
    /// An approved root inside the profile, for the tests that ask Explore. See
    /// <see cref="ExploreRefusesABuildDirectoryAProgramIsWorkingInTheProjectOf"/> for why the
    /// scratch tree's default will not do.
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

    private BuildDirectoryProvider ProviderFor(Toolchain toolchain, ILiveTreeInspector live) => toolchain switch
    {
        Toolchain.Unity => Unity(live: live),
        Toolchain.Cargo => Cargo(live: live),
        Toolchain.Node => Node(live: live),
        Toolchain.Python => Python(live: live),
        Toolchain.Unreal => Unreal(live: live),
        Toolchain.Godot => Godot(live: live),
        _ => throw new ArgumentOutOfRangeException(nameof(toolchain), toolchain, null),
    };

    /// <summary>A project this toolchain's recogniser accepts, returning its build directory.</summary>
    private static string CreateRecognised(Toolchain toolchain, string project) => toolchain switch
    {
        Toolchain.Unity => BuildDirectoryFixture.CreateUnityProject(project),
        Toolchain.Cargo => BuildDirectoryFixture.CreateCargoProject(project),
        Toolchain.Node => BuildDirectoryFixture.CreateNodeProject(project),
        Toolchain.Python => BuildDirectoryFixture.CreatePythonProject(project),
        Toolchain.Unreal => BuildDirectoryFixture.CreateUnrealProject(project),
        Toolchain.Godot => GodotProjectFixture.CreateProject(project),
        _ => throw new ArgumentOutOfRangeException(nameof(toolchain), toolchain, null),
    };

    /// <summary>
    /// What the toolchain's row offers from a build directory <see cref="CreateRecognised"/> made: the
    /// directory itself, or for Cargo and Godot, whose <c>target</c> and data folder are tool roots,
    /// the one part inside it the row offers.
    /// </summary>
    private static string Offered(Toolchain toolchain, string build) => toolchain switch
    {
        Toolchain.Cargo => Path.Combine(build, "debug"),
        Toolchain.Godot => Path.Combine(build, "imported"),
        _ => build,
    };

    /// <summary>
    /// A project whose build directory has the right name and lacks one piece of the evidence, so
    /// the recogniser rejects it. Returns that directory.
    /// </summary>
    private static string CreateUnrecognised(Toolchain toolchain, string project) => toolchain switch
    {
        Toolchain.Unity => BuildDirectoryFixture.CreateUnityProject(project, writePackages: false),
        Toolchain.Cargo => BuildDirectoryFixture.CreateCargoProject(project, writeCacheTag: false),
        Toolchain.Node => BuildDirectoryFixture.CreateNodeProject(project, lockFile: null),
        Toolchain.Python => BuildDirectoryFixture.CreatePythonProject(project, writeConfig: false),
        Toolchain.Unreal => BuildDirectoryFixture.CreateUnrealProject(project, descriptor: null),
        Toolchain.Godot => GodotProjectFixture.CreateProject(project, dataFolderName: "godot"),
        _ => throw new ArgumentOutOfRangeException(nameof(toolchain), toolchain, null),
    };

    private Task<CleanupPlan> PlanWith(
        Func<IDirectoryScanner?, ILiveTreeInspector?, IVolumeInventory?, BuildDirectoryProvider> create,
        IDirectoryScanner? scanner = null,
        ILiveTreeInspector? liveTrees = null) =>
        create(scanner, liveTrees, null).PlanAsync();

    private BuildDirectoryProvider Unity(
        IDirectoryScanner? scanner = null, ILiveTreeInspector? live = null, IVolumeInventory? volumes = null)
    {
        scanner ??= new FakeDirectoryScanner();

        return new UnityLibraryProvider(
            _roots, OverVolumes(scanner, volumes), live ?? FakeLiveTreeInspector.NothingLive, _environment,
            new FakeProcessRunner(), FakeProcessInspector.NothingRunning, scanner);
    }

    private BuildDirectoryProvider Cargo(
        IDirectoryScanner? scanner = null, ILiveTreeInspector? live = null, IVolumeInventory? volumes = null)
    {
        scanner ??= new FakeDirectoryScanner();

        return new CargoTargetProvider(
            _roots, OverVolumes(scanner, volumes), live ?? FakeLiveTreeInspector.NothingLive, _environment,
            new FakeProcessRunner(), FakeProcessInspector.NothingRunning, scanner);
    }

    private BuildDirectoryProvider Node(
        IDirectoryScanner? scanner = null, ILiveTreeInspector? live = null, IVolumeInventory? volumes = null)
    {
        scanner ??= new FakeDirectoryScanner();

        return new NodeModulesProvider(
            _roots, OverVolumes(scanner, volumes), live ?? FakeLiveTreeInspector.NothingLive, _environment,
            new FakeProcessRunner(), FakeProcessInspector.NothingRunning, scanner);
    }

    private BuildDirectoryProvider Python(
        IDirectoryScanner? scanner = null, ILiveTreeInspector? live = null, IVolumeInventory? volumes = null)
    {
        scanner ??= new FakeDirectoryScanner();

        return new PythonVirtualEnvironmentProvider(
            _roots, OverVolumes(scanner, volumes), live ?? FakeLiveTreeInspector.NothingLive, _environment,
            new FakeProcessRunner(), FakeProcessInspector.NothingRunning, scanner);
    }

    private BuildDirectoryProvider Unreal(
        IDirectoryScanner? scanner = null, ILiveTreeInspector? live = null, IVolumeInventory? volumes = null)
    {
        scanner ??= new FakeDirectoryScanner();

        return new UnrealIntermediateProvider(
            _roots, OverVolumes(scanner, volumes), live ?? FakeLiveTreeInspector.NothingLive, _environment,
            new FakeProcessRunner(), FakeProcessInspector.NothingRunning, scanner);
    }

    private BuildDirectoryProvider Godot(
        IDirectoryScanner? scanner = null, ILiveTreeInspector? live = null, IVolumeInventory? volumes = null)
    {
        scanner ??= new FakeDirectoryScanner();

        return new GodotImportCacheProvider(
            _roots, OverVolumes(scanner, volumes), live ?? FakeLiveTreeInspector.NothingLive, _environment,
            new FakeProcessRunner(), FakeProcessInspector.NothingRunning, scanner);
    }

    /// <summary>
    /// A discovery over volumes a test states rather than over the developer's own. An inventory
    /// reporting nothing is "nothing was measured", which is what every test here but one wants: the
    /// scratch tree is searched whatever the machine running the suite has mounted.
    /// </summary>
    private static SourceDirectoryDiscovery OverVolumes(IDirectoryScanner scanner, IVolumeInventory? volumes) =>
        new(scanner, volumes ?? new FakeVolumeInventory());

}
