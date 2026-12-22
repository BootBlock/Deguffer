using System.Collections.Concurrent;
using Deguffer.Core.Scanning;
using Deguffer.Core.Scanning.Mft;
using Deguffer.Testing;

namespace Deguffer.Benchmark.Tests;

/// <summary>
/// The race the benchmark times is a race: the walk and the build raced run at the same time, each
/// is also timed alone, the order alternates every round, and the command given runs before
/// every part. The parts here are fakes that record what ran, so nothing reads this machine's drives.
/// </summary>
public sealed class RaceRouteTests : IDisposable
{
    private const char Drive = 'C';

    /// <summary>Long enough that a part only waits it out where the part it waits for never runs beside it.</summary>
    private static readonly TimeSpan Meeting = TimeSpan.FromSeconds(10);

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>
    /// The fourth walk (after the untimed walk, the walk alone and the second untimed walk) and the second build of a first
    /// round are the raced pair. Each waits for the
    /// other to start: run one after the other, the first waits out <see cref="Meeting"/> alone.
    /// </summary>
    [Fact]
    public void TheRacedWalkAndBuildRunAtTheSameTime()
    {
        using var walking = new ManualResetEventSlim();
        using var building = new ManualResetEventSlim();
        var walks = 0;
        var builds = 0;
        var walkMetBuild = false;
        var buildMetWalk = false;

        var route = new RaceRoute(
            Route.Walk,
            _ =>
            {
                if (Interlocked.Increment(ref walks) == 4)
                {
                    walking.Set();
                    walkMetBuild = building.Wait(Meeting);
                }

                return Tally();
            },
            _ =>
            {
                if (Interlocked.Increment(ref builds) == 2)
                {
                    building.Set();
                    buildMetWalk = walking.Wait(Meeting);
                }

                return Tally();
            },
            beforePart: null);

        var tally = route.Run(TestContext.Current.CancellationToken);

        Assert.False(tally.Race!.Reversed);
        Assert.True(walkMetBuild);
        Assert.True(buildMetWalk);
    }

    /// <summary>
    /// The first round walks alone, builds alone, then races. The second races first and walks alone
    /// last, so a cache the first part warms favours each walk in turn. Each timed walk follows an
    /// untimed walk, so neither follows a build directly.
    /// </summary>
    [Fact]
    public void EveryOtherRoundRacesFirstAndWalksAloneLast()
    {
        var log = new ConcurrentQueue<string>();
        var route = Logging(log, beforePart: null);

        var first = route.Run(TestContext.Current.CancellationToken);
        var firstParts = Drain(log);
        var second = route.Run(TestContext.Current.CancellationToken);
        var secondParts = Drain(log);

        Assert.False(first.Race!.Reversed);
        Assert.Equal(new[] { "walk", "walk", "build", "walk" }, firstParts[..4]);
        Assert.Equal(new[] { "build", "walk" }, firstParts[4..].Order().ToArray());

        Assert.True(second.Race!.Reversed);
        Assert.Equal("walk", secondParts[0]);
        Assert.Equal(new[] { "build", "walk" }, secondParts[1..3].Order().ToArray());
        Assert.Equal(new[] { "build", "walk", "walk" }, secondParts[3..]);
    }

    /// <summary>
    /// The command given runs before the walk alone, before the build alone and before the
    /// raced pair, and never between the two raced parts, which start together. It runs after the
    /// untimed walk, so a command that empties the cache leaves the walk alone cold.
    /// </summary>
    [Fact]
    public void TheCommandGivenRunsBeforeEveryPart()
    {
        var log = new ConcurrentQueue<string>();
        var route = Logging(log, _ => log.Enqueue("command"));

        route.Run(TestContext.Current.CancellationToken);
        var parts = Drain(log);

        Assert.Equal(new[] { "walk", "command", "walk", "command", "build", "walk", "command" }, parts[..7]);
        Assert.Equal(new[] { "build", "walk" }, parts[7..].Order().ToArray());
    }

    [Fact]
    public void WithNoCommandNothingRunsBetweenParts()
    {
        var log = new ConcurrentQueue<string>();

        Logging(log, beforePart: null).Run(TestContext.Current.CancellationToken);

        Assert.DoesNotContain("command", log);
    }

    /// <summary>A part that answered for less than everything leaves the whole round incomplete.</summary>
    [Fact]
    public void AnIncompletePartLeavesTheRoundIncomplete()
    {
        var builds = 0;
        var route = new RaceRoute(
            Route.Walk,
            _ => Tally(),
            _ => Tally(complete: Interlocked.Increment(ref builds) != 2),
            beforePart: null);

        var tally = route.Run(TestContext.Current.CancellationToken);

        Assert.True(tally.Race!.BuildAlone.Complete);
        Assert.False(tally.Race.BuildRaced.Complete);
        Assert.False(tally.Complete);
    }

    /// <summary>
    /// On a folder and a fixture table: the walk counts the folder's entries each time, the build reads
    /// every record each time, and the round is reported as the walk alone's count.
    /// </summary>
    [Fact]
    public void RacesTheWalkOfAFolderAgainstTheBuildOfAVolume()
    {
        var root = _temp.CreateDirectory("root");
        _temp.CreateFile(10, "root", "a", "one.bin");
        _temp.CreateFile(10, "root", "two.bin");

        var volume = new MftFixture()
            .AddDirectory(16, 5, "folder")
            .AddFile(17, 16, "file.bin", allocated: 4096, logical: 4000)
            .WithoutBitmap();

        var route = RaceRoute.On(
            FakeMftSourceFactory.Serving(Drive, volume), root, Route.Walk, WalkTuning.Default, Drive, TableTuning.Default, buildYields: false, beforePart: null);

        var tally = route.Run(TestContext.Current.CancellationToken);
        var race = tally.Race!;

        // a, one.bin in it, and two.bin.
        Assert.Equal(3, tally.Items);
        Assert.Equal(3, race.WalkAlone.Items);
        Assert.Equal(3, race.WalkRaced.Items);
        Assert.Equal(18, race.BuildAlone.Items);
        Assert.Equal(18, race.BuildRaced.Items);
        Assert.Equal(Route.Walk, race.Racer);
        Assert.True(tally.Complete);
    }

    /// <summary>The command given on the command line runs before each of the round's three parts.</summary>
    [Fact]
    public void OnAFolderTheCommandGivenRunsBeforeEachPart()
    {
        var root = _temp.CreateDirectory("root");
        var marker = Path.Combine(_temp.CreateDirectory("marks"), "parts.txt");

        var route = RaceRoute.On(
            FakeMftSourceFactory.Serving(Drive, new MftFixture().WithoutBitmap()),
            root,
            Route.Walk,
            WalkTuning.Default,
            Drive,
            TableTuning.Default,
            buildYields: false,
            $"echo part>> \"{marker}\"");

        route.Run(TestContext.Current.CancellationToken);

        Assert.Equal(3, File.ReadAllLines(marker).Length);
    }

    /// <summary>
    /// A build yields where it was asked to, unless it reads a volume on another disk or the walked
    /// folder's own volume, as Auto's would not (#1081), and the route and its description follow the
    /// same answer.
    /// </summary>
    [Fact]
    public void ABuildYieldsWhereAskedUnlessItIsOfAnotherDiskOrTheWalksOwnVolume()
    {
        Assert.False(RaceRoute.BuildYields(asked: true, DiskRelation.SameVolume));
        Assert.True(RaceRoute.BuildYields(asked: true, DiskRelation.SameDisk));
        Assert.True(RaceRoute.BuildYields(asked: true, DiskRelation.Unknown));
        Assert.False(RaceRoute.BuildYields(asked: true, DiskRelation.OtherDisk));
        Assert.False(RaceRoute.BuildYields(asked: false, DiskRelation.SameDisk));
    }

    /// <summary>
    /// A yielding build reads at low priority while the walk runs beside it and at normal priority once
    /// it ends, as a scan's build does. The walk runs inside the build here, so the two overlap
    /// whatever the machine's timing.
    /// </summary>
    [Fact]
    public void AYieldingBuildReadsAtLowPriorityOnlyWhileTheWalkRuns()
    {
        var volume = new ServedVolume(new MftFixture().WithoutBitmap().Build());
        var (_, building) = WalkInsideBuild(volume, yields: true);

        building(TestContext.Current.CancellationToken);

        Assert.Equal([ReadPriority.Low, ReadPriority.Normal], volume.Priorities);
    }

    /// <summary>A build that does not yield is never lowered, though the walk runs inside it.</summary>
    [Fact]
    public void ABuildThatDoesNotYieldIsNeverLowered()
    {
        var volume = new ServedVolume(new MftFixture().WithoutBitmap().Build());
        var (_, building) = WalkInsideBuild(volume, yields: false);

        building(TestContext.Current.CancellationToken);

        Assert.Empty(volume.Priorities);
    }

    /// <summary>A walk with no build beside it, as the walk alone runs, lowers no later build.</summary>
    [Fact]
    public void AWalkAloneLowersNoLaterBuild()
    {
        var volume = new ServedVolume(new MftFixture().WithoutBitmap().Build());
        var (walking, building) = RaceRoute.Yielding(
            _ => Tally(),
            (opened, _) =>
            {
                opened?.Invoke(volume);
                return Tally();
            },
            yields: true);

        walking(TestContext.Current.CancellationToken);
        building(TestContext.Current.CancellationToken);

        Assert.Empty(volume.Priorities);
    }

    /// <summary>The race's two parts, the walk run from inside the build after the build opens <paramref name="volume"/>.</summary>
    private static (Func<CancellationToken, RunTally> Walk, Func<CancellationToken, RunTally> Build) WalkInsideBuild(
        ServedVolume volume, bool yields)
    {
        Func<CancellationToken, RunTally>? walk = null;
        var parts = RaceRoute.Yielding(
            _ => Tally(),
            (opened, ct) =>
            {
                opened?.Invoke(volume);
                walk!(ct);
                return Tally();
            },
            yields);
        walk = parts.Walk;

        return parts;
    }

    private static RaceRoute Logging(ConcurrentQueue<string> log, Action<CancellationToken>? beforePart) =>
        new(
            Route.Walk,
            _ =>
            {
                log.Enqueue("walk");
                return Tally();
            },
            _ =>
            {
                log.Enqueue("build");
                return Tally();
            },
            beforePart);

    private static string[] Drain(ConcurrentQueue<string> log)
    {
        var parts = log.ToArray();
        log.Clear();
        return parts;
    }

    private static RunTally Tally(bool complete = true) => new(1, BytesRead: 0, complete);
}
