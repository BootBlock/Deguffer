using Deguffer.Core.Configuration;
using Deguffer.Core.Planning;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The four rows that ask git what it tracks, sharing one check as
/// <see cref="Deguffer.Core.Execution.SourceTreeRows"/> builds them. Each asks git and the veto beside each
/// other (#444), and a later pass uses what git said only while it still holds (#1104).
/// </summary>
public sealed class SourceTreeRowsGitTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly SourceRootStore _roots;
    private readonly ManualTimeProvider _clock = new();
    private readonly string _repository;
    private readonly string _index;

    public SourceTreeRowsGitTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path).WithExecutable("git");
        _roots = new SourceRootStore(_environment);
        var root = _temp.CreateDirectory("src");
        _roots.Save([new SourceRoot(root)]);
        _repository = Path.Combine(root, "repo");
        Directory.CreateDirectory(Path.Combine(_repository, ".git"));
        _index = Path.Combine(_repository, ".git", "index");
        File.WriteAllText(_index, "DIRC");
        _clock.Advance(TimeSpan.FromDays(10_000));
    }

    public void Dispose() => _temp.Dispose();

    private string Git => _environment.FindExecutable("git")!;

    public static TheoryData<string> Rows => ["obj", ".vs", ".dart_tool", ".nx"];

    /// <summary>
    /// Git stays open until the veto is asked, so a row that waits for git before it asks what is running
    /// never finishes.
    /// </summary>
    [Theory]
    [MemberData(nameof(Rows))]
    public async Task AsksWhatIsRunningWhileGitAnswers(string row)
    {
        var project = CreateProject(row, "app");
        var live = new FakeLiveTreeInspector();
        var runner = GitListing(static () => string.Empty).Holding(Git, "ls-files", live.FirstAsked);

        var plan = await CreateRow(row, runner, live).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.All(plan.TargetedPaths, path => Assert.True(LongPath.Contains(project.Folder, path)));
        Assert.NotEmpty(plan.TargetedPaths);
    }

    /// <summary>
    /// A folder git declines and a program is using is reported once, for git's reason, as when git was asked
    /// first. The one beside it that only a program is using is held back by the veto.
    /// </summary>
    [Theory]
    [MemberData(nameof(Rows))]
    public async Task ReportsAFolderBothChecksHoldBackForGitsReasonAlone(string row)
    {
        var committed = CreateProject(row, "committed");
        var busy = CreateProject(row, "busy");
        var live = new FakeLiveTreeInspector(committed.Folder, busy.Folder);
        var runner = GitListing(() => committed.Tracked);

        var plan = await CreateRow(row, runner, live).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        Assert.Contains(plan.Notes, note => note.Message.Contains("tracked in git", StringComparison.Ordinal));
        var held = Assert.Single(plan.ProtectedPaths, path => path.Reason == LiveTreeVeto.ProtectedReason);
        Assert.Equal(busy.Folder, held.Path, ignoreCase: true);
        Assert.DoesNotContain(plan.Notes, note => note.Message.Contains("could not be confirmed", StringComparison.Ordinal));
    }

    /// <summary>
    /// §5.6. A file committed inside an <c>obj</c> between two previews changes the index, so the second
    /// declines the folder git cleared for the first, and the clean leaves it whole while its neighbour goes.
    /// </summary>
    [Fact]
    public async Task AFileCommittedBetweenTwoPreviewsKeepsItsFolderFromTheClean()
    {
        var project = CreateProject("obj", "app");
        var neighbour = CreateProject("obj", "neighbour");
        var tracked = string.Empty;
        var provider = CreateRow("obj", GitListing(() => tracked), FakeLiveTreeInspector.NothingLive);
        var ct = TestContext.Current.CancellationToken;

        Assert.Contains(project.Folder, (await provider.PlanAsync(ct: ct)).TargetedPaths);

        var kept = Path.Combine(project.Folder, "committed.props");
        File.WriteAllText(kept, "<Project />");
        File.AppendAllText(_index, "one more entry");
        tracked = project.Tracked;
        provider.InvalidateCaches();

        var plan = await provider.PlanAsync(ct: ct);
        Assert.Equal([neighbour.Folder], plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, path => path.Path.Equals(project.Folder, StringComparison.OrdinalIgnoreCase));

        Assert.True((await provider.ExecuteAsync(plan, ct: ct)).Succeeded);

        Assert.True(LongPath.FileExists(kept));
        Assert.False(LongPath.DirectoryExists(neighbour.Folder));
        Assert.True((await provider.VerifyAsync(plan, ct: ct)).Passed);
    }

    /// <summary>
    /// The first pass costs each row one listing and one question of which repository git reads. The next
    /// starts git no times, and every row still leaves alone what git tracks.
    /// </summary>
    [Fact]
    public async Task ASecondPassOverTheFourRowsStartsGitNoTimes()
    {
        var names = Rows.Select(row => row.Data).ToList();
        var committed = names.ToDictionary(row => row, row => CreateProject(row, "committed" + row));
        var runner = GitListing(() => string.Concat(committed.Values.Select(project => project.Tracked)));
        var check = new TrackedFileCheck(_environment, runner, new ToolAnswerMemory(_clock));
        var rows = names.Select(row => CreateRow(row, runner, FakeLiveTreeInspector.NothingLive, check)).ToList();

        for (var pass = 0; pass < 2; pass++)
        {
            rows.ForEach(row => row.InvalidateCaches());
            var plans = await Task.WhenAll(rows.Select(row => row.PlanAsync(ct: TestContext.Current.CancellationToken)));

            Assert.All(plans, plan => Assert.Empty(plan.TargetedPaths));
            Assert.Equal(8, runner.Invocations.Count);
        }
    }

    private FakeProcessRunner GitListing(Func<string> tracked) =>
        new FakeProcessRunner().Replying(Git, arguments =>
            new CommandOutcome(0, arguments.Contains("rev-parse", StringComparison.Ordinal) ? "true\n\n.git\n" : tracked(), string.Empty));

    /// <param name="Folder">The folder the row recognises.</param>
    /// <param name="Tracked">A file in what the row would remove, as git lists it.</param>
    private sealed record Project(string Folder, string Tracked);

    private Project CreateProject(string row, string name)
    {
        var place = Path.Combine(_repository, name);

        switch (row)
        {
            case "obj":
                return new(ProjectFixture.CreateProject(place, "Example"), $"{name}/obj/committed.props\0");
            case ".vs":
                return new(VisualStudioFolderFixture.Create(place).Vs, $"{name}/.vs/App/v17/.suo\0");
            case ".dart_tool":
                return new(BuildDirectoryFixture.CreateDartPackage(place), $"{name}/.dart_tool/package_config.json\0");
            default:
                NxCacheFixture.Write(Path.Combine(place, "nx.json"), "{}");
                NxCacheFixture.Write(Path.Combine(place, "package.json"), "{}");
                return new(NxCacheFixture.CreateCurrent(Path.Combine(place, ".nx"), "workspace-data").Folder, $"{name}/.nx/cache/terminalOutputs/1\0");
        }
    }

    private ICleanupProvider CreateRow(string row, FakeProcessRunner runner, ILiveTreeInspector live, TrackedFileCheck? tracked = null)
    {
        var scanner = new FakeDirectoryScanner();
        var discovery = new SourceDirectoryDiscovery(scanner, new FakeVolumeInventory());
        var inspector = FakeProcessInspector.NothingRunning;
        tracked ??= new TrackedFileCheck(_environment, runner, new ToolAnswerMemory(_clock));

        return row switch
        {
            "obj" => new DotNetObjProvider(_roots, discovery, live, _environment, runner, inspector, scanner, tracked: tracked),
            ".vs" => new VisualStudioSolutionCacheProvider(_roots, discovery, live, _environment, runner, inspector, scanner, tracked: tracked),
            ".dart_tool" => new DartToolProvider(_roots, discovery, live, _environment, runner, inspector, scanner, tracked: tracked),
            _ => new NxWorkspaceCacheProvider(_roots, discovery, live, _environment, runner, inspector, scanner, tracked: tracked),
        };
    }
}
