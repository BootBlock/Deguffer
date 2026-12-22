using System.Runtime.InteropServices;
using Deguffer.Core.Diagnostics;
using Deguffer.Core.Execution;
using Deguffer.Core.Execution.Timing;
using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.Benchmark.Tests;

/// <summary>
/// The plan route (#443): asked for with no target, it runs a planner's whole pass, and the report
/// states the pass and when each provider took a slot and ended, by id and never by place.
/// </summary>
public sealed class PlanRouteTests
{
    private static readonly MachineFacts Machine = new(
        16,
        new Version(10, 0, 26100),
        new Version(10, 0, 0),
        Architecture.X64,
        Elevated: false,
        DebugBuild: false,
        new CollectorFacts(Server: false, Concurrent: true, Gen0Size: null));

    [Fact]
    public void ThePlanRouteTakesNoTarget()
    {
        var request = BenchmarkRequest.Parse(["plan"], out var error);

        Assert.Null(error);
        Assert.Equal(Route.Plan, request!.Route);
        Assert.Empty(request.Folders);
        Assert.Equal(BenchmarkRequest.DefaultRuns, request.Runs);
    }

    [Fact]
    public void ThePlanRouteTakesARunCount()
    {
        var request = BenchmarkRequest.Parse(["plan", "--runs", "12"], out var error);

        Assert.Null(error);
        Assert.Equal(12, request!.Runs);
    }

    /// <summary>A target or another route's option would be ignored, so both are refused rather than timed as something else.</summary>
    [Theory]
    [InlineData("plan", @"C:\Users\testuser")]
    [InlineData("plan", "--threads", "4")]
    [InlineData("plan", "--read-size", "64")]
    public void ThePlanRouteRefusesATargetAndAnotherRoutesOptions(params string[] args)
    {
        Assert.Null(BenchmarkRequest.Parse(args, out var error));
        Assert.NotNull(error);
    }

    /// <summary>Every other route still needs its target.</summary>
    [Fact]
    public void AnotherRouteStillNeedsATarget()
    {
        Assert.Null(BenchmarkRequest.Parse(["walk"], out var error));
        Assert.NotNull(error);
    }

    /// <summary>The route plans every provider of its planner once a run, and keeps each one's time.</summary>
    [Fact]
    public async Task ARunPlansEveryProviderAndTimesEach()
    {
        var providers = new[] { new FakeCleanupProvider("npm"), new FakeCleanupProvider("conda") };

        var tally = await new PlanRoute(new CleanupPlanner(providers)).Timed.Run(TestContext.Current.CancellationToken);

        Assert.Equal(2, tally.Items);
        Assert.True(tally.Complete);
        Assert.Equal(["conda", "npm"], tally.Planning!.Times.Select(time => time.Provider.Id).Order());
    }

    /// <summary>
    /// The costly questions to Windows a pass asks are counted with it (#516), wherever its providers
    /// ask them, and a run counts only its own.
    /// </summary>
    [Fact]
    public async Task ARunCountsTheMachineCallsItsPassMade()
    {
        var asking = new FakeCleanupProvider("asking")
        {
            WhilePlanning = () =>
            {
                using (MachineCallTally.Time(MachineCall.ProcessTable))
                {
                }

                using (MachineCallTally.Time(MachineCall.ProcessTable))
                {
                }
            },
        };
        var route = new PlanRoute(new CleanupPlanner([asking, new FakeCleanupProvider("quiet")])).Timed;

        var first = (await route.Run(TestContext.Current.CancellationToken)).Planning!;
        var second = (await route.Run(TestContext.Current.CancellationToken)).Planning!;

        Assert.Equal(2, first.Of(MachineCall.ProcessTable).Calls);
        Assert.Equal(2, second.Of(MachineCall.ProcessTable).Calls);
        Assert.Equal(0, first.Of(MachineCall.RestartManagerSession).Calls);
        Assert.Equal(Enum.GetValues<MachineCall>().Length, first.Calls.Count);
    }

    /// <summary>
    /// Which route answered each question about a volume is recorded with the pass (#1081), wherever its
    /// providers ask, and a run records only its own.
    /// </summary>
    [Fact]
    public async Task ARunRecordsWhichRouteAnsweredEachVolumesQuestions()
    {
        var asking = new FakeCleanupProvider("asking")
        {
            WhilePlanning = () =>
            {
                IndexBuildLog.Answered('d', ScanStrategy.MasterFileTable);
                IndexBuildLog.Answered('C', ScanStrategy.ParallelEnumeration);
                IndexBuildLog.Answered('c', ScanStrategy.MasterFileTable);
            },
        };
        var route = new PlanRoute(new CleanupPlanner([asking])).Timed;

        var first = (await route.Run(TestContext.Current.CancellationToken)).Planning!;
        var second = (await route.Run(TestContext.Current.CancellationToken)).Planning!;

        Assert.Equal([('C', 1, 1), ('D', 1, 0)], first.Builds.Select(build => (build.DriveLetter, build.TableAnswers, build.WalkAnswers)));
        Assert.Equal(first.Builds.Select(build => (build.DriveLetter, build.TableAnswers, build.WalkAnswers)), second.Builds.Select(build => (build.DriveLetter, build.TableAnswers, build.WalkAnswers)));
        Assert.All(first.Builds, build => Assert.Null(build.Started));
    }

    /// <summary>
    /// Each volume's build start, ready time, low span and answers, by drive letter, with the later
    /// runs' medians beside them, and a dash for a build that never opened or never finished.
    /// </summary>
    [Fact]
    public void TheReportStatesEachVolumesBuild()
    {
        var npm = new FakeCleanupProvider("npm");
        IndexBuildTimes C(double ready, double low, int table, int walk) =>
            new('C', TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(ready), TimeSpan.FromSeconds(low), table, walk);
        var unbuilt = new IndexBuildTimes('D', null, null, TimeSpan.Zero, 0, 3);

        var text = Report.Render(
            Route.Plan,
            "tuning",
            [],
            Machine,
            [
                Pass(7, 0, [C(25, 22, 2, 20), unbuilt], (npm, 0, 1)),
                Pass(5, 0, [C(5, 1, 18, 4), unbuilt], (npm, 0, 1)),
                Pass(6, 0, [C(7, 3, 16, 6), unbuilt], (npm, 0, 1)),
            ]);

        var lines = text.Split('\n');
        Assert.Contains(lines, line => line.StartsWith("index of ", StringComparison.Ordinal));
        Assert.Equal(
            ["C:", "100.0 ms", "25.000 s", "22.000 s", "2", "20", "100.0 ms", "6.000 s", "2.000 s", "17", "5"],
            BuildColumns(lines.Single(line => line.StartsWith("C: ", StringComparison.Ordinal))));
        Assert.Equal(
            ["D:", "-", "-", "0.0 ms", "0", "3", "-", "-", "0.0 ms", "0", "3"],
            BuildColumns(lines.Single(line => line.StartsWith("D: ", StringComparison.Ordinal))));
    }

    /// <summary>
    /// Each provider's start, end and time, in the order the first run started them, with the later
    /// runs' medians beside them, and the bound stated with the tuning.
    /// </summary>
    [Fact]
    public void TheReportStatesEachProvidersStartEndAndTime()
    {
        var npm = new FakeCleanupProvider("npm");
        var conda = new FakeCleanupProvider("conda");

        var text = Report.Render(
            Route.Plan,
            Tuning.Describe(Route.Plan, WalkTuning.Default, BenchmarkRequest.UnknownDrive, snapshots: false, LinkRead.Name, BenchmarkRequest.DefaultTree, trees: 1),
            [],
            Machine,
            [
                // npm starts first, though conda is listed first and sorts first by name.
                Pass(7, (conda, 0.010, 5.232), (npm, 0.002, 0.130)),
                Pass(5, (npm, 0.001, 0.101), (conda, 0.001, 4.001)),
                Pass(6, (npm, 0.003, 0.203), (conda, 0.003, 4.503)),
            ]);

        var lines = text.Split('\n');
        Assert.Contains(lines, line => line.StartsWith("tuning", StringComparison.Ordinal) && line.Contains($"{CleanupPlanner.ProvidersAtOnce} providers at once", StringComparison.Ordinal));
        Assert.Contains("not elevated", text, StringComparison.Ordinal);
        Assert.DoesNotContain(lines, line => line.StartsWith("place", StringComparison.Ordinal));
        Assert.DoesNotContain("providers/s", text, StringComparison.Ordinal);

        var conda0 = Array.FindIndex(lines, line => line.StartsWith("conda ", StringComparison.Ordinal));
        var npm0 = Array.FindIndex(lines, line => line.StartsWith("npm ", StringComparison.Ordinal));
        Assert.True(npm0 > 0 && conda0 == npm0 + 1, "The providers are listed in the order the first run started them.");

        Assert.Equal(["npm", "2.0 ms", "130.0 ms", "128.0 ms", "2.0 ms", "152.0 ms", "150.0 ms"], Columns(lines[npm0]));
        Assert.Equal(["conda", "10.0 ms", "5.232 s", "5.222 s", "2.0 ms", "4.252 s", "4.250 s"], Columns(lines[conda0]));

        // Every kind of machine call has its row, the first run's figure and the later runs' median.
        Assert.All(Enum.GetValues<MachineCall>(), call => Assert.Single(lines, line => line.StartsWith(call + " ", StringComparison.Ordinal)));
        var processes = lines.Single(line => line.StartsWith(nameof(MachineCall.ProcessTable) + " ", StringComparison.Ordinal));
        Assert.Equal(["ProcessTable", "3", "45.0 ms", "2", "22.5 ms"], CallColumns(processes));
    }

    /// <summary>One run has no later runs, so a provider's row has only the first run's columns.</summary>
    [Fact]
    public void OneRunHasOnlyTheFirstRunsColumns()
    {
        var npm = new FakeCleanupProvider("npm");

        var text = Report.Render(Route.Plan, "tuning", [], Machine, [Pass(1, (npm, 0, 0.5))]);

        var row = text.Split('\n').Single(line => line.StartsWith("npm ", StringComparison.Ordinal));
        Assert.Equal(["npm", "0.0 ms", "500.0 ms", "500.0 ms"], Columns(row));
        Assert.DoesNotContain("later runs", text, StringComparison.Ordinal);
    }

    private static RunSample Pass(double seconds, params (FakeCleanupProvider Provider, double Began, double Ended)[] times) =>
        Pass(seconds, processTables: Math.Max(0, (int)seconds - 4), times);

    /// <param name="processTables">How many process table readings the pass made, each taking 15 ms.</param>
    private static RunSample Pass(double seconds, int processTables, params (FakeCleanupProvider Provider, double Began, double Ended)[] times) =>
        Pass(seconds, processTables, [], times);

    /// <param name="processTables">How many process table readings the pass made, each taking 15 ms.</param>
    /// <param name="builds">What each volume's index build did in the pass.</param>
    private static RunSample Pass(
        double seconds,
        int processTables,
        IReadOnlyList<IndexBuildTimes> builds,
        params (FakeCleanupProvider Provider, double Began, double Ended)[] times) =>
        new(
            TimeSpan.FromSeconds(seconds),
            new RunTally(
                times.Length,
                BytesRead: 0,
                Complete: true,
                Planning: new PlanRun(
                [
                    .. times.Select(time => new ProviderPlanTime(time.Provider, TimeSpan.FromSeconds(time.Began), TimeSpan.FromSeconds(time.Ended))),
                ],
                [
                    .. Enum.GetValues<MachineCall>().Select(call => call is MachineCall.ProcessTable
                        ? new MachineCallCount(processTables, TimeSpan.FromMilliseconds(15 * processTables))
                        : default),
                ],
                builds)),
            AllocatedBytes: 0,
            FullCollections: 0,
            PeakWorkingSet: 0,
            ProcessorTime: TimeSpan.Zero);

    /// <summary>A call's name, then each count and the time beside it.</summary>
    private static string[] CallColumns(string line)
    {
        var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return [words[0], .. words.Skip(1).Chunk(3).SelectMany(group => new[] { group[0], string.Join(' ', group.Skip(1)) })];
    }

    /// <summary>A volume's letter, then each time as a number and its unit, a dash alone, or a count alone.</summary>
    private static string[] BuildColumns(string line)
    {
        var words = new Queue<string>(line.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        var columns = new List<string> { words.Dequeue() };

        while (words.TryDequeue(out var word))
        {
            columns.Add(words.TryPeek(out var unit) && unit is "ms" or "s" ? word + " " + words.Dequeue() : word);
        }

        return [.. columns];
    }

    /// <summary>A row's id and its times, each a number and its unit.</summary>
    private static string[] Columns(string line)
    {
        var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return [words[0], .. words.Skip(1).Chunk(2).Select(pair => string.Join(' ', pair))];
    }
}
