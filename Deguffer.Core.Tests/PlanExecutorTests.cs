using Deguffer.Core.Execution;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Core.SystemProtection;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// What the executor reports a run reclaimed, which is the one number the user checks the tool
/// against. §5.4 names the cost of getting it wrong: "the user will prune, see no change, and lose
/// trust in the tool."
///
/// It had no test file of its own. Seven of the eight providers that emit a command step never call
/// <c>ExecuteAsync</c> in their own tests, so the arithmetic below ran unexamined.
/// </summary>
public sealed class PlanExecutorTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>
    /// A record under this test's own invented profile. The executor requires one precisely so that
    /// nothing can default to the signed-in user's, which is what a suite run would otherwise write
    /// into.
    /// </summary>
    private RefusalRecord RefusalLog => RefusalRecord.For(new FakeUserEnvironment(_temp.Path));

    /// <summary>
    /// Every deletion records where Windows refused it, so the next preview of the same location can
    /// leave out what is still refused — and a later clean that is refused nothing clears what an
    /// earlier one recorded, or the row would go on hiding bytes that are free to go.
    /// </summary>
    [Fact]
    public async Task RecordsWhereADeletionWasRefusedAndClearsItOnceNothingIs()
    {
        var cache = _temp.CreateDirectory("cache");
        var held = _temp.CreateFile(2048, "cache", "packages", "held.nupkg");

        var executor = new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog);
        var plan = PlanDeleting(new DeleteDirectoryStep(cache, "A cache"));

        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var refused = await executor.ExecuteAsync(plan, runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);

            Assert.Equal(new RefusalTally(1, 2048), refused.Refused.InUse);
            Assert.Equal([Path.Combine(cache, "packages")], RefusalLog.At(cache));
        }

        await executor.ExecuteAsync(plan, runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);

        Assert.Empty(RefusalLog.At(cache));
    }

    /// <summary>
    /// A single named file is its own place, and a file the guard kept was not asked about at all —
    /// so an earlier refusal there is still the latest answer, and must not be cleared by a step that
    /// never reached Windows.
    /// </summary>
    [Fact]
    public async Task RecordsARefusedFileAsItselfAndLeavesTheRecordAloneWhenTheGuardKeptIt()
    {
        var dump = _temp.CreateFile(4096, "Windows", "MEMORY.DMP");
        var executor = new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog);
        var step = new DeleteFileStep(dump, "A crash dump");

        using (new FileStream(dump, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await executor.ExecuteAsync(PlanDeleting(step), runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);
        }

        Assert.Equal([dump], RefusalLog.At(dump));

        var guarded = PlanDeleting(step) with { Keep = MinimumAge.WithinHours(8, DateTime.UtcNow) };
        var kept = await executor.ExecuteAsync(guarded, runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);

        Assert.Equal(1, Assert.Single(kept.Steps).Kept);
        Assert.Equal([dump], RefusalLog.At(dump));
    }

    /// <summary>
    /// A link that appeared at a file step's path after the preview is left under the guard, and the
    /// step says so, rather than reporting "Removed." with nothing reclaimed and nothing kept.
    /// </summary>
    [Fact]
    public async Task LeavesALinkAtAFileStepThatChangedInsideTheWindow()
    {
        var target = TempDirectory.Age(_temp.CreateFile(4096, "precious", "irreplaceable.bin"), TimeSpan.FromDays(9));
        var link = Path.Combine(_temp.CreateDirectory("Windows"), "MEMORY.DMP");

        SymbolicLink.ToFile(link, target);

        var plan = PlanDeleting(new DeleteFileStep(link, "A crash dump"))
            with { Keep = MinimumAge.WithinHours(8, DateTime.UtcNow) };

        var result = await new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog)
            .ExecuteAsync(plan, runReach: null, residue: null, activity: null, progress: null, underway: null, ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(result.Steps);

        Assert.True(File.Exists(link), "a link made a moment ago was removed under a guard");
        Assert.True(File.Exists(target), "a file was deleted through a link");
        Assert.Equal("Left alone: it changed too recently.", step.Message);
        Assert.Equal(1, step.Kept);
        Assert.Equal(1, result.Steps.Sum(step => step.Kept));
    }

    /// <summary>
    /// A clear that took something and was denied the rest says so in those words. Windows' own
    /// refusal is staged, so the reason is the one a real denial produces rather than a fake's.
    /// </summary>
    [Fact]
    public async Task SaysAClearLeftWhatWindowsDeniedRatherThanCallingItInUse()
    {
        var scratch = _temp.CreateDirectory("scratch");
        _temp.CreateFile(1024, "scratch", "abandoned.tmp");
        var guarded = _temp.CreateFile(2048, "scratch", "profile", "Cookies");

        using var undeletable = new UndeletableFile(guarded);

        var executor = new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog);
        var result = await executor.ExecuteAsync(
            PlanDeleting(new ClearDirectoryStep(scratch, "Scratch files")), runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);

        var step = Assert.Single(result.Steps);

        Assert.True(step.Succeeded);
        Assert.Contains(
            $"1 file ({FreeSpace.Format(2048)}) left in place because Windows would not let Deguffer remove it",
            step.Message!,
            StringComparison.Ordinal);
        Assert.DoesNotContain("in use", step.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(guarded), "the fixture let a denied file go");
    }

    /// <summary>
    /// §9 through each of the three removals a plan can hold. The store stays, the step still
    /// succeeds at what it could do, and its sentence names the rule rather than a refusal, the guard
    /// or a program in use — the three things a reader would otherwise go looking for.
    /// </summary>
    [Fact]
    public async Task ADirectoryStepLeavesAnOutlookDataFileAndSaysWhy()
    {
        var cache = _temp.CreateDirectory("cache");
        var archive = _temp.CreateFile(4096, "cache", "saved", "archive.pst");
        _temp.CreateFile(1024, "cache", "blob.bin");

        var executor = new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog);
        var result = await executor.ExecuteAsync(
            PlanDeleting(new DeleteDirectoryStep(cache, "A cache")), runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);

        var step = Assert.Single(result.Steps);

        Assert.True(File.Exists(archive), "an Outlook data file was deleted");
        Assert.True(step.Succeeded);
        Assert.Equal(1, step.MailStores);
        Assert.Equal(1, result.Steps.Sum(step => step.MailStores));
        Assert.Equal(1024, step.BytesReclaimed);
        Assert.Contains("1 Outlook data file left alone", step.Message!, StringComparison.Ordinal);
        Assert.DoesNotContain("changed recently", step.Message!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AClearStepLeavesAnOutlookDataFileAndSaysWhy()
    {
        var scratch = _temp.CreateDirectory("scratch");
        var archive = _temp.CreateFile(4096, "scratch", "Temp1_mail.zip", "archive.pst");
        _temp.CreateFile(1024, "scratch", "abandoned.tmp");

        var executor = new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog);
        var result = await executor.ExecuteAsync(
            PlanDeleting(new ClearDirectoryStep(scratch, "Scratch files")), runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);

        var step = Assert.Single(result.Steps);

        Assert.True(File.Exists(archive), "an Outlook data file was deleted");
        Assert.True(step.Succeeded);
        Assert.Equal(1, step.MailStores);
        Assert.StartsWith("Cleared", step.Message!, StringComparison.Ordinal);
        Assert.Contains("1 Outlook data file left alone", step.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// A step whose whole subject is a store did nothing, and nothing was meant to go: the same shape
    /// as a file the guard kept, and reported the same way — a success that says what stayed.
    /// </summary>
    [Fact]
    public async Task AFileStepNamingAnOutlookDataFileLeavesItAndSaysWhy()
    {
        var archive = _temp.CreateFile(4096, "Downloads", "archive.pst");

        var executor = new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog);
        var result = await executor.ExecuteAsync(
            PlanDeleting(new DeleteFileStep(archive, "A file")), runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);

        var step = Assert.Single(result.Steps);

        Assert.True(File.Exists(archive), "an Outlook data file was deleted");
        Assert.True(step.Succeeded);
        Assert.Equal(1, step.MailStores);
        Assert.Equal(0, step.EntriesRemoved);
        Assert.Contains("Outlook data file", step.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// A plan is made minutes before it runs, and a store can arrive in between — an archive saved
    /// into a cache folder while the preview sat on screen. A tool's own command cannot leave it, so
    /// the executor looks on the disk again immediately before it runs one, as it asks the guard
    /// again before it deletes a file.
    /// </summary>
    [Fact]
    public async Task DoesNotRunAToolsCommandWhenAStoreArrivedInsideWhatItClearsAfterThePreview()
    {
        var cache = _temp.CreateDirectory("npm-cache");
        _temp.CreateFile(4096, "npm-cache", "_cacache", "blob");

        var command = new RunCommandStep("npm.cmd", "cache clean --force", "Clear the npm cache")
        {
            WhenCancelled = CancelledCommand.Ended,
            Estimated = new ScanSize(4096, 4096),
            MeasuredPaths = [cache],
        };

        var archive = _temp.CreateFile(8192, "npm-cache", "saved", "archive.pst");

        // The program answers, so a command that ran anyway fails the assertion rather than the fake.
        var runner = new FakeProcessRunner().Responding(command.FileName, command.Arguments, string.Empty);
        var executor = new PlanExecutor(runner, ParallelEnumerationScanner.Default, RefusalLog);
        var result = await executor.ExecuteAsync(PlanDeleting(command), runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);

        var step = Assert.Single(result.Steps);

        Assert.Empty(runner.Invocations);
        Assert.False(step.Succeeded);
        Assert.Equal(1, step.MailStores);
        Assert.Contains(archive, step.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(archive));
    }

    /// <summary>A command has administrator rights only where its step says that the work needs them.</summary>
    [Theory]
    [InlineData(false, ToolRights.Ordinary)]
    [InlineData(true, ToolRights.Administrator)]
    public async Task ACommandHasOnlyTheRightsItsStepNeeds(bool requiresElevation, ToolRights rights)
    {
        var command = new RunCommandStep(@"C:\Windows\System32\tool.exe", "clean", "Clear a cache")
        {
            WhenCancelled = CancelledCommand.Ended,
            Estimated = ScanSize.Zero,
            RequiresElevation = requiresElevation,
        };

        var runner = new FakeProcessRunner().Responding(command.FileName, command.Arguments, string.Empty);
        var executor = new PlanExecutor(runner, ParallelEnumerationScanner.Default, RefusalLog);
        await executor.ExecuteAsync(PlanDeleting(command), runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);

        Assert.Equal(rights, Assert.Single(runner.Invocations).Run.Rights);
    }

    /// <summary>
    /// A tool's own command may follow a link inside what it clears: pip's purge walks into a junction
    /// and deletes the files on the far side. So a command is not run over a tree that holds a link,
    /// at any depth, and what the link points at is untouched.
    /// </summary>
    [Theory]
    [MemberData(nameof(DirectoryLink.Kinds), MemberType = typeof(DirectoryLink))]
    public async Task DoesNotRunAToolsCommandOverATreeHoldingALink(DirectoryLinkKind kind)
    {
        var cache = _temp.CreateDirectory("pip-cache");
        _temp.CreateFile(4096, "pip-cache", "http-v2", "a", "blob");
        var elsewhere = _temp.CreateDirectory("elsewhere");
        var precious = _temp.CreateFile(16, "elsewhere", "precious.txt");
        var link = Path.Combine(cache, "http-v2", "a", "linked");
        DirectoryLink.Create(kind, link, elsewhere);

        var command = new RunCommandStep("pip.exe", "cache purge", "Clear the pip cache")
        {
            WhenCancelled = CancelledCommand.Ended,
            Estimated = new ScanSize(4096, 4096),
            MeasuredPaths = [cache],
        };

        // The program answers, so a command that ran anyway fails the assertion rather than the fake.
        var runner = new FakeProcessRunner().Responding(command.FileName, command.Arguments, string.Empty);
        var executor = new PlanExecutor(runner, ParallelEnumerationScanner.Default, RefusalLog);
        var result = await executor.ExecuteAsync(PlanDeleting(command), runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);

        var step = Assert.Single(result.Steps);

        Assert.Empty(runner.Invocations);
        Assert.False(step.Succeeded);
        Assert.Contains(link, step.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("never removes anything through a link", step.Message!, StringComparison.Ordinal);
        Assert.True(File.Exists(precious));
    }

    /// <summary>
    /// The look on the disk before a command walks everything it clears and can take minutes, and a
    /// target check guards against what the machine does in that time: a build started, or a handle
    /// given to another item. So the check is asked again once the look is done, and a change it finds
    /// then stops the command as surely as one found before.
    /// </summary>
    [Fact]
    public async Task AsksATargetCheckAgainAfterTheLookAndBeforeTheCommand()
    {
        var cache = _temp.CreateDirectory("tool-cache");
        _temp.CreateFile(4096, "tool-cache", "blob");
        var check = new ChangesAnswerAfterFirstAsk("a build started while the folders were looked over");

        var command = new RunCommandStep("tool.exe", "clean", "Clear the tool's cache")
        {
            WhenCancelled = CancelledCommand.Ended,
            Estimated = new ScanSize(4096, 4096),
            MeasuredPaths = [cache],
            TargetCheck = check,
        };

        // The program answers, so a command that ran anyway fails the assertion rather than the fake.
        var runner = new FakeProcessRunner().Responding(command.FileName, command.Arguments, string.Empty);
        var executor = new PlanExecutor(runner, ParallelEnumerationScanner.Default, RefusalLog);
        var result = await executor.ExecuteAsync(PlanDeleting(command), runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);

        var step = Assert.Single(result.Steps);

        Assert.Equal(2, check.Asked);
        Assert.Empty(runner.Invocations);
        Assert.False(step.Succeeded);
        Assert.Equal("Not run: a build started while the folders were looked over.", step.Message);
    }

    /// <summary>
    /// A command that is to start without some variables is asked of the runner without them, so git's
    /// prune reads the repository it was sent to rather than one an inherited <c>GIT_DIR</c> names. The
    /// variables a step sets are asked for in the same way.
    /// </summary>
    [Fact]
    public async Task RunsACommandWithoutTheVariablesItsStepUnsetsAndWithThoseItSets()
    {
        var unset = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "GIT_DIR", "GIT_INDEX_FILE" };
        var command = new RunCommandStep("git.exe", "lfs prune", "Prune")
        {
            WhenCancelled = CancelledCommand.Ended,
            Preamble = "-c core.pager=",
            Unset = unset,
            Set = new Dictionary<string, string> { ["GIT_NO_LAZY_FETCH"] = "1" },
        };

        var runner = new FakeProcessRunner().Responding(command.FileName, "-c core.pager= lfs prune", string.Empty);
        var executor = new PlanExecutor(runner, ParallelEnumerationScanner.Default, RefusalLog);
        await executor.ExecuteAsync(PlanDeleting(command), runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);

        var run = Assert.Single(runner.Invocations).Run;

        Assert.True(run.Unset.SetEquals(unset), $"The command was run without: {string.Join(", ", run.Unset)}.");
        Assert.Equal(new Dictionary<string, string> { ["GIT_NO_LAZY_FETCH"] = "1" }, run.Set);
        Assert.Equal(CancelledCommand.Ended, run.WhenCancelled);
    }

    /// <summary>The same for a Recycle Bin Windows would empty whole: a store deleted into it after the preview.</summary>
    [Fact]
    public async Task DoesNotEmptyABinWhenAStoreArrivedInItAfterThePreview()
    {
        var volume = _temp.CreateDirectory("volumes", "D");
        var bin = _temp.CreateDirectory("volumes", "D", "$Recycle.Bin", FakeUserEnvironment.SecurityIdentifier);
        var store = _temp.CreateFile(8192, "volumes", "D", "$Recycle.Bin", FakeUserEnvironment.SecurityIdentifier, "$RA1B2C3.pst");

        var emptier = new FakeRecycleBinEmptier();
        var executor = new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog, [new RecycleBinRun(emptier)]);
        var result = await executor.ExecuteAsync(
            PlanDeleting(new EmptyRecycleBinStep(bin, "A bin")), runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);

        var step = Assert.Single(result.Steps);

        Assert.Empty(emptier.VolumeRoots);
        Assert.False(step.Succeeded);
        Assert.Equal(1, step.MailStores);
        Assert.True(File.Exists(store));
        Assert.True(Directory.Exists(volume));
    }

    /// <summary>
    /// The routes that hand Windows a whole volume, a cloud account, the restore points or a profile are
    /// never defaulted to the machine's own, so an executor given none cannot carry out a step that needs
    /// one. It refuses the plan before the first step runs, so nothing is half done.
    /// </summary>
    [Theory]
    [InlineData("recycle-bin")]
    [InlineData("disk-cleanup")]
    [InlineData("cloud")]
    [InlineData("restore-points")]
    [InlineData("profile")]
    public async Task RefusesAPlanWhoseRouteItWasNotGivenBeforeRemovingAnything(string route)
    {
        var cache = _temp.CreateDirectory("cache");
        var file = _temp.CreateFile(4096, "cache", "blob");
        var bin = _temp.CreateDirectory("volumes", "D", "$Recycle.Bin", FakeUserEnvironment.SecurityIdentifier);

        CleanupStep needsARoute = route switch
        {
            "recycle-bin" => new EmptyRecycleBinStep(bin, "A bin"),
            "disk-cleanup" => new DiskCleanupStep(cache, "A leftover") { Handler = "Previous Installations", Volume = @"C:\" },
            "cloud" => new ReleaseLocalCopiesStep(cache, "OneDrive", "Local copies"),
            "restore-points" => new RemoveRestorePointsStep([], new RestorePoint(2, DateTime.UnixEpoch, "Kept"), "Restore points"),
            _ => new RemoveProfileStep(
                new Profiles.UserProfile("S-1-5-21-1-2-3-1002", @"C:\Users\testuser", Profiles.ProfileLoad.NotLoaded, null),
                "A profile"),
        };

        var plan = PlanDeleting(new DeleteDirectoryStep(cache, "A cache")) with
        {
            Steps = [new DeleteDirectoryStep(cache, "A cache"), needsARoute],
        };

        var executor = new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => executor.ExecuteAsync(plan, runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken));

        Assert.Contains(needsARoute.GetType().Name, refused.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(file), "a step ran before the plan was refused");
        Assert.True(Directory.Exists(bin));
    }

    /// <summary>
    /// A route is found by the kind of step it carries, so a route given for one kind never stands in for
    /// another: a plan holding a Disk Cleanup step is refused by an executor given only a Recycle Bin's
    /// route, before its first step runs and without the bin's route being asked anything.
    /// </summary>
    [Fact]
    public async Task ARouteForAnotherKindOfStepDoesNotCarryAStep()
    {
        var cache = _temp.CreateDirectory("cache");
        var file = _temp.CreateFile(4096, "cache", "blob");
        var leftover = _temp.CreateDirectory("leftover");
        var handled = new DiskCleanupStep(leftover, "A leftover") { Handler = "Previous Installations", Volume = @"C:\" };

        var plan = PlanDeleting(new DeleteDirectoryStep(cache, "A cache")) with
        {
            Steps = [new DeleteDirectoryStep(cache, "A cache"), handled],
        };

        var emptier = new FakeRecycleBinEmptier();
        var executor = new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog, [new RecycleBinRun(emptier)]);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => executor.ExecuteAsync(plan, runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken));

        Assert.Contains(nameof(DiskCleanupStep), refused.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(file), "a step ran before the plan was refused");
        Assert.Empty(emptier.VolumeRoots);
    }

    /// <summary>
    /// Two routes for one kind of step would leave which of them acts to the order they were given in,
    /// so the executor refuses to be built with them rather than choosing one.
    /// </summary>
    [Fact]
    public void RefusesTwoRoutesForOneKindOfStep()
    {
        Assert.Throws<ArgumentException>(() => new PlanExecutor(
            new FakeProcessRunner(),
            ParallelEnumerationScanner.Default,
            RefusalLog,
            [new RecycleBinRun(new FakeRecycleBinEmptier()), new RecycleBinRun(new FakeRecycleBinEmptier())]));
    }

    /// <summary>
    /// A Recycle Bin removed file by file goes whole or not at all: a deleted folder and the record
    /// that restores it are two entries. Stepping over a store that arrived in one after the preview
    /// would keep the store and take its record, so an indivisible step is looked at again on the disk
    /// and refused whole.
    /// </summary>
    [Fact]
    public async Task DoesNotRemoveAnIndivisibleFolderWhenAStoreArrivedInItAfterThePreview()
    {
        var bin = _temp.CreateDirectory("volumes", "D", "$Recycle.Bin", FakeUserEnvironment.SecurityIdentifier);
        var step = new DeleteDirectoryStep(bin, "A bin") { IsIndivisible = true };

        var store = _temp.CreateFile(
            8192, "volumes", "D", "$Recycle.Bin", FakeUserEnvironment.SecurityIdentifier, "$RDEF456", "mail", "archive.pst");
        var record = _temp.CreateFile(544, "volumes", "D", "$Recycle.Bin", FakeUserEnvironment.SecurityIdentifier, "$IDEF456");

        var executor = new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog);
        var result = await executor.ExecuteAsync(PlanDeleting(step), runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);

        var outcome = Assert.Single(result.Steps);

        Assert.True(File.Exists(store), "a store was removed");
        Assert.True(File.Exists(record), "the record that restores the folder holding a store was removed");
        Assert.False(outcome.Succeeded);
        Assert.Equal(1, outcome.MailStores);
        Assert.Contains(store, outcome.Message!, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// §9 against §5.3 for a tool's own command. The tool clears what it was sent to whole, so a folder
    /// inside that Windows will not let Deguffer list could hold a store nobody saw, and the command
    /// does not run. The look used to skip that folder and answer "no store".
    /// </summary>
    [Fact]
    public async Task DoesNotRunAToolsCommandWhenAFolderInsideWhatItClearsWillNotBeListed()
    {
        var cache = _temp.CreateDirectory("npm-cache");
        _temp.CreateFile(4096, "npm-cache", "_cacache", "blob");
        var locked = _temp.CreateDirectory("npm-cache", "saved");
        var archive = _temp.CreateFile(8192, "npm-cache", "saved", "archive.pst");

        var command = new RunCommandStep("npm.cmd", "cache clean --force", "Clear the npm cache")
        {
            WhenCancelled = CancelledCommand.Ended,
            Estimated = new ScanSize(4096, 4096),
            MeasuredPaths = [cache],
        };

        var runner = new FakeProcessRunner().Responding(command.FileName, command.Arguments, string.Empty);
        var executor = new PlanExecutor(runner, ParallelEnumerationScanner.Default, RefusalLog);

        StepOutcome step;
        using (new DeniedDirectory(locked))
        {
            step = Assert.Single(
                (await executor.ExecuteAsync(PlanDeleting(command), runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken)).Steps);
        }

        Assert.Empty(runner.Invocations);
        Assert.False(step.Succeeded);
        Assert.Equal(0, step.MailStores);
        Assert.StartsWith($"Not run: Windows would not let Deguffer look inside {locked},", step.Message!, StringComparison.Ordinal);
        Assert.True(File.Exists(archive));
    }

    /// <summary>The same for a Recycle Bin Windows would empty whole: a deleted folder it will not list.</summary>
    [Fact]
    public async Task DoesNotEmptyABinWhenAFolderInItWillNotBeListed()
    {
        var volume = _temp.CreateDirectory("volumes", "D");
        var bin = _temp.CreateDirectory("volumes", "D", "$Recycle.Bin", FakeUserEnvironment.SecurityIdentifier);
        var locked = _temp.CreateDirectory("volumes", "D", "$Recycle.Bin", FakeUserEnvironment.SecurityIdentifier, "$RDEF456");
        var store = _temp.CreateFile(
            8192, "volumes", "D", "$Recycle.Bin", FakeUserEnvironment.SecurityIdentifier, "$RDEF456", "archive.pst");

        var emptier = new FakeRecycleBinEmptier();
        var executor = new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog, [new RecycleBinRun(emptier)]);

        StepOutcome step;
        using (new DeniedDirectory(locked))
        {
            step = Assert.Single((await executor.ExecuteAsync(
                PlanDeleting(new EmptyRecycleBinStep(bin, "A bin")), runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken)).Steps);
        }

        Assert.Empty(emptier.VolumeRoots);
        Assert.False(step.Succeeded);
        Assert.Contains(locked, step.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(store));
        Assert.True(Directory.Exists(volume));
    }

    /// <summary>
    /// The same for a Recycle Bin removed file by file. The walk would leave the folder it cannot list
    /// and take the record that restores it, so a store inside would stay with nothing able to put it
    /// back. The step is refused whole.
    /// </summary>
    [Fact]
    public async Task DoesNotRemoveAnIndivisibleFolderWhenAFolderInItWillNotBeListed()
    {
        var bin = _temp.CreateDirectory("volumes", "D", "$Recycle.Bin", FakeUserEnvironment.SecurityIdentifier);
        var locked = _temp.CreateDirectory("volumes", "D", "$Recycle.Bin", FakeUserEnvironment.SecurityIdentifier, "$RDEF456");
        var store = _temp.CreateFile(
            8192, "volumes", "D", "$Recycle.Bin", FakeUserEnvironment.SecurityIdentifier, "$RDEF456", "archive.pst");
        var record = _temp.CreateFile(544, "volumes", "D", "$Recycle.Bin", FakeUserEnvironment.SecurityIdentifier, "$IDEF456");

        var executor = new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog);

        StepOutcome outcome;
        using (new DeniedDirectory(locked))
        {
            outcome = Assert.Single((await executor.ExecuteAsync(
                PlanDeleting(new DeleteDirectoryStep(bin, "A bin") { IsIndivisible = true }),
                runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken)).Steps);
        }

        Assert.True(File.Exists(store), "a store was removed");
        Assert.True(File.Exists(record), "the record that restores a folder nobody could list was removed");
        Assert.False(outcome.Succeeded);
        Assert.Contains(locked, outcome.Message!, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The last check before a removal. A provider should never plan the account's own folder, and
    /// every provider handed a folder by a setting asks first — but a step that names one anyway must
    /// not run, because it would take somebody's files and §5.6 would protect only the profile above.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task NeverRemovesOneOfTheAccountsOwnFoldersEvenWhenAStepNamesIt(bool clear, bool extended)
    {
        var environment = new FakeUserEnvironment(_temp.Path);
        var plain = Path.Combine(environment.UserProfile, "Downloads");
        var downloads = extended ? LongPath.Extended(plain) : plain;
        Assert.Equal(extended, downloads.StartsWith(@"\\?\", StringComparison.Ordinal));
        var kept = _temp.CreateFile(2048, "profile", "Downloads", "setup.exe");
        var step = clear
            ? (CleanupStep)new ClearDirectoryStep(downloads, "A cache")
            : new DeleteDirectoryStep(downloads, "A cache");

        var result = await new PlanExecutor(
                new FakeProcessRunner(),
                ParallelEnumerationScanner.Default,
                RefusalLog,
                environment: environment,
                system: new FakeSystemDirectories(Path.Combine(_temp.Path, "machine")))
            .ExecuteAsync(PlanDeleting(step), runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);

        Assert.True(File.Exists(kept));
        var outcome = Assert.Single(result.Steps);
        Assert.False(outcome.Succeeded);
        Assert.Contains("one of your own folders", outcome.Message, StringComparison.Ordinal);
        Assert.Equal(0, result.BytesReclaimed);
    }

    /// <summary>
    /// The same last check for a step naming the folder through a letter <c>subst</c> made for the
    /// profile. The executor asks about every path the folder is reachable at, so the step does not
    /// run. With the same machine, a step naming an ordinary folder in the profile still runs (§5.6).
    /// </summary>
    [Fact]
    public async Task NeverRemovesOneOfTheAccountsOwnFoldersNamedThroughASubstitutedLetter()
    {
        var environment = new FakeUserEnvironment(_temp.Path);
        var letter = UnmappedDriveLetter.Any();
        var volumes = new FakeVolumeInventory().Substituting(letter, environment.UserProfile);
        var executor = new PlanExecutor(
            new FakeProcessRunner(),
            ParallelEnumerationScanner.Default,
            RefusalLog,
            environment: environment,
            system: new FakeSystemDirectories(Path.Combine(_temp.Path, "machine")),
            volumes: volumes);
        var cache = _temp.CreateDirectory("profile", "cache");

        var refused = await executor.ExecuteAsync(
            PlanDeleting(new DeleteDirectoryStep(LongPath.Extended(Path.Join(letter, "Downloads")), "A cache")),
            runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);

        var outcome = Assert.Single(refused.Steps);
        Assert.False(outcome.Succeeded);
        Assert.Contains("one of your own folders", outcome.Message, StringComparison.Ordinal);

        var removed = await executor.ExecuteAsync(
            PlanDeleting(new DeleteDirectoryStep(cache, "A cache")),
            runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);

        Assert.True(Assert.Single(removed.Steps).Succeeded);
        Assert.False(Directory.Exists(cache));
    }

    /// <summary>
    /// A file standing where a directory step's folder was is left alone and said to be, rather than
    /// reported as the folder removed. A folder that is simply gone is still a success, and is asserted
    /// beside it so the two stay apart.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LeavesAFileWhereADirectoryStepsFolderWasAndSaysSo(bool clear)
    {
        var file = _temp.CreateFile(1024, "cache");
        var sibling = _temp.CreateFile(16, "beside.bin");
        CleanupStep step = clear ? new ClearDirectoryStep(file, "A cache") : new DeleteDirectoryStep(file, "A cache");

        var result = await new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog)
            .ExecuteAsync(PlanDeleting(step), runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);

        var outcome = Assert.Single(result.Steps);

        Assert.False(outcome.Succeeded);
        Assert.Equal(LeftInPlace.NotAFolder, outcome.Message);
        Assert.Equal(0, outcome.BytesReclaimed);

        // §5.6: nothing was taken, at the path or beside it.
        Assert.Equal(1024, new FileInfo(file).Length);
        Assert.True(File.Exists(sibling));
        Assert.True(result.Verification!.Passed);
    }

    /// <summary>
    /// The same file at the path of a step that goes whole or not at all is met before anything is
    /// deleted, and the run used to say Windows would not let Deguffer look inside it, though nothing
    /// was refused. The step says what stands there, and the file and what is beside it stay (§5.6).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaysAFileStandsWhereAnAllOrNothingStepsFolderWas(bool indivisible)
    {
        var file = _temp.CreateFile(1024, "cache");
        var sibling = _temp.CreateFile(16, "beside.bin");
        var step = indivisible
            ? new DeleteDirectoryStep(file, "A cache") { IsIndivisible = true }
            : new DeleteDirectoryStep(file, "A cache") { IsAllOrNothing = true };

        var result = await new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog)
            .ExecuteAsync(PlanDeleting(step), runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);

        var outcome = Assert.Single(result.Steps);

        Assert.False(outcome.Succeeded);
        Assert.StartsWith(
            $"Nothing was removed: a file now stands where the folder {file} was, so this is not what the preview showed.",
            outcome.Message!,
            StringComparison.Ordinal);
        Assert.Equal(1024, new FileInfo(file).Length);
        Assert.True(File.Exists(sibling));
        Assert.True(result.Verification!.Passed);
    }

    [Fact]
    public async Task StillReportsAFolderThatWentBeforeTheRunAsRemoved()
    {
        var result = await new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog)
            .ExecuteAsync(
                PlanDeleting(new DeleteDirectoryStep(Path.Combine(_temp.Path, "gone"), "A cache")),
                runReach: null,
                residue: null,
                activity: null,
                progress: null,
                underway: null,
                TestContext.Current.CancellationToken);

        var outcome = Assert.Single(result.Steps);

        Assert.True(outcome.Succeeded);
        Assert.Equal("Removed.", outcome.Message);
    }

    /// <summary>
    /// A file standing where an index was is no evidence the index went, so the removal of the index
    /// is not complete and the directory it indexes is not touched. The removal read the file as the
    /// index gone. Asked of the index removal itself, because in a run the judgement made on what the
    /// step gathered meets the file first and stops the step before the index removal.
    /// </summary>
    [Fact]
    public async Task AFileWhereAnIndexWasLeavesTheIndexRemovalIncomplete()
    {
        var index = _temp.CreateFile(64, "project", "index");
        var output = _temp.CreateDirectory("project", "out");
        var step = new DeleteDirectoryStep(output, "Output") { IndexedBy = [index] };

        var gathered = await GatheredRemoval.TakeAsync(step.IndexedBy, MinimumAge.Off, WindowsFileSystem.Default, TimeProvider.System, TestContext.Current.CancellationToken);
        var removal = await IndexRemoval.RemoveAsync(step, gathered, RefusalLog, new RunResidue(), WindowsFileSystem.Default, TimeProvider.System, new ThreadAllowance(DirectoryRemover.MostAtOnce), TestContext.Current.CancellationToken);

        Assert.False(removal.Complete);
        Assert.True(removal.NotADirectory);

        var outcome = removal.Stopped(step);

        Assert.False(outcome.Succeeded);
        Assert.Equal(
            $"Left {LongPath.Display(output)} alone: a file now stands where part of its index was, "
            + "so nothing shows the index is gone.",
            outcome.Message);
        Assert.Equal(64, new FileInfo(index).Length);
    }

    /// <summary>
    /// The same file met by a whole run: whatever stops it, the folder the index belongs to and the
    /// file both stay (§5.6).
    /// </summary>
    [Fact]
    public async Task LeavesTheIndexedFolderAloneWhenAFileStandsWhereItsIndexWas()
    {
        var index = _temp.CreateFile(64, "project", "index");
        var output = _temp.CreateDirectory("project", "out");
        var built = _temp.CreateFile(1024, "project", "out", "built.bin");
        var step = new DeleteDirectoryStep(output, "Output") { IndexedBy = [index] };

        var result = await new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog)
            .ExecuteAsync(PlanDeleting(step), runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken);

        var outcome = Assert.Single(result.Steps);

        Assert.False(outcome.Succeeded);
        Assert.StartsWith(
            $"Nothing was removed: a file now stands where the folder {index} was,", outcome.Message!, StringComparison.Ordinal);
        Assert.True(File.Exists(built));
        Assert.Equal(64, new FileInfo(index).Length);
    }

    /// <summary>
    /// An index that went whole, and a file where the folder it indexes was: what came out was the
    /// index, and the sentence says so rather than calling the folder removed. Asked of the outcome
    /// directly, because in a run the judgement made on what the step gathered meets the file first.
    /// </summary>
    [Fact]
    public void AnIndexRemovedBeforeAFileWasFoundAtTheFolderIsNotCalledTheFolderRemoved()
    {
        var step = new DeleteDirectoryStep(Path.Combine(_temp.Path, "out"), "Output")
        {
            IndexedBy = [Path.Combine(_temp.Path, "index")],
        };
        var removal = new RemovalOutcome(64, Refusals.None, RootRemoved: false, EntriesRemoved: 2) { NotADirectory = true };

        var outcome = DirectoryStepRun.Deleted(step, removal, stores: 0);

        Assert.True(outcome.Succeeded);
        Assert.Equal(64, outcome.BytesReclaimed);
        Assert.Equal("Removed its index, and left alone a file that now stands where this folder was.", outcome.Message);
    }

    private static CleanupPlan PlanDeleting(CleanupStep step) => new()
    {
        ProviderId = "test",
        ProviderName = "Test",
        Tier = SafetyTier.RegenerableCache,
        WhatHappensOnNextUse = "Nothing.",
        Steps = [step],
    };

    /// <summary>
    /// A command step's reclaim is the plan-time figure minus a re-measurement of the same paths,
    /// and both readings go through the provider's own scanner. Where the volume index serves them
    /// the second one is not a measurement at all: it is the same pre-command snapshot, because
    /// nothing invalidates the index between planning and executing — <c>Invalidate</c> is called
    /// once, at the top of a planning pass. The two readings cancel and a clean that freed
    /// gigabytes reports nothing.
    ///
    /// <para>Observed on a real volume, elevated, before this test was written: a 10 MB tree
    /// measured through the index at 10,485,760 bytes, deleted, then measured again through the
    /// same scanner at 10,485,760 bytes. Not a rounding difference — the identical figure.</para>
    ///
    /// <para>The fixture serves the table from before the command ran, which is exactly the
    /// snapshot the product holds: the index is built during planning and kept for the life of the
    /// pass. The command here deletes the tree, so a genuine second look answers zero.</para>
    /// </summary>
    [Fact]
    public async Task ReportsWhatACommandFreedRatherThanSubtractingASnapshotFromItself()
    {
        var (cache, fixture) = MirroredTree.Realise(
            _temp,
            new TreeDirectory("cache", new TreeFile("a.bin", 4096), new TreeFile("b.bin", 8192)));

        var scanner = new DirectoryScanner(FakeMftSourceFactory.Serving(VolumeLetter(cache), fixture), tuning: RouteTuners.Table);

        var planTime = await scanner.MeasureAsync(cache, ct: TestContext.Current.CancellationToken);
        Assert.Equal(ScanStrategy.MasterFileTable, planTime.Strategy);

        // The step's own command is what empties the tree, as a real cache eviction does.
        var runner = new FakeProcessRunner().Replying("tool", _ =>
        {
            Directory.Delete(cache, recursive: true);
            return new CommandOutcome(0, "cleared", string.Empty);
        });

        var plan = new CleanupPlan
        {
            ProviderId = "test",
            ProviderName = "Test",
            Tier = SafetyTier.RegenerableCache,
            WhatHappensOnNextUse = "Nothing.",
            Steps =
            [
                new RunCommandStep("tool", "clean", "Clear the cache with the tool's own command")
                {
                    WhenCancelled = CancelledCommand.Ended,
                    Estimated = planTime.Size,
                    MeasuredPaths = [cache],
                },
            ],
        };

        var result = await new PlanExecutor(runner, scanner, RefusalLog).ExecuteAsync(plan, runReach: null, residue: null, activity: null, progress: null, underway: null, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.False(Directory.Exists(cache), "the fixture command did not actually empty the tree.");
        Assert.Equal(4096 + 8192, result.BytesReclaimed);
    }

    /// <summary>
    /// A command that freed nothing must report nothing, and the trap is that the two readings come
    /// from different routes.
    ///
    /// <para>The plan-time figure can come from the file table, which knows what a file occupies.
    /// The after-measure comes from a walk, which knows only what a file's length is and says so by
    /// setting allocated equal to logical. Subtracting one from the other compares two different
    /// kinds of byte, and the gap is not academic: cluster slack across a cache of small files makes
    /// allocated much the larger, so a clean that removed nothing would report a reclaim.</para>
    ///
    /// <para>The fixture is a file the table says occupies 8192 bytes and whose length is 4096 — the
    /// ordinary shape of a small file on a 4 KB-cluster volume. Every other mirrored tree in the
    /// suite sets the two equal, which is why nothing here could discriminate before.</para>
    /// </summary>
    [Fact]
    public async Task ReportsNothingWhenTheCommandFreedNothing()
    {
        var (cache, fixture) = MirroredTree.Realise(
            _temp,
            new TreeDirectory("cache", new TreeFile("a.bin", 4096, Allocated: 8192)));

        var scanner = new DirectoryScanner(FakeMftSourceFactory.Serving(VolumeLetter(cache), fixture), tuning: RouteTuners.Table);

        var planTime = await scanner.MeasureAsync(cache, ct: TestContext.Current.CancellationToken);
        Assert.Equal(ScanStrategy.MasterFileTable, planTime.Strategy);
        Assert.Equal(8192, planTime.Size.Allocated);
        Assert.Equal(4096, planTime.Size.Logical);

        // A command that succeeds and clears nothing, which is what a failed eviction looks like
        // from here, and what conda's clean looks like for everything an environment still links.
        var runner = new FakeProcessRunner().Responding("tool", "clean", string.Empty);

        var plan = new CleanupPlan
        {
            ProviderId = "test",
            ProviderName = "Test",
            Tier = SafetyTier.RegenerableCache,
            WhatHappensOnNextUse = "Nothing.",
            Steps =
            [
                new RunCommandStep("tool", "clean", "Clear the cache with the tool's own command")
                {
                    WhenCancelled = CancelledCommand.Ended,
                    Estimated = planTime.Size,
                    MeasuredPaths = [cache],
                },
            ],
        };

        var result = await new PlanExecutor(runner, scanner, RefusalLog).ExecuteAsync(plan, runReach: null, residue: null, activity: null, progress: null, underway: null, ct: TestContext.Current.CancellationToken);

        Assert.Equal(0, result.BytesReclaimed);
    }

    /// <summary>
    /// The after-measure must not be served from the index, and that is a property of the executor
    /// rather than of any one provider — so it is asserted where every command step passes.
    /// </summary>
    [Fact]
    public async Task TakesTheAfterMeasureFromDiskRatherThanFromACachedIndex()
    {
        var (cache, fixture) = MirroredTree.Realise(
            _temp,
            new TreeDirectory("cache", new TreeFile("a.bin", 4096)));

        var scanner = new DirectoryScanner(FakeMftSourceFactory.Serving(VolumeLetter(cache), fixture), tuning: RouteTuners.Table);

        Assert.Equal(ScanStrategy.MasterFileTable, (await scanner.MeasureAsync(cache, ct: TestContext.Current.CancellationToken)).Strategy);

        Directory.Delete(cache, recursive: true);

        // The ordinary route still answers from the snapshot, which is correct for planning and is
        // why the executor cannot use it here.
        Assert.Equal(4096, (await scanner.MeasureAsync(cache, ct: TestContext.Current.CancellationToken)).Size.Reclaimable);
        Assert.Equal(0, (await scanner.MeasureFromDiskAsync([new ScanRequest(cache)], TestContext.Current.CancellationToken))[0].Size.Reclaimable);
    }

    /// <summary>
    /// A command step names several paths, and what they hold afterwards is read in one go rather than
    /// one walk a path. The total is still each path's own answer summed, a path inside another
    /// included, so the reclaim is the estimate less exactly what each path holds now.
    /// </summary>
    [Fact]
    public async Task ReadsEveryPathACommandStepNamesInOneReadingAfterItRuns()
    {
        var build = _temp.CreateDirectory("go-build");
        var evicted = _temp.CreateFile(4096, "go-build", "a.bin");
        var module = _temp.CreateDirectory("go-mod");
        var kept = _temp.CreateFile(4096, "go-mod", "b.bin");
        var download = _temp.CreateDirectory("go-mod", "cache", "download");
        var nested = _temp.CreateFile(1024, "go-mod", "cache", "download", "c.bin");

        var command = new RunCommandStep("go.exe", "clean -cache -modcache", "Clear the Go caches")
        {
            WhenCancelled = CancelledCommand.Ended,
            Estimated = new ScanSize(10240, 10240),
            MeasuredPaths = [build, module, download],
        };

        var runner = new FakeProcessRunner().Replying(command.FileName, _ =>
        {
            File.Delete(evicted);
            return null;
        });

        var scanner = new FakeDirectoryScanner();
        var step = Assert.Single((await new PlanExecutor(runner, scanner, RefusalLog)
            .ExecuteAsync(PlanDeleting(command), runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken)).Steps);

        // What remains: nothing in the build cache, 5120 in the module cache, and the 1024 inside it
        // again as a path of its own.
        Assert.Equal(10240 - 6144, step.BytesReclaimed);
        Assert.Equal(1, scanner.MeasureFromDiskCalls);
        Assert.True(File.Exists(kept), "the executor removed what the command left");
        Assert.True(File.Exists(nested), "the executor removed what the command left");
    }

    /// <summary>
    /// Read in one go, the step still names the first path Windows would not let it read afterwards,
    /// in the order the step lists them, and counts nothing.
    /// </summary>
    [Fact]
    public async Task NamesTheFirstPathACommandStepCouldNotReadAfterItRan()
    {
        var reached = _temp.CreateDirectory("tools", "reached");
        _temp.CreateFile(4096, "tools", "reached", "a.bin");
        var first = _temp.CreateDirectory("tools", "first", "cache");
        _temp.CreateFile(4096, "tools", "first", "cache", "b.bin");
        var second = _temp.CreateDirectory("tools", "second", "cache");
        _temp.CreateFile(4096, "tools", "second", "cache", "c.bin");

        var command = new RunCommandStep("tool.exe", "clean", "Clear the tool's caches")
        {
            WhenCancelled = CancelledCommand.Ended,
            Estimated = new ScanSize(12288, 12288),
            MeasuredPaths = [reached, first, second],
        };

        // Refused only once the command has run, because the look before it would refuse to run it.
        var denied = new List<DeniedDirectory>();
        var runner = new FakeProcessRunner().Replying(command.FileName, _ =>
        {
            denied.Add(DeniedDirectory.WithUnreadableAttributes(first));
            denied.Add(DeniedDirectory.WithUnreadableAttributes(second));
            return null;
        });

        StepOutcome step;

        try
        {
            step = Assert.Single((await new PlanExecutor(runner, new FakeDirectoryScanner(), RefusalLog)
                .ExecuteAsync(PlanDeleting(command), runReach: null, residue: null, activity: null, progress: null, underway: null, TestContext.Current.CancellationToken)).Steps);
        }
        finally
        {
            denied.ForEach(entry => entry.Dispose());
        }

        Assert.Equal(2, denied.Count);
        Assert.Equal(0, step.BytesReclaimed);
        Assert.Contains($"read '{first}' afterwards", step.Message!, StringComparison.Ordinal);
        Assert.DoesNotContain(second, step.Message!, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A step reports 0 to 1 about itself, and what reaches the caller is that step's slice of the
    /// plan. Getting the offset wrong is not a cosmetic fault: the bar would reach the end while
    /// the first of five steps was still running, and then sit there for the rest of the clean.
    ///
    /// <para>Both steps here finish in one report, so the discriminating value is the first one.
    /// The directory removal's own "done" is 1.0, and it must arrive as 0.5. Neither step carries
    /// an estimate, so this is the equal-share branch of <c>ProgressWeights</c>; the test below
    /// covers the weighting.</para>
    /// </summary>
    [Fact]
    public async Task AStepsOwnFractionArrivesAsItsSliceOfThePlan()
    {
        var directory = _temp.CreateDirectory("cache");
        _temp.CreateFile(64, "cache", "a.bin");
        _temp.CreateFile(64, "cache", "b.bin");
        var file = _temp.CreateFile(64, "dump.dmp");

        var plan = new CleanupPlan
        {
            ProviderId = "test",
            ProviderName = "Test",
            Tier = SafetyTier.RegenerableCache,
            WhatHappensOnNextUse = "Nothing.",
            Steps =
            [
                new DeleteDirectoryStep(directory, "A cache"),
                new DeleteFileStep(file, "A dump"),
            ],
        };

        var progress = new ProgressRecorder<double>();

        // A clock held still, so a removal slowed by the machine still reports only its end.
        await new PlanExecutor(new FakeProcessRunner(), new FakeDirectoryScanner(), RefusalLog, time: new ManualTimeProvider())
            .ExecuteAsync(plan, runReach: null, residue: null, activity: null, progress, underway: null, TestContext.Current.CancellationToken);

        // Repeats are ordinary — the removal reports its last file and then its own completion —
        // so the claim is about which values appear and in what order, not how many times.
        Assert.Equal([0.5, 1.0], progress.Reports.Distinct());
    }

    /// <summary>
    /// Steps share the bar by what each will free, the same rule the planner applies to whole
    /// plans. One <c>obj</c> of 4 GB beside five of 20 MB is six steps, and an equal split would
    /// crawl through the first sixth of the bar and then jump the rest of it.
    ///
    /// <para>A command between the two folders runs alone, so the big folder ends before the small one
    /// starts, as two folders apart would not. The command frees nothing it was estimated at, so it
    /// takes none of the bar.</para>
    /// </summary>
    [Fact]
    public async Task WeightsTheBarByWhatEachStepFreesRatherThanByHowManyThereAre()
    {
        var big = _temp.CreateDirectory("big");
        _temp.CreateFile(64, "big", "a.bin");
        var small = _temp.CreateDirectory("small");
        _temp.CreateFile(64, "small", "a.bin");

        var plan = new CleanupPlan
        {
            ProviderId = "test",
            ProviderName = "Test",
            Tier = SafetyTier.RegenerableCache,
            WhatHappensOnNextUse = "Nothing.",
            Steps =
            [
                new DeleteDirectoryStep(big, "The big one") { Estimated = new ScanSize(9_000, 9_000) },
                new RunCommandStep("tool", "prune", "Between them") { WhenCancelled = CancelledCommand.Ended },
                new DeleteDirectoryStep(small, "The small one") { Estimated = new ScanSize(1_000, 1_000) },
            ],
        };

        var progress = new ProgressRecorder<double>();

        // A clock held still, so a removal slowed by the machine still reports only its end.
        await new PlanExecutor(
                new FakeProcessRunner().Responding("tool", "prune", string.Empty), new FakeDirectoryScanner(), RefusalLog, time: new ManualTimeProvider())
            .ExecuteAsync(plan, runReach: null, residue: null, activity: null, progress, underway: null, TestContext.Current.CancellationToken);

        Assert.Equal([0.9, 1.0], progress.Reports.Select(r => Math.Round(r, 6)).Distinct());
    }

    /// <summary>
    /// A command step reports nothing at all while it runs, so the executor's own report at the end
    /// of each step is the only thing that carries the bar across it.
    ///
    /// <para>The other progress tests here use removals, and a removal reports its own 1.0 on the
    /// way out — which lands on exactly the value the executor would report anyway, and so hides
    /// whether that line ran at all. This is the step type that cannot hide it.</para>
    /// </summary>
    [Fact]
    public async Task ACommandStepAdvancesTheBarThoughItReportsNothingItself()
    {
        var plan = new CleanupPlan
        {
            ProviderId = "test",
            ProviderName = "Test",
            Tier = SafetyTier.RegenerableCache,
            WhatHappensOnNextUse = "Nothing.",
            Steps =
            [
                new RunCommandStep("tool", "clean", "The big one")
                {
                    WhenCancelled = CancelledCommand.Ended,
                    Estimated = new ScanSize(9_000, 9_000),
                },
                new RunCommandStep("tool", "clean", "The small one")
                {
                    WhenCancelled = CancelledCommand.Ended,
                    Estimated = new ScanSize(1_000, 1_000),
                },
            ],
        };

        var progress = new ProgressRecorder<double>();

        await new PlanExecutor(new FakeProcessRunner().Responding("tool", "clean", string.Empty), new FakeDirectoryScanner(), RefusalLog)
            .ExecuteAsync(plan, runReach: null, residue: null, activity: null, progress, underway: null, TestContext.Current.CancellationToken);

        // Two steps, two reports, and nothing else could have produced either of them.
        Assert.Equal([0.9, 1.0], progress.Reports.Select(r => Math.Round(r, 6)));
    }

    /// <summary>
    /// The program a step names is the one its provider resolved, and the executor runs exactly that:
    /// not a bare name for Windows to search the path for, not quoted, not trimmed. A path with a space
    /// in it is where a rewrite would show.
    /// </summary>
    [Fact]
    public async Task RunsACommandStepWithTheProgramItNamesUnchanged()
    {
        var step = new RunCommandStep(@"C:\Program Files\Example Tool\example.exe", "cache clean --force", "Clear the cache") { WhenCancelled = CancelledCommand.Ended };
        var runner = new FakeProcessRunner().Responding(step.FileName, step.Arguments, string.Empty);

        var result = await new PlanExecutor(runner, new FakeDirectoryScanner(), RefusalLog)
            .ExecuteAsync(PlanDeleting(step), runReach: null, residue: null, activity: null, progress: null, underway: null, ct: TestContext.Current.CancellationToken);

        Assert.True(Assert.Single(result.Steps).Succeeded);
        Assert.Equal([(step.FileName, step.Arguments)], runner.Invocations.Select(i => (i.FileName, i.Arguments)));
    }

    /// <summary>
    /// A command step's output is read as its provider says the tool writes it, so a tool that writes
    /// UTF-8 under a console set to another code page reports its paths whole. Every other step keeps
    /// the console's code page, which every parser of tool output was written against.
    /// </summary>
    [Theory]
    [InlineData(ToolOutputEncoding.ConsoleCodePage)]
    [InlineData(ToolOutputEncoding.Utf8)]
    public async Task RunsACommandStepWithItsOutputReadAsTheStepSays(ToolOutputEncoding output)
    {
        var step = new RunCommandStep(@"C:\Tools\tool.exe", "prune", "Prune") { WhenCancelled = CancelledCommand.Ended, Output = output };
        var runner = new FakeProcessRunner().Responding(step.FileName, step.Arguments, string.Empty);

        await new PlanExecutor(runner, new FakeDirectoryScanner(), RefusalLog)
            .ExecuteAsync(PlanDeleting(step), runReach: null, residue: null, activity: null, progress: null, underway: null, ct: TestContext.Current.CancellationToken);

        Assert.Equal(output, Assert.Single(runner.Invocations).Run.Output);
    }

    /// <summary>
    /// Every reason must have a sentence or a considered silence, because <c>ScanResult</c> exposes
    /// the lookup as a property and a switch with no arm throws rather than returning nothing. A new
    /// member added without one is a crash on a property access, which is a poor way to find out.
    /// </summary>
    [Fact]
    public void EveryFallbackReasonHasAnAnswerRatherThanAThrow()
    {
        foreach (var reason in Enum.GetValues<FallbackReason>())
        {
            var exception = Record.Exception(() => FallbackReasonText.Describe(reason));

            Assert.True(exception is null, $"{reason} has no arm in FallbackReasonText.Describe.");
        }
    }

    private static char VolumeLetter(string path) => char.ToUpperInvariant(path[0]);

    /// <summary>
    /// A directory whose files are all inside the guard window reclaims nothing and keeps its root,
    /// which is the shape the executor otherwise reads as a step that achieved nothing. It is the
    /// setting working, so it reports success and says what it left — a red row for correct
    /// behaviour would teach the user to distrust the report.
    /// </summary>
    [Fact]
    public async Task ReportsAStepThatKeptEverythingAsSuccessRatherThanFailure()
    {
        var cache = _temp.CreateDirectory("cache");
        _temp.CreateFile(4096, "cache", "written-just-now.bin");

        var plan = new CleanupPlan
        {
            ProviderId = "test",
            ProviderName = "Test",
            Tier = SafetyTier.RegenerableCache,
            WhatHappensOnNextUse = "Nothing.",
            Keep = MinimumAge.WithinHours(8, DateTime.UtcNow),
            Steps = [new DeleteDirectoryStep(cache, "A cache")],
        };

        var result = await new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog)
            .ExecuteAsync(plan, runReach: null, residue: null, activity: null, progress: null, underway: null, ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(result.Steps);

        Assert.True(step.Succeeded);
        Assert.Equal(1, step.Kept);
        Assert.Equal(0, step.BytesReclaimed);
        Assert.Equal(1, result.Steps.Sum(step => step.Kept));
        Assert.Contains("changed too recently", step.Message!, StringComparison.Ordinal);
        Assert.True(Directory.Exists(cache), "the guard kept a file and the folder around it went");
    }

    /// <summary>
    /// The count of what the guard kept agrees with its noun, as every count Deguffer writes does,
    /// rather than hedging with "file(s)".
    /// </summary>
    [Theory]
    [InlineData(1, "Left alone: 1 file changed too recently.")]
    [InlineData(2, "Left alone: 2 files changed too recently.")]
    public async Task SaysHowManyFilesTheGuardKeptInWordsThatAgree(int files, string expected)
    {
        var cache = _temp.CreateDirectory("cache");

        for (var i = 0; i < files; i++)
        {
            _temp.CreateFile(4096, "cache", $"written-just-now-{i}.bin");
        }

        var plan = PlanDeleting(new DeleteDirectoryStep(cache, "A cache")) with { Keep = MinimumAge.WithinHours(8, DateTime.UtcNow) };

        var result = await new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog)
            .ExecuteAsync(plan, runReach: null, residue: null, activity: null, progress: null, underway: null, ct: TestContext.Current.CancellationToken);

        Assert.Equal(expected, Assert.Single(result.Steps).Message);
        Assert.True(Directory.Exists(cache), "the guard kept every file and the folder around them went");
    }

    /// <summary>
    /// The guard travels on the plan, so a plan made without one deletes exactly what it always did.
    /// Reading the setting again at execution is what this rules out: the cut-off would then have
    /// moved, and the clean would take files the preview promised to leave.
    /// </summary>
    [Fact]
    public async Task DeletesEverythingWhenThePlanCarriesNoGuard()
    {
        var cache = _temp.CreateDirectory("cache");
        _temp.CreateFile(4096, "cache", "written-just-now.bin");

        var plan = new CleanupPlan
        {
            ProviderId = "test",
            ProviderName = "Test",
            Tier = SafetyTier.RegenerableCache,
            WhatHappensOnNextUse = "Nothing.",
            Steps = [new DeleteDirectoryStep(cache, "A cache")],
        };

        var result = await new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog)
            .ExecuteAsync(plan, runReach: null, residue: null, activity: null, progress: null, underway: null, ct: TestContext.Current.CancellationToken);

        Assert.Equal(0, result.Steps.Sum(step => step.Kept));
        Assert.Equal(4096, result.BytesReclaimed);
        Assert.False(Directory.Exists(cache));
    }

    /// <summary>
    /// A directory the guard emptied of candidates is still standing, so the step must not say it
    /// was removed. The success classification is right — Deguffer did what it was asked — but
    /// "Removed" is a claim about the user's disk, and here it is false.
    /// </summary>
    [Fact]
    public async Task DoesNotSayRemovedAboutADirectoryThatIsStillThere()
    {
        var cache = _temp.CreateDirectory("cache");
        _temp.CreateFile(4096, "cache", "written-just-now.bin");

        var plan = new CleanupPlan
        {
            ProviderId = "test",
            ProviderName = "Test",
            Tier = SafetyTier.RegenerableCache,
            WhatHappensOnNextUse = "Nothing.",
            Keep = MinimumAge.WithinHours(8, DateTime.UtcNow),
            Steps = [new DeleteDirectoryStep(cache, "A cache")],
        };

        var result = await new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog)
            .ExecuteAsync(plan, runReach: null, residue: null, activity: null, progress: null, underway: null, ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(result.Steps);

        Assert.True(Directory.Exists(cache));
        Assert.DoesNotContain("Removed", step.Message!, StringComparison.Ordinal);
        Assert.Contains("changed too recently", step.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// A clearing step empties its folder and leaves it, and the entries it was told to spare stay
    /// with everything under them.
    /// </summary>
    [Fact]
    public async Task ClearsAFolderInPlaceAndLeavesWhatItWasToldToSpare()
    {
        var scratch = _temp.CreateDirectory("scratch");
        var live = _temp.CreateDirectory("scratch", "live-session");

        _temp.CreateFile(4096, "scratch", "abandoned.tmp");
        _temp.CreateFile(8192, "scratch", "live-session", "working.txt");

        var result = await Execute(new ClearDirectoryStep(scratch, "Scratch files") { Spared = [live] });
        var step = Assert.Single(result.Steps);

        Assert.True(step.Succeeded);
        Assert.Equal(4096, result.BytesReclaimed);
        Assert.True(Directory.Exists(scratch), "the folder itself was removed");
        Assert.True(File.Exists(Path.Combine(live, "working.txt")), "a spared entry was emptied");
        Assert.Contains("Cleared", step.Message!, StringComparison.Ordinal);
        Assert.Contains("something is using it", step.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// A folder whose every entry was spared reclaims nothing and has failed at nothing. "Cleared"
    /// would be a false statement about a folder that is exactly as full as it was, so the message
    /// is about what stayed.
    /// </summary>
    [Fact]
    public async Task DoesNotSayClearedAboutAFolderThatIsStillFull()
    {
        var scratch = _temp.CreateDirectory("scratch");
        var live = _temp.CreateDirectory("scratch", "live-session");
        _temp.CreateFile(8192, "scratch", "live-session", "working.txt");

        var result = await Execute(new ClearDirectoryStep(scratch, "Scratch files") { Spared = [live] });
        var step = Assert.Single(result.Steps);

        Assert.True(step.Succeeded);
        Assert.Equal(0, result.BytesReclaimed);
        Assert.DoesNotContain("Cleared", step.Message!, StringComparison.Ordinal);
        Assert.Contains("Nothing was cleared", step.Message!, StringComparison.Ordinal);
        Assert.Contains("something is using it", step.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// The case issue #118 names, end to end through a real removal. A clear that fails to spare a
    /// folder a program is working in takes every file in it and leaves that folder and the chain above
    /// it. The run holds no tool's command, so a question about content reads the chain as a survivor.
    /// What the removal left standing inside the protected folder is read instead.
    /// </summary>
    [Fact]
    public async Task AClearThatWentIntoAFolderItShouldHaveSparedFailsVerification()
    {
        var scratch = _temp.CreateDirectory("scratch");
        var live = _temp.CreateDirectory("scratch", "live");
        var working = _temp.CreateDirectory("scratch", "live", "session", "work");
        _temp.CreateFile(4096, "scratch", "live", "session", "work", "state.bin");
        _temp.CreateFile(1024, "scratch", "abandoned.tmp");

        var plan = PlanDeleting(new ClearDirectoryStep(scratch, "Scratch files")) with
        {
            // Protected as the provider protects a live entry, and left out of Spared: that omission
            // is the over-reach under test.
            ProtectedPaths =
            [
                new ProtectedPath(live, "A program is working in it.", PresenceBefore: PathPresence.Present, HeldContentBefore: true),
            ],
        };

        CleanupResult result;

        using (new HeldDirectory(working))
        {
            result = await new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog)
                .ExecuteAsync(plan, runReach: null, residue: null, activity: null, progress: null, underway: null, ct: TestContext.Current.CancellationToken);
        }

        Assert.False(File.Exists(Path.Combine(working, "state.bin")), "the removal never went inside the folder");
        Assert.True(Directory.Exists(live), "the fixture let the folder a program was working in go");

        var check = Assert.Single(result.Verification!.Checks);

        Assert.Equal(VerificationOutcome.Entered, check.Outcome);
        Assert.False(result.Verification.Passed);
    }

    /// <summary>
    /// The report this was found by. A program a scratch entry was spared for removed that entry itself
    /// when it finished, while the clean ran, and the folder holding it was still standing, so the run
    /// was told a protected path had not survived and asked to report it. The clear met the entry and
    /// held it back, and that is the evidence.
    /// </summary>
    [Fact]
    public async Task ASparedEntryItsProgramRemovedDuringTheCleanWasRemovedFromOutside()
    {
        var scratch = _temp.CreateDirectory("scratch");
        var live = _temp.CreateDirectory("scratch", "kitprobe");
        _temp.CreateFile(1024, "scratch", "kitprobe", "closeup.py");
        _temp.CreateFile(1024, "scratch", "abandoned.tmp");
        var plan = ClearSparing(scratch, live, spared: true);
        var residue = new RunResidue();

        await new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog)
            .ExecuteAsync(plan, runReach: null, residue, activity: null, progress: null, underway: null, ct: TestContext.Current.CancellationToken);

        Assert.True(Directory.Exists(live), "the clear took an entry it was told to spare");

        // The program finishing, after the removal and before the check.
        Directory.Delete(live, recursive: true);

        var verification = PlanVerifier.Verify(plan, runReach: null, residue, sources: new VerificationSources(Volumes: new FakeVolumeInventory()), ct: TestContext.Current.CancellationToken);
        var check = Assert.Single(verification.Checks);

        Assert.Equal(VerificationOutcome.RemovedFromOutside, check.Outcome);
        Assert.Contains("this clean left it alone", check.Detail, StringComparison.Ordinal);
        Assert.Empty(verification.Failures);
    }

    /// <summary>
    /// The same, with the program finished before the clean began. The walk cannot meet an entry that
    /// is not there, so the clear records nothing about it, but the run read it gone before its first
    /// deletion, and nothing in the run can have taken it. See RunResidue.BeginAsync.
    /// </summary>
    [Fact]
    public async Task ASparedEntryGoneBeforeTheClearBeganWasRemovedFromOutside()
    {
        var scratch = _temp.CreateDirectory("scratch");
        var live = _temp.CreateDirectory("scratch", "kitprobe");
        _temp.CreateFile(1024, "scratch", "abandoned.tmp");
        var plan = ClearSparing(scratch, live, spared: true);

        Directory.Delete(live, recursive: true);

        var result = await new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog)
            .ExecuteAsync(plan, runReach: null, residue: null, activity: null, progress: null, underway: null, ct: TestContext.Current.CancellationToken);

        Assert.Equal(VerificationOutcome.RemovedFromOutside, Assert.Single(result.Verification!.Checks).Outcome);
        Assert.Empty(result.Verification.Failures);
        Assert.False(File.Exists(Path.Combine(scratch, "abandoned.tmp")), "the clear kept the scratch around the entry");
        Assert.True(Directory.Exists(scratch), "the clear removed the folder it was told to keep");
    }

    /// <summary>
    /// The negative: a clear that took the entry it should have spared is still the alarm. The plan
    /// protects the entry and leaves it out of the step's spared entries, which is the over-reach.
    /// </summary>
    [Fact]
    public async Task AClearThatTookAnEntryItShouldHaveSparedStillFailsVerification()
    {
        var scratch = _temp.CreateDirectory("scratch");
        var live = _temp.CreateDirectory("scratch", "kitprobe");
        _temp.CreateFile(1024, "scratch", "kitprobe", "closeup.py");
        var plan = ClearSparing(scratch, live, spared: false);

        var result = await new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog)
            .ExecuteAsync(plan, runReach: null, residue: null, activity: null, progress: null, underway: null, ct: TestContext.Current.CancellationToken);

        Assert.False(Directory.Exists(live), "the fixture's over-reach did not take the entry");
        Assert.Equal(VerificationOutcome.Failed, Assert.Single(result.Verification!.Checks).Outcome);
    }

    /// <summary>
    /// The over-reach no comparison of paths can see, which must still be the alarm. An earlier plan in
    /// the run deletes the spared entry through a junction to its folder, so no target holds it as
    /// text, and the clear then finds it already gone. Only an entry the clear met, or one gone before
    /// the run removed anything, may be read as something else's doing, and this is neither.
    /// </summary>
    [Fact]
    public async Task ASparedEntryAnEarlierPlanTookThroughALinkStillFailsVerification()
    {
        var scratch = _temp.CreateDirectory("scratch");
        var live = _temp.CreateDirectory("scratch", "kitprobe");
        _temp.CreateFile(1024, "scratch", "kitprobe", "closeup.py");
        var alias = Path.Combine(_temp.Path, "alias");
        DirectoryLink.Create(DirectoryLinkKind.Junction, alias, scratch);

        var overReach = PlanDeleting(new DeleteDirectoryStep(Path.Combine(alias, "kitprobe"), "A cache"));
        var clear = ClearSparing(scratch, live, spared: true);
        var reach = RunReach.Of([overReach, clear]);
        var residue = new RunResidue();
        var executor = new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog);

        await executor.ExecuteAsync(overReach, reach, residue, activity: null, progress: null, underway: null, ct: TestContext.Current.CancellationToken);
        var result = await executor.ExecuteAsync(clear, reach, residue, activity: null, progress: null, underway: null, ct: TestContext.Current.CancellationToken);

        Assert.False(Directory.Exists(live), "the fixture's link did not take the entry");
        Assert.Equal(VerificationOutcome.Failed, Assert.Single(result.Verification!.Checks).Outcome);
    }

    /// <summary>A clear of <paramref name="scratch"/> protecting <paramref name="live"/>, and sparing it where asked.</summary>
    private static CleanupPlan ClearSparing(string scratch, string live, bool spared) =>
        PlanDeleting(new ClearDirectoryStep(scratch, "Scratch files") { Spared = spared ? [live] : [] }) with
        {
            ProtectedPaths =
            [
                new ProtectedPath(live, "Left alone because blender was started with it.", PresenceBefore: PathPresence.Present),
            ],
        };

    /// <summary>
    /// A clear that left a folder a program is working in says so, rather than "Cleared." about a
    /// folder still holding it. The reader answers it by closing that program, which is why the reason
    /// is named.
    /// </summary>
    [Fact]
    public async Task SaysAClearLeftAFolderAnotherProgramWasUsing()
    {
        var scratch = _temp.CreateDirectory("scratch");
        var working = _temp.CreateDirectory("scratch", "tool", "work");
        _temp.CreateFile(1024, "scratch", "abandoned.tmp");

        CleanupResult result;

        using (new HeldDirectory(working))
        {
            result = await Execute(new ClearDirectoryStep(scratch, "Scratch files"));
        }

        var step = Assert.Single(result.Steps);

        Assert.True(step.Succeeded);
        Assert.Equal(new FolderRefusals(InUse: 1, Denied: 0), step.RefusedFolders);
        Assert.Equal(new FolderRefusals(InUse: 1, Denied: 0), result.RefusedFolders);
        Assert.Equal(
            "Cleared, 1 folder left in place because another program was using it.",
            step.Message);
    }

    /// <summary>
    /// A folder that is the whole of a step, and that a program is working in, is not removed and nothing
    /// else happened. The sentence says why rather than "Nothing was removed." with no reason at all, and
    /// a clear whose only outcome was such a folder is not reported as a folder that held nothing.
    /// </summary>
    [Fact]
    public async Task SaysWhyAFolderAProgramIsWorkingInWasNotRemoved()
    {
        var cache = _temp.CreateDirectory("cache");
        var scratch = _temp.CreateDirectory("scratch");
        var working = _temp.CreateDirectory("scratch", "work");

        CleanupResult deleted;
        CleanupResult cleared;

        using (new HeldDirectory(cache))
        using (new HeldDirectory(working))
        {
            deleted = await Execute(new DeleteDirectoryStep(cache, "A cache"));
            cleared = await Execute(new ClearDirectoryStep(scratch, "Scratch files"));
        }

        var delete = Assert.Single(deleted.Steps);
        var clear = Assert.Single(cleared.Steps);

        Assert.False(delete.Succeeded);
        Assert.Equal("Nothing was removed: another program was using 1 folder.", delete.Message);
        Assert.True(Directory.Exists(cache));

        Assert.False(clear.Succeeded);
        Assert.Equal("Nothing was removed: another program was using 1 folder.", clear.Message);
    }

    /// <summary>An empty folder is cleared, and says so rather than claiming a reclaim.</summary>
    [Fact]
    public async Task SaysAnEmptyFolderHeldNothingRatherThanFailing()
    {
        var result = await Execute(new ClearDirectoryStep(_temp.CreateDirectory("scratch"), "Scratch files"));
        var step = Assert.Single(result.Steps);

        Assert.True(step.Succeeded);
        Assert.Contains("held nothing", step.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// The count a run of empty leftovers reports in place of bytes, from each kind of removal Deguffer
    /// carries out itself.
    /// </summary>
    [Fact]
    public async Task ReportsHowManyEntriesEachRemovalTook()
    {
        var folder = _temp.CreateDirectory("leftover");
        _temp.CreateDirectory("leftover", "empty");
        var file = _temp.CreateFile(64, "handshake.lock");

        var result = await new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog)
            .ExecuteAsync(
                PlanDeleting(new DeleteDirectoryStep(folder, "A leftover")) with
                {
                    Steps = [new DeleteDirectoryStep(folder, "A leftover"), new DeleteFileStep(file, "A lock")],
                },
                runReach: null,
                residue: null,
                activity: null,
                progress: null,
                underway: null,
                ct: TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Steps[0].EntriesRemoved);
        Assert.Equal(1, result.Steps[1].EntriesRemoved);
        Assert.Equal(3, result.EntriesRemoved);
        Assert.Equal(64, result.BytesReclaimed);
    }

    /// <summary>
    /// A file that went between the preview and the clean is gone, which is a success, and this clean
    /// took nothing, so it adds no item to what the result says was removed. A folder already gone
    /// counts none for the same reason.
    /// </summary>
    [Fact]
    public async Task CountsNoEntryForAFileThatWasAlreadyGone()
    {
        var result = await Execute(new DeleteFileStep(Path.Combine(_temp.Path, "handshake.lock"), "A lock"));
        var step = Assert.Single(result.Steps);

        Assert.True(step.Succeeded);
        Assert.Equal(0, step.EntriesRemoved);
        Assert.Equal(0, result.EntriesRemoved);
    }

    /// <summary>
    /// A folder whose only contents were empty folders did have something cleared out of it. "It held
    /// nothing to clear" would be a false sentence about a folder the user can see was emptied.
    /// </summary>
    [Fact]
    public async Task DoesNotSayAFolderOfEmptyFoldersHeldNothing()
    {
        var scratch = _temp.CreateDirectory("scratch");
        _temp.CreateDirectory("scratch", "empty-one");
        _temp.CreateDirectory("scratch", "empty-two");

        var result = await Execute(new ClearDirectoryStep(scratch, "Scratch files"));
        var step = Assert.Single(result.Steps);

        Assert.True(step.Succeeded);
        Assert.Equal(2, step.EntriesRemoved);
        Assert.True(Directory.Exists(scratch), "the folder cleared in place was removed");
        Assert.DoesNotContain("held nothing", step.Message!, StringComparison.Ordinal);
        Assert.Contains("Cleared", step.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// A folder the guard kept standing, with only empty folders taken out of it, lost something. Saying
    /// it was left alone would deny a removal the user can see happened.
    /// </summary>
    [Fact]
    public async Task DoesNotSayAFolderWasLeftAloneWhenEmptyFoldersWentFromIt()
    {
        var cache = _temp.CreateDirectory("cache");
        _temp.CreateFile(4096, "cache", "written-just-now.bin");
        _temp.CreateDirectory("cache", "empty");

        var plan = PlanDeleting(new DeleteDirectoryStep(cache, "A cache")) with
        {
            Keep = MinimumAge.WithinHours(8, DateTime.UtcNow),
        };

        var result = await new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog)
            .ExecuteAsync(plan, runReach: null, residue: null, activity: null, progress: null, underway: null, ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(result.Steps);

        Assert.Equal(1, step.EntriesRemoved);
        Assert.False(Directory.Exists(Path.Combine(cache, "empty")));
        Assert.DoesNotContain("Left alone", step.Message!, StringComparison.Ordinal);
    }

    private Task<CleanupResult> Execute(CleanupStep step) =>
        new PlanExecutor(new FakeProcessRunner(), ParallelEnumerationScanner.Default, RefusalLog).ExecuteAsync(
            new CleanupPlan
            {
                ProviderId = "test",
                ProviderName = "Test",
                Tier = SafetyTier.RegenerableCache,
                WhatHappensOnNextUse = "Nothing.",
                Steps = [step],
            },
            runReach: null,
            residue: null,
            activity: null,
            progress: null,
            underway: null,
            ct: TestContext.Current.CancellationToken);

    /// <summary>A target check that finds nothing wrong the first time it is asked, and <paramref name="why"/> every time after.</summary>
    private sealed class ChangesAnswerAfterFirstAsk(string why) : ICommandTargetCheck
    {
        public int Asked { get; private set; }

        public Task<string?> WhyNotAsync(RunCommandStep step, CancellationToken ct) => Task.FromResult(++Asked == 1 ? null : why);
    }
}
