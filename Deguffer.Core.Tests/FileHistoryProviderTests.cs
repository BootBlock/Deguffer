using Deguffer.Core.Configuration;
using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The File History target: Tier 3, cleared by Windows' own command, and never by a path deletion.
///
/// <para>Two things separate this from every other command provider, and most of what follows is
/// about one or the other. The command takes an <em>age</em>, so the figure Deguffer shows is the
/// aged part of the folder rather than the whole of it — which makes a zero mean "nothing old
/// enough" rather than "already clear". And the target is shared twice over, by account and then by
/// machine, so the folders that must survive are siblings of the one being measured.</para>
///
/// <para>Everything runs against a synthetic profile and a synthetic backup drive. A test that only
/// passed on a machine with File History switched on would be asserting the machine.</para>
/// </summary>
public sealed class FileHistoryProviderTests : IDisposable
{
    /// <summary>Recognisably invented, and shaped like a second person's account and a second machine.</summary>
    private const string AnotherAccount = "otheruser";

    private const string AnotherMachine = "OTHERMACHINE";

    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly FakeSystemDirectories _system;
    private readonly FakeProcessRunner _runner = new();

    public FileHistoryProviderTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path);
        _system = new FakeSystemDirectories(_temp.Path);
        _temp.CreateFile(64, "Windows", "System32", "FhManagew.exe");
    }

    public void Dispose() => _temp.Dispose();

    /// <summary>
    /// Windows' File History command, where Windows ships it, written out rather than read from the
    /// provider so a provider that ran another file is caught: the fake answers no other program.
    /// </summary>
    private string Manager => Path.Combine(_system.WindowsDirectory, "System32", "FhManagew.exe");

    private FileHistoryProvider CreateProvider(AppPreferences? preferences = null, FakeDirectoryScanner? scanner = null) => new(
        _environment,
        _runner,
        FakeProcessInspector.NothingRunning,
        scanner ?? new FakeDirectoryScanner(),
        new FakePreferences(preferences ?? AppPreferences.Default),
        _system);

    /// <summary>A drive root under the scratch tree, standing in for a backup disk.</summary>
    private string CreateDrive(string name = "E") => _temp.CreateDirectory("drives", name);

    /// <summary>This machine's history folder on <paramref name="drive"/>, as a path.</summary>
    private static string CreateHistory(string drive) => Path.Combine(
        drive, "FileHistory", FakeUserEnvironment.Account, FakeUserEnvironment.Machine);

    /// <summary>
    /// Somebody else's whole File History on the same drive, created and holding a saved version.
    /// This is the sibling §5.2 is about: identical in shape to this user's, and not theirs to trim.
    /// </summary>
    private static string CreateAnotherAccountsHistory(string drive)
    {
        var theirs = Path.Combine(drive, "FileHistory", AnotherAccount);

        Directory.CreateDirectory(Path.Combine(theirs, AnotherMachine, "Data"));
        File.WriteAllBytes(Path.Combine(theirs, AnotherMachine, "Data", "theirs.docx"), new byte[2048]);

        return theirs;
    }

    /// <summary>This user's history of a different machine, created. Their other laptop's backup.</summary>
    private static string CreateAnotherMachinesHistory(string drive) => Directory.CreateDirectory(
        Path.Combine(drive, "FileHistory", FakeUserEnvironment.Account, AnotherMachine)).FullName;

    /// <summary>This machine's <c>Data</c> folder, created.</summary>
    private string CreateData(string drive)
    {
        var data = Path.Combine(CreateHistory(drive), "Data");
        Directory.CreateDirectory(data);
        return data;
    }

    /// <summary>
    /// One saved version, aged. Both timestamps move, because <see cref="MinimumAge"/> reads the
    /// newer of the two — see <see cref="TempDirectory.Age"/>.
    /// </summary>
    private static string CreateVersion(string data, string name, int bytes, TimeSpan age)
    {
        var file = Path.Combine(data, "C", "Users", name);

        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, new byte[bytes]);

        return TempDirectory.Age(file, age);
    }

    private void Configure(string drive)
    {
        var directory = Path.Combine(
            _environment.LocalAppData, "Microsoft", "Windows", "FileHistory", "Configuration");

        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, "Config.xml"),
            $"<DataProtectionConfig><Target><Url>{drive}</Url></Target></DataProtectionConfig>");
    }

    /// <summary>A configured target holding one year-old version and one written today.</summary>
    private string CreateConfiguredDrive(int oldBytes = 4096, int recentBytes = 8192)
    {
        var drive = CreateDrive();
        var data = CreateData(drive);

        Configure(drive);

        if (oldBytes > 0)
        {
            CreateVersion(data, "report (2024_01_02 03_04_05 UTC).docx", oldBytes, TimeSpan.FromDays(800));
        }

        if (recentBytes > 0)
        {
            CreateVersion(data, "report (2026_09_01 03_04_05 UTC).docx", recentBytes, TimeSpan.FromMinutes(5));
        }

        return drive;
    }

    /// <summary>
    /// <c>FhManagew.exe</c> ships with every Windows 11 install, including machines that have never
    /// used the feature. Reading its presence as a hit would put a row on every machine and plan
    /// nothing on almost all of them, so presence is File History actually being set up.
    /// </summary>
    [Fact]
    public async Task ReportsNotPresentWhenFileHistoryWasNeverSetUp()
    {
        var provider = CreateProvider();

        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.False(plan.WasNotExamined);
    }

    [Fact]
    public async Task ReportsPresentOnceFileHistoryIsSetUp()
    {
        Configure(CreateDrive());

        Assert.True(await CreateProvider().IsPresentAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// §5.1 and §5.2 together, and the whole design in one assertion. The saved versions are only
    /// ever removed by asking Windows to remove them: the plan runs the documented command and
    /// targets no path at all, because the target's layout is documented nowhere and every child of
    /// it is therefore Tier 4.
    /// </summary>
    [Fact]
    public async Task RunsWindowsOwnCommandAndTargetsNoPath()
    {
        CreateConfiguredDrive();

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        var step = Assert.IsType<RunCommandStep>(Assert.Single(plan.Steps));
        Assert.Equal(Manager, step.FileName);
        Assert.Equal("-cleanup 365 -quiet", step.Arguments);
        Assert.Empty(plan.TargetedPaths);
    }

    /// <summary>
    /// FhManagew trims the backups of whichever account runs it, from that account's configuration, on a
    /// drive outside its profile. The step says so, so a run as another account than the signed-in user
    /// withholds it rather than trimming that account's history in the user's name.
    /// </summary>
    [Fact]
    public async Task TheCommandActsOnTheBackupsOfTheAccountThatRunsIt()
    {
        CreateConfiguredDrive();

        var step = Assert.IsType<RunCommandStep>(Assert.Single((await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken)).Steps));

        Assert.True(step.ActsForCallingAccount);
    }

    /// <summary>
    /// The saved versions are wherever the configuration sends them, so only reading it names the
    /// place the command trims.
    /// </summary>
    [Fact]
    public async Task CleanedPlacesCoverEveryPathThePlanCleans()
    {
        CreateConfiguredDrive();

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider()));
    }

    /// <summary>
    /// §9 reaches Windows' own cleanup. <c>-cleanup</c> removes a saved version once it is past the
    /// age and either a newer one exists or the file has left what File History protects — so the
    /// last saved copy of an Outlook data file the user has since deleted is exactly what it takes.
    /// Deguffer cannot tell it which versions to keep, so it does not run the command at all while a
    /// version of one is saved, and it names the version it found.
    /// </summary>
    [Fact]
    public async Task WithholdsWindowsOwnCleanupWhileAVersionOfAnOutlookDataFileIsSaved()
    {
        var drive = CreateConfiguredDrive();
        var archive = CreateVersion(
            Path.Combine(CreateHistory(drive), "Data"), "archive (2024_01_02 03_04_05 UTC).pst", 4096, TimeSpan.FromDays(800));

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(archive, StringComparison.OrdinalIgnoreCase)
            && p.Withheld == Withholding.MailStore);
        Assert.Contains(plan.Notes, n => n.Message.Contains("Outlook data file", StringComparison.Ordinal));

        await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(_runner.Invocations, i => i.Arguments.Contains("-cleanup", StringComparison.Ordinal));
    }

    /// <summary>
    /// The first of Microsoft's two conditions, measured. The command considers only versions past
    /// the retention age, so a figure counting the whole folder would promise bytes the clean will
    /// not take — §5.4's broken promise arriving from the other direction.
    /// </summary>
    [Fact]
    public async Task EstimatesOnlyWhatIsOlderThanTheRetentionAge()
    {
        CreateConfiguredDrive(oldBytes: 4096, recentBytes: 8192);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(4096, plan.EstimatedBytes);
    }

    /// <summary>
    /// The second condition cannot be measured in advance — <c>FhManagew.exe</c> reports nothing
    /// before it runs — so the figure is a ceiling rather than a forecast and has to say so. The
    /// flag is what makes the shell render it with a "~".
    /// </summary>
    [Fact]
    public async Task SaysTheFigureIsAnUpperBoundRatherThanAMeasurement()
    {
        CreateConfiguredDrive();

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.Estimated.IsApproximate);
        Assert.Contains(plan.Notes, n => n.Message.Contains("will usually free less", StringComparison.Ordinal));
    }

    /// <summary>
    /// The delta the executor reports has to subtract like from like, so the step carries Deguffer's
    /// own unguarded probe of the folder it re-measures. Subtracting the aged estimate instead would
    /// report a reclaim larger than anything that happened, because the recent versions it excludes
    /// are still there afterwards.
    /// </summary>
    [Fact]
    public async Task CarriesTheWholeFolderAsTheBeforeFigure()
    {
        CreateConfiguredDrive(oldBytes: 4096, recentBytes: 8192);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);
        var step = Assert.IsType<RunCommandStep>(Assert.Single(plan.Steps));

        Assert.Equal(Manager, step.FileName);
        Assert.Equal(4096 + 8192, step.MeasuredBefore!.Value.Reclaimable);
    }

    /// <summary>
    /// The before figure and the estimate come from one reading of the target. The target is a
    /// backup disk or a network share, usually the slowest tree a preview reads, and measuring it
    /// once for each figure would read it twice.
    /// </summary>
    [Fact]
    public async Task ReadsTheTargetOnceForBothFigures()
    {
        var drive = CreateConfiguredDrive(oldBytes: 4096, recentBytes: 8192);
        var scanner = new FakeDirectoryScanner();

        var plan = await CreateProvider(scanner: scanner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(4096, plan.EstimatedBytes);
        Assert.Equal([Path.Combine(CreateHistory(drive), "Data")], scanner.Measured);
    }

    /// <summary>
    /// A target full of recent versions measures zero and is not clear, and "Already clear" is a
    /// claim about the folder. This is the one command step in the product that holds content back
    /// from its own figure, because the command itself takes an age.
    /// </summary>
    [Fact]
    public async Task ADriveWithNothingOldEnoughIsNotReportedAsClear()
    {
        CreateConfiguredDrive(oldBytes: 0, recentBytes: 8192);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(0, plan.EstimatedBytes);
        Assert.True(plan.HasRecentContentHeldBack);
        Assert.False(plan.WasNotExamined);
    }

    /// <summary>
    /// The other side of it: a target holding nothing at all really is clear, and must not claim
    /// something was held back from a folder with nothing in it.
    /// </summary>
    [Fact]
    public async Task AnEmptyTargetIsReportedAsClear()
    {
        CreateConfiguredDrive(oldBytes: 0, recentBytes: 0);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(0, plan.EstimatedBytes);
        Assert.False(plan.HasRecentContentHeldBack);
        Assert.False(plan.WasNotExamined);
    }

    /// <summary>
    /// The retention age is the user's, read at plan time so a change on the Settings page takes
    /// effect from the next preview. It reaches both the command and the figure, and the two must
    /// agree: a preview measured against one age and a command run against another describes a
    /// deletion nobody is going to perform.
    /// </summary>
    [Fact]
    public async Task TakesTheRetentionAgeFromTheSettings()
    {
        // Two versions either side of the 30 days asked for, so the figure discriminates: at the
        // shipped 365 days neither would count, and unfiltered both would.
        var drive = CreateConfiguredDrive(oldBytes: 0, recentBytes: 0);
        CreateVersion(CreateData(drive), "notes (older).txt", 2048, TimeSpan.FromDays(40));
        CreateVersion(CreateData(drive), "notes (newer).txt", 1024, TimeSpan.FromDays(20));

        var plan = await CreateProvider(AppPreferences.Default with { FileHistoryRetentionDays = 30 })
            .PlanAsync(ct: TestContext.Current.CancellationToken);

        var step = Assert.IsType<RunCommandStep>(Assert.Single(plan.Steps));

        Assert.Equal(Manager, step.FileName);
        Assert.Equal("-cleanup 30 -quiet", step.Arguments);
        Assert.Equal(2048, plan.EstimatedBytes);
    }

    /// <summary>
    /// <c>-cleanup 0</c> keeps only the newest version of files <em>currently in the protection
    /// scope</em>, so it silently discards every version of everything the user has since moved,
    /// renamed or deleted. It is the one input this provider must never produce, and nothing
    /// validates a hand-edited <c>preferences.json</c> on the way in.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public async Task NeverAsksWindowsToKeepOnlyTheNewestVersion(int configured)
    {
        CreateConfiguredDrive();

        var plan = await CreateProvider(AppPreferences.Default with { FileHistoryRetentionDays = configured })
            .PlanAsync(ct: TestContext.Current.CancellationToken);

        var step = Assert.IsType<RunCommandStep>(Assert.Single(plan.Steps));

        Assert.Equal(Manager, step.FileName);
        Assert.Equal("-cleanup 1 -quiet", step.Arguments);
    }

    /// <summary>
    /// The other end of the clamp. Past ten years the age cannot be expressed as a
    /// <see cref="MinimumAge"/> at all, and building one throws rather than saturating — so a
    /// preference nobody can read would stop the whole preview rather than one row.
    /// </summary>
    [Fact]
    public async Task ClampsARetentionAgePastTheLongestWindowItCanMeasure()
    {
        CreateConfiguredDrive();

        var plan = await CreateProvider(AppPreferences.Default with { FileHistoryRetentionDays = int.MaxValue })
            .PlanAsync(ct: TestContext.Current.CancellationToken);

        var step = Assert.IsType<RunCommandStep>(Assert.Single(plan.Steps));

        Assert.Equal(Manager, step.FileName);
        Assert.Equal($"-cleanup {FileHistoryProvider.MaximumRetentionDays} -quiet", step.Arguments);
    }

    /// <summary>
    /// §5.2's unrecognised case, at both levels a File History drive is shared at. Another person's
    /// backup and this user's backup of another machine are siblings of identical shape, and neither
    /// is this run's to trim — so both are named as survivors rather than left out silently.
    /// </summary>
    [Fact]
    public async Task NamesEveryOtherAccountAndMachineOnTheDriveAsASurvivor()
    {
        var drive = CreateConfiguredDrive();
        var theirs = CreateAnotherAccountsHistory(drive);
        var elsewhere = CreateAnotherMachinesHistory(drive);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(theirs, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(elsewhere, StringComparison.OrdinalIgnoreCase));
        Assert.Empty(plan.TargetedPaths);
    }

    /// <summary>
    /// §5.6, on the folder whose loss no size comparison would show. The catalogue sits beside the
    /// versions, and removing it leaves every one of them on the drive and unreachable.
    /// </summary>
    [Fact]
    public async Task AssertsTheCatalogueBesideTheVersionsSurvived()
    {
        var drive = CreateConfiguredDrive();
        var catalogue = Directory.CreateDirectory(
            Path.Combine(CreateHistory(drive), "Configuration")).FullName;

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(catalogue, StringComparison.OrdinalIgnoreCase)
            && p.PresenceBefore is PathPresence.Present);
    }

    /// <summary>
    /// The settings folder on this machine is a different path from the catalogue on the drive, and
    /// the one that records what is protected and where. Naming it as a tool root keeps Explore out
    /// of it, and does not make §5.6 assert it.
    /// </summary>
    [Fact]
    public async Task AssertsTheSettingsFolderSurvived()
    {
        CreateConfiguredDrive();
        var settings = Path.Combine(
            _environment.LocalAppData, "Microsoft", "Windows", "FileHistory", "Configuration");

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(settings, StringComparison.OrdinalIgnoreCase)
            && p.PresenceBefore is PathPresence.Present);
    }

    /// <summary>
    /// The other accounts and machines are survivors only because a listing found them. A listing
    /// that is refused leaves that set incomplete, and the plan has to say so rather than let the
    /// negative read as whole.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AListingOfTheNeighboursThatIsRefusedIsSaidSo(bool refuseTheUserFolder)
    {
        var drive = CreateConfiguredDrive();
        var history = Path.Combine(drive, "FileHistory");
        var refused = refuseTheUserFolder ? Path.Combine(history, FakeUserEnvironment.Account) : history;

        using var denied = new DeniedDirectory(refused);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Single(plan.Steps);
        Assert.True(plan.HasUnreadableRoot);
    }

    /// <summary>
    /// §5.6's whole purpose against a command whose reach Deguffer does not control. Windows decides
    /// what <c>-cleanup</c> removes, and every assertion that the target shrank would pass just as
    /// happily if it had taken somebody else's backup with it. Only the negative catches that.
    ///
    /// <para>The test holds the check rather than a measurement of Windows: it proves that if the
    /// command ever did reach this far, Deguffer would report the run as a failure rather than as a
    /// success.</para>
    /// </summary>
    [Fact]
    public async Task ACleanupThatReachedAnotherAccountFailsTheNegative()
    {
        var drive = CreateConfiguredDrive();
        var theirs = CreateAnotherAccountsHistory(drive);

        _runner.Replying(Manager, _ =>
        {
            Directory.Delete(theirs, recursive: true);
            return new CommandOutcome(0, string.Empty, string.Empty);
        });

        var provider = CreateProvider();
        var result = await provider.ExecuteAsync(await provider.PlanAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken);

        Assert.False(result.Verification!.Passed);
        Assert.Contains(
            result.Verification.Failures,
            c => c.Subject.Equals(theirs, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The same over-reach in the shape a trim leaves rather than the shape a deletion leaves: every
    /// saved version of another account gone, and every folder that held one still standing. A
    /// question about existence passes over that.
    ///
    /// <para>Two things used to hide it, and the test needs both gone. A run holding a command step
    /// was excused from the emptied-in-place question outright, and that question looked only at the
    /// top level, where the account's folder still holds its machine's folder.</para>
    /// </summary>
    [Fact]
    public async Task ACleanupThatEmptiedAnotherAccountInPlaceFailsTheNegative()
    {
        var drive = CreateConfiguredDrive();
        var theirs = CreateAnotherAccountsHistory(drive);
        var theirData = Path.Combine(theirs, AnotherMachine, "Data");

        _runner.Replying(Manager, _ =>
        {
            File.Delete(Path.Combine(theirData, "theirs.docx"));
            return new CommandOutcome(0, string.Empty, string.Empty);
        });

        var provider = CreateProvider();
        var result = await provider.ExecuteAsync(await provider.PlanAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken);

        Assert.True(Directory.Exists(theirData));
        Assert.False(result.Verification!.Passed);
        Assert.Contains(
            result.Verification.Failures,
            c => c.Subject.Equals(theirs, StringComparison.OrdinalIgnoreCase)
                && c.Outcome == VerificationOutcome.Emptied);
    }

    /// <summary>
    /// The command doing what it is for, on a drive holding nothing else: every version of this
    /// machine goes, and the folders above <c>Data</c> end the run holding only empty folders. Each of
    /// them holds the path the command was sent to clear, so that is the plan's own declared work,
    /// and an alarm over it would cry wolf on the ordinary run.
    /// </summary>
    [Fact]
    public async Task ACleanupThatTookEveryVersionOfThisMachineRaisesNoAlarm()
    {
        var drive = CreateConfiguredDrive();
        var history = CreateHistory(drive);

        _runner.Replying(Manager, _ =>
        {
            foreach (var version in Directory.EnumerateFiles(history, "*", SearchOption.AllDirectories).ToList())
            {
                File.Delete(version);
            }

            return new CommandOutcome(0, string.Empty, string.Empty);
        });

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        // The shape the exemption exists for, asserted rather than assumed: every folder above Data
        // was recorded as holding something, and none of them holds a file now.
        Assert.All(
            [Path.Combine(drive, "FileHistory"), Path.GetDirectoryName(history)!, history],
            folder => Assert.Contains(plan.ProtectedPaths, p =>
                p.Path.Equals(folder, StringComparison.OrdinalIgnoreCase) && p.HeldContentBefore));
        Assert.Empty(Directory.EnumerateFiles(history, "*", SearchOption.AllDirectories));

        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// The backup drive is unplugged, which is the ordinary state of an external one. A zero here is
    /// about what was examined, and nothing was — so the row must not read as clear.
    /// </summary>
    [Fact]
    public async Task OffersNothingWhenTheBackupDriveIsNotConnected()
    {
        Configure(CreateDrive());

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.True(plan.WasNotExamined);
    }

    /// <summary>
    /// A target Windows will not describe is reported as one Deguffer could not reach, never as a
    /// drive that may not be connected: the drive is there, and a link or an access rule is what the
    /// user has to go and look at. Explore goes on refusing it and the settings folder, because the
    /// plan names it and nothing established that it is not the target in use.
    /// </summary>
    [Fact]
    public async Task ATargetWindowsWillNotDescribeIsSaidToBeUnreachedAndStaysDeclared()
    {
        var drive = CreateConfiguredDrive();
        var data = Path.Combine(CreateHistory(drive), "Data");

        using var denied = DeniedDirectory.WithUnreadableAttributes(data);

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.True(plan.HasUnreadableRoot);
        Assert.Empty(_runner.Invocations);
        Assert.Contains(plan.Notes, n =>
            n.Severity == PlanNoteSeverity.Warning && n.Message.Contains(data, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(plan.Notes, n => n.Message.Contains("not be connected", StringComparison.Ordinal));

        var root = Assert.Single(
            provider.ToolRoots,
            r => r.Path.Equals(Path.Combine(drive, "FileHistory"), StringComparison.Ordinal));
        Assert.False(root.RecognisesFolder(FakeUserEnvironment.Account));
        Assert.Contains(provider.ToolRoots, r => r.Path.Equals(
            Path.Combine(_environment.LocalAppData, "Microsoft", "Windows", "FileHistory", "Configuration"),
            StringComparison.Ordinal));
    }

    /// <summary>
    /// A target after a refused one is declared as well. It may be a stale copy, and it may be the
    /// only record of a file, so Explore refuses it though the plan trims neither.
    /// </summary>
    [Fact]
    public void ATargetAfterOneWindowsWillNotDescribeIsDeclaredToo()
    {
        var refused = CreateDrive("E");
        var refusedData = CreateData(refused);
        var stale = CreateDrive("F");
        CreateData(stale);

        var directory = Path.Combine(
            _environment.LocalAppData, "Microsoft", "Windows", "FileHistory", "Configuration");
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, "Config.xml"),
            $"<DataProtectionConfig><Target><Url>{refused}</Url></Target><Old><Url>{stale}</Url></Old></DataProtectionConfig>");

        using var denied = DeniedDirectory.WithUnreadableAttributes(refusedData);

        var roots = CreateProvider().ToolRoots;

        foreach (var drive in new[] { refused, stale })
        {
            var root = Assert.Single(
                roots, r => r.Path.Equals(Path.Combine(drive, "FileHistory"), StringComparison.Ordinal));
            Assert.False(root.RecognisesFolder(FakeUserEnvironment.Account));
        }
    }

    /// <summary>
    /// Windows' own command is the only route to removing a saved version, so without it there is
    /// nothing to offer — and a path deletion is not the fallback, because §5.2 puts the whole
    /// directory out of reach.
    /// </summary>
    [Fact]
    public async Task OffersNothingWhenWindowsOwnCommandIsMissing()
    {
        CreateConfiguredDrive();
        File.Delete(Manager);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.True(plan.WasNotExamined);
        Assert.False(plan.HasUnreadableRoot);
        Assert.Empty(_runner.Invocations);
        Assert.Contains(plan.Notes, note => note.Message.Contains($"command is not at {Manager}", StringComparison.Ordinal));
    }

    /// <summary>
    /// The command is found where Windows ships it, never on <c>PATH</c>. A <c>PATH</c> can put a
    /// writable folder ahead of <c>System32</c>, and a file planted there would otherwise be run for a
    /// Tier 3 command, possibly elevated. A <c>PATH</c> that lost <c>System32</c> must not hide it
    /// either, which the fixture's environment, knowing no command at all, already is.
    /// </summary>
    [Fact]
    public async Task RunsTheCommandWindowsShipsRatherThanOneOnPath()
    {
        CreateConfiguredDrive();
        var planted = _temp.CreateFile(64, "writable", "FhManagew.exe");
        _environment.WithExecutable("FhManagew", planted);

        var step = Assert.IsType<RunCommandStep>(Assert.Single((await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken)).Steps));

        Assert.Equal(Manager, step.FileName);
    }

    /// <summary>
    /// A command found only on <c>PATH</c> is not Windows' own, so it is not offered in its place.
    /// </summary>
    [Fact]
    public async Task OffersNothingFromACommandFoundOnlyOnPath()
    {
        CreateConfiguredDrive();
        File.Delete(Manager);
        _environment.WithExecutable("FhManagew", _temp.CreateFile(64, "writable", "FhManagew.exe"));

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.WasNotExamined);
        Assert.Empty(plan.Steps);
    }

    /// <summary>
    /// A command Windows will not describe is not said to be missing, which nothing established, and
    /// a file nobody could look at is not run for a Tier 3 command.
    /// </summary>
    [Fact]
    public async Task ACommandWindowsWillNotDescribeIsNotSaidToBeMissing()
    {
        CreateConfiguredDrive();

        CleanupPlan plan;
        using (DeniedDirectory.WithUnreadableFile(Manager))
        {
            plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);
        }

        Assert.Empty(plan.Steps);
        Assert.Empty(_runner.Invocations);
        Assert.True(plan.WasNotExamined);
        Assert.True(plan.HasUnreadableRoot);
        Assert.Contains(plan.Notes, note => note.Message.StartsWith("Windows would not say whether its own File History command", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Notes, note => note.Message.Contains("command is not at", StringComparison.Ordinal));
    }

    /// <summary>
    /// §5.2 as §7.1 reads it. Explore lets the user pick a folder out of a picture of the drive, and
    /// nothing inside a File History target is disposable by path — which is the whole reason this
    /// provider runs a command. The root is declared so Explore refuses it with a sentence rather
    /// than greying a menu item out.
    /// </summary>
    [Fact]
    public void DeclaresTheTargetAsARootWithNoDisposableChildren()
    {
        var drive = CreateConfiguredDrive();

        var root = Assert.Single(
            CreateProvider().ToolRoots,
            r => r.Path.Equals(Path.Combine(drive, "FileHistory"), StringComparison.Ordinal));

        Assert.False(root.RecognisesFolder("Data"));

        // The settings folder beside it, which the plan names as a path that must survive and §7.1
        // therefore refuses in Explore.
        var settings = Assert.Single(
            CreateProvider().ToolRoots,
            r => r.Path.Equals(
                Path.Combine(_environment.LocalAppData, "Microsoft", "Windows", "FileHistory", "Configuration"),
                StringComparison.Ordinal));

        Assert.False(settings.RecognisesFolder("Config1.xml"));
        Assert.False(root.RecognisesFolder(FakeUserEnvironment.Account));
    }

    /// <summary>
    /// The target is remembered for the life of a pass (G4), so a backup drive plugged in while the
    /// app was open has to be picked up on the next preview like every other cached view of the
    /// machine.
    /// </summary>
    [Fact]
    public async Task InvalidatingReachesTheTargetLookup()
    {
        var drive = CreateDrive();
        Configure(drive);

        var provider = CreateProvider();
        Assert.True((await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).IsEmpty);

        CreateData(drive);
        CreateVersion(Path.Combine(CreateHistory(drive), "Data"), "old.txt", 4096, TimeSpan.FromDays(800));
        provider.InvalidateCaches();

        Assert.Equal(4096, (await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).EstimatedBytes);
        Assert.Equal(1, _environment.InvalidateCount);
    }
}
