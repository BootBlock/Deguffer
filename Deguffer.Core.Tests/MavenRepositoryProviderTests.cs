using Deguffer.Core.Execution;
using Deguffer.Core.Exploring.Acting;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// Maven names the one directory it removes rather than listing the root that holds it, so §5.2 is
/// enforced the way the declared-path providers enforce it: there is no enumeration through which
/// an unnamed sibling could be reached at all. What that has to be shown to mean is that the
/// credentials in <c>settings.xml</c>, the master password beside it and anything else in the root
/// are all still there after a run — which
/// <see cref="ExecutingRemovesTheRepositoryAndLeavesTheRestOfTheRootStanding"/> executes a plan to
/// establish.
/// </summary>
public sealed class MavenRepositoryProviderTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;

    public MavenRepositoryProviderTests() => _environment = new FakeUserEnvironment(_temp.Path);

    public void Dispose() => _temp.Dispose();

    private MavenRepositoryProvider CreateProvider(IVolumeInventory? volumes = null) =>
        new(_environment, new FakeProcessRunner(), FakeProcessInspector.NothingRunning, volumes: volumes ?? new FakeVolumeInventory());

    private string Home => Path.Combine(_environment.UserProfile, ".m2");

    private string DefaultRepository => Path.Combine(Home, "repository");

    private static string Populate(string directory, int bytes = 4096)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "artefact.jar"), new byte[bytes]);
        return directory;
    }

    /// <summary>
    /// A repository as Maven lays one out, for a folder the settings move it to: one artifact, filed by
    /// group, artifact and version, with its .pom and the record of where it came from.
    /// </summary>
    private static string PopulateRepository(string directory, int bytes = 4096)
    {
        var version = Path.Combine(directory, "org", "example", "library", "1.0");
        Directory.CreateDirectory(version);
        File.WriteAllText(Path.Combine(version, "library-1.0.pom"), "<project />");
        File.WriteAllText(Path.Combine(version, "_remote.repositories"), "library-1.0.pom>central=");
        File.WriteAllBytes(Path.Combine(version, "library-1.0.jar"), new byte[bytes]);
        return directory;
    }

    /// <summary>A settings file, in Maven's own namespace, optionally naming a local repository.</summary>
    private string WriteSettings(string? localRepository = null)
    {
        var element = localRepository is null
            ? string.Empty
            : $"  <localRepository>{localRepository}</localRepository>\n";

        var settings = Path.Combine(Home, "settings.xml");
        Directory.CreateDirectory(Home);
        File.WriteAllText(
            settings,
            "<settings xmlns=\"http://maven.apache.org/SETTINGS/1.0.0\">\n"
            + element
            + "  <servers><server><id>internal</id><username>ci</username></server></servers>\n"
            + "</settings>\n");

        return settings;
    }

    [Fact]
    public async Task ReportsNotPresentWhenMavenHasNeverRun()
    {
        var provider = CreateProvider();

        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        Assert.True(plan.IsEmpty);
        Assert.Equal(0, plan.EstimatedBytes);
    }

    /// <summary>
    /// A settings file with no repository beside it is a configured machine that has never resolved
    /// anything. Reading the root as presence would offer a row the plan has nothing to say about.
    /// </summary>
    [Fact]
    public async Task AConfiguredRootWithNoRepositoryIsNotPresence()
    {
        WriteSettings();

        Assert.False(await CreateProvider().IsPresentAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// A settings file Windows will not describe may move the repository somewhere else. Read as
    /// absent, it was "no override": the row was not drawn, or the default was offered with nothing
    /// said about the repository the settings name. The sentence must not say the file could not be
    /// read, because nothing established that it is there.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SettingsWindowsWillNotDescribeAreSaidToBeUnreached(bool defaultRepositoryOnDisk)
    {
        if (defaultRepositoryOnDisk)
        {
            PopulateRepository(DefaultRepository);
        }

        var settings = WriteSettings(Path.Combine(_temp.Path, "elsewhere", "repository"));

        using var denied = DeniedDirectory.WithUnreadableFile(settings);

        var provider = CreateProvider();
        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(defaultRepositoryOnDisk ? [DefaultRepository] : [], plan.TargetedPaths);
        Assert.True(plan.HasUnreadableRoot);
        Assert.Contains(plan.Notes, n =>
            n.Severity == PlanNoteSeverity.Warning
            && n.Message.StartsWith($"Windows would not say whether your Maven settings file is at '{settings}'", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Notes, n => n.Message.Contains("has not downloaded anything", StringComparison.Ordinal));
    }

    /// <summary>
    /// A settings file that is there and will not be read may move the repository just as well, so it
    /// is said by name. Read as "no override", the plan said Maven had downloaded nothing.
    /// </summary>
    [Fact]
    public async Task SettingsThatWillNotBeReadAreSaidToBeUnread()
    {
        var settings = WriteSettings(Path.Combine(_temp.Path, "elsewhere", "repository"));

        using var held = new FileStream(settings, FileMode.Open, FileAccess.Read, FileShare.None);

        var provider = CreateProvider();
        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.True(plan.HasUnreadableRoot);
        Assert.Contains(plan.Notes, n =>
            n.Severity == PlanNoteSeverity.Warning
            && n.Message.StartsWith($"Deguffer could not read your Maven settings file at '{settings}'", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Notes, n => n.Message.Contains("has not downloaded anything", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PlansTheRepositoryAndNeverTheRootThatHoldsIt()
    {
        Populate(DefaultRepository);
        WriteSettings();

        var provider = CreateProvider();
        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([DefaultRepository], plan.TargetedPaths);
        Assert.DoesNotContain(Home, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(plan.ProtectedPaths, p =>
            p.Path.Equals(Home, StringComparison.OrdinalIgnoreCase) && p.PresenceBefore is PathPresence.Present);
    }

    /// <summary>
    /// The §5.2 trap the survey names verbatim. Both files hold credentials, both sit in the root,
    /// and both are asserted to survive rather than merely being left out of the plan.
    /// </summary>
    [Fact]
    public async Task NeverPlansTheServerCredentialsOrTheMasterPassword()
    {
        Populate(DefaultRepository);
        var settings = WriteSettings();
        var security = Path.Combine(Home, "settings-security.xml");
        File.WriteAllText(security, "<settingsSecurity><master>{redacted}</master></settingsSecurity>");

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        foreach (var file in (string[])[settings, security])
        {
            Assert.DoesNotContain(file, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
            Assert.All(plan.TargetedPaths, path => Assert.False(
                IsAtOrUnder(file, path), $"{path} would have taken {Path.GetFileName(file)} with it."));

            Assert.Contains(plan.ProtectedPaths, p =>
                p.Path.Equals(file, StringComparison.OrdinalIgnoreCase) && p.PresenceBefore is PathPresence.Present);
        }
    }

    [Fact]
    public async Task HonoursALocalRepositoryConfiguredInSettingsXml()
    {
        var moved = PopulateRepository(Path.Combine(_temp.Path, "shared", "m2-repository"));
        WriteSettings(moved);

        var provider = CreateProvider();
        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([moved], plan.TargetedPaths);
        Assert.DoesNotContain(DefaultRepository, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CleanedPlacesCoverTheDefaultRepositoryThePlanCleans()
    {
        Populate(DefaultRepository);
        WriteSettings();

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider()));
    }

    [Fact]
    public async Task CleanedPlacesCoverARepositoryTheSettingsMoveElsewhere()
    {
        var moved = PopulateRepository(Path.Combine(_temp.Path, "shared", "m2-repository"));
        WriteSettings(moved);

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider()));
    }

    /// <summary>
    /// A settings file naming one of the account's own folders as the repository. The repository is
    /// removed whole, so this would take all of the Desktop or Downloads, and §5.6 protected only the
    /// profile above it. The folder is laid out exactly as Maven lays one out, so nothing but the
    /// account-folder refusal can be what keeps it.
    /// </summary>
    [Theory]
    [InlineData("Desktop")]
    [InlineData("Documents")]
    [InlineData("Downloads")]
    public async Task NeverTargetsOneOfTheAccountsOwnFoldersTheSettingsNameAsTheRepository(string name)
    {
        var folder = PopulateRepository(Path.Combine(_environment.UserProfile, name));
        WriteSettings("${user.home}/" + name);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p =>
            p.Path.Equals(folder, StringComparison.OrdinalIgnoreCase) && p.PresenceBefore is PathPresence.Present);
        Assert.Contains(plan.Notes, n =>
            n.Message.Contains(folder, StringComparison.OrdinalIgnoreCase)
            && n.Message.Contains("one of your own folders", StringComparison.Ordinal));
    }

    /// <summary>
    /// The same refusal for a folder Windows is built out of, answered from the directories the
    /// provider was handed rather than the machine it runs on.
    /// </summary>
    [Fact]
    public async Task NeverTargetsAFolderWindowsIsBuiltOutOfTheSettingsNameAsTheRepository()
    {
        var system = new FakeSystemDirectories(Path.Combine(_temp.Path, "machine"));
        var programFiles = PopulateRepository(system.ProgramFiles);
        WriteSettings(programFiles);

        var plan = await new MavenRepositoryProvider(
                _environment, new FakeProcessRunner(), FakeProcessInspector.NothingRunning, system: system)
            .PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.Contains(plan.Notes, n =>
            n.Message.Contains(programFiles, StringComparison.OrdinalIgnoreCase)
            && n.Message.Contains("a folder Windows is built out of", StringComparison.Ordinal));
    }

    /// <summary>
    /// A folder the settings name is Maven's only if Maven filled it: a folder per group, artifact
    /// and version holding the artifact's .pom, and nothing at the top but folders. Anything else is
    /// somebody's, and the repository is removed whole.
    /// </summary>
    [Theory]
    [InlineData(false, "nothing in it is laid out as Maven lays out an artifact")]
    [InlineData(true, "'notes.txt' is in it")]
    public async Task LeavesAMovedRepositoryAloneUnlessItIsLaidOutAsMavenLaysOneOut(bool laidOut, string reason)
    {
        var moved = Path.Combine(_temp.Path, "shared", "projects");

        if (laidOut)
        {
            PopulateRepository(moved);
            File.WriteAllText(Path.Combine(moved, "notes.txt"), "mine");
        }
        else
        {
            Populate(Path.Combine(moved, "website", "src"));
        }

        WriteSettings(moved);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(moved, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.Notes, n =>
            n.Message.Contains(moved, StringComparison.OrdinalIgnoreCase)
            && n.Message.Contains(reason, StringComparison.Ordinal));
    }

    /// <summary>
    /// Maven run with <c>-llr</c> keeps no record of where an artifact came from, and the metadata in
    /// the artifact's folder says the same thing in its place.
    /// </summary>
    [Fact]
    public async Task TakesAMovedRepositoryWhoseArtifactsCarryMetadataInsteadOfARecord()
    {
        var moved = Path.Combine(_temp.Path, "shared", "m2-repository");
        var artifact = Path.Combine(moved, "org", "example", "library");
        Populate(Path.Combine(artifact, "1.0"));
        File.WriteAllText(Path.Combine(artifact, "1.0", "library-1.0.pom"), "<project />");
        File.WriteAllText(Path.Combine(artifact, "maven-metadata-central.xml"), "<metadata />");
        WriteSettings(moved);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([moved], plan.TargetedPaths);
    }

    /// <summary>
    /// The one property Maven interpolation idiom this resolves, because writing the settings file
    /// portably is the common reason to use it at all.
    /// </summary>
    [Fact]
    public async Task ResolvesTheUserHomePropertyInAConfiguredPath()
    {
        var moved = PopulateRepository(Path.Combine(_environment.UserProfile, "m2-repository"));
        WriteSettings("${user.home}/m2-repository");

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([moved], plan.TargetedPaths);
    }

    /// <summary>
    /// §5.2. A configured value naming the Maven home, or anything above it, would make the tool
    /// root the target — and the same plan would delete <c>.m2</c> while asserting that the
    /// <c>settings.xml</c> inside it survives. Both of these are a plausible typo for the correct
    /// <c>${user.home}/.m2/repository</c>, and a settings file arrives from a dotfiles repository as
    /// often as it is typed.
    /// </summary>
    [Theory]
    [InlineData("${user.home}")]
    [InlineData("${user.home}/.m2")]
    public async Task RefusesALocalRepositoryThatWouldTakeTheMavenHomeWithIt(string configured)
    {
        Populate(DefaultRepository);
        WriteSettings(configured);

        var provider = CreateProvider();

        // The configured directory is on disk, so the row is present with nothing to reclaim — and
        // a full repository behind it would otherwise be reported as "Already clear".
        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.Contains(plan.Notes, n =>
            n.Message.Contains("holds your Maven configuration", StringComparison.Ordinal));

        // Not HasUnreadableRoot: Windows refused nothing. Deguffer refused to target the value it
        // was given, so nothing under it was examined.
        Assert.True(plan.WasNotExamined);
        Assert.False(plan.HasUnreadableRoot);
    }

    /// <summary>
    /// One level in from the guard above, and the same contradiction: the plan would target the
    /// directory it also names as a survivor, and §5.6 would report a correct run as a failure.
    /// </summary>
    [Fact]
    public async Task RefusesALocalRepositoryThatNamesSomethingItPromisesToLeaveAlone()
    {
        Populate(DefaultRepository);
        Populate(Path.Combine(Home, "wrapper", "dists"));
        WriteSettings("${user.home}/.m2/wrapper");

        var provider = CreateProvider();

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.Contains(plan.Notes, n => n.Message.Contains("'wrapper'", StringComparison.Ordinal));
        Assert.True(plan.WasNotExamined);
    }

    /// <summary>
    /// §5.2 through an alias. With a letter substituted for the profile, <c>.m2</c> below it is the
    /// Maven home and <c>.m2\wrapper</c> is a folder in it the plan promises to leave alone, though
    /// neither text names the home. The negative, a repository reached the same way, is the test after
    /// this one (§5.6).
    /// </summary>
    /// <param name="named">The folder the settings name, below the letter.</param>
    [Theory]
    [InlineData(".m2", "holds your Maven configuration")]
    [InlineData("", "holds your Maven configuration")]
    [InlineData(@".m2\wrapper", "'wrapper'")]
    public async Task RefusesALocalRepositoryThatNamesTheMavenHomeThroughASubstitutedLetter(string named, string refusal)
    {
        var letter = UnmappedDriveLetter.Any();
        Populate(DefaultRepository);
        Populate(Path.Combine(Home, "wrapper", "dists"));
        WriteSettings(Path.Join(letter, named));

        var plan = await CreateProvider(new FakeVolumeInventory().Substituting(letter, _environment.UserProfile)).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.Contains(plan.Notes, n => n.Message.Contains(refusal, StringComparison.Ordinal));
        Assert.True(plan.WasNotExamined);
    }

    /// <summary>
    /// The negative beside the refusal above: a repository named through the same letter, in the home
    /// or beside it, is not refused as the home's own (§5.6). The machine has nothing at the letter, so
    /// nothing is measured there, and only the refusal is asked about.
    /// </summary>
    /// <param name="named">The folder the settings name, below the letter.</param>
    [Theory]
    [InlineData(@".m2\repository")]
    [InlineData("maven-repository")]
    public async Task DoesNotRefuseARepositoryNamedThroughASubstitutedLetterAsTheMavenHome(string named)
    {
        var letter = UnmappedDriveLetter.Any();
        Populate(DefaultRepository);
        WriteSettings(Path.Join(letter, named));

        var plan = await CreateProvider(new FakeVolumeInventory().Substituting(letter, _environment.UserProfile)).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(plan.Notes, n => n.Message.Contains("holds your Maven configuration", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Notes, n => n.Message.Contains("in your Maven home", StringComparison.Ordinal));
    }

    /// <summary>
    /// The device-namespace form of the same value. It is fully qualified, so it reaches the guard,
    /// and it would compare equal to nothing unless the prefix comes off first.
    /// </summary>
    [Fact]
    public async Task RefusesTheMavenHomeWrittenInTheDeviceNamespace()
    {
        Populate(DefaultRepository);
        WriteSettings(@"\\?\" + Home);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.True(plan.WasNotExamined);
    }

    /// <summary>
    /// A trailing separator makes the leaf name empty, and a location with an empty relative path
    /// resolves back to the root that holds it — so the plan would target the very directory it also
    /// asserts must survive, and §5.6 would report a correct run as a failure.
    /// </summary>
    [Fact]
    public async Task NormalisesAConfiguredRepositoryThatEndsInASeparator()
    {
        var moved = PopulateRepository(Path.Combine(_temp.Path, "shared", "m2-repository"));
        WriteSettings(moved + Path.DirectorySeparatorChar);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([moved], plan.TargetedPaths);
        Assert.DoesNotContain(plan.ProtectedPaths, p =>
            p.Path.Equals(moved, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A relative or otherwise unresolvable value names a directory Deguffer cannot place, and
    /// reaching into one nobody pointed at is the guess §5.2 forbids.
    /// </summary>
    [Fact]
    public async Task OffersNothingWhenTheConfiguredRepositoryIsNotAFullPath()
    {
        Populate(DefaultRepository);
        WriteSettings("${settings.localRepository}/artifacts");

        var provider = CreateProvider();

        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        Assert.True(plan.IsEmpty);
        Assert.Contains(plan.Notes, n => n.Message.Contains("not a full path", StringComparison.Ordinal));
    }

    /// <summary>
    /// Even with the repository moved away, the credentials are still in <c>.m2</c> and are still
    /// what §5.6 has to have subjects for. That is the second declared root, which names no location
    /// at all.
    /// </summary>
    [Fact]
    public async Task StillAssertsTheCredentialsWhenTheRepositoryHasMovedElsewhere()
    {
        var moved = PopulateRepository(Path.Combine(_temp.Path, "shared", "m2-repository"));
        var settings = WriteSettings(moved);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.ProtectedPaths, p =>
            p.Path.Equals(settings, StringComparison.OrdinalIgnoreCase) && p.PresenceBefore is PathPresence.Present);
        Assert.Contains(plan.ProtectedPaths, p =>
            p.Path.Equals(Home, StringComparison.OrdinalIgnoreCase) && p.PresenceBefore is PathPresence.Present);
    }

    /// <summary>
    /// §7's age column is deliberately blank here. A repository nests by group, artifact and version
    /// before it reaches a file, so its top level moves only when a whole new group first appears —
    /// and a repository built against every day would report as years old, which is backwards for
    /// the one thing an age is read for.
    /// </summary>
    [Fact]
    public async Task ReportsNoAgeForARepositoryBecauseItsTopLevelDoesNotMoveWithUse()
    {
        Populate(DefaultRepository);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Null(Assert.Single(plan.Steps).LastWritten);
    }

    [Theory]
    [MemberData(nameof(DirectoryLink.Kinds), MemberType = typeof(DirectoryLink))]
    public async Task DeclinesARepositoryThatIsALinkToSomewhereElse(DirectoryLinkKind kind)
    {
        var outside = Populate(Path.Combine(_temp.Path, "elsewhere"));
        Directory.CreateDirectory(Home);
        DirectoryLink.Create(kind, DefaultRepository, outside);

        var provider = CreateProvider();

        // The probe follows the link, so the row is present with nothing to reclaim. The whole
        // repository sits on the far side, and "Already clear" about it is the claim
        // CleanupPlan.WasNotExamined exists to stop.
        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.Contains(plan.Notes, n => n.Message.Contains("link to somewhere else", StringComparison.Ordinal));
        Assert.True(Directory.Exists(outside));
        Assert.True(plan.WasNotExamined);
        Assert.False(plan.HasUnreadableRoot);
    }

    /// <summary>
    /// A Maven coordinate becomes a directory per group segment, so a deeply nested group passes
    /// <c>MAX_PATH</c> without trying. Both halves of the provider's work are put over such a tree:
    /// the artefact is measured, and then reclaimed.
    ///
    /// Reach and removal are all it shows. .NET prepends <c>\\?\</c> to a path of 260 characters or
    /// more before Win32 sees it, so nothing here would change if Core stopped doing so —
    /// <see cref="LongPathTests.TheRuntimeStillReachesPastMaxPathWithoutOurPrefix"/> guards that
    /// assumption, and the form assertions on the removal seams are where §6.3 is established.
    /// </summary>
    [Fact]
    public async Task ReachesAnArtefactBeyondMaxPath()
    {
        Directory.CreateDirectory(DefaultRepository);

        var deep = DefaultRepository;
        while (deep.Length < 400)
        {
            deep = Path.Combine(deep, new string('g', 40));
        }

        Directory.CreateDirectory(LongPath.Extended(deep));
        File.WriteAllBytes(LongPath.Extended(Path.Combine(deep, "artefact.jar")), new byte[8192]);

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(8192, plan.EstimatedBytes);

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(8192, result.BytesReclaimed);
        Assert.False(Directory.Exists(LongPath.Extended(deep)));
    }

    /// <summary>
    /// §5.6, executed rather than asserted on paper. The unnamed neighbour matters as much as the
    /// named ones: a rule that removed the root would take a directory nothing in this provider ever
    /// mentions, and only running it shows that it does not.
    /// </summary>
    [Fact]
    public async Task ExecutingRemovesTheRepositoryAndLeavesTheRestOfTheRootStanding()
    {
        Populate(DefaultRepository);
        var settings = WriteSettings();
        var wrapper = Populate(Path.Combine(Home, "wrapper", "dists"));
        var stray = Populate(Path.Combine(Home, "something-else"));

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.True(result.BytesReclaimed > 0);
        Assert.False(Directory.Exists(DefaultRepository));

        Assert.True(Directory.Exists(Home));
        Assert.True(File.Exists(settings));
        Assert.True(Directory.Exists(wrapper));
        Assert.True(Directory.Exists(stray));

        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    [Fact]
    public async Task VerificationFailsLoudlyIfTheSettingsFileVanished()
    {
        Populate(DefaultRepository);
        var settings = WriteSettings();

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        // Simulate the over-broad rule §5.6 exists to catch.
        File.Delete(settings);

        var verification = await provider.VerifyAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.False(verification.Passed);
        Assert.Contains(verification.Failures, c => c.Subject.Equals(settings, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The settings file is edited by hand and by every IDE, so a rescan has to read it again rather
    /// than measure a directory Maven has stopped filling.
    /// </summary>
    [Fact]
    public async Task ReadsTheSettingsFileAgainAfterAnInvalidation()
    {
        Populate(DefaultRepository);
        var moved = PopulateRepository(Path.Combine(_temp.Path, "shared", "m2-repository"));

        var provider = CreateProvider();
        Assert.Equal([DefaultRepository], (await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).TargetedPaths);

        WriteSettings(moved);
        provider.InvalidateCaches();

        Assert.Equal([moved], (await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).TargetedPaths);
    }

    [Fact]
    public async Task WarnsWhenAJavaProcessIsHoldingTheRepositoryOpen()
    {
        Populate(DefaultRepository);

        var provider = new MavenRepositoryProvider(
            _environment, new FakeProcessRunner(), new FakeProcessInspector("java"));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.Notes, n => n.Severity == PlanNoteSeverity.Warning);
    }

    private static bool IsAtOrUnder(string candidate, string ancestor) =>
        candidate.Equals(ancestor, StringComparison.OrdinalIgnoreCase) ||
        candidate.StartsWith(ancestor + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// §7.1 over the directory holding a repository <c>settings.xml</c> moved out of <c>.m2</c>. The
    /// plan asserts that directory survives and nothing else in it, so Explore refuses the
    /// directory itself and leaves what is inside it ordinary, the repository included.
    /// </summary>
    [Fact]
    public async Task ExploreRefusesTheFolderHoldingARelocatedRepository()
    {
        var container = Path.Combine(_environment.UserProfile, "build-tools");
        var repository = PopulateRepository(Path.Combine(container, "maven-repo"));
        var neighbour = Populate(Path.Combine(container, "other-tool"));
        WriteSettings(repository);

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        var policy = await ExploreActionPolicy.ForAsync(
            new FakeSystemDirectories(_temp.Path), _environment, new FakeVolumeInventory(), [provider], TestContext.Current.CancellationToken);

        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(container, StringComparison.OrdinalIgnoreCase));

        Assert.False(policy.MayRemove(container).IsAllowed);
        Assert.True(policy.MayRemove(neighbour).IsAllowed);
        Assert.True(policy.MayRemove(repository).IsAllowed);
    }

    /// <summary>
    /// A repository directly in the profile makes the profile its container. Explore refuses the
    /// profile anyway, and must not refuse the rest of what is in it because Maven's repository sits
    /// there too.
    /// </summary>
    [Fact]
    public async Task ARepositoryInTheProfileLeavesTheRestOfTheProfileOrdinary()
    {
        var repository = PopulateRepository(Path.Combine(_environment.UserProfile, "maven-repo"));
        var documents = Populate(Path.Combine(_environment.UserProfile, "Documents"));
        WriteSettings(repository);

        var policy = await ExploreActionPolicy.ForAsync(
            new FakeSystemDirectories(_temp.Path), _environment, new FakeVolumeInventory(), [CreateProvider()], TestContext.Current.CancellationToken);

        Assert.True(policy.MayRemove(documents).IsAllowed);
        Assert.True(policy.MayRemove(repository).IsAllowed);
    }

    /// <summary>
    /// A setting the plan leaves unexamined declares nothing, because the plan protects nothing
    /// there. Among these is the setting that names the file holding the master password.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("settings-security.xml")]
    [InlineData("wrapper")]
    public async Task DeclaresNothingForARepositoryThePlanLeavesAlone(string named)
    {
        WriteSettings(Path.Combine(Home, named));

        var provider = CreateProvider();

        Assert.Empty((await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).TargetedPaths);
        Assert.Empty(await provider.DiscoverToolRootsAsync(TestContext.Current.CancellationToken));
    }
}
