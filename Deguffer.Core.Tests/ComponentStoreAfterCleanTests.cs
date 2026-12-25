using System.Globalization;
using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The planning pass directly after a clean of the component store, which starts from the analysis the
/// clean ended on rather than wait a minute or more for DISM to read the same store again.
///
/// <para>Each analysis answers with a figure of its own, so a plan's figure says which one it was made
/// from as well as how many were asked.</para>
/// </summary>
public sealed class ComponentStoreAfterCleanTests : IDisposable
{
    private const long Gigabyte = 1_000_000_000;

    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly FakeSystemDirectories _system;
    private readonly FakeProcessRunner _runner = new();
    private readonly ICleanupProvider[] _rows;
    private readonly CleanupPlanner _planner;

    /// <summary>Which analysis, counted from 1, fails, or 0 for none.</summary>
    private int _failing;

    public ComponentStoreAfterCleanTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path).AsAdministrator();
        _system = new FakeSystemDirectories(_temp.Path);
        _temp.CreateFile(4096, "Windows", "WinSxS", "Manifests", "component.manifest");
        _temp.CreateFile(2048, "Windows", "servicing", "Packages", "Package_for_RollupFix.mum");
        _temp.CreateFile(1024, "Windows", "System32", "kernel32.dll");
        _temp.CreateFile(512, "Windows", "Installer", "patch.msp");

        var servicing = FakeWindowsServicing.Settled;
        var calls = new OwnServicingCalls(servicing);
        var analysis = new ComponentStoreAnalysis(_system, _runner, calls);
        var settlement = new ComponentStoreSettlement(_environment);
        _rows =
        [
            new ComponentStoreCleanupProvider(_environment, _runner, FakeProcessInspector.NothingRunning, _system, servicing, analysis, servicingCalls: calls, settlement: settlement),
            new ComponentStoreResetBaseProvider(_environment, _runner, FakeProcessInspector.NothingRunning, _system, servicing, analysis, servicingCalls: calls, settlement: settlement),
        ];
        _planner = new CleanupPlanner(_rows);

        var analyses = 0;
        _runner.Replying(NativeSystemTool.In(_system, "Dism.exe"), arguments =>
            !IsAnalysis(arguments) ? new CommandOutcome(0, "The operation completed successfully.", string.Empty)
            : ++analyses == _failing ? new CommandOutcome(unchecked((int)0x800F0806), "Error: 0x800f0806", string.Empty)
            : new CommandOutcome(0, Report(31 - analyses), string.Empty));
    }

    public void Dispose() => _temp.Dispose();

    /// <summary>
    /// A clean of one row asks DISM before and after its command, and the re-plan asks nothing: it is
    /// made from the figure the clean ended on, in which that row is settled and the other is offered.
    /// </summary>
    [Fact]
    public async Task TheRePlanAfterACleanStartsFromTheCleansLastAnalysis()
    {
        var run = await CleanAsync(_rows[0]);
        Assert.Equal(["analyse", "analyse", "clean", "analyse"], Called());

        var findings = await RePlanAsync(run);

        Assert.Equal(["analyse", "analyse", "clean", "analyse"], Called());
        Assert.All(findings, finding => Assert.Contains(FreeSpace.Format(28 * Gigabyte), Analysed(finding), StringComparison.Ordinal));
        Assert.Empty(PlanOf(findings, _rows[0]).Steps);
        Assert.Contains(PlanOf(findings, _rows[0]).Notes, note => note.Message.Contains("already ran to its end", StringComparison.Ordinal));
        Assert.Single(PlanOf(findings, _rows[1]).Steps);
    }

    /// <summary>A clean of both rows asks three times, and its re-plan still adds none.</summary>
    [Fact]
    public async Task TheRePlanAfterACleanOfBothRowsAsksNothingEither()
    {
        var run = await CleanAsync(_rows);

        var findings = await RePlanAsync(run);

        Assert.Equal(["analyse", "analyse", "clean", "analyse", "reset", "analyse"], Called());
        Assert.All(findings, finding => Assert.Empty(finding.Plan!.Steps));
    }

    /// <summary>Something that acted after the clean's last analysis may have changed the store, so DISM is asked.</summary>
    [Fact]
    public async Task TheRePlanAsksWhereAnythingActedAfterTheLastAnalysis()
    {
        var run = await CleanAsync(_rows[0]);
        run.Begin().Dispose();

        await AssertAsksAsync(() => RePlanAsync(run));
    }

    /// <summary>A last analysis that failed gave no figure to start from, and an older one is not the store as it is.</summary>
    [Fact]
    public async Task TheRePlanAsksWhereTheCleansLastAnalysisFailed()
    {
        _failing = 3;
        var run = await CleanAsync(_rows[0]);

        await AssertAsksAsync(() => RePlanAsync(run));
    }

    /// <summary>A scan follows no clean, however soon after one it starts, and neither does a second scan after the re-plan.</summary>
    [Fact]
    public async Task AScanAfterTheRePlanAsks()
    {
        var run = await CleanAsync(_rows[0]);
        await RePlanAsync(run);

        await AssertAsksAsync(() => _planner.PlanAllAsync(ct: TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// A clean of what the re-plan offered asks DISM before its command, because the reading that sized the
    /// offer was another clean's.
    /// </summary>
    [Fact]
    public async Task ACleanOfWhatTheRePlanOfferedAsksBeforeItsCommand()
    {
        var run = await CleanAsync(_rows[0]);
        var findings = await RePlanAsync(run);
        var before = Called().Count;

        await ExecuteAsync(findings.Where(finding => finding.Provider == _rows[1]), new RunActivity());

        Assert.Equal(["analyse", "reset", "analyse"], Called().Skip(before));
    }

    /// <summary>
    /// The row's plan can ask before what the pass started early does, so the pass says which clean it
    /// follows before either runs. Here the early question never runs at all.
    /// </summary>
    [Fact]
    public async Task ARowThatAsksBeforeTheEarlyQuestionStartsFromTheCleanToo()
    {
        var run = await CleanAsync(_rows[0]);
        var before = Called().Count;
        _rows[1].InvalidateCaches();
        using var start = new PassStart(1, new CancellationToken(canceled: true)) { Follows = run };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _rows[1].BeginPass(start));

        await _rows[1].PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(before, Called().Count);
    }

    /// <summary>
    /// Scans, then cleans <paramref name="chosen"/> as one run, holds the run to §5.6's negative over the
    /// store and Windows, and returns the run's record.
    /// </summary>
    private async Task<RunActivity> CleanAsync(params ICleanupProvider[] chosen)
    {
        var findings = await _planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);
        var run = new RunActivity();

        await ExecuteAsync(findings.Where(finding => chosen.Contains(finding.Provider)), run);

        return run;
    }

    private async Task ExecuteAsync(IEnumerable<Finding> chosen, RunActivity run)
    {
        Finding[] selected = [.. chosen];
        var results = await _planner.ExecuteAsync(
            selected,
            [.. selected.Select(finding => new Confirmation(finding.Provider.Id, finding.Provider.Name))],
            requireTypedPhrase: false,
            activity: run,
            ct: TestContext.Current.CancellationToken);

        Assert.Equal(selected.Length, results.Count);
        Assert.All(results, result =>
        {
            Assert.True(Assert.Single(result.Steps).Succeeded);
            Assert.True(result.Verification!.Passed, result.Verification.Summary);
        });
        Assert.True(File.Exists(Path.Combine(_system.WindowsDirectory, "WinSxS", "Manifests", "component.manifest")));
    }

    private Task<IReadOnlyList<Finding>> RePlanAsync(RunActivity run) =>
        _planner.PlanAsync(_rows, follows: run, ct: TestContext.Current.CancellationToken);

    /// <summary>One analysis for the pass, whose figure both rows are planned from.</summary>
    private async Task AssertAsksAsync(Func<Task<IReadOnlyList<Finding>>> pass)
    {
        var before = Called().Count;

        var findings = await pass();

        Assert.Equal(["analyse"], Called().Skip(before));
        Assert.All(findings, finding => Assert.Contains(FreeSpace.Format(27 * Gigabyte), Analysed(finding), StringComparison.Ordinal));
    }

    private static CleanupPlan PlanOf(IReadOnlyList<Finding> findings, ICleanupProvider row) =>
        Assert.Single(findings, finding => finding.Provider == row).Plan!;

    private static string Analysed(Finding finding) =>
        Assert.Single(finding.Plan!.Notes, note => note.Message.StartsWith("Explorer counts", StringComparison.Ordinal)).Message;

    private static bool IsAnalysis(string arguments) => arguments == ComponentStoreAnalysis.AnalyzeArguments;

    private List<string> Called() =>
    [
        .. _runner.Invocations.Select(call =>
            IsAnalysis(call.Arguments) ? "analyse" : call.Arguments.Contains("/ResetBase", StringComparison.Ordinal) ? "reset" : "clean"),
    ];

    private static string Report(int gigabytes) => ComponentStoreReportTests.Sample.Replace(
        "Actual Size of Component Store : 21.33 GB",
        $"Actual Size of Component Store : {gigabytes.ToString(CultureInfo.InvariantCulture)}.00 GB",
        StringComparison.Ordinal);
}
