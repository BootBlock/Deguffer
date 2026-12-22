using Deguffer.Core.Execution;
using Deguffer.Core.Exploring.Acting;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The first provider whose targets are decided by reading another tool's own index, and the first
/// whose root is shared by every application of a kind rather than owned by one.
///
/// <para>Three things have to hold. The staging folder gives up only the directories Squirrel's own
/// name generator produced, and a directory something is installing through is refused rather than
/// warned about. The packages folder gives up only what the application's index has stopped naming,
/// never the index itself — a shortcut reads that file to decide which build to launch — and never
/// a package for a build newer than the one installed, which is a download in progress. And an
/// index that cannot be read leaves the whole folder alone.</para>
/// </summary>
public sealed class SquirrelStagingProviderTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;

    public SquirrelStagingProviderTests() => _environment = new FakeUserEnvironment(_temp.Path);

    public void Dispose() => _temp.Dispose();

    /// <summary>Squirrel's shared staging folder, where it sits when nothing has moved it.</summary>
    private string StagingRoot =>
        Path.Combine(_environment.LocalAppData, SquirrelDiscovery.StagingDirectoryName);

    private SquirrelStagingProvider CreateProvider(ILiveTreeInspector? liveTrees = null, IVolumeInventory? volumes = null) =>
        new(
            _environment,
            liveTrees: liveTrees ?? FakeLiveTreeInspector.NothingLive,
            runner: new FakeProcessRunner(),
            inspector: FakeProcessInspector.NothingRunning,
            volumes: volumes);

    /// <summary>A directory with a file in it, so it measures above zero and is selectable.</summary>
    private static string Populate(string path)
    {
        Directory.CreateDirectory(path);
        File.WriteAllBytes(Path.Combine(path, "data.bin"), new byte[4096]);
        return path;
    }

    /// <summary>
    /// An application Squirrel installed: the updater it puts beside every one, and a directory per
    /// build. Both halves are needed — the provider treats neither alone as an installation.
    /// </summary>
    private string CreateApplication(string name, params string[] versions)
    {
        var root = Path.Combine(_environment.LocalAppData, name);
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, SquirrelDiscovery.UpdaterName), new byte[64]);

        foreach (var version in versions)
        {
            Populate(Path.Combine(root, "app-" + version));
        }

        return root;
    }

    /// <summary>
    /// A packages folder holding <paramref name="files"/>, with an index naming
    /// <paramref name="indexed"/>. The index is written in Squirrel's own format, because a provider
    /// that only read a format nobody writes would find nothing on every real machine.
    /// </summary>
    private static string CreatePackages(string root, string[] indexed, params string[] files)
    {
        var packages = Path.Combine(root, SquirrelDiscovery.PackagesDirectoryName);
        Directory.CreateDirectory(packages);

        foreach (var file in files)
        {
            File.WriteAllBytes(Path.Combine(packages, file), new byte[2048]);
        }

        File.WriteAllText(
            Path.Combine(packages, SquirrelReleaseIndex.FileName),
            string.Join("\n", indexed.Select(f => $"{new string('A', 40)} {f} 2048")));

        return packages;
    }

    [Fact]
    public async Task ReportsNotPresentOnAMachineWithNoSquirrelApplication()
    {
        var provider = CreateProvider();

        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));
        Assert.True((await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).IsEmpty);
    }

    /// <summary>
    /// The staging folder, with the logs and the installer state Squirrel leaves beside its unpacked
    /// directories. Only the unpacked directories go, and the rest is asserted rather than omitted.
    /// </summary>
    [Fact]
    public async Task PlansTheUnpackedDirectoriesAndNothingElseInTheStagingFolder()
    {
        var first = Populate(Path.Combine(StagingRoot, "tempa"));
        var second = Populate(Path.Combine(StagingRoot, "tempb"));
        var unrecognised = Populate(Path.Combine(StagingRoot, "notes"));

        File.WriteAllText(Path.Combine(StagingRoot, "SquirrelSetup.log"), "log");
        File.WriteAllText(Path.Combine(StagingRoot, "setup.json"), "{}");

        var provider = CreateProvider();
        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(
            new[] { first, second }.Order(StringComparer.OrdinalIgnoreCase),
            plan.TargetedPaths.Order(StringComparer.OrdinalIgnoreCase));

        Assert.Equal(SafetyTier.RegenerableCache, plan.Tier);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == unrecognised && p.PresenceBefore is PathPresence.Present);
    }

    /// <summary>
    /// §5.2's dangerous direction is an unknown thing treated as safe. A name Squirrel's generator
    /// hands out is the prefix and a single character from its own alphabet, so a bare <c>temp</c>,
    /// a numbered one, a differently cased one and every ordinary word beginning "temp" are all
    /// somebody else's directory.
    /// </summary>
    [Theory]
    [InlineData("temp")]
    [InlineData("temp1")]
    [InlineData("TEMPA")]
    [InlineData("tempa-old")]
    [InlineData("logs")]
    // Ordinary words beginning "temp". The generator hands out the first free name, so it produces
    // a one-character suffix until 360 directories exist at once — a longer run of Latin letters is
    // an English word, and under a SQUIRREL_TEMP pointed at a shared folder these are somebody's.
    [InlineData("templates")]
    [InlineData("temporary")]
    [InlineData("tempdata")]
    public async Task AnUnrecognisedNeighbourInTheStagingFolderIsNeverATarget(string name)
    {
        Populate(Path.Combine(StagingRoot, "tempz"));

        var neighbour = Populate(Path.Combine(StagingRoot, name));

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(neighbour, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.True(Directory.Exists(neighbour), $"{neighbour} was removed");
    }

    /// <summary>
    /// The packages folder against its own index: the one it still names stays, and the one it has
    /// stopped naming goes. This is the whole of what makes the folder safe to reach into.
    /// </summary>
    [Fact]
    public async Task PlansOnlyThePackagesTheApplicationsIndexNoLongerNames()
    {
        var root = CreateApplication("Chatterbox", "1.0.9254");
        var packages = CreatePackages(
            root,
            ["Chatterbox-1.0.9254-full.nupkg"],
            "Chatterbox-1.0.9254-full.nupkg",
            "Chatterbox-1.0.9007-full.nupkg");

        var provider = CreateProvider();
        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(
            Path.Combine(packages, "Chatterbox-1.0.9007-full.nupkg"),
            Assert.Single(plan.TargetedPaths));

        // §7's age column. It comes from the enumeration that found the file rather than from a
        // second look, so it can never be the start of the Windows epoch for a package the
        // updater's own prune removed while the scan was reading the folder.
        var step = Assert.Single(plan.Steps);
        Assert.NotNull(step.LastWritten);
        Assert.True(step.LastWritten > new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    }

    /// <summary>
    /// Two of everything, because a sentence that reads correctly only on a machine with one of
    /// something is the defect this project has met before. Both counts are written out rather than
    /// switched on a verb, so the plural form is a real sentence.
    /// </summary>
    [Fact]
    public async Task TheSentenceAboutSeveralApplicationsIsGrammatical()
    {
        foreach (var name in new[] { "Chatterbox", "Notepad" })
        {
            var root = CreateApplication(name, "1.0.0");
            Populate(Path.Combine(root, "app-1.1.0-beta1"));
            CreatePackages(root, [$"{name}-1.0.0-full.nupkg"], $"{name}-1.0.0-full.nupkg");
        }

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(
            plan.Notes,
            n => n.Message.Contains("which builds are installed", StringComparison.Ordinal)
                && n.Message.Contains("comparison with them", StringComparison.Ordinal));
    }

    /// <summary>
    /// The <c>steamapps\downloading</c> trap, in Squirrel's own shape: an update is written into the
    /// packages folder <em>before</em> the index is rewritten, so a package the index does not name
    /// is not automatically debris. The version decides, and nothing newer than the installed build
    /// is ever offered.
    /// </summary>
    [Fact]
    public async Task APackageForABuildNewerThanTheInstalledOneIsLeftAlone()
    {
        var root = CreateApplication("Chatterbox", "1.0.9254");
        var packages = CreatePackages(
            root,
            ["Chatterbox-1.0.9254-full.nupkg"],
            "Chatterbox-1.0.9254-full.nupkg",
            "Chatterbox-1.0.9300-full.nupkg");

        var downloading = Path.Combine(packages, "Chatterbox-1.0.9300-full.nupkg");

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == downloading && p.PresenceBefore is PathPresence.Present);

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.True(File.Exists(downloading), $"{downloading} was removed");
    }

    /// <summary>
    /// An update that stopped while it unpacked, with its package downloaded. Taking the unfinished
    /// build as the installed one makes that package look spent — neither newer than the build nor
    /// named by an index the updater had not yet rewritten — so the package the update is applied
    /// from was offered beside a genuinely spent one.
    /// </summary>
    [Fact]
    public async Task AnUnfinishedUpdateLeavesEveryPackageAlone()
    {
        var root = CreateApplication("Chatterbox", "1.5.0", "2.0.0");
        File.WriteAllText(Path.Combine(root, "app-2.0.0", SquirrelDiscovery.UnfinishedMarkerName), string.Empty);

        var packages = CreatePackages(
            root,
            ["Chatterbox-1.5.0-full.nupkg"],
            "Chatterbox-1.5.0-full.nupkg",
            "Chatterbox-2.0.0-full.nupkg",
            "Chatterbox-1.0.0-full.nupkg");

        string[] files =
        [
            Path.Combine(packages, "Chatterbox-2.0.0-full.nupkg"),
            Path.Combine(packages, "Chatterbox-1.5.0-full.nupkg"),
            Path.Combine(packages, "Chatterbox-1.0.0-full.nupkg"),
            Path.Combine(packages, SquirrelReleaseIndex.FileName),
        ];

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.True(plan.WasNotExamined);
        Assert.Contains(plan.Notes, n => n.Message.Contains("which build is installed", StringComparison.Ordinal));
        Assert.Contains(plan.ProtectedPaths, p => p.Path == packages && p.PresenceBefore is PathPresence.Present);

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.All(files, f => Assert.True(File.Exists(f), $"{f} was removed"));
        Assert.All(
            new[] { "app-1.5.0", "app-2.0.0" }.Select(b => Path.Combine(root, b)),
            b => Assert.True(Directory.Exists(b), $"{b} was removed"));
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// An index Windows would not describe is not known to be there, so the sentence about it may not
    /// say it was read and failed — and nothing in the folder is offered, as for any index not read.
    /// </summary>
    [Fact]
    public async Task AnIndexWindowsWillNotDescribeIsNamedAndLeavesEveryPackageAlone()
    {
        var root = CreateApplication("Chatterbox", "1.0.9254");
        var packages = CreatePackages(
            root,
            ["Chatterbox-1.0.9254-full.nupkg"],
            "Chatterbox-1.0.9254-full.nupkg",
            "Chatterbox-1.0.9007-full.nupkg");

        var index = Path.Combine(packages, SquirrelReleaseIndex.FileName);
        var spent = Path.Combine(packages, "Chatterbox-1.0.9007-full.nupkg");

        var provider = CreateProvider();
        CleanupPlan plan;

        using (DeniedDirectory.WithUnreadableFile(index))
        {
            plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        }

        Assert.Empty(plan.TargetedPaths);
        Assert.True(plan.WasNotExamined);
        Assert.Contains(plan.Notes, n => n.Message.StartsWith(
            $"Windows would not say whether Chatterbox's record of the packages it still needs is at '{index}'",
            StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Notes, n => n.Message.Contains("could not read the record", StringComparison.Ordinal));

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.True(File.Exists(spent), $"{spent} was removed");
    }

    /// <summary>
    /// Without the index there is no way to tell a spent package from the one the next update is
    /// built against, so nothing in the folder is offered — and the row must not read "Already
    /// clear" about a folder Deguffer declined to classify.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("this is not a release index")]
    public async Task AnIndexThatCannotBeReadLeavesEveryPackageAlone(string? contents)
    {
        var root = CreateApplication("Chatterbox", "1.0.9254");
        var packages = Path.Combine(root, SquirrelDiscovery.PackagesDirectoryName);
        Directory.CreateDirectory(packages);

        var spent = Path.Combine(packages, "Chatterbox-1.0.9007-full.nupkg");
        File.WriteAllBytes(spent, new byte[2048]);

        if (contents is not null)
        {
            File.WriteAllText(Path.Combine(packages, SquirrelReleaseIndex.FileName), contents);
        }

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.True(plan.WasNotExamined);
        Assert.Contains(plan.Notes, n => n.Message.Contains("could not read the record", StringComparison.Ordinal));

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.True(File.Exists(spent), $"{spent} was removed");
    }

    /// <summary>
    /// §5.6's negative, and the one that matters most here: the index a shortcut reads to decide
    /// which build to start, the identifier that places this machine in a staged rollout, the
    /// updater, the installed build and the package the next update is patched against all survive
    /// a run that removed a spent package and two staging directories.
    /// </summary>
    [Fact]
    public async Task TheIndexTheStagedIdentifierAndTheInstalledBuildAllSurvive()
    {
        Populate(Path.Combine(StagingRoot, "tempa"));
        Populate(Path.Combine(StagingRoot, "tempb"));

        var root = CreateApplication("Chatterbox", "1.0.9254");
        var packages = CreatePackages(
            root,
            ["Chatterbox-1.0.9254-full.nupkg"],
            "Chatterbox-1.0.9254-full.nupkg",
            "Chatterbox-1.0.9007-full.nupkg");

        File.WriteAllText(Path.Combine(packages, ".betaId"), Guid.NewGuid().ToString());

        string[] directories =
        [
            StagingRoot,
            root,
            packages,
            Path.Combine(root, "app-1.0.9254"),
        ];

        File.WriteAllText(Path.Combine(StagingRoot, "SquirrelSetup.log"), "log");
        File.WriteAllText(Path.Combine(StagingRoot, "setup.json"), "{}");

        // Files, not directories. Child classification enumerates directories, so these are only
        // ever asserted because the provider names them — the NVIDIA 'accounts' lesson.
        string[] files =
        [
            Path.Combine(StagingRoot, "SquirrelSetup.log"),
            Path.Combine(StagingRoot, "setup.json"),
            Path.Combine(root, SquirrelDiscovery.UpdaterName),
            Path.Combine(packages, SquirrelReleaseIndex.FileName),
            Path.Combine(packages, ".betaId"),
            Path.Combine(packages, "Chatterbox-1.0.9254-full.nupkg"),
        ];

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(3, plan.TargetedPaths.Count);

        foreach (var path in directories.Concat(files))
        {
            Assert.DoesNotContain(path, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
            Assert.Contains(plan.ProtectedPaths, p =>
                p.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && p.PresenceBefore is PathPresence.Present);
        }

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.All(directories, d => Assert.True(Directory.Exists(d), $"{d} was removed"));
        Assert.All(files, f => Assert.True(File.Exists(f), $"{f} was removed"));
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// §5.3, and here it is a refusal rather than a warning. Every Squirrel application shares the
    /// staging folder, so a directory being unpacked into by one application is a directory another
    /// must not remove.
    /// </summary>
    [Fact]
    public async Task AStagingDirectorySomethingIsInstallingThroughIsRefused()
    {
        var busy = Populate(Path.Combine(StagingRoot, "tempa"));
        var idle = Populate(Path.Combine(StagingRoot, "tempb"));

        var provider = CreateProvider(new FakeLiveTreeInspector(busy));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(idle, Assert.Single(plan.TargetedPaths));
        Assert.Contains(plan.ProtectedPaths, p => p.Path == busy && p.PresenceBefore is PathPresence.Present);
        Assert.Contains(plan.Notes, n => n.Message.Contains("installing or updating", StringComparison.Ordinal));

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.True(Directory.Exists(busy), $"{busy} was removed while in use");
    }

    /// <summary>
    /// An update is unpacked by the application's own <c>Update.exe</c>, or by the application
    /// itself, and both run from the installation folder rather than from the staging directory.
    /// One already running when a staging directory was last written may be writing it, so the
    /// directory is refused. One written before the program started cannot be its, and is still
    /// offered, so the rule does not hold every leftover while an application is open.
    /// </summary>
    [Theory]
    [InlineData(SquirrelDiscovery.UpdaterName)]
    [InlineData(@"app-1.0.9254\Chatterbox.exe")]
    public async Task AStagingDirectoryWrittenWhileAnInstalledApplicationsProgramRanIsRefused(string program)
    {
        var application = CreateApplication("Chatterbox", "1.0.9254");
        var busy = Populate(Path.Combine(StagingRoot, "tempa"));
        var idle = Populate(Path.Combine(StagingRoot, "tempb"));
        var started = DateTimeOffset.UtcNow.AddHours(-1);

        Written(busy, started.AddMinutes(1));
        Written(idle, started.AddHours(-1));

        var liveTrees = new FakeLiveTreeInspector().WithProgram(
            Path.GetFileNameWithoutExtension(program),
            Path.Combine(application, program),
            application,
            started: started);

        var provider = CreateProvider(liveTrees);
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(idle, Assert.Single(plan.TargetedPaths));
        Assert.Contains(plan.ProtectedPaths, p => p.Path == busy && p.PresenceBefore is PathPresence.Present);
        Assert.Contains(plan.Notes, n => n.Message.Contains("installing or updating", StringComparison.Ordinal));

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.True(Directory.Exists(busy), $"{busy} was removed while an update may have been writing it");
        Assert.True(Directory.Exists(StagingRoot), "the shared staging folder was removed");
        Assert.True(Directory.Exists(application), "the installation was removed");
        Assert.False(Directory.Exists(idle), $"{idle} was kept although it was written before anything ran");
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// A program with the updater's name running from anywhere other than an installation Deguffer
    /// found is no evidence about the staging folder. Other software ships an <c>Update.exe</c>.
    /// </summary>
    [Fact]
    public async Task AnUpdaterOutsideEveryFoundInstallationHoldsNothing()
    {
        CreateApplication("Chatterbox", "1.0.9254");
        var staging = Populate(Path.Combine(StagingRoot, "tempa"));
        var elsewhere = Path.Combine(_temp.Path, "Vendor");

        Written(staging, DateTimeOffset.UtcNow);

        var liveTrees = new FakeLiveTreeInspector().WithProgram(
            "Update",
            Path.Combine(elsewhere, SquirrelDiscovery.UpdaterName),
            elsewhere,
            started: DateTimeOffset.UtcNow.AddDays(-1));

        var plan = await CreateProvider(liveTrees).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(staging, Assert.Single(plan.TargetedPaths));
    }

    /// <summary>
    /// An installation's program whose start Windows would not give cannot be compared with the
    /// directory's last write, and "could not tell" is not "nothing is using it" (§3).
    /// </summary>
    [Fact]
    public async Task AStagingDirectoryWhoseWriterCannotBeTimedIsHeldBackAsUnchecked()
    {
        var application = CreateApplication("Chatterbox", "1.0.9254");
        var staging = Populate(Path.Combine(StagingRoot, "tempa"));

        var liveTrees = new FakeLiveTreeInspector().WithProgram(
            "Update",
            Path.Combine(application, SquirrelDiscovery.UpdaterName),
            application,
            started: null);

        var plan = await CreateProvider(liveTrees).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == staging && p.Reason == LiveTreeVeto.UncheckedReason);
    }

    /// <summary>
    /// §7.1 over a staging directory an update may be writing. Its name matches the staging pattern,
    /// so only the declaration that asks the same question as the plan keeps Explore from offering it.
    /// </summary>
    [Fact]
    public async Task ExploreRefusesAStagingDirectoryAnUpdateMayBeWriting()
    {
        var application = CreateApplication("Chatterbox", "1.0.9254");
        var busy = Populate(Path.Combine(StagingRoot, "tempa"));
        var idle = Populate(Path.Combine(StagingRoot, "tempb"));
        var started = DateTimeOffset.UtcNow.AddHours(-1);

        Written(busy, started.AddMinutes(1));
        Written(idle, started.AddHours(-1));

        var provider = CreateProvider(new FakeLiveTreeInspector().WithProgram(
            "Update",
            Path.Combine(application, SquirrelDiscovery.UpdaterName),
            application,
            started: started));

        var policy = await ExploreActionPolicy.ForAsync(
            new FakeSystemDirectories(_temp.Path), _environment, new FakeVolumeInventory(), [provider], TestContext.Current.CancellationToken);

        var refusal = policy.MayRemove(busy);
        Assert.False(refusal.IsAllowed);
        Assert.Contains("already running when it was last written", refusal.Reason, StringComparison.Ordinal);
        Assert.True(policy.MayRemove(idle).IsAllowed);
    }

    public enum WriterPlace
    {
        /// <summary>An application whose only build has a pre-release version Deguffer cannot read.</summary>
        UnreadableVersion,

        /// <summary>An application folder that holds the updater and refuses to be listed.</summary>
        UnlistedApplicationFolder,

        /// <summary>An application folder whose updater Windows will not describe.</summary>
        UndescribedUpdater,

        /// <summary>An application folder moved to another place, with a junction left behind.</summary>
        LinkedApplicationFolder,

        /// <summary>A profile whose <c>%LOCALAPPDATA%</c> refuses to be listed, with the staging folder moved out.</summary>
        UnlistedLocalAppData,

        /// <summary>An install running from one staging directory, unpacking into another.</summary>
        StagingFolder,
    }

    /// <summary>
    /// The writer folders are wider than the installations a plan may remove from, because the two
    /// lists err in opposite directions. An application discovery cannot establish is never offered,
    /// and its updater must still hold the staging directory it is writing. Each case keeps the
    /// directory written while the writer ran, and still offers the leftover written before it
    /// started (§5.6 both ways).
    /// </summary>
    [Theory]
    [InlineData(WriterPlace.UnreadableVersion)]
    [InlineData(WriterPlace.UnlistedApplicationFolder)]
    [InlineData(WriterPlace.UndescribedUpdater)]
    [InlineData(WriterPlace.LinkedApplicationFolder)]
    [InlineData(WriterPlace.UnlistedLocalAppData)]
    [InlineData(WriterPlace.StagingFolder)]
    public async Task AWriterDiscoveryCannotEstablishStillHoldsWhatItWrote(WriterPlace place)
    {
        var staging = place is WriterPlace.UnlistedLocalAppData
            ? Path.Combine(_temp.Path, "squirrel-staging")
            : StagingRoot;

        if (place is WriterPlace.UnlistedLocalAppData)
        {
            _environment.WithEnvironmentVariable(SquirrelDiscovery.StagingVariable, staging);
        }

        var busy = Populate(Path.Combine(staging, "tempb"));
        var idle = Populate(Path.Combine(staging, "tempc"));
        var application = place is WriterPlace.LinkedApplicationFolder
            ? Path.Combine(_temp.Path, "moved", "Chatterbox")
            : Path.Combine(_environment.LocalAppData, "Chatterbox");
        var program = Path.Combine(application, SquirrelDiscovery.UpdaterName);

        Directory.CreateDirectory(application);
        File.WriteAllBytes(program, new byte[64]);

        switch (place)
        {
            case WriterPlace.UnreadableVersion:
                Populate(Path.Combine(application, "app-3.0.0-beta1"));
                break;

            case WriterPlace.StagingFolder:
                program = Path.Combine(Populate(Path.Combine(staging, "tempa")), SquirrelDiscovery.UpdaterName);
                break;

            // The program reports the folder it really runs from, which is the far side of the link.
            case WriterPlace.LinkedApplicationFolder:
                Populate(Path.Combine(application, "app-1.0.9254"));
                Junction.ToDirectory(Path.Combine(_environment.LocalAppData, "Chatterbox"), application);
                break;
        }

        var started = DateTimeOffset.UtcNow.AddHours(-1);

        Written(busy, started.AddMinutes(1));
        Written(idle, started.AddHours(-1));

        if (place is WriterPlace.StagingFolder)
        {
            Written(Path.Combine(staging, "tempa"), started.AddHours(-1));
        }

        using var denied = place switch
        {
            WriterPlace.UnlistedApplicationFolder => new DeniedDirectory(application),
            WriterPlace.UndescribedUpdater => DeniedDirectory.WithUnreadableFile(program),
            WriterPlace.UnlistedLocalAppData => new DeniedDirectory(_environment.LocalAppData),
            _ => null,
        };

        // Working outside the staging folder, as a setup program started from a download does: one
        // working in it holds every directory there, and would prove nothing about the writer rule.
        var liveTrees = new FakeLiveTreeInspector().WithProgram("Update", program, _temp.Path, started: started);

        var provider = CreateProvider(liveTrees);
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(busy, plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == busy && p.PresenceBefore is PathPresence.Present);
        Assert.Contains(idle, plan.TargetedPaths);

        await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(Directory.Exists(busy), $"{busy} was removed while an update may have been writing it");
        Assert.True(Directory.Exists(staging), "the shared staging folder was removed");
        Assert.False(Directory.Exists(idle), $"{idle} was kept although it was written before anything ran");
    }

    /// <summary>
    /// A staging folder on a share is dated by the share's clock, which cannot be compared with this
    /// machine's start time for a program. With a writer running, the directory is held back as
    /// unchecked rather than compared across two clocks.
    /// </summary>
    [Fact]
    public async Task AStagingFolderOnAShareIsHeldBackWhileAWriterRuns()
    {
        var application = CreateApplication("Chatterbox", "1.0.9254");
        var staging = Populate(Path.Combine(StagingRoot, "tempa"));

        Written(staging, DateTimeOffset.UtcNow.AddDays(-1));

        var liveTrees = new FakeLiveTreeInspector().WithProgram(
            "Update",
            Path.Combine(application, SquirrelDiscovery.UpdaterName),
            application,
            started: DateTimeOffset.UtcNow);

        var volumes = new FakeVolumeInventory().With(Path.GetPathRoot(_temp.Path)!, DriveType.Network);
        var plan = await CreateProvider(liveTrees, volumes).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(staging, plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == staging && p.Reason == LiveTreeVeto.UncheckedReason);
    }

    /// <summary>Sets both of a directory's own times, which is what the staging veto compares.</summary>
    private static void Written(string directory, DateTimeOffset when)
    {
        Directory.SetCreationTimeUtc(directory, when.UtcDateTime);
        Directory.SetLastWriteTimeUtc(directory, when.UtcDateTime);
    }

    /// <summary>
    /// The single-directory machine, which is the ordinary one: everything the folder holds is in
    /// use, so the plan has no steps. The row must not read "Already clear" and must not carry a
    /// sentence saying the updater left nothing behind, beside a warning saying the opposite.
    /// </summary>
    [Fact]
    public async Task AStagingFolderWhoseEveryDirectoryIsInUseIsNotReportedAsClear()
    {
        var busy = Populate(Path.Combine(StagingRoot, "tempa"));

        var plan = await CreateProvider(new FakeLiveTreeInspector(busy)).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.True(plan.WasNotExamined);
        Assert.DoesNotContain(plan.Notes, n => n.Message.Contains("left nothing behind", StringComparison.Ordinal));
    }

    /// <summary>
    /// A check that could not run must not look like a check that found nothing (§5.5's reasoning,
    /// applied to a safeguard rather than a measurement).
    /// </summary>
    [Fact]
    public async Task AMachineWhereLivenessCannotBeEstablishedOffersNothingAndSaysSo()
    {
        var staging = Populate(Path.Combine(StagingRoot, "tempa"));

        var provider = CreateProvider(FakeLiveTreeInspector.CannotTell);
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.Contains(plan.ProtectedPaths, p => p.Path == staging && p.Reason == LiveTreeVeto.UncheckedReason);
        Assert.Contains(plan.Notes, n => n.Message.Contains("could not check", StringComparison.Ordinal));

        // §7.1: Explore refuses what the plan withholds, though the name-shaped declaration
        // recognises it.
        var policy = await ExploreActionPolicy.ForAsync(
            new FakeSystemDirectories(_temp.Path), _environment, new FakeVolumeInventory(), [provider], TestContext.Current.CancellationToken);

        Assert.False(policy.MayRemove(staging).IsAllowed);
    }

    /// <summary>
    /// A package file somebody moved onto another drive with a link. The file enumeration hands one
    /// back exactly as it hands back a file, so this is the check every other root in this provider
    /// makes, applied to the one route that ends in a deletion.
    /// </summary>
    [Fact]
    public async Task ALinkedPackageIsLeftAloneAndReported()
    {
        var root = CreateApplication("Chatterbox", "1.0.9254");
        var packages = CreatePackages(root, ["Chatterbox-1.0.9254-full.nupkg"], "Chatterbox-1.0.9254-full.nupkg");

        var outside = Path.Combine(_temp.Path, "elsewhere.nupkg");
        File.WriteAllBytes(outside, new byte[2048]);

        var link = Path.Combine(packages, "Chatterbox-1.0.9007-full.nupkg");
        SymbolicLink.ToFile(link, outside);

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.True(plan.WasNotExamined);
        Assert.Contains(plan.Notes, n => n.Message.Contains("link to somewhere else", StringComparison.Ordinal));

        Assert.True((await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken)).Succeeded);
        Assert.True(File.Exists(outside), $"{outside} was removed through the link");
    }

    /// <summary>
    /// An application whose builds could not be ordered has no installed version to compare a
    /// package against, so its packages are left alone — and the reason the user is given is that
    /// one, not the wrong one about a record Deguffer read perfectly well.
    /// </summary>
    [Fact]
    public async Task AnApplicationWhoseBuildsCannotBeOrderedKeepsItsPackagesAndIsToldWhy()
    {
        var root = CreateApplication("Chatterbox", "1.0.9254");
        Populate(Path.Combine(root, "app-1.1.0-beta1"));

        var packages = CreatePackages(
            root,
            ["Chatterbox-1.0.9254-full.nupkg"],
            "Chatterbox-1.0.9254-full.nupkg",
            "Chatterbox-1.0.9007-full.nupkg");

        var spent = Path.Combine(packages, "Chatterbox-1.0.9007-full.nupkg");

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.True(plan.WasNotExamined);
        Assert.Contains(plan.Notes, n => n.Message.Contains("which build", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Notes, n => n.Message.Contains("could not read the record", StringComparison.Ordinal));

        Assert.True((await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken)).Succeeded);
        Assert.True(File.Exists(spent), $"{spent} was removed");
    }

    /// <summary>
    /// An application folder that holds the updater and then refuses to be listed. It passes the
    /// first half of the identification test and fails the second, and the row must say so — the
    /// facts about what the sweep could not read are only known once the sweep has run, so a plan
    /// that read them too early reported the refusal as though it had not happened.
    /// </summary>
    [Fact]
    public async Task AnApplicationFolderThatWillNotBeListedIsReported()
    {
        // The staging folder exists, which is what used to let the presence probe answer true
        // without the sweep ever running.
        Populate(Path.Combine(StagingRoot, "tempa"));

        var root = Path.Combine(_environment.LocalAppData, "Chatterbox");
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, SquirrelDiscovery.UpdaterName), new byte[64]);

        using var denied = new DeniedDirectory(root);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.HasUnreadableRoot);
        Assert.Contains(plan.Notes, n => n.Message.Contains(root, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A packages folder whose index reads and whose listing is refused. Nothing in it is planned,
    /// since the packages its index no longer names were never seen, and the row names the folder
    /// rather than reading as an application with nothing to give up.
    /// </summary>
    [Fact]
    public async Task APackagesFolderThatWillNotBeListedIsReportedAndNothingInItIsPlanned()
    {
        var root = CreateApplication("Chatterbox", "1.0.9254");
        var packages = CreatePackages(
            root,
            ["Chatterbox-1.0.9254-full.nupkg"],
            "Chatterbox-1.0.9254-full.nupkg",
            "Chatterbox-1.0.9007-full.nupkg");

        using var denied = new DeniedDirectory(packages);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.True(plan.HasUnreadableRoot);
        Assert.Contains(plan.Notes, n => n.Message.Contains(packages, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The staging folder moved onto another drive with a link. Nothing is removed through it, and
    /// the row says so rather than reading as clear.
    /// </summary>
    [Theory]
    [MemberData(nameof(DirectoryLink.Kinds), MemberType = typeof(DirectoryLink))]
    public async Task ALinkedStagingFolderIsLeftAloneAndReported(DirectoryLinkKind kind)
    {
        var outside = Populate(Path.Combine(_temp.Path, "elsewhere", "tempa"));
        DirectoryLink.Create(kind, StagingRoot, Path.Combine(_temp.Path, "elsewhere"));

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.True(plan.WasNotExamined);
        Assert.Contains(plan.Notes, n => n.Message.Contains("link to somewhere else", StringComparison.Ordinal));

        Assert.True((await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken)).Succeeded);
        Assert.True(Directory.Exists(outside), $"{outside} was removed through the link");
    }

    /// <summary>
    /// §5.2's "never assume a location" applied to the root itself. Squirrel reads
    /// <c>SQUIRREL_TEMP</c> before it falls back to the profile, so a machine that sets it keeps its
    /// staging somewhere else entirely.
    /// </summary>
    [Fact]
    public async Task TheConfiguredStagingFolderIsUsedInsteadOfTheDefault()
    {
        var elsewhere = Path.Combine(_temp.Path, "squirrel-staging");
        var configured = Populate(Path.Combine(elsewhere, "tempa"));
        var untouched = Populate(Path.Combine(StagingRoot, "tempa"));

        _environment.WithEnvironmentVariable(SquirrelDiscovery.StagingVariable, elsewhere);

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(configured, Assert.Single(plan.TargetedPaths));

        Assert.True((await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken)).Succeeded);
        Assert.True(Directory.Exists(untouched), $"{untouched} was removed");
    }

    [Fact]
    public async Task CleanedPlacesCoverTheDefaultStagingFolderAndEverySpentPackage()
    {
        Populate(Path.Combine(StagingRoot, "tempa"));
        var root = CreateApplication("Chatterbox", "1.0.9254");
        CreatePackages(
            root,
            ["Chatterbox-1.0.9254-full.nupkg"],
            "Chatterbox-1.0.9254-full.nupkg",
            "Chatterbox-1.0.9007-full.nupkg");

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider()));
    }

    [Fact]
    public async Task CleanedPlacesCoverTheConfiguredStagingFolder()
    {
        var elsewhere = Path.Combine(_temp.Path, "squirrel-staging");
        Populate(Path.Combine(elsewhere, "tempa"));
        _environment.WithEnvironmentVariable(SquirrelDiscovery.StagingVariable, elsewhere);

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider()));
    }

    /// <summary>
    /// A configured value that is not a full path. Squirrel resolves it against whichever process is
    /// updating, which Deguffer is not — so the folder is declined by name rather than guessed at,
    /// and the default is not quietly used in its place.
    /// </summary>
    [Fact]
    public async Task AConfiguredStagingFolderThatIsNotAPathIsDeclinedByName()
    {
        Populate(Path.Combine(StagingRoot, "tempa"));
        _environment.WithEnvironmentVariable(SquirrelDiscovery.StagingVariable, "staging");

        var provider = CreateProvider();
        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.True(plan.WasNotExamined);
        Assert.Contains(plan.Notes, n => n.Message.Contains("'staging'", StringComparison.Ordinal));
    }

    /// <summary>
    /// G4: the profile is swept once for the life of a planning pass, however many questions are put
    /// to the provider — and again after an invalidation, so an application installed while the app
    /// was open is seen on the next preview.
    /// </summary>
    [Fact]
    public async Task TheProfileIsSweptOncePerPassAndAgainAfterInvalidation()
    {
        var provider = CreateProvider();

        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var root = CreateApplication("Chatterbox", "1.0.9254");
        CreatePackages(root, ["Chatterbox-1.0.9254-full.nupkg"], "Chatterbox-1.0.9007-full.nupkg");

        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        provider.InvalidateCaches();

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));
        Assert.Single((await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).TargetedPaths);
    }

    /// <summary>
    /// Identification is the updater <em>and</em> a build directory. A folder with only one of them
    /// is not established as a Squirrel application, so its packages folder is never reached into —
    /// reclaiming nothing being the safe direction to be wrong in.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AFolderMissingHalfTheIdentificationIsNeverReachedInto(bool updater, bool build)
    {
        var root = Path.Combine(_environment.LocalAppData, "NotSquirrel");
        Directory.CreateDirectory(root);

        if (updater)
        {
            File.WriteAllBytes(Path.Combine(root, SquirrelDiscovery.UpdaterName), new byte[64]);
        }

        if (build)
        {
            Populate(Path.Combine(root, "app-1.0.0"));
        }

        var packages = CreatePackages(root, ["Other-2.0.0-full.nupkg"], "Other-1.0.0-full.nupkg");

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);

        Assert.True((await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken)).Succeeded);
        Assert.True(
            File.Exists(Path.Combine(packages, "Other-1.0.0-full.nupkg")),
            "a package was removed from a folder that is not a Squirrel application");
    }

    /// <summary>
    /// §7.1 over a staging directory an application is installing through. Its name matches the
    /// staging pattern, so the name-shaped declaration recognises it while the plan refuses it, and
    /// only a declaration that asks what is running keeps Explore from offering it.
    /// </summary>
    [Fact]
    public async Task ExploreRefusesAStagingDirectorySomethingIsInstallingThrough()
    {
        var busy = Populate(Path.Combine(StagingRoot, "tempa"));
        var idle = Populate(Path.Combine(StagingRoot, "tempb"));

        var provider = CreateProvider(new FakeLiveTreeInspector(busy));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        var policy = await ExploreActionPolicy.ForAsync(
            new FakeSystemDirectories(_temp.Path), _environment, new FakeVolumeInventory(), [provider], TestContext.Current.CancellationToken);

        Assert.Contains(provider.ToolRoots, r => r.RecognisesFolder("tempa"));
        Assert.Contains(plan.ProtectedPaths, p => p.Path == busy);

        var refusal = policy.MayRemove(busy);
        Assert.False(refusal.IsAllowed);
        Assert.Contains("installing or updating", refusal.Reason, StringComparison.Ordinal);
        Assert.False(policy.MayRemove(Path.Combine(busy, "data.bin")).IsAllowed);

        Assert.True(policy.MayRemove(idle).IsAllowed);
    }

    /// <summary>
    /// §7.1 over a staging folder Windows will not describe. Nothing could ask which of its
    /// directories an application is installing through, so Explore refuses all of them, rather than
    /// letting the name-shaped declaration allow every one.
    /// </summary>
    [Fact]
    public async Task ExploreRefusesAllOfAStagingFolderWindowsWillNotDescribe()
    {
        var idle = Populate(Path.Combine(StagingRoot, "tempb"));

        using var denied = DeniedDirectory.WithUnreadableAttributes(StagingRoot);

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        var policy = await ExploreActionPolicy.ForAsync(
            new FakeSystemDirectories(_temp.Path), _environment, new FakeVolumeInventory(), [provider], TestContext.Current.CancellationToken);

        Assert.True(plan.HasUnreadableRoot);
        Assert.False(policy.MayRemove(idle).IsAllowed);
        Assert.False(policy.MayRemove(StagingRoot).IsAllowed);
    }
}
