using Deguffer.Core.Execution;
using Deguffer.Core.Exploring.Acting;
using Deguffer.Core.Exploring.Knowledge;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Core.VirtualDisks;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The WSL and Docker virtual disks, found from the tools' own records, measured from outside, and
/// reported with the vendor's route and no step (§5.4, and <c>unreached-locations.md</c> §11).
///
/// <para>Every test reads WSL's registration and Docker Desktop's settings through
/// <see cref="FakeUserEnvironment"/>, and every disk is a file in the test's own folder. Docker is a
/// <see cref="FakeProcessRunner"/> that throws for any program it was not told about, so a test that
/// set up no reply also proves that nothing was run.</para>
/// </summary>
public sealed class VirtualDiskProviderTests : IDisposable
{
    private const string Ubuntu = "{0b6f3c42-1d5e-4f39-9a6c-2f1e0d7b8a11}";
    private const string Debian = "{5c2e9d10-7a4b-4c61-8e3f-6d9a1b2c3e44}";
    private const string DockerData = "{9e8d7c6b-5a49-4382-9171-605f4e3d2c1b}";

    private const int Wsl2 = 0xF;
    private const int Wsl1 = 0x7;
    private const int Installed = 1;

    private const string DockerUsage =
        """
        {"Active":"1","Reclaimable":"1.2GB (60%)","Size":"2GB","TotalCount":"4","Type":"Images"}
        {"Active":"0","Reclaimable":"300MB (100%)","Size":"300MB","TotalCount":"2","Type":"Containers"}
        {"Active":"1","Reclaimable":"500MB (50%)","Size":"1GB","TotalCount":"3","Type":"Local Volumes"}
        {"Active":"0","Reclaimable":"250MB","Size":"250MB","TotalCount":"9","Type":"Build Cache"}
        """;

    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly FakeSystemDirectories _system;

    public VirtualDiskProviderTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path);
        _system = new FakeSystemDirectories(_temp.Path);
    }

    public void Dispose() => _temp.Dispose();

    private VirtualDiskProvider Provider(FakeProcessRunner? runner = null, FakeProcessInspector? inspector = null) =>
        new(_system, _environment, runner ?? new FakeProcessRunner(), inspector ?? FakeProcessInspector.NothingRunning);

    /// <summary>A WSL registration, as WSL writes it, naming <paramref name="basePath"/>.</summary>
    private void Register(
        string key, string name, string basePath, int flags = Wsl2, int state = Installed, string? diskName = null)
    {
        var path = $@"{WslRegistrations.LxssKey}\{key}";

        _environment
            .WithRegistryValue(path, "DistributionName", name)
            .WithRegistryValue(path, "BasePath", basePath)
            .WithRegistryNumber(path, "Flags", flags)
            .WithRegistryNumber(path, "State", state);

        if (diskName is not null)
        {
            _environment.WithRegistryValue(path, "VhdFileName", diskName);
        }
    }

    /// <summary>
    /// WSL registers a distribution in the hive of the account that installed it. Elevated as another
    /// account, both the signed-in user's distributions and the running account's are virtual machines'
    /// storage, so a disk registered in either hive is read, and a disk listed only in the signed-in
    /// user's is refused though the running account's hive lists none.
    /// </summary>
    [Fact]
    public void ADiskEitherAccountRegisteredIsRead()
    {
        var mine = Folder("wsl", "Ubuntu");
        var myDisk = Disk(mine);
        Register(Ubuntu, "Ubuntu", mine);

        var theirs = Folder("wsl", "Debian");
        var theirDisk = Disk(theirs);
        var key = $@"{WslRegistrations.LxssKey}\{Debian}";
        var running = new FakeUserHive()
            .WithValue(key, "DistributionName", "Debian")
            .WithValue(key, "BasePath", theirs)
            .WithNumber(key, "Flags", Wsl2)
            .WithNumber(key, "State", Installed);

        _environment.ElevatedAsAnotherAccount(running);

        Assert.Equal([myDisk, theirDisk], WslRegistrations.Read(_environment).Select(disk => disk.Path));

        _environment.ElevatedAsAnotherAccount(new FakeUserHive());

        Assert.Equal([myDisk], WslRegistrations.Read(_environment).Select(disk => disk.Path));
    }

    private string Folder(params string[] parts)
    {
        var folder = Path.Combine([_temp.Path, .. parts]);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static string Disk(string folder, string name = WslRegistrations.DefaultDiskName, int bytes = 4096)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    private void DockerSettings(string json)
    {
        var folder = Path.Combine(_environment.RoamingAppData, "Docker");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "settings-store.json"), json);
    }

    private static string Text(CleanupPlan plan) => string.Join("\n", plan.Notes.Select(note => note.Message));

    [Fact]
    public async Task ARegisteredDistributionsDiskIsFoundFromItsBasePathAndAnUnregisteredOneBesideItIsNot()
    {
        var folder = Folder("wsl", "Ubuntu");
        var disk = Disk(folder);
        var stray = Disk(folder, "copy-of-ext4.vhdx");
        Register(Ubuntu, "Ubuntu", folder);

        var provider = Provider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));
        Assert.Contains(disk, Text(plan), StringComparison.Ordinal);
        Assert.DoesNotContain(stray, Text(plan), StringComparison.Ordinal);
        Assert.Contains("The WSL distribution 'Ubuntu'", Text(plan), StringComparison.Ordinal);
    }

    /// <summary>
    /// The row offers nothing and says so, rather than "Already clear", which would be hidden by default
    /// and would claim the opposite of what the report is for.
    /// </summary>
    [Fact]
    public async Task ThePlanOnlyReportsAndTheRowSaysSo()
    {
        Register(Ubuntu, "Ubuntu", Folder("wsl", "Ubuntu"));
        Disk(Path.Combine(_temp.Path, "wsl", "Ubuntu"));

        var provider = Provider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.Empty(plan.TargetedPaths);
        Assert.True(plan.ReportsOnly);
        Assert.Equal(FindingStatus.ReportOnly, new Finding(provider, true, plan).ToStatus(isElevated: false));
        Assert.Contains(plan.Notes, note => note.Message == VirtualDiskRoutes.InsideIsNotOnTheDrive
            || note.Message.EndsWith(VirtualDiskRoutes.InsideIsNotOnTheDrive, StringComparison.Ordinal));
        Assert.Contains(plan.Notes, note => note.Message == VirtualDiskRoutes.ReportOnly);
    }

    /// <summary>
    /// The row names no cleaned place, which holds only while its report deletes no file and sends no
    /// command anywhere a file could be.
    /// </summary>
    [Fact]
    public async Task ThePlanCleansNoPathSoItNamesNoCleanedPlace()
    {
        Register(Ubuntu, "Ubuntu", Folder("wsl", "Ubuntu"));
        Disk(Path.Combine(_temp.Path, "wsl", "Ubuntu"));

        var plan = await Provider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.NotEmpty(plan.Notes);
        Assert.Empty(CleanedPlaceCoverage.Cleaned(plan));
    }

    [Fact]
    public async Task AMissingDiskIsReportedAsMissingRatherThanAsZero()
    {
        var folder = Folder("wsl", "Ubuntu");
        Register(Ubuntu, "Ubuntu", folder);

        var provider = Provider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        var missing = Assert.Single(plan.Notes, note => note.Severity == PlanNoteSeverity.Warning);

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));
        Assert.Contains("missing", missing.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(folder, WslRegistrations.DefaultDiskName), missing.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("0 B", Text(plan), StringComparison.Ordinal);
        Assert.DoesNotContain("on this drive. ", Text(plan), StringComparison.Ordinal);
    }

    /// <summary>A disk Windows will not describe is not a disk that is missing.</summary>
    [Fact]
    public async Task ADiskWindowsWillNotDescribeIsNotReportedAsMissing()
    {
        var folder = Folder("wsl", "Ubuntu");
        var disk = Disk(folder);
        Register(Ubuntu, "Ubuntu", folder);

        using var denied = DeniedDirectory.WithUnreadableFile(disk);

        var plan = await Provider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains("would not let Deguffer read", Text(plan), StringComparison.Ordinal);
        Assert.DoesNotContain("missing", Text(plan), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWsl1DistributionHasNoDiskToReport()
    {
        var folder = Folder("wsl", "Legacy");
        Disk(folder);
        Register(Ubuntu, "Legacy", folder, flags: Wsl1);

        Assert.False(await Provider().IsPresentAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>A distribution WSL is still installing or already removing has no settled disk.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(4)]
    public void ADistributionThatIsNotSettledIsLeftOut(int state)
    {
        Register(Ubuntu, "Ubuntu", Folder("wsl", "Ubuntu"), state: state);

        Assert.Empty(VirtualDiskInventory.Read(_environment, _system).Disks);
    }

    [Fact]
    public void OnlyARegistrationNamedByAnIdentifierIsADistribution()
    {
        Register("AppxInstallerCache", "Ubuntu", Folder("wsl", "Ubuntu"));

        Assert.Empty(VirtualDiskInventory.Read(_environment, _system).Disks);
    }

    /// <summary>
    /// WSL has been seen to write the device prefix into <c>BasePath</c>. The disk's path loses it, so
    /// it is the path Explore draws and the note names.
    /// </summary>
    [Fact]
    public void ABasePathWithTheDevicePrefixNamesThePlainPath()
    {
        var folder = Folder("wsl", "Ubuntu");
        Register(Ubuntu, "Ubuntu", @"\\?\" + folder);

        var disk = Assert.Single(VirtualDiskInventory.Read(_environment, _system).Disks);

        Assert.Equal(Path.Combine(folder, WslRegistrations.DefaultDiskName), disk.Path);
    }

    [Fact]
    public void TheDiskFileWslNamesIsReadAndANameThatIsAPathIsRefused()
    {
        var imported = Folder("wsl", "Imported");
        Register(Ubuntu, "Imported", imported, diskName: "imported.vhd");
        Register(Debian, "Escaping", Folder("wsl", "Escaping"), diskName: @"..\..\elsewhere.vhdx");

        var disk = Assert.Single(VirtualDiskInventory.Read(_environment, _system).Disks);

        Assert.Equal(Path.Combine(imported, "imported.vhd"), disk.Path);
    }

    [Fact]
    public void DockerDesktopsDataDiskIsWhereItsSettingsPutIt()
    {
        var moved = Folder("D", "DockerWSL");
        DockerSettings($$"""{"wslEngineEnabled": true, "CustomWslDistroDir": {{System.Text.Json.JsonSerializer.Serialize(moved)}}}""");

        var disk = Assert.Single(VirtualDiskInventory.Read(_environment, _system).Disks);

        Assert.Equal(Path.Combine(moved, "disk", "docker_data.vhdx"), disk.Path);
        Assert.Equal(DockerDesktopData.Instance, disk.Owner);
    }

    [Fact]
    public void DockerDesktopsDataDiskIsInItsDocumentedPlaceWhenTheSettingsDoNotMoveIt()
    {
        DockerSettings("""{"autoPauseTimeoutSeconds": 300}""");

        var disk = Assert.Single(VirtualDiskInventory.Read(_environment, _system).Disks);

        Assert.Equal(Path.Combine(_environment.LocalAppData, "Docker", "wsl", "disk", "docker_data.vhdx"), disk.Path);
    }

    [Fact]
    public void TheHyperVBackendsDiskIsReadFromItsOwnSetting()
    {
        DockerSettings("""{"WslEngineEnabled": false}""");
        Assert.Equal(
            Path.Combine(_system.ProgramData, "DockerDesktop", "vm-data", "DockerDesktop.vhdx"),
            Assert.Single(VirtualDiskInventory.Read(_environment, _system).Disks).Path);

        var moved = Folder("D", "HyperV");
        DockerSettings($$"""{"wslEngineEnabled": false, "dataFolder": {{System.Text.Json.JsonSerializer.Serialize(moved)}}}""");
        Assert.Equal(
            Path.Combine(moved, "DockerDesktop.vhdx"),
            Assert.Single(VirtualDiskInventory.Read(_environment, _system).Disks).Path);
    }

    /// <summary>
    /// An installation from before 4.30 keeps its docker-desktop-data distribution, and its settings
    /// name a newer disk that was never made. That one is not reported as missing.
    /// </summary>
    [Fact]
    public void AnOlderDockerInstallationsDiskIsTheRegisteredOne()
    {
        var older = Folder("Docker", "wsl", "data");
        Disk(older);
        Register(DockerData, "docker-desktop-data", older);
        DockerSettings("{}");

        var disk = Assert.Single(VirtualDiskInventory.Read(_environment, _system).Disks);

        Assert.Equal(Path.Combine(older, WslRegistrations.DefaultDiskName), disk.Path);
        Assert.Equal(DockerDesktopData.Instance, disk.Owner);
    }

    [Fact]
    public async Task UnreadableDockerSettingsAreSaidRatherThanTakenForNoDocker()
    {
        DockerSettings("{ this is not json");

        var provider = Provider();

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));
        Assert.Contains("Docker Desktop's settings", Text(await provider.PlanAsync(ct: TestContext.Current.CancellationToken)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADockerEngineThatIsNotRunningGivesTheHostFigureOnlyAndSaysWhy()
    {
        DockerSettings("{}");
        Disk(Folder("profile", "AppData", "Local", "Docker", "wsl", "disk"), "docker_data.vhdx", bytes: 8192);
        _environment.WithExecutable("docker");
        var runner = new FakeProcessRunner();

        var plan = await Provider(runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains($"{FreeSpace.Format(8192)} on the drive", Text(plan), StringComparison.Ordinal);
        Assert.Contains("Docker Desktop is not running", Text(plan), StringComparison.Ordinal);
        Assert.DoesNotContain("could be pruned (", Text(plan), StringComparison.Ordinal);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task ARunningEngineGivesDockersOwnFigureBesideTheHostOne()
    {
        DockerSettings("{}");
        Disk(Folder("profile", "AppData", "Local", "Docker", "wsl", "disk"), "docker_data.vhdx");
        _environment.WithExecutable("docker");
        var docker = _environment.FindExecutable("docker")!;
        var runner = new FakeProcessRunner().Responding(docker, "system df", DockerUsage);

        var plan = await Provider(runner, new FakeProcessInspector(DockerInsideFigure.EngineProcess)).PlanAsync(ct: TestContext.Current.CancellationToken);
        var inside = Assert.Single(plan.Notes, note => note.Message.StartsWith("Inside Docker's data disk", StringComparison.Ordinal));

        Assert.Contains($"{FreeSpace.Format(3_550_000_000)} in use", inside.Message, StringComparison.Ordinal);
        Assert.Contains($"{FreeSpace.Format(2_250_000_000)} could be pruned", inside.Message, StringComparison.Ordinal);
        Assert.Contains("Unused volumes hold data", inside.Message, StringComparison.Ordinal);
        Assert.Contains($"{FreeSpace.Format(4096)} on the drive", Text(plan), StringComparison.Ordinal);
    }

    /// <summary>#450: Docker is asked for its own figure as the pass begins, and the plan reports that answer.</summary>
    [Fact]
    public async Task AsksDockerForItsOwnFigureAsThePassBegins()
    {
        DockerSettings("{}");
        Disk(Folder("profile", "AppData", "Local", "Docker", "wsl", "disk"), "docker_data.vhdx");
        _environment.WithExecutable("docker");
        var runner = new FakeProcessRunner().Responding(_environment.FindExecutable("docker")!, "system df", DockerUsage);
        var provider = Provider(runner, new FakeProcessInspector(DockerInsideFigure.EngineProcess));

        var plan = await EarlyStartProof.StartsBeforeItPlansAsync(provider, runner, "system df");

        Assert.Single(plan.Notes, note => note.Message.StartsWith("Inside Docker's data disk", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AsksDockerNothingAsThePassBeginsWhenDockerDesktopIsNotRunning()
    {
        DockerSettings("{}");
        Disk(Folder("profile", "AppData", "Local", "Docker", "wsl", "disk"), "docker_data.vhdx");
        _environment.WithExecutable("docker");
        var runner = new FakeProcessRunner();

        await EarlyStartProof.StartsNothingAsync(Provider(runner), runner);
    }

    /// <summary>The refused case: a data disk Docker Desktop's settings name but that is not there is not asked about.</summary>
    [Fact]
    public async Task AsksDockerNothingAsThePassBeginsWhereItsDataDiskIsMissing()
    {
        DockerSettings("{}");
        _environment.WithExecutable("docker");
        var runner = new FakeProcessRunner();

        await EarlyStartProof.StartsNothingAsync(Provider(runner, new FakeProcessInspector(DockerInsideFigure.EngineProcess)), runner);
    }

    /// <summary>
    /// The one command this provider may run, and the only one it runs, across presence, planning, the
    /// declarations Explore reads, a run and its verification: Docker's own read of its disk usage, sent
    /// to Docker Desktop's context. Nothing that prunes, compacts, shuts down or changes a disk.
    /// </summary>
    [Fact]
    public async Task NoCommandThatChangesStateIsEverRun()
    {
        var folder = Folder("wsl", "Ubuntu");
        Disk(folder);
        Register(Ubuntu, "Ubuntu", folder);
        DockerSettings("{}");
        Disk(Folder("profile", "AppData", "Local", "Docker", "wsl", "disk"), "docker_data.vhdx");
        _environment.WithExecutable("docker").WithExecutable("wsl");
        var docker = _environment.FindExecutable("docker")!;
        var runner = new FakeProcessRunner().Responding(docker, "system df", DockerUsage);

        var provider = Provider(runner, new FakeProcessInspector(DockerInsideFigure.EngineProcess));
        await provider.IsPresentAsync(TestContext.Current.CancellationToken);
        await provider.DiscoverToolRootsAsync(TestContext.Current.CancellationToken);
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);
        await provider.VerifyAsync(plan, ct: TestContext.Current.CancellationToken);

        var call = Assert.Single(runner.Invocations);
        Assert.Equal(docker, call.FileName);
        Assert.Equal("--context desktop-linux system df --format \"{{json .}}\"", call.Arguments);
    }

    [Fact]
    public async Task ASparseDiskIsReportedAsSparseWithItsOwnRoute()
    {
        var folder = Folder("wsl", "Ubuntu");
        var disk = Path.Combine(folder, WslRegistrations.DefaultDiskName);
        SparseFile.Create(disk, 1_000_000_000);
        Register(Ubuntu, "Ubuntu", folder);

        var size = VirtualDiskFile.Measure(disk);
        var plan = await Provider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(size.IsSparse);
        Assert.Equal(1_000_000_000, size.Length);
        Assert.True(size.Taken < 1_000_000, $"A sparse file with nothing written took {size.Taken} bytes.");
        Assert.Contains("It is sparse", Text(plan), StringComparison.Ordinal);
        Assert.Contains("fstrim", Text(plan), StringComparison.Ordinal);
        Assert.DoesNotContain("--compact", Text(plan), StringComparison.Ordinal);
        Assert.DoesNotContain("Optimize-VHD", Text(plan), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnOrdinaryDiskIsGivenWslsOwnCompactionInOrder()
    {
        var folder = Folder("wsl", "Ubuntu");
        Disk(folder);
        Register(Ubuntu, "Ubuntu", folder);

        var text = Text(await Provider().PlanAsync(ct: TestContext.Current.CancellationToken));

        Assert.False(VirtualDiskFile.Measure(Path.Combine(folder, WslRegistrations.DefaultDiskName)).IsSparse);
        Assert.Contains("wsl --manage Ubuntu --compact", text, StringComparison.Ordinal);
        Assert.True(
            text.IndexOf("delete what is no longer needed", StringComparison.Ordinal)
                < text.IndexOf("--compact", StringComparison.Ordinal),
            "The route names pruning inside before compacting the disk.");
    }

    /// <summary>
    /// Explore refuses the disk, and nothing else in its folder: a distribution can be imported to the
    /// top of a drive, and what else is there is the user's. The refusal comes from the row's
    /// registration alone, which is the only thing a report has to declare.
    /// </summary>
    [Fact]
    public async Task ExploreRefusesTheDiskAndLeavesWhatIsBesideIt()
    {
        // Inside the profile, which Explore otherwise lets its own user act in.
        var folder = Path.Combine(_environment.UserProfile, "wsl", "Ubuntu");
        Directory.CreateDirectory(folder);
        var disk = Disk(folder);
        var notes = Path.Combine(folder, "notes.txt");
        File.WriteAllText(notes, "mine");
        Register(Ubuntu, "Ubuntu", folder);

        var provider = Provider();
        var policy = await ExploreActionPolicy.ForAsync(_system, _environment, new FakeVolumeInventory(), [provider], TestContext.Current.CancellationToken);

        Assert.Empty(await provider.DiscoverToolRootsAsync(TestContext.Current.CancellationToken));

        var refused = policy.MayRemove(disk);
        Assert.False(refused.IsAllowed);
        Assert.Contains("WSL distribution 'Ubuntu'", refused.Reason, StringComparison.Ordinal);
        Assert.True(policy.MayRemove(notes).IsAllowed);
        Assert.False(policy.MayRemove(folder).IsAllowed);
    }

    /// <summary>
    /// Each container tool's distributions are its own, named and routed by that tool, and a
    /// distribution no tool claims is the user's. Podman prefixes a machine's name only where it does not
    /// already begin with "podman", so its default machine is podman-machine-default.
    /// </summary>
    [Theory]
    [InlineData("Ubuntu", typeof(WslDistributionOwner), "the WSL distribution 'Ubuntu'")]
    [InlineData("docker-desktop-data", typeof(DockerDesktopData), "Docker Desktop's data")]
    [InlineData("docker-desktop", typeof(DockerDesktopSystem), "Docker Desktop's own Linux distribution")]
    [InlineData("podman-machine-default", typeof(PodmanMachine), "the Podman machine 'podman-machine-default'")]
    [InlineData("podman-dev", typeof(PodmanMachine), "the Podman machine 'podman-dev'")]
    [InlineData("podman-net-usermode", typeof(PodmanNetworking), "Podman's user-mode networking distribution")]
    [InlineData("rancher-desktop-data", typeof(RancherDesktopData), "Rancher Desktop's data")]
    [InlineData("rancher-desktop", typeof(RancherDesktopSystem), "Rancher Desktop's own Linux distribution")]
    [InlineData("my-podman", typeof(WslDistributionOwner), "the WSL distribution 'my-podman'")]
    [InlineData("rancher-desktop-old", typeof(WslDistributionOwner), "the WSL distribution 'rancher-desktop-old'")]
    public void EachDistributionIsTheToolsThatRegisteredIt(string name, Type owner, string whose)
    {
        var folder = Folder("wsl", name);
        Register(Ubuntu, name, folder);

        var disk = Assert.Single(WslRegistrations.Read(_environment));

        Assert.IsType(owner, disk.Owner);
        Assert.Equal(whose, disk.Whose);
    }

    /// <summary>
    /// Each tool's route is its own: Podman's prune before WSL's compaction, and Rancher Desktop's data
    /// pruned with the engine's own commands, while a distribution the tool makes itself has nothing to
    /// prune.
    /// </summary>
    [Fact]
    public async Task EachContainerToolsDistributionIsGivenItsOwnRoute()
    {
        var podman = Folder("podman", "wsldist", "podman-machine-default");
        Disk(podman);
        Register(Ubuntu, "podman-machine-default", podman);

        var rancher = Folder("rancher-desktop", "distro-data");
        Disk(rancher);
        Register(Debian, "rancher-desktop-data", rancher);

        var engine = Folder("rancher-desktop", "distro");
        Disk(engine);
        Register(DockerData, "rancher-desktop", engine);

        var text = Text(await Provider().PlanAsync(ct: TestContext.Current.CancellationToken));

        Assert.Contains("'podman system prune'", text, StringComparison.Ordinal);
        Assert.True(
            text.IndexOf("'podman system prune'", StringComparison.Ordinal)
                < text.IndexOf("wsl --manage podman-machine-default --compact", StringComparison.Ordinal),
            "Podman's route prunes inside the machine before WSL compacts its disk.");
        Assert.Contains("'docker image prune --all'", text, StringComparison.Ordinal);
        Assert.Contains("rdctl reset --factory", text, StringComparison.Ordinal);
        Assert.Contains(
            "Rancher Desktop's own Linux distribution: " + Path.Combine(engine, WslRegistrations.DefaultDiskName),
            text,
            StringComparison.Ordinal);
        Assert.Contains("Rancher Desktop makes this distribution itself", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// The route names what Optimize-VHD needs, which the Hyper-V module refuses an unelevated user
    /// outside Hyper-V Administrators without, and claims nothing about a sparse file that no Microsoft
    /// page states.
    /// </summary>
    [Fact]
    public async Task TheCompactionRouteSaysWhatOptimizeVhdNeedsAndNothingUnsourced()
    {
        var folder = Folder("wsl", "Ubuntu");
        Disk(folder);
        Register(Ubuntu, "Ubuntu", folder);

        var text = Text(await Provider().PlanAsync(ct: TestContext.Current.CancellationToken));

        Assert.Contains("Optimize-VHD", text, StringComparison.Ordinal);
        Assert.Contains("elevated PowerShell or membership of the Hyper-V Administrators group", text, StringComparison.Ordinal);
        Assert.DoesNotContain("refuses a sparse", text, StringComparison.Ordinal);
    }

    /// <summary>Hovering a disk in Explore names its owner and its route, from the same text as the report.</summary>
    [Fact]
    public void ExploreSaysWhoseDiskItIsAndHowItIsMadeSmaller()
    {
        var folder = Folder("wsl", "Ubuntu");
        var disk = Disk(folder);
        Register(Ubuntu, "Ubuntu", folder);

        var item = ItemGuide.For(_system, _environment, new FakeVolumeInventory()).Describe(disk);

        Assert.NotNull(item);
        Assert.Contains("WSL distribution 'Ubuntu'", item.Summary, StringComparison.Ordinal);
        Assert.Contains("wsl --manage Ubuntu --compact", item.Removal, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', item.Removal);
    }

    /// <summary>
    /// The run-wide refusal (<c>unreached-locations.md</c> §11): another row whose location holds a
    /// registered disk does not remove it, and the run's §5.6 negative names the disk as having survived.
    /// Only that row is scanned, as a chosen scan does, so neither the refusal nor the proof may depend on
    /// the report's own row. The row's plan taken outside the planner shows the fixture would otherwise
    /// have taken the disk.
    /// </summary>
    [Fact]
    public async Task ARowWhoseLocationHoldsARegisteredDiskLeavesItAndTheRunProvesIt()
    {
        var (gradle, disk) = DiskInsideGradlesCaches();

        Assert.Contains((await gradle.PlanAsync(ct: TestContext.Current.CancellationToken)).TargetedPaths, path => LongPath.Contains(path, disk));

        var report = Provider();
        var planner = new CleanupPlanner([gradle, report], volumes: new FakeVolumeInventory());
        var cache = Assert.Single(await planner.PlanAsync([gradle], ct: TestContext.Current.CancellationToken));

        Assert.DoesNotContain(cache.Plan!.TargetedPaths, path => LongPath.Contains(path, disk));
        Assert.Contains(
            cache.Plan.ProtectedPaths,
            p => p.Path == disk && p.Withheld == Withholding.VirtualMachineStorage);

        var results = await planner.ExecuteAsync([cache], ct: TestContext.Current.CancellationToken);

        Assert.True(File.Exists(disk), "a row whose location held a registered disk deleted it");
        Assert.All(results, result => Assert.True(result.Verification!.Passed, result.Verification.Summary));
        Assert.All(
            results,
            result => Assert.Contains(
                result.Verification!.Checks,
                check => check.Subject == disk && check.Outcome == VerificationOutcome.Survived));
        Assert.Contains(results, result => result.ProviderId == report.Id);
    }

    /// <summary>
    /// Every clean proves each registered disk is standing, and a disk a step took anyway, through a rule
    /// broader than its plan said, fails the run's verification by name.
    /// </summary>
    [Fact]
    public async Task ADiskARunDeletesAnywayFailsTheRunNamingIt()
    {
        var (gradle, disk) = DiskInsideGradlesCaches();
        var planner = new CleanupPlanner([gradle, Provider()], volumes: new FakeVolumeInventory());

        var overReaching = new CleanupPlan
        {
            ProviderId = gradle.Id,
            ProviderName = gradle.Name,
            Tier = gradle.Tier,
            WhatHappensOnNextUse = gradle.WhatHappensOnNextUse,
            Steps = [new DeleteDirectoryStep(Path.GetDirectoryName(disk)!, "Over-reaching")],
        };

        var results = await planner.ExecuteAsync([new Finding(gradle, IsPresent: true, overReaching)], ct: TestContext.Current.CancellationToken);

        Assert.False(File.Exists(disk));
        var proof = Assert.Single(results, result => result.ProviderId == "virtual-disks");
        Assert.Equal(disk, Assert.Single(proof.Verification!.Failures).Subject);
    }

    private (GradleCacheProvider Gradle, string Disk) DiskInsideGradlesCaches()
    {
        var caches = Path.Combine(_environment.UserProfile, ".gradle", "caches");
        var imported = Path.Combine(caches, "imported");
        Directory.CreateDirectory(imported);
        var disk = Disk(imported);
        File.WriteAllBytes(Path.Combine(caches, "modules.bin"), new byte[4096]);
        Register(Ubuntu, "Ubuntu", imported);

        return (new GradleCacheProvider(_environment, new FakeProcessRunner(), FakeProcessInspector.NothingRunning), disk);
    }

    [Fact]
    public async Task NoRecordMeansNoRow()
    {
        Assert.False(await Provider().IsPresentAsync(TestContext.Current.CancellationToken));
        Assert.Empty(VirtualDiskInventory.Read(_environment, _system).Disks);
    }
}
