using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The second provider to reach into the Windows directory, and the one whose targets are nested
/// deepest — <c>System32\LogFiles\WMI\RtBackup</c> is four levels down.
///
/// What has to hold is that reaching that deep never widens what is reachable. Every directory
/// passed through on the way is a container rather than a target, is checked for being a link, and
/// is asserted to have survived; and §9's exclusions in the same parent are still out of reach.
/// </summary>
public sealed class WindowsServicingLogProviderTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly FakeSystemDirectories _system;

    public WindowsServicingLogProviderTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path);
        _system = new FakeSystemDirectories(_temp.Path);
    }

    public void Dispose() => _temp.Dispose();

    private string Windows => _system.WindowsDirectory;

    /// <summary>
    /// With fake handlers always: the real <em>Windows Reset Log Files</em> cleanup would clear the
    /// reset logs of whoever runs the suite.
    /// </summary>
    private WindowsServicingLogProvider CreateProvider(FakeDiskCleanupHandlers? handlers = null) =>
        new(
            handlers ?? FakeDiskCleanupHandlers.Windows(),
            _environment,
            new FakeProcessRunner(),
            FakeProcessInspector.NothingRunning,
            system: _system);

    /// <summary>A directory at the top of the system drive with one log in it.</summary>
    private string AtTheTop(string relative, string file = "setupact.log")
    {
        var directory = Path.Combine(_system.SystemDrive, relative);
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, file), new byte[4096]);
        return directory;
    }

    /// <summary>A log directory with a file in it, so it measures above zero and is selectable.</summary>
    private string Populate(string name, int bytes = 4096, string file = "log.log")
    {
        var directory = Path.Combine(Windows, name);
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, file), new byte[bytes]);
        return directory;
    }

    /// <summary>
    /// A container Windows would not describe when the plan was made is asserted like any other, and
    /// a run after which it is gone fails. Before, it was never asserted at all, so §5.6 passed over
    /// whatever had taken it.
    /// </summary>
    [Fact]
    public async Task AContainerWindowsWouldNotDescribeThatIsGoneAfterTheRunFailsVerification()
    {
        Populate(Path.Combine("Logs", "CBS"), file: "CBS.log");
        Populate(Path.Combine("System32", "LogFiles", "WMI", "RtBackup"), file: "EtwRT.etl");
        var logFiles = Path.Combine(Windows, "System32", "LogFiles");

        var provider = CreateProvider();
        CleanupPlan plan;

        using (DeniedDirectory.WithUnreadableAttributes(logFiles))
        {
            plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        }

        Assert.Contains(plan.ProtectedPaths, p =>
            p.Path.Equals(logFiles, StringComparison.OrdinalIgnoreCase) && p.PresenceBefore is PathPresence.Refused);

        // The run begins with the container standing, and the deletion stands in for the over-broad
        // rule the negative exists to catch. Gone before the run began, it would be somebody else's.
        var residue = await RunResidue.BeginAsync([plan], ScanTuner.Shipped);
        Directory.Delete(logFiles, recursive: true);

        var result = await provider.ExecuteAsync(plan, residue: residue, ct: TestContext.Current.CancellationToken);
        var check = Assert.Single(
            result.Verification!.Checks,
            c => c.Subject.Equals(logFiles, StringComparison.OrdinalIgnoreCase));

        Assert.Equal(VerificationOutcome.Failed, check.Outcome);
        Assert.False(result.Verification.Passed);
        Assert.Equal(RunVerdict.VerificationFailed, RunOutcome.For([result]).Verdict);
    }

    /// <summary>
    /// The same container, still undescribed after the run. The run neither passes nor fails over it:
    /// the report names it as a check that could not be made, and the Windows directory, which is
    /// never a target, is still there.
    /// </summary>
    [Fact]
    public async Task AContainerWindowsStillWillNotDescribeAfterTheRunIsReportedAsNotChecked()
    {
        Populate(Path.Combine("Logs", "CBS"), file: "CBS.log");
        Populate(Path.Combine("System32", "LogFiles", "WMI", "RtBackup"), file: "EtwRT.etl");
        var logFiles = Path.Combine(Windows, "System32", "LogFiles");

        using var denied = DeniedDirectory.WithUnreadableAttributes(logFiles);

        var provider = CreateProvider();
        var result = await provider.ExecuteAsync(await provider.PlanAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken);
        var verification = result.Verification!;

        Assert.True(
            logFiles.Equals(Assert.Single(verification.Unverified).Subject, StringComparison.OrdinalIgnoreCase),
            verification.Summary);
        Assert.Empty(verification.Failures);
        Assert.False(verification.Passed);
        Assert.Equal(RunVerdict.Unverified, RunOutcome.For([result]).Verdict);
        Assert.True(Directory.Exists(Windows));
    }

    [Fact]
    public async Task ReportsNotPresentOnAMachineHoldingNoneOfThem()
    {
        var provider = CreateProvider();

        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));
        Assert.True((await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).IsEmpty);
    }

    /// <summary>The Windows directory is on every machine, so its existence cannot be presence.</summary>
    [Fact]
    public async Task TheWindowsDirectoryExistingIsNotPresence()
    {
        Populate("WinSxS", file: "component.manifest");
        Populate(Path.Combine("Logs", "DISM"), file: "dism.log");

        Assert.False(await CreateProvider().IsPresentAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PlansOneStepPerDeclaredLocationThatIsThere()
    {
        var cbs = Populate(Path.Combine("Logs", "CBS"), file: "CBS.log");
        var windowsUpdate = Populate(Path.Combine("Logs", "WindowsUpdate"), file: "trace.etl");
        var panther = Populate("Panther", file: "setupact.log");
        var rtBackup = Populate(Path.Combine("System32", "LogFiles", "WMI", "RtBackup"), file: "EtwRT.etl");

        var provider = CreateProvider();
        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(
            new[] { cbs, windowsUpdate, panther, rtBackup }.Order(StringComparer.OrdinalIgnoreCase),
            plan.TargetedPaths.Order(StringComparer.OrdinalIgnoreCase));

        Assert.Equal(SafetyTier.UserData, plan.Tier);
    }

    /// <summary>
    /// The containers on the way down. Each is left standing while something inside it is removed,
    /// which is the one case where "we did not recognise that" would be an actively false thing to
    /// say — the same correction Chromium's <c>Cache</c> forced. So each carries its own reason and
    /// is asserted individually.
    /// </summary>
    [Fact]
    public async Task EveryDirectoryPassedThroughIsAContainerRatherThanATarget()
    {
        Populate(Path.Combine("Logs", "CBS"), file: "CBS.log");
        Populate(Path.Combine("System32", "LogFiles", "WMI", "RtBackup"), file: "EtwRT.etl");

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        string[] containers =
        [
            Windows,
            Path.Combine(Windows, "Logs"),
            Path.Combine(Windows, "System32"),
            Path.Combine(Windows, "System32", "LogFiles"),
            Path.Combine(Windows, "System32", "LogFiles", "WMI"),
        ];

        foreach (var container in containers)
        {
            Assert.DoesNotContain(container, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
            Assert.Contains(plan.ProtectedPaths, p =>
                p.Path.Equals(container, StringComparison.OrdinalIgnoreCase) && p.PresenceBefore is PathPresence.Present);
        }

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.All(containers, c => Assert.True(Directory.Exists(c), $"{c} was removed"));
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// §5.2 against the operating system's own directory, proved by running a plan.
    ///
    /// §9 keeps every removal by path out of <c>WinSxS</c> and <c>Windows\Installer</c>, and an over-broad rule
    /// passes every positive assertion — so the evidence that this one is not over-broad is that they
    /// are still there, along with a sibling of a target that the declaration never named.
    /// </summary>
    [Fact]
    public async Task TheSection9ExclusionsAndAnUnnamedSiblingSurviveARun()
    {
        var cbs = Populate(Path.Combine("Logs", "CBS"), file: "CBS.log");

        var winSxS = Populate("WinSxS", file: "component.manifest");
        var installer = Populate("Installer", file: "patch.msp");

        // §5.2's unrecognised case in the form this provider can have one. Nothing is enumerated
        // here, so what has to hold is that a directory the table does not name — including one
        // sitting inside a container it does reach into — is never touched.
        var dism = Populate(Path.Combine("Logs", "DISM"), file: "dism.log");
        var config = Populate(Path.Combine("System32", "config"), file: "SOFTWARE");

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        string[] mustSurvive = [Windows, winSxS, installer, dism, config];

        Assert.Equal([cbs], plan.TargetedPaths);

        foreach (var asserted in new[] { Windows, winSxS, installer })
        {
            Assert.Contains(plan.ProtectedPaths, p =>
                p.Path.Equals(asserted, StringComparison.OrdinalIgnoreCase) && p.PresenceBefore is PathPresence.Present);
        }

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.False(Directory.Exists(cbs));
        Assert.All(mustSurvive, path => Assert.True(Directory.Exists(path), $"{path} was destroyed"));
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// §7's age, and the reason it is not the directory's own timestamp.
    ///
    /// A log is appended to, which moves the file and leaves the parent untouched. Reading the
    /// directory alone would report a servicing log being written right now as months old — and
    /// "somebody is diagnosing a failed update at this moment" is exactly the case Tier 3 and the age
    /// column exist to put in front of the user.
    /// </summary>
    [Fact]
    public async Task TheAgeComesFromTheNewestFileInsideRatherThanTheDirectory()
    {
        var cbs = Populate(Path.Combine("Logs", "CBS"), file: "CBS.log");

        var appended = DateTime.UtcNow.AddMinutes(-3);
        EntryTime.Set(Path.Combine(cbs, "CBS.log"), appended);
        EntryTime.Set(cbs, DateTime.UtcNow.AddDays(-240));

        var step = Assert.Single((await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken)).Steps);

        Assert.NotNull(step.LastWritten);
        Assert.Equal(appended, step.LastWritten!.Value, TimeSpan.FromSeconds(1));
    }

    /// <summary>
    /// Every step here is under the Windows directory, so none of them can run unelevated. The plan
    /// says so rather than letting the removal discover it, and the offer that fixes it fires.
    /// </summary>
    [Fact]
    public async Task EveryStepSaysItNeedsAdministratorRights()
    {
        Populate(Path.Combine("Logs", "CBS"), file: "CBS.log");
        Populate("Panther", file: "setupact.log");

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.RequiresElevation);
        Assert.All(plan.Steps, s => Assert.True(s.RequiresElevation));
        Assert.Contains(plan.Notes, n => n.Message.Contains("administrator", StringComparison.OrdinalIgnoreCase));

        Assert.True(ElevationOffer.ShouldOffer(
            isElevated: false, [new Finding(provider, IsPresent: true, plan)]));
    }

    /// <summary>
    /// §5.3, stated unconditionally rather than only when a named process is up. The WMI service
    /// holds its own trace files open and is always running, so reclaiming less than the size shown
    /// is the expected outcome here — and a user who was not told that reads it as a failure.
    /// </summary>
    [Fact]
    public async Task SaysPlainlyThatSomeOfTheseAreAlwaysHeldOpen()
    {
        Populate(Path.Combine("System32", "LogFiles", "WMI", "RtBackup"), file: "EtwRT.etl");

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.Notes, n => n.Message.Contains("held open", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// §5.3's other half: what is genuinely held open stays, and the step reports that rather than
    /// claiming a clean sweep. The directory survives too, which is correct — it still has a file.
    /// </summary>
    [Fact]
    public async Task AHeldLogIsLeftInPlaceAndCounted()
    {
        var cbs = Populate(Path.Combine("Logs", "CBS"), file: "CBS.log");
        File.WriteAllBytes(Path.Combine(cbs, "CbsPersist.log"), new byte[2048]);

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        using var held = new FileStream(
            Path.Combine(cbs, "CBS.log"), FileMode.Open, FileAccess.Read, FileShare.Read);

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.Equal(1, result.Refused.InUse.Files);
        Assert.True(result.Refused.Denied.Files == 0, "a log another process held open was reported as denied");
        Assert.True(result.BytesReclaimed > 0, "the log that was not held should still have gone");
        Assert.True(File.Exists(Path.Combine(cbs, "CBS.log")), "a held log was deleted");
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// A step that achieved nothing says which kind of refusal it met, and nothing beyond that.
    ///
    /// <para>A log another process holds open is in use, and the deletion says so with a sharing
    /// violation, so the message can name it. An unelevated delete under the Windows directory is
    /// denied instead — see <see cref="AStepWindowsDeniedIsNotCalledInUse"/>. What neither message
    /// does is guess why Windows denied: naming administrator rights is advice the reader has already
    /// taken, because the shell does not offer such a step to a process without them, so the plan
    /// states what needs administrator rights and the message states what happened.</para>
    /// </summary>
    [Fact]
    public async Task AStepThatAchievedNothingSaysSoWithoutGuessingWhy()
    {
        var cbs = Populate(Path.Combine("Logs", "CBS"), file: "CBS.log");

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        using var held = new FileStream(
            Path.Combine(cbs, "CBS.log"), FileMode.Open, FileAccess.Read, FileShare.Read);

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        var outcome = Assert.Single(result.Steps);

        Assert.False(outcome.Succeeded);
        Assert.Equal(0, outcome.BytesReclaimed);
        Assert.DoesNotContain("Removed", outcome.Message!, StringComparison.Ordinal);
        Assert.Contains("another program had 1 file", outcome.Message!, StringComparison.Ordinal);
        Assert.DoesNotContain("administrator", outcome.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(cbs));
    }

    /// <summary>
    /// The case the old wording got wrong. An unelevated delete under the Windows directory is
    /// denied file by file, and reporting that as "in use" sends the reader looking for a program to
    /// close that is not there. Windows' own refusal is staged here, so the classification is the one
    /// a real denial produces.
    /// </summary>
    [Fact]
    public async Task AStepWindowsDeniedIsNotCalledInUse()
    {
        var cbs = Populate(Path.Combine("Logs", "CBS"), file: "CBS.log");

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        using var denied = new UndeletableFile(Path.Combine(cbs, "CBS.log"));

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);
        var outcome = Assert.Single(result.Steps);

        Assert.False(outcome.Succeeded);
        Assert.Equal(1, result.Refused.Denied.Files);
        Assert.Contains("Windows would not let Deguffer remove 1 file", outcome.Message!, StringComparison.Ordinal);
        Assert.DoesNotContain("in use", outcome.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("another program", outcome.Message!, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A link at a level the declaration only passes through. <c>Logs</c> is a container for two
    /// targets, so a check on the final path alone would walk straight through a linked one and
    /// delete in a tree the plan never named.
    /// </summary>
    [Theory]
    [MemberData(nameof(DirectoryLink.Kinds), MemberType = typeof(DirectoryLink))]
    public async Task ALinkedContainerIsNeverLookedThrough(DirectoryLinkKind kind)
    {
        var outside = Path.Combine(_temp.Path, "elsewhere");
        Directory.CreateDirectory(Path.Combine(outside, "CBS"));

        var bystander = Path.Combine(outside, "CBS", "irreplaceable.log");
        File.WriteAllBytes(bystander, new byte[4096]);

        DirectoryLink.Create(kind, Path.Combine(Windows, "Logs"), outside);

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);

        // Once, not twice. Two declarations sit under Logs and each walks the whole chain down from
        // the root, so the container is met once per declaration — and one folder described twice
        // reads as two folders.
        var declines = plan.Notes
            .Where(n => n.Message.Contains("link", StringComparison.Ordinal))
            .ToList();

        Assert.Single(declines);
        Assert.Contains("Logs", declines[0].Message, StringComparison.Ordinal);

        // Nothing targeted and something declined, so the row must not read "Already clear".
        Assert.True(plan.WasNotExamined);

        await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(File.Exists(bystander), "planning looked through a linked container");
    }

    /// <summary>
    /// §7: Tier 3, so never pre-selected, and held to the typed phrase wherever the user has left
    /// that setting on.
    /// </summary>
    [Fact]
    public async Task ATier3PlanIsNeverPreSelectedAndDemandsTheTypedPhrase()
    {
        Populate("Panther", file: "setupact.log");

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.False(new Finding(provider, IsPresent: true, plan).IsPreSelectedByDefault);

        var requirement = ConfirmationRequirement.For(plan);

        Assert.Equal(ConfirmationLevel.TypedPhrase, requirement.Level);
        Assert.Equal(provider.Name, requirement.RequiredPhrase);
        Assert.False(requirement.IsSatisfiedBy([new Confirmation(provider.Id)]));
    }

    /// <summary>
    /// §6.3. <c>Panther</c> keeps a whole setup tree, and <c>MAX_PATH</c> is reachable inside one. A
    /// truncation would be a partial deletion, which is the failure §6.3 exists to prevent.
    ///
    /// A crash guard rather than a discriminating test:
    /// <see cref="DirectoryRemoverTests.HandsEveryPathToTheFilesystemInExtendedLengthForm"/> is what
    /// proves the form of the path.
    /// </summary>
    [Fact]
    public async Task MeasuresAndRemovesContentPastMaxPath()
    {
        var panther = Path.Combine(Windows, "Panther");
        Directory.CreateDirectory(panther);

        var deep = panther;
        while (deep.Length < 300)
        {
            deep = Path.Combine(deep, new string('d', 40));
        }

        var file = Path.Combine(deep, "setupact.log");
        Assert.True(file.Length > 260);

        Directory.CreateDirectory(LongPath.Extended(deep));
        File.WriteAllBytes(LongPath.Extended(file), new byte[8192]);

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(panther, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
        Assert.True(plan.EstimatedBytes > 0, "a setup log past MAX_PATH was not measured.");

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.False(LongPath.FileExists(file), "a file past MAX_PATH survived the removal.");
        Assert.True(Directory.Exists(Windows));
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// §5.3's warning for the servicing stack, which holds the log it is currently writing. A user
    /// mid-update should see that before they type the phrase.
    /// </summary>
    [Fact]
    public async Task WarnsWhileTheServicingStackIsRunning()
    {
        Populate(Path.Combine("Logs", "CBS"), file: "CBS.log");

        var provider = new WindowsServicingLogProvider(
            FakeDiskCleanupHandlers.Windows(),
            _environment,
            new FakeProcessRunner(),
            new FakeProcessInspector("TiWorker"),
            system: _system);

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.Notes, n =>
            n.Severity == PlanNoteSeverity.Warning &&
            n.Message.Contains("TiWorker", StringComparison.Ordinal));
    }

    /// <summary>
    /// The declaration itself, pinned by name rather than by shape.
    ///
    /// Asserting that the root is absent from its own targets proves nothing on its own: a target is
    /// built by combining the root with a relative path, so only an empty relative path could ever
    /// make the two equal. What has to hold is that the declared set is exactly these four, since a
    /// fifth entry added without a test is a path nobody decided to delete.
    /// </summary>
    [Fact]
    public void TheDeclarationIsTheFourPathsAndNothingElse()
    {
        var root = Assert.Single(CreateProvider().Roots);

        Assert.Equal(Windows, root.Path);
        Assert.Equal(
            [
                Path.Combine("Logs", "CBS"),
                Path.Combine("Logs", "WindowsUpdate"),
                "Panther",
                Path.Combine("System32", "LogFiles", "WMI", "RtBackup"),
            ],
            root.Locations.Select(l => l.RelativePath));

        Assert.All(root.Locations, l => Assert.Equal(DeclaredLocationKind.Directory, l.Kind));
        Assert.Equal(WindowsSystemRoot.Exclusions, root.ProtectedNames);
        Assert.True(root.RequiresElevation);
    }

    /// <summary>
    /// Both routes: the logs removed by path, and every folder the reset logs' cleanup clears, the
    /// ones it carries beside its first among them.
    /// </summary>
    [Fact]
    public async Task CleanedPlacesCoverEveryPathThePlanCleans()
    {
        Populate(Path.Combine("Logs", "CBS"), file: "CBS.log");
        Populate(Path.Combine("Logs", "WindowsUpdate"), file: "WindowsUpdate.20260901.etl");
        Populate("Panther", file: "setupact.log");
        Populate(Path.Combine("System32", "LogFiles", "WMI", "RtBackup"), file: "EtwRT.etl");
        AtTheTop(Path.Combine("$SysReset", "Logs"));
        AtTheTop(Path.Combine("$SysReset", "OldOSLogs"));
        Populate(Path.Combine("Logs", "PBR"), file: "PBR.log");

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider()));
    }

    /// <summary>
    /// The logs a reset of this PC leaves are named by Windows' own <em>System recovery log files</em>
    /// cleanup, so §5.1 sends them there: one row for the three directories it clears, and Windows,
    /// not Deguffer, removes them. The <c>$SysReset</c> folder holding two of them is asserted to
    /// survive, and so is the Windows directory holding the third.
    /// </summary>
    [Fact]
    public async Task ClearsTheLogsAResetLeavesThroughWindowsOwnCleanup()
    {
        var logs = AtTheTop(Path.Combine("$SysReset", "Logs"));
        var oldLogs = AtTheTop(Path.Combine("$SysReset", "OldOSLogs"));
        var pbr = Populate(Path.Combine("Logs", "PBR"), file: "PBR.log");
        var handlers = FakeDiskCleanupHandlers.Windows();
        var provider = CreateProvider(handlers);

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        var step = Assert.IsType<DiskCleanupStep>(Assert.Single(plan.Steps));
        Assert.Equal(WindowsServicingLogProvider.ResetLogsHandler, step.Handler);
        Assert.Equal(logs, step.Path);
        Assert.Equal([oldLogs, pbr], step.AlsoClears);
        Assert.Equal([logs, oldLogs, pbr], plan.TargetedPaths);
        Assert.Equal([(WindowsServicingLogProvider.ResetLogsHandler, DiskCleanupQuestion.Starts)], handlers.Surveyed);

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        var (handler, volume) = Assert.Single(handlers.Calls);
        Assert.Equal(WindowsServicingLogProvider.ResetLogsHandler, handler);
        Assert.Equal(LongPath.Display(_system.SystemDrive), volume);
        Assert.False(Directory.Exists(logs));
        Assert.False(Directory.Exists(oldLogs));
        Assert.False(Directory.Exists(pbr));
        Assert.True(Directory.Exists(Path.Combine(_system.SystemDrive, "$SysReset")));
        Assert.True(Directory.Exists(Path.Combine(Windows, "Logs")));
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// The one row Windows' cleanup clears is as old as the newest of its three directories, each
    /// dated by the newest write one level down, as every other row here is dated.
    /// </summary>
    [Fact]
    public async Task TheResetLogsAreAsOldAsTheNewestOfTheirDirectories()
    {
        var logs = AtTheTop(Path.Combine("$SysReset", "Logs"));
        var oldLogs = AtTheTop(Path.Combine("$SysReset", "OldOSLogs"));
        var pbr = Populate(Path.Combine("Logs", "PBR"), file: "PBR.log");

        var longAgo = DateTime.UtcNow.AddDays(-400);
        var appended = DateTime.UtcNow.AddDays(-20);

        foreach (var directory in new[] { logs, oldLogs, pbr })
        {
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                EntryTime.Set(file, longAgo);
            }

            EntryTime.Set(directory, longAgo);
        }

        EntryTime.Set(Path.Combine(oldLogs, "setupact.log"), appended);

        var plan = await CreateProvider(FakeDiskCleanupHandlers.Windows()).PlanAsync(ct: TestContext.Current.CancellationToken);

        var step = Assert.IsType<DiskCleanupStep>(Assert.Single(plan.Steps));
        Assert.NotNull(step.LastWritten);
        Assert.Equal(appended, step.LastWritten!.Value, TimeSpan.FromSeconds(1));
    }

    /// <summary>
    /// Where Windows does not register that cleanup, the reset logs stay rather than being deleted by
    /// hand, and the logs removed by path are still offered beside them.
    /// </summary>
    [Fact]
    public async Task LeavesTheResetLogsStandingWhereWindowsOwnCleanupIsMissing()
    {
        var logs = AtTheTop(Path.Combine("$SysReset", "Logs"));
        var cbs = Populate(Path.Combine("Logs", "CBS"), file: "CBS.log");
        var handlers = FakeDiskCleanupHandlers.NoneRegistered();
        var provider = CreateProvider(handlers);

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([cbs], plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(logs, StringComparison.OrdinalIgnoreCase));

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.Empty(handlers.Calls);
        Assert.True(File.Exists(Path.Combine(logs, "setupact.log")));
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// Where Windows' own cleanup finds nothing of its own in the reset logs, they stay: the run would
    /// otherwise ask Windows to clear them and report a failure over a folder exactly as full.
    /// </summary>
    [Fact]
    public async Task LeavesTheResetLogsStandingWhereWindowsOwnCleanupFindsNothing()
    {
        var logs = AtTheTop(Path.Combine("$SysReset", "Logs"));
        var handlers = FakeDiskCleanupHandlers.FindingNothing();
        var provider = CreateProvider(handlers);

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.True(plan.WasNotExamined);

        await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.Empty(handlers.Calls);
        Assert.True(File.Exists(Path.Combine(logs, "setupact.log")));
    }

    /// <summary>
    /// Windows' own cleanup is asked whether it starts while the logs removed by path are measured,
    /// neither before nor after: the measurement waits for the question to be asked, and the handler
    /// answers only once the measurement has reached the servicing logs. A plan that asked only after
    /// measuring leaves the measurement waiting out its patience. What is offered is unchanged.
    /// </summary>
    [Fact]
    public async Task AsksWindowsOwnCleanupWhileTheOtherLogsAreMeasured()
    {
        var logs = AtTheTop(Path.Combine("$SysReset", "Logs"));
        var cbs = Populate(Path.Combine("Logs", "CBS"), file: "CBS.log");
        var inner = new FakeDirectoryScanner();
        var handlers = FakeDiskCleanupHandlers.Measuring(inner.WhenMeasured(cbs));
        var scanner = new MeasuringOnceAsked(inner, handlers.SurveyStarted);
        var provider = new WindowsServicingLogProvider(
            handlers, _environment, new FakeProcessRunner(), FakeProcessInspector.NothingRunning, scanner, _system);

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.True(scanner.MetTheQuestion);
        Assert.Equal([cbs, logs], plan.TargetedPaths);
        Assert.Equal(WindowsServicingLogProvider.ResetLogsHandler, Assert.IsType<DiskCleanupStep>(plan.Steps[1]).Handler);
    }

    /// <summary>
    /// A measurement that fails while Windows' own cleanup is still deciding fails the plan, and the
    /// handler is told to stop and has returned by then, so none is left running past the plan that
    /// started it, where the clean could start a second beside it.
    /// </summary>
    [Fact]
    public async Task AMeasurementThatFailsStopsWindowsOwnCleanupAndWaitsForIt()
    {
        AtTheTop(Path.Combine("$SysReset", "Logs"));
        Populate(Path.Combine("Logs", "CBS"), file: "CBS.log");
        var undecided = new TaskCompletionSource();
        var handlers = FakeDiskCleanupHandlers.Measuring(undecided.Task);
        var failure = new InvalidOperationException("The measurement failed.");
        var scanner = new MeasuringOnceAsked(new FakeDirectoryScanner(), handlers.SurveyStarted, failure);
        var provider = new WindowsServicingLogProvider(
            handlers, _environment, new FakeProcessRunner(), FakeProcessInspector.NothingRunning, scanner, _system);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.PlanAsync(ct: TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

        Assert.Same(failure, thrown);
        Assert.Equal([(WindowsServicingLogProvider.ResetLogsHandler, true)], handlers.Returned);
    }

    /// <summary>The reset logs' declaration, pinned by name as the four removed by path are.</summary>
    [Fact]
    public void TheResetLogDeclarationIsTheThreeDirectoriesWindowsOwnCleanupNames()
    {
        var root = CreateProvider().ResetLogs;

        Assert.Equal(_system.SystemDrive, root.Path);
        Assert.Equal(
            [
                Path.Combine("$SysReset", "Logs"),
                Path.Combine("$SysReset", "OldOSLogs"),
                Path.Combine("Windows", "Logs", "PBR"),
            ],
            root.Locations.Select(l => l.RelativePath));
        Assert.Equal(SystemDriveRoot.Survivors, root.ProtectedNames);
        Assert.True(root.RequiresElevation);
    }

    /// <summary>
    /// Where only the reset logs are there, their measurement is the plan's, so a slower route taken
    /// to measure them is reported rather than the empty measurement of the logs removed by path.
    /// </summary>
    [Fact]
    public async Task ReportsTheRouteTheResetLogsWereMeasuredBy()
    {
        AtTheTop(Path.Combine("$SysReset", "Logs"));
        var provider = new WindowsServicingLogProvider(
            FakeDiskCleanupHandlers.Windows(),
            _environment,
            new FakeProcessRunner(),
            FakeProcessInspector.NothingRunning,
            new DirectoryScanner(FakeMftSourceFactory.Unavailable(FallbackReason.NotElevated)),
            system: _system);

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Single(plan.Steps);
        Assert.Equal(FallbackReason.NotElevated, plan.Fallback);
    }

    /// <summary>
    /// A scanner whose measurements wait, up to a patience, for Windows' own cleanup to be asked, and
    /// then measure or throw <c>failure</c>. A measurement that waited out its patience ran before the
    /// question was asked.
    /// </summary>
    private sealed class MeasuringOnceAsked(FakeDirectoryScanner inner, Task asked, Exception? failure = null) : IDirectoryScanner
    {
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

        private const int Unmeasured = 0, Met = 1, Missed = 2;

        /// <summary>
        /// The first measurement's only: the reset logs are measured after the question in any order,
        /// so a later measurement always finds it asked.
        /// </summary>
        private int _first;

        /// <summary>Whether the first measurement saw the question asked within its patience.</summary>
        public bool MetTheQuestion => Volatile.Read(ref _first) == Met;

        public ScanTuner Tuning => inner.Tuning;

        public async ValueTask<IReadOnlyList<ScanResult>> MeasureManyAsync(
            IReadOnlyList<ScanRequest> requests,
            MinimumAge keep = default,
            IProgress<ScanSize>? progress = null,
            CancellationToken ct = default)
        {
            var met = await Task.WhenAny(asked, Task.Delay(Patience, ct)).ConfigureAwait(false) == asked;
            Interlocked.CompareExchange(ref _first, met ? Met : Missed, Unmeasured);

            if (failure is not null)
            {
                throw failure;
            }

            return await inner.MeasureManyAsync(requests, keep, progress, ct).ConfigureAwait(false);
        }

        public ValueTask<ScanResult> MeasureAsync(
            string path,
            MinimumAge keep = default,
            ScanBounds bounds = default,
            IProgress<ScanSize>? progress = null,
            CancellationToken ct = default) =>
            inner.MeasureAsync(path, keep, bounds, progress, ct);

        public ValueTask<AgedScan> MeasureAgedAsync(string path, MinimumAge age, IProgress<ScanSize>? progress = null, CancellationToken ct = default) =>
            inner.MeasureAgedAsync(path, age, progress, ct);

        public ValueTask<IReadOnlyList<ScanResult>> MeasureFromDiskAsync(IReadOnlyList<ScanRequest> requests, CancellationToken ct = default) =>
            inner.MeasureFromDiskAsync(requests, ct);

        public ValueTask<IReadOnlyList<string>?> TryFindDirectoriesAsync(
            DirectorySearch search,
            string root,
            CancellationToken ct = default) =>
            inner.TryFindDirectoriesAsync(search, root, ct);

        public void Invalidate() => inner.Invalidate();

        public PassHold Hold() => inner.Hold();
    }
}
