using System.Globalization;
using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The component store's two rows: DISM's own cleanup at Tier 2, and its reset at Tier 3. Neither ever
/// deletes a path.
///
/// <para>Everything runs against a synthetic Windows directory and a fake DISM. The real store can only
/// be analysed by an administrator, and a test that cleaned it would change the Windows of whoever ran
/// the suite.</para>
/// </summary>
public sealed class ComponentStoreProviderTests : IDisposable
{
    private const long Gigabyte = 1_000_000_000;

    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly FakeSystemDirectories _system;
    private readonly FakeProcessRunner _runner = new();
    private readonly FakeWindowsServicing _servicing = FakeWindowsServicing.Settled;
    private readonly string _store;
    private readonly string _packages;
    private readonly string _system32;
    private readonly string _installer;

    public ComponentStoreProviderTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path);
        _system = new FakeSystemDirectories(_temp.Path);
        _temp.CreateFile(4096, "Windows", "WinSxS", "Manifests", "component.manifest");
        _temp.CreateFile(2048, "Windows", "servicing", "Packages", "Package_for_RollupFix.mum");
        _temp.CreateFile(1024, "Windows", "System32", "kernel32.dll");
        _temp.CreateFile(512, "Windows", "Installer", "patch.msp");
        _store = Path.Combine(_system.WindowsDirectory, "WinSxS");
        _packages = Path.Combine(_system.WindowsDirectory, "servicing", "Packages");
        _system32 = Path.Combine(_system.WindowsDirectory, "System32");
        _installer = Path.Combine(_system.WindowsDirectory, "Installer");
    }

    public void Dispose() => _temp.Dispose();

    private ComponentStoreCleanupProvider Cleanup(ComponentStoreAnalysis? analysis = null) =>
        new(_environment, _runner, FakeProcessInspector.NothingRunning, _system, _servicing, analysis);

    private ComponentStoreCleanupProvider Cleanup(FakeProcessInspector inspector, OwnServicingCalls servicingCalls) =>
        new(_environment, _runner, inspector, _system, _servicing, servicingCalls: servicingCalls);

    private ComponentStoreResetBaseProvider Reset(ComponentStoreAnalysis? analysis = null) =>
        new(_environment, _runner, FakeProcessInspector.NothingRunning, _system, _servicing, analysis);

    /// <summary>DISM, where the providers must run it: the fake answers no other program.</summary>
    private string Dism => NativeSystemTool.In(_system, "Dism.exe");

    private static bool IsAnalysis(string arguments) =>
        arguments.Contains("/AnalyzeComponentStore", StringComparison.Ordinal);

    private static bool IsCleanup(string arguments) =>
        arguments.Contains("/StartComponentCleanup", StringComparison.Ordinal);

    /// <summary>DISM's English report with the figures a test cares about put into it.</summary>
    private static string Report(long actual, long backups = 3 * Gigabyte, bool recommended = true) =>
        ComponentStoreReportTests.Sample
            .Replace("Actual Size of Component Store : 21.33 GB", $"Actual Size of Component Store : {Size(actual)}", StringComparison.Ordinal)
            .Replace("Backups and Disabled Features : 12.98 GB", $"Backups and Disabled Features : {Size(backups)}", StringComparison.Ordinal)
            .Replace("Recommended : Yes", recommended ? "Recommended : Yes" : "Recommended : No", StringComparison.Ordinal);

    private static string Size(long bytes) =>
        (bytes / (decimal)Gigabyte).ToString("0.00", CultureInfo.InvariantCulture) + " GB";

    /// <summary>
    /// DISM answering each analysis with the next of <paramref name="actualSizes"/>, and each cleanup
    /// with success after running <paramref name="onCleanup"/>.
    /// </summary>
    private void Analyses(Action<string>? onCleanup = null, params long[] actualSizes)
    {
        var next = 0;

        _runner.Replying(Dism, arguments =>
        {
            if (IsAnalysis(arguments))
            {
                return new CommandOutcome(0, Report(actualSizes[Math.Min(next++, actualSizes.Length - 1)]), string.Empty);
            }

            onCleanup?.Invoke(arguments);
            return new CommandOutcome(0, "The operation completed successfully.", string.Empty);
        });
    }

    [Fact]
    public async Task ItIsPresentWhereWindowsKeepsAComponentStore()
    {
        Assert.True(await Cleanup().IsPresentAsync(TestContext.Current.CancellationToken));

        Directory.Delete(_store, recursive: true);

        Assert.False(await Cleanup().IsPresentAsync(TestContext.Current.CancellationToken));
        Assert.Empty((await Cleanup().PlanAsync(ct: TestContext.Current.CancellationToken)).Steps);
        Assert.Empty(_runner.Invocations);
    }

    /// <summary>
    /// §5.1: the plan is DISM's own cleanup, run from the Windows directory, elevated, held while Windows
    /// updates, and sized by the overhead Windows reports rather than by anything Deguffer measured.
    /// </summary>
    [Fact]
    public async Task ItPlansDismsOwnCleanupSizedByTheOverheadWindowsReports()
    {
        Analyses(null, 21 * Gigabyte);

        var plan = await Cleanup().PlanAsync(ct: TestContext.Current.CancellationToken);

        var step = Assert.IsType<RunCommandStep>(Assert.Single(plan.Steps));
        Assert.Equal(_system.WindowsDirectory, Path.GetDirectoryName(Path.GetDirectoryName(step.FileName)));
        Assert.Equal("Dism.exe", Path.GetFileName(step.FileName));
        Assert.Equal(Dism, step.FileName);
        Assert.Equal("/Online /English /Cleanup-Image /StartComponentCleanup", step.Arguments);
        Assert.Equal(3 * Gigabyte, step.EstimatedBytes);
        Assert.True(step.Estimated.IsCeiling);
        Assert.Equal($"up to {FreeSpace.Format(3 * Gigabyte)}", FreeSpace.Format(step.Estimated));
        Assert.True(step.RequiresElevation);
        Assert.True(step.HeldWhileUpdating);
        Assert.IsType<ComponentStoreMeasurement>(step.MeasuredBy);
        Assert.Equal(SafetyTier.RegenerableWithCost, plan.Tier);

        // Only the analysis ran while planning, and it went to the same DISM.
        var asked = Assert.Single(_runner.Invocations);
        Assert.Equal(step.FileName, asked.FileName);
        Assert.Equal(ComponentStoreAnalysis.AnalyzeArguments, asked.Arguments);
    }

    /// <summary>
    /// The reset loses the means to uninstall every update installed so far, so it is never carried by the
    /// cleanup's row, and its own row is Tier 3.
    /// </summary>
    [Fact]
    public async Task TheResetIsItsOwnTier3RowAndTheCleanupNeverCarriesIt()
    {
        Analyses(null, 21 * Gigabyte);

        var cleanup = Assert.IsType<RunCommandStep>(Assert.Single((await Cleanup().PlanAsync(ct: TestContext.Current.CancellationToken)).Steps));
        var resetPlan = await Reset().PlanAsync(ct: TestContext.Current.CancellationToken);
        var reset = Assert.IsType<RunCommandStep>(Assert.Single(resetPlan.Steps));

        Assert.DoesNotContain("/ResetBase", cleanup.Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("/Online /English /Cleanup-Image /StartComponentCleanup /ResetBase", reset.Arguments);
        Assert.Equal(Dism, cleanup.FileName);
        Assert.Equal(Dism, reset.FileName);
        Assert.Equal(SafetyTier.UserData, resetPlan.Tier);
        Assert.NotEqual(Cleanup().Id, Reset().Id);
    }

    /// <summary>
    /// §7: the reset's confirmation says the loss is permanent and names it, and does not call it user
    /// data, which it is not.
    /// </summary>
    [Fact]
    public async Task TheResetsConfirmationNamesWhatIsLostWithoutCallingItUserData()
    {
        Analyses(null, 21 * Gigabyte);

        var requirement = ConfirmationRequirement.For(await Reset().PlanAsync(ct: TestContext.Current.CancellationToken));

        Assert.Equal(ConfirmationLevel.TypedPhrase, requirement.Level);
        Assert.Contains("cannot be undone", requirement.Consequence, StringComparison.Ordinal);
        Assert.Contains("No update installed so far can be uninstalled", requirement.Consequence, StringComparison.Ordinal);
        Assert.DoesNotContain("user data", requirement.Consequence, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Both rows offer the same overhead, so a clean of both confirms it once rather than promising
    /// twice what the store can give back.
    /// </summary>
    [Fact]
    public async Task BothRowsOfferOneOverheadAndAConfirmationOfBothCountsItOnce()
    {
        Analyses(null, 21 * Gigabyte);
        var analysis = new ComponentStoreAnalysis(_system, _runner, OwnServicingCalls.For(_servicing));
        IReadOnlyList<CleanupPlan> plans = [await Cleanup(analysis).PlanAsync(ct: TestContext.Current.CancellationToken), await Reset(analysis).PlanAsync(ct: TestContext.Current.CancellationToken)];

        Assert.All(plans, plan => Assert.Equal(ComponentStoreProviderBase.Overhead, Assert.Single(plan.Steps).SharesReclaim));
        var confirmation = CleanConfirmation.For(
            [.. plans.Select(plan => new Finding(new FakeCleanupProvider(plan.ProviderId, plan.Tier), IsPresent: true, plan))],
            requireTypedPhrase: true,
            CompletionAction.Nothing);
        Assert.Equal($"up to {FreeSpace.Format(3 * Gigabyte)}", confirmation.TotalOf(confirmation.Opening));
    }

    /// <summary>G4: the analysis takes a minute or more, so both rows share one per planning pass.</summary>
    [Fact]
    public async Task BothRowsShareOneAnalysisPerPlanningPass()
    {
        Analyses(null, 21 * Gigabyte);
        var analysis = new ComponentStoreAnalysis(_system, _runner, OwnServicingCalls.For(_servicing));
        var cleanup = Cleanup(analysis);
        var reset = Reset(analysis);

        await cleanup.PlanAsync(ct: TestContext.Current.CancellationToken);
        await reset.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Single(_runner.Invocations);

        cleanup.InvalidateCaches();
        reset.InvalidateCaches();
        await cleanup.PlanAsync(ct: TestContext.Current.CancellationToken);
        await reset.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(2, _runner.Invocations.Count);
    }

    /// <summary>
    /// DISM answers only an administrator. A refusal is a reason to elevate, so the row says so and is
    /// not read as a store with nothing in it.
    /// </summary>
    [Fact]
    public async Task AnAccountDismRefusesIsNotExaminedAndIsToldToElevate()
    {
        _runner.Responding(
            Dism,
            "/AnalyzeComponentStore",
            "\r\nError: 740\r\n\r\nElevated permissions are required to run DISM.\r\nUse an elevated command prompt to complete these tasks.\r\n",
            ComponentStoreAnalysis.ElevationRequired);

        var plan = await Cleanup().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.True(plan.WasNotExamined);
        Assert.Contains(plan.Notes, n => n.Message.Contains("Scanning as administrator", StringComparison.Ordinal));
    }

    /// <summary>A failed or unreadable analysis is not an empty store, and says why without DISM's banner.</summary>
    [Theory]
    [InlineData(unchecked((int)0x800F0806), "Deployment Image Servicing and Management tool\r\n\r\nError: 0x800f0806\r\n\r\nThe operation could not be completed due to pending operations.\r\n", "Error: 0x800f0806 The operation could not be completed due to pending operations.")]
    [InlineData(0, "Component Store (WinSxS) information:\r\n", "did not include every figure")]
    public async Task AnAnalysisWindowsDidNotCompleteOffersNothingAndIsNotClear(int exitCode, string output, string reason)
    {
        _runner.Responding(Dism, "/AnalyzeComponentStore", output, exitCode);

        var plan = await Cleanup().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.True(plan.WasNotExamined);
        Assert.Contains(plan.Notes, n => n.Message.Contains(reason, StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Notes, n => n.Message.Contains("Deployment Image", StringComparison.Ordinal));
    }

    /// <summary>Windows' own verdict decides, and its "no" is exact, so the row is clear.</summary>
    [Fact]
    public async Task AStoreWindowsDoesNotRecommendCleaningIsClear()
    {
        _runner.Responding(Dism, "/AnalyzeComponentStore", Report(21 * Gigabyte, recommended: false));

        var plan = await Cleanup().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.False(plan.WasNotExamined);
    }

    /// <summary>The arithmetic that answers Explorer's figure: most of the store is Windows itself.</summary>
    [Fact]
    public async Task ThePlanShowsWindowsOwnArithmetic()
    {
        Analyses(null, 21 * Gigabyte);

        var plan = await Cleanup().PlanAsync(ct: TestContext.Current.CancellationToken);

        var note = Assert.Single(plan.Notes, n => n.Message.StartsWith("Explorer counts", StringComparison.Ordinal)).Message;
        Assert.Contains(FreeSpace.Format(23_360_000_000), note, StringComparison.Ordinal);
        Assert.Contains(FreeSpace.Format(8_350_000_000), note, StringComparison.Ordinal);
        Assert.Contains(FreeSpace.Format(21 * Gigabyte), note, StringComparison.Ordinal);
        Assert.Contains("7 superseded packages", note, StringComparison.Ordinal);
        Assert.Contains("2026-09-25 06:30:36", note, StringComparison.Ordinal);
    }

    /// <summary>DISM is not even asked while Windows is in the middle of an update.</summary>
    [Fact]
    public async Task NothingIsAskedOrOfferedWhileWindowsIsUpdating()
    {
        Analyses(null, 21 * Gigabyte);
        _servicing.IsRestartPending = true;

        var plan = await Cleanup().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.True(plan.WaitsForAnUpdate);
        Assert.Empty(_runner.Invocations);
    }

    /// <summary>An update that starts while the preview is on screen holds the cleanup at the run.</summary>
    [Fact]
    public async Task ARunThatReachesAnUnfinishedUpdateDoesNotClean()
    {
        Analyses(null, 21 * Gigabyte);
        var provider = Cleanup();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        _servicing.IsRestartPending = true;
        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.False(Assert.Single(result.Steps).Succeeded);
        Assert.DoesNotContain(_runner.Invocations, call => IsCleanup(call.Arguments));
    }

    /// <summary>
    /// The analysis before the command takes a minute or more, so an update that starts during it
    /// still holds the cleanup.
    /// </summary>
    [Fact]
    public async Task AnUpdateThatStartsDuringTheAnalysisBeforeTheCommandHoldsTheCleanup()
    {
        var analyses = 0;
        _runner.Replying(Dism, arguments =>
        {
            if (!IsAnalysis(arguments))
            {
                return new CommandOutcome(0, "The operation completed successfully.", string.Empty);
            }

            if (++analyses == 2)
            {
                _servicing.IsRestartPending = true;
            }

            return new CommandOutcome(0, Report(21 * Gigabyte), string.Empty);
        });

        var provider = Cleanup();
        var result = await provider.ExecuteAsync(await provider.PlanAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken);

        Assert.Equal(2, analyses);
        Assert.False(Assert.Single(result.Steps).Succeeded);
        Assert.DoesNotContain(_runner.Invocations, call => IsCleanup(call.Arguments));
    }

    /// <summary>
    /// Windows starts its servicing stack for every analysis and keeps it running for minutes, so the
    /// stack the analysis before the command woke is running when the hold is asked again. Taken for an
    /// update, it held the cleanup on every run, and the store was offered again at the same size.
    /// </summary>
    [Fact]
    public async Task TheServicingStackDeguffersOwnAnalysisWokeDoesNotHoldTheCleanup()
    {
        var inspector = FakeProcessInspector.NothingRunning;
        WakingTheServicingStack(inspector, 21 * Gigabyte, 21 * Gigabyte, 19 * Gigabyte);

        var provider = Cleanup(inspector, new OwnServicingCalls(_servicing));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(result.Steps);
        Assert.True(step.Succeeded, step.Message);
        Assert.Equal(2 * Gigabyte, step.BytesReclaimed);
        Assert.Contains(_runner.Invocations, call => IsCleanup(call.Arguments));
        Assert.Equal(["TrustedInstaller", "TiWorker"], inspector.FindRunning(["TrustedInstaller", "TiWorker"]));
    }

    /// <summary>
    /// The cleanup command is one of Deguffer's own DISM calls too. A servicing stack Windows starts for
    /// it does not hold the scan that follows the clean.
    /// </summary>
    [Fact]
    public async Task TheServicingStackTheCleanupWokeDoesNotHoldTheNextScan()
    {
        var inspector = FakeProcessInspector.NothingRunning;
        // The next scan finds the store changed since the clean, or the clean would have settled the row.
        Analyses(_ => inspector.WithRunning("TiWorker", DateTimeOffset.UtcNow), 21 * Gigabyte, 21 * Gigabyte, 19 * Gigabyte, 20 * Gigabyte);

        var provider = Cleanup(inspector, new OwnServicingCalls(_servicing));
        Assert.True(Assert.Single((await provider.ExecuteAsync(await provider.PlanAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken)).Steps).Succeeded);

        // The scan reads the machine afresh, and the premise is that it finds the stack running.
        provider.InvalidateCaches();
        Assert.Single(inspector.FindRunning(["TiWorker"]));

        var next = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.False(next.WaitsForAnUpdate);
        Assert.Single(next.Steps);
    }

    /// <summary>
    /// A servicing stack created outside every one of Deguffer's own calls was started by something
    /// else, which may be an update, so it still holds the cleanup.
    /// </summary>
    [Fact]
    public async Task AServicingStackStartedOutsideDeguffersOwnCallsHoldsTheCleanup()
    {
        var inspector = FakeProcessInspector.NothingRunning;
        Analyses(null, 21 * Gigabyte);

        var provider = Cleanup(inspector, new OwnServicingCalls(_servicing));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        inspector.WithRunning("TiWorker", DateTimeOffset.UtcNow).PassTheReadingLimit();
        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(result.Steps);
        Assert.False(step.Succeeded);
        Assert.Contains("TiWorker", step.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_runner.Invocations, call => IsCleanup(call.Arguments));
    }

    /// <summary>
    /// A servicing stack whose creation time could not be read, as on an unelevated run, may be an
    /// update's, so it holds even while Deguffer's own analysis is running.
    /// </summary>
    [Fact]
    public async Task AServicingStackOfUnknownStartHoldsTheCleanup()
    {
        var inspector = FakeProcessInspector.NothingRunning;
        _runner.Replying(Dism, arguments =>
        {
            // An analysis takes minutes, so the check after it reads the machine again.
            inspector.WithRunning("TrustedInstaller").PassTheReadingLimit();
            return new CommandOutcome(0, Report(21 * Gigabyte), string.Empty);
        });

        var provider = Cleanup(inspector, new OwnServicingCalls(_servicing));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.False(Assert.Single(result.Steps).Succeeded);
        Assert.DoesNotContain(_runner.Invocations, call => IsCleanup(call.Arguments));
    }

    /// <summary>
    /// #691: for as long as a DISM session lasts, Windows keeps its servicing session key, one of the
    /// keys that say a restart is owed, and it can still be present as the check after the analysis
    /// reads it. The key Deguffer's own analysis wrote does not hold the cleanup it measured for.
    /// </summary>
    [Fact]
    public async Task TheSessionKeyDeguffersOwnAnalysisWroteDoesNotHoldTheCleanup()
    {
        var sizes = new Queue<long>([21 * Gigabyte, 21 * Gigabyte, 19 * Gigabyte]);
        _runner.Replying(Dism, arguments =>
        {
            if (!IsAnalysis(arguments))
            {
                return new CommandOutcome(0, "The operation completed successfully.", string.Empty);
            }

            _servicing.ServicingSessionWritten = DateTimeOffset.UtcNow;
            return new CommandOutcome(0, Report(sizes.Dequeue()), string.Empty);
        });

        var provider = Cleanup(FakeProcessInspector.NothingRunning, new OwnServicingCalls(_servicing));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        // The preview's DISM exited, and Windows removed the key with its session.
        _servicing.ServicingSessionWritten = null;
        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(result.Steps);
        Assert.True(step.Succeeded, step.Message);
        Assert.Equal(2 * Gigabyte, step.BytesReclaimed);
        Assert.Contains(_runner.Invocations, call => IsCleanup(call.Arguments));
    }

    /// <summary>
    /// A session key written while none of Deguffer's own calls ran is another servicing session's,
    /// which may be an update's, so it holds the cleanup.
    /// </summary>
    [Fact]
    public async Task ASessionKeyWrittenOutsideDeguffersOwnCallsHoldsTheCleanup()
    {
        Analyses(null, 21 * Gigabyte);

        var provider = Cleanup(FakeProcessInspector.NothingRunning, new OwnServicingCalls(_servicing));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        Assert.Single(plan.Steps);

        _servicing.ServicingSessionWritten = DateTimeOffset.UtcNow;
        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(result.Steps);
        Assert.False(step.Succeeded);
        Assert.Contains("waiting for a restart", step.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_runner.Invocations, call => IsCleanup(call.Arguments));
    }

    /// <summary>
    /// DISM as <see cref="Analyses"/> sets it, which also starts Windows' servicing stack the first time
    /// it is called, as Windows does for any DISM call, and leaves it running.
    /// </summary>
    private void WakingTheServicingStack(FakeProcessInspector inspector, params long[] actualSizes)
    {
        var woken = false;
        var next = 0;

        _runner.Replying(Dism, arguments =>
        {
            if (!woken)
            {
                woken = true;
                inspector.WithRunning("TrustedInstaller", DateTimeOffset.UtcNow).WithRunning("TiWorker", DateTimeOffset.UtcNow);
            }

            // A DISM call takes minutes, so the check after it reads the machine again.
            inspector.PassTheReadingLimit();

            return IsAnalysis(arguments)
                ? new CommandOutcome(0, Report(actualSizes[Math.Min(next++, actualSizes.Length - 1)]), string.Empty)
                : new CommandOutcome(0, "The operation completed successfully.", string.Empty);
        });
    }

    /// <summary>
    /// The reclaim is Windows' before-and-after pair around the command. Windows' own scheduled cleanup
    /// shrank the store after the preview, and the plan's figure would credit Deguffer with that too.
    /// </summary>
    [Fact]
    public async Task TheReclaimIsWindowsOwnFigureImmediatelyBeforeAndAfterTheCommand()
    {
        Analyses(null, 21 * Gigabyte, 20 * Gigabyte, 18 * Gigabyte);

        var provider = Cleanup();
        var result = await provider.ExecuteAsync(await provider.PlanAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(result.Steps);
        Assert.True(step.Succeeded);
        Assert.Equal(2 * Gigabyte, step.BytesReclaimed);
        Assert.Equal(
            ["analyse", "analyse", "clean", "analyse"],
            _runner.Invocations.Select(call => IsAnalysis(call.Arguments) ? "analyse" : "clean"));
    }

    /// <summary>
    /// DISM ended mid-servicing risks the component store, so a cleanup the user cancels is left to
    /// finish and reported as run, and the analysis after it, which only measures, is not started. The
    /// plan is not interrupted, because its only step ran to its end. The
    /// analyses themselves only read, so they are ended when a scan is cancelled, and given far longer
    /// than an ordinary query because they take minutes.
    /// </summary>
    [Fact]
    public async Task ACancelledCleanLeavesDismsCleanupToFinishAndEndsOnlyItsAnalyses()
    {
        using var cts = new CancellationTokenSource();
        Analyses(_ => cts.Cancel(), 21 * Gigabyte, 20 * Gigabyte, 18 * Gigabyte);

        var provider = Cleanup();
        var result = await provider.ExecuteAsync(await provider.PlanAsync(ct: TestContext.Current.CancellationToken), ct: cts.Token);

        var step = Assert.Single(result.Steps);
        Assert.True(step.Succeeded);
        Assert.False(step.Interrupted);
        Assert.Contains("it was left to finish", step.Message, StringComparison.Ordinal);

        Assert.Equal(
            [
                ("analyse", CancelledCommand.Ended),
                ("analyse", CancelledCommand.Ended),
                ("clean", CancelledCommand.Finishes),
            ],
            _runner.Invocations.Select(call => (IsAnalysis(call.Arguments) ? "analyse" : "clean", call.Run.WhenCancelled)));

        Assert.All(
            _runner.Invocations.Where(call => IsAnalysis(call.Arguments)),
            call => Assert.True(call.Run.Limit > ToolRun.QueryLimit, "DISM's analysis was given an ordinary query's time."));

        // DISM answers and cleans only as an administrator, and is Windows' own, so it alone keeps those rights.
        Assert.All(_runner.Invocations, call => Assert.Equal(ToolRights.Administrator, call.Run.Rights));
    }

    /// <summary>Both rows in one clean count each gigabyte once, although both were planned from one figure.</summary>
    [Fact]
    public async Task CleaningAndResettingInOneCleanCountEachReclaimOnce()
    {
        Analyses(null, 21 * Gigabyte, 21 * Gigabyte, 19 * Gigabyte, 19 * Gigabyte, 18 * Gigabyte);
        var analysis = new ComponentStoreAnalysis(_system, _runner, OwnServicingCalls.For(_servicing));
        var cleanup = Cleanup(analysis);
        var reset = Reset(analysis);
        var cleanupPlan = await cleanup.PlanAsync(ct: TestContext.Current.CancellationToken);
        var resetPlan = await reset.PlanAsync(ct: TestContext.Current.CancellationToken);

        var cleaned = await cleanup.ExecuteAsync(cleanupPlan, ct: TestContext.Current.CancellationToken);
        var wasReset = await reset.ExecuteAsync(resetPlan, ct: TestContext.Current.CancellationToken);

        Assert.Equal(2 * Gigabyte, cleaned.BytesReclaimed);
        Assert.Equal(1 * Gigabyte, wasReset.BytesReclaimed);
    }

    /// <summary>
    /// In one clean of both rows the cleanup's analysis after its command and the reset's before its own
    /// read the same store with nothing run between them, so the reset starts from the cleanup's finish
    /// rather than spend a minute or more asking DISM again. The figures say which analysis each used:
    /// the reset's reclaim is the cleanup's after-figure less the reset's own.
    /// </summary>
    [Fact]
    public async Task TheResetStartsFromTheCleanupsFinishWhereNothingRanBetweenThem()
    {
        Analyses(null, 21 * Gigabyte, 21 * Gigabyte, 19 * Gigabyte, 18 * Gigabyte);
        var (cleanup, reset, cleanupPlan, resetPlan) = await BothRowsPlanned();
        var clean = new RunActivity();

        var cleaned = await cleanup.ExecuteAsync(cleanupPlan, activity: clean, ct: TestContext.Current.CancellationToken);
        var wasReset = await reset.ExecuteAsync(resetPlan, activity: clean, ct: TestContext.Current.CancellationToken);

        Assert.Equal(2 * Gigabyte, cleaned.BytesReclaimed);
        Assert.Equal(1 * Gigabyte, wasReset.BytesReclaimed);
        Assert.Equal(
            ["analyse", "analyse", "clean", "analyse", "reset", "analyse"],
            _runner.Invocations.Select(call => Called(call.Arguments)));
    }

    /// <summary>
    /// Anything that acts between the rows could have changed the store, so the reset asks afresh: a
    /// removal, or another tool's command. The cleanup's after-figure would otherwise credit the reset
    /// with what happened in between.
    /// </summary>
    [Theory]
    [InlineData("removal")]
    [InlineData("command")]
    public async Task TheResetAsksAfreshWhereAnythingActedBetweenTheRows(string between)
    {
        Analyses(null, 21 * Gigabyte, 21 * Gigabyte, 19 * Gigabyte, 18 * Gigabyte, 17 * Gigabyte);
        var (cleanup, reset, cleanupPlan, resetPlan) = await BothRowsPlanned();
        var clean = new RunActivity();

        await cleanup.ExecuteAsync(cleanupPlan, activity: clean, ct: TestContext.Current.CancellationToken);
        var acted = await Between(between, clean);
        var wasReset = await reset.ExecuteAsync(resetPlan, activity: clean, ct: TestContext.Current.CancellationToken);

        Assert.True(Assert.Single(acted.Steps).Succeeded, Assert.Single(acted.Steps).Message);
        Assert.Equal(1 * Gigabyte, wasReset.BytesReclaimed);
        Assert.Equal(
            ["analyse", "analyse", "clean", "analyse", "analyse", "reset", "analyse"],
            _runner.Invocations.Select(call => Called(call.Arguments)));
    }

    /// <summary>
    /// An analysis that gave no figure is no saving to keep, and the next may give one, so the reset asks
    /// afresh after a cleanup whose after-analysis failed.
    /// </summary>
    [Fact]
    public async Task TheResetAsksAfreshWhereTheCleanupsAnalysisAfterwardsFailed()
    {
        var analyses = 0;
        _runner.Replying(Dism, arguments => IsAnalysis(arguments)
            ? ++analyses == 3
                ? new CommandOutcome(unchecked((int)0x800F0806), "Error: 0x800f0806", string.Empty)
                : new CommandOutcome(0, Report(analyses < 3 ? 21 * Gigabyte : (22 - analyses) * Gigabyte), string.Empty)
            : new CommandOutcome(0, "The operation completed successfully.", string.Empty));
        var (cleanup, reset, cleanupPlan, resetPlan) = await BothRowsPlanned();
        var clean = new RunActivity();

        await cleanup.ExecuteAsync(cleanupPlan, activity: clean, ct: TestContext.Current.CancellationToken);
        var wasReset = await reset.ExecuteAsync(resetPlan, activity: clean, ct: TestContext.Current.CancellationToken);

        Assert.Equal(1 * Gigabyte, wasReset.BytesReclaimed);
        Assert.Equal(5, _runner.Invocations.Count(call => IsAnalysis(call.Arguments)));
    }

    /// <summary>Both rows over one analysis, planned in one pass as the planner plans them.</summary>
    private async Task<(ComponentStoreCleanupProvider Cleanup, ComponentStoreResetBaseProvider Reset, CleanupPlan CleanupPlan, CleanupPlan ResetPlan)> BothRowsPlanned()
    {
        var analysis = new ComponentStoreAnalysis(_system, _runner, OwnServicingCalls.For(_servicing));
        var cleanup = Cleanup(analysis);
        var reset = Reset(analysis);

        return (cleanup, reset, await cleanup.PlanAsync(), await reset.PlanAsync());
    }

    /// <summary>A plan of another row's, run in the same clean between the two component store rows.</summary>
    private Task<CleanupResult> Between(string kind, RunActivity clean)
    {
        var tool = Path.Combine(_temp.Path, "tool.exe");
        var cache = _temp.CreateDirectory("cache");
        _temp.CreateFile(64, "cache", "entry.bin");

        CleanupStep step = kind == "command"
            ? new RunCommandStep(tool, "clean", "Another tool's own eviction command") { WhenCancelled = CancelledCommand.Ended, MeasuredPaths = [cache] }
            : new DeleteDirectoryStep(cache, "Another tool's cache");

        return new PlanExecutor(
                new FakeProcessRunner().Responding(tool, "clean", string.Empty),
                ParallelEnumerationScanner.Default,
                RefusalRecord.For(_environment))
            .ExecuteAsync(
                new CleanupPlan
                {
                    ProviderId = "another",
                    ProviderName = "Another",
                    Tier = SafetyTier.RegenerableCache,
                    WhatHappensOnNextUse = "Rebuilt.",
                    Steps = [step],
                },
                runReach: null,
                residue: null,
                clean,
                progress: null,
                underway: null,
                TestContext.Current.CancellationToken);
    }

    private static string Called(string arguments) =>
        IsAnalysis(arguments) ? "analyse" : IsCleanup(arguments) && arguments.Contains("/ResetBase", StringComparison.Ordinal) ? "reset" : "clean";

    /// <summary>
    /// The start figure is Windows' own immediately before the command, so a store that grew grew while
    /// the command ran, and the run says so rather than blaming the time since the scan.
    /// </summary>
    [Fact]
    public async Task AStoreThatGrewSaysItGrewWhileTheCommandRan()
    {
        Analyses(null, 21 * Gigabyte, 19 * Gigabyte, 20 * Gigabyte);

        var provider = Cleanup();
        var result = await provider.ExecuteAsync(await provider.PlanAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(result.Steps);
        Assert.Equal(0, step.BytesReclaimed);
        Assert.Contains("grew while the command ran", step.Message, StringComparison.Ordinal);
    }

    /// <summary>Windows would not say what the store held before the command, so nothing is counted.</summary>
    [Fact]
    public async Task ARunWindowsWouldNotMeasureBeforehandCountsNothing()
    {
        var analyses = 0;
        _runner.Replying(Dism, arguments => IsAnalysis(arguments)
            ? ++analyses == 2
                ? new CommandOutcome(unchecked((int)0x800F0806), "Error: 0x800f0806", string.Empty)
                : new CommandOutcome(0, Report(21 * Gigabyte - analyses * Gigabyte), string.Empty)
            : new CommandOutcome(0, "The operation completed successfully.", string.Empty));

        var provider = Cleanup();
        var result = await provider.ExecuteAsync(await provider.PlanAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(result.Steps);
        Assert.Equal(0, step.BytesReclaimed);
        Assert.Contains("before the command, so nothing is counted as freed", step.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A cleanup Deguffer ran to its end on the store as it is now has nothing left to do. DISM goes on
    /// recommending it on a Windows whose checkpoint update it counts as reclaimable, and the row offered
    /// the same gigabytes at every scan while every clean freed nothing. The record outlives the
    /// session, so a provider built afresh, as the next start of Deguffer builds one, reads it.
    /// </summary>
    [Fact]
    public async Task ACleanupThatRanToItsEndOnTheStoreAsItIsNowIsNotOfferedAgain()
    {
        Analyses(null, 21 * Gigabyte);

        var first = Cleanup();
        var cleaned = Assert.Single((await first.ExecuteAsync(await first.PlanAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken)).Steps);
        Assert.True(cleaned.Succeeded, cleaned.Message);
        Assert.Equal(0, cleaned.BytesReclaimed);

        var next = await Cleanup().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(next.Steps);
        Assert.False(next.WasNotExamined);
        var settled = Assert.Single(next.Notes, n => n.Message.Contains("already ran to its end", StringComparison.Ordinal)).Message;
        Assert.Contains("Windows still counts 7 superseded packages it could remove, and its cleanup keeps them.", settled, StringComparison.Ordinal);
        Assert.Contains(next.Notes, n => n.Message.StartsWith("Explorer counts", StringComparison.Ordinal));
        Assert.Single(_runner.Invocations, call => IsCleanup(call.Arguments));
    }

    /// <summary>Anything that changes the store, such as an update installed, offers the cleanup again.</summary>
    [Fact]
    public async Task AStoreThatChangedSinceTheCleanupIsOfferedAgain()
    {
        Analyses(null, 21 * Gigabyte, 21 * Gigabyte, 21 * Gigabyte, 22 * Gigabyte);

        var first = Cleanup();
        Assert.True(Assert.Single((await first.ExecuteAsync(await first.PlanAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken)).Steps).Succeeded);

        Assert.IsType<RunCommandStep>(Assert.Single((await Cleanup().PlanAsync(ct: TestContext.Current.CancellationToken)).Steps));
    }

    /// <summary>
    /// A cleanup that failed, or that was cancelled before Windows was asked what it left, is no evidence
    /// that the store has nothing left to give.
    /// </summary>
    [Fact]
    public async Task ACleanupThatFailedOrWasCancelledSettlesNothing()
    {
        _runner.Replying(Dism, arguments => IsAnalysis(arguments)
            ? new CommandOutcome(0, Report(21 * Gigabyte), string.Empty)
            : new CommandOutcome(unchecked((int)0x800F0806), "Error: 0x800f0806", string.Empty));

        var failing = Cleanup();
        Assert.False(Assert.Single((await failing.ExecuteAsync(await failing.PlanAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken)).Steps).Succeeded);
        Assert.Single((await Cleanup().PlanAsync(ct: TestContext.Current.CancellationToken)).Steps);

        using var cts = new CancellationTokenSource();
        Analyses(_ => cts.Cancel(), 21 * Gigabyte);

        var cancelled = Cleanup();
        await cancelled.ExecuteAsync(await cancelled.PlanAsync(ct: TestContext.Current.CancellationToken), ct: cts.Token);
        Assert.Single((await Cleanup().PlanAsync(ct: TestContext.Current.CancellationToken)).Steps);
    }

    /// <summary>
    /// The reset removes everything the cleanup removes, so a reset that ran to its end settles the
    /// cleanup's row as well as its own, although the cleanup itself never ran.
    /// </summary>
    [Fact]
    public async Task AResetThatRanToItsEndSettlesTheCleanupToo()
    {
        Analyses(null, 21 * Gigabyte);

        var reset = Reset();
        await reset.ExecuteAsync(await reset.PlanAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(_runner.Invocations, call => call.Arguments.EndsWith("/StartComponentCleanup", StringComparison.Ordinal));
        Assert.Empty((await Reset().PlanAsync(ct: TestContext.Current.CancellationToken)).Steps);
        Assert.Empty((await Cleanup().PlanAsync(ct: TestContext.Current.CancellationToken)).Steps);
    }

    /// <summary>The cleanup removes less than the reset, so it settles only its own row.</summary>
    [Fact]
    public async Task ACleanupThatRanToItsEndLeavesTheResetOffered()
    {
        Analyses(null, 21 * Gigabyte);

        var cleanup = Cleanup();
        await cleanup.ExecuteAsync(await cleanup.PlanAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken);

        Assert.Empty((await Cleanup().PlanAsync(ct: TestContext.Current.CancellationToken)).Steps);
        Assert.Single((await Reset().PlanAsync(ct: TestContext.Current.CancellationToken)).Steps);
    }

    /// <summary>
    /// §5.2 and §5.6: no path is a target, and the store, Windows' record of its updates, Windows
    /// itself and §9's installer cache are protected on their contents as well as their existence.
    /// </summary>
    [Fact]
    public async Task TheRunTargetsNoPathAndProtectsTheStoreAndWindows()
    {
        Analyses(null, 21 * Gigabyte, 21 * Gigabyte, 19 * Gigabyte);

        var provider = Cleanup();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.Empty(Assert.IsType<RunCommandStep>(Assert.Single(plan.Steps)).MeasuredPaths);
        Assert.All(
            [_store, _packages, _system32, _installer],
            path => Assert.Contains(plan.ProtectedPaths, p =>
                p.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && p.HeldContentBefore));
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>The negative is live: a command that emptied any of them fails the run.</summary>
    [Theory]
    [InlineData("WinSxS")]
    [InlineData("servicing")]
    [InlineData("System32")]
    [InlineData("Installer")]
    public async Task ACommandThatEmptiedAProtectedFolderFailsTheNegative(string folder)
    {
        var emptied = folder == "servicing" ? _packages : Path.Combine(_system.WindowsDirectory, folder);

        Analyses(
            _ =>
            {
                foreach (var file in Directory.EnumerateFiles(emptied, "*", SearchOption.AllDirectories))
                {
                    File.Delete(file);
                }

                foreach (var directory in Directory.EnumerateDirectories(emptied))
                {
                    Directory.Delete(directory, recursive: true);
                }
            },
            21 * Gigabyte);

        var provider = Reset();
        var result = await provider.ExecuteAsync(await provider.PlanAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken);

        Assert.False(result.Verification!.Passed);
        Assert.Contains(result.Verification.Failures, c => c.Subject.Equals(emptied, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// §7.4 keeps no duplicate copy where the next clean could remove it. DISM's command names no
    /// path, so the plan's command has nothing to cover and the places are asked about directly: the
    /// store and the update record DISM prunes, and not the rest of Windows, which shares the store's
    /// files without the cleanup removing anything from it.
    /// </summary>
    [Fact]
    public async Task CleanedPlacesNameTheStoreAndTheUpdateRecordAndNotWindows()
    {
        Analyses(null, 21 * Gigabyte);

        foreach (var provider in new ICleanupProvider[] { Cleanup(), Reset() })
        {
            Assert.IsType<RunCommandStep>(Assert.Single((await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).Steps));

            var places = await provider.CleanedPlacesAsync(TestContext.Current.CancellationToken);

            Assert.Contains(places, place => place.Holds(Path.Combine(_store, "Manifests", "component.manifest")));
            Assert.Contains(places, place => place.Holds(Path.Combine(_packages, "Package_for_RollupFix.mum")));
            Assert.DoesNotContain(places, place => place.Holds(Path.Combine(_system32, "kernel32.dll")));
            Assert.DoesNotContain(places, place => place.Holds(Path.Combine(_installer, "patch.msp")));
        }
    }
}
