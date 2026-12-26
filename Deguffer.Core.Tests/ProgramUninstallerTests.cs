using Deguffer.Core.InstalledApps;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// Running an installed program's own uninstaller (§7.3): what is run for each kind of entry, what is
/// refused, and that the report states what the list says afterwards rather than claiming anything.
/// </summary>
public sealed class ProgramUninstallerTests : IDisposable
{
    private const string Msiexec = @"C:\Windows\System32\msiexec.exe";

    private const string Winget = @"C:\Users\testuser\AppData\Local\Microsoft\WindowsApps\winget.exe";

    private const string ProductKey = "{12345678-9ABC-DEF0-1234-56789ABCDEF0}";

    private readonly TempDirectory _temp = new();

    private readonly FakeUninstallRegistry _registry = new();

    private readonly FakeWindowsInstaller _installer = new();

    private readonly FakePathProbe _paths = new();

    /// <summary>A file the probe reports standing, named under the test's tree.</summary>
    private string StandingFile(string folder, string name)
    {
        var path = Path.Combine(_temp.Path, folder, name);
        _paths.File(path);
        return path;
    }

    private string StandingFolder(string folder)
    {
        var path = Path.Combine(_temp.Path, folder);
        _paths.Directory(path);
        return path;
    }

    /// <summary>One program a bare name finds, and no other.</summary>
    private static string? FindProgram(string name) => name == "winget" ? Winget : null;

    private static readonly UninstallMeans Means = new(Msiexec, StartsAsAnotherAccount: false, AsksForRights: true);

    private readonly FakeUninstallLauncher _launcher = new();

    public void Dispose() => _temp.Dispose();

    private InstalledAppsReader Reader => new(_registry, _installer, _paths, FixedSystemDirectories.Standard, new FakePackageDependencies(), new FakeVolumeInventory(), FindProgram);

    private ProgramUninstaller Uninstaller => new(Reader, _launcher, Means);

    private InstalledEntry Current(UninstallKey key) => Reader.ReadAgain(key)!;

    private (ActionVerdict Verdict, UninstallLaunch? Launch) Policy(UninstallKey key) =>
        UninstallPolicy.MayUninstall(Current(key), Means);

    private UninstallKey Installed(string name, string arguments = "/uninstall")
    {
        var uninstaller = StandingFile(name, "setup.exe");
        return _registry.With(UninstallScope.Machine64, name, ("DisplayName", name), ("UninstallString", $"\"{uninstaller}\" {arguments}"));
    }

    [Fact]
    public void AProgramRunsTheCommandItsEntryRecords()
    {
        var key = Installed("Tool");

        var (verdict, launch) = Policy(key);

        Assert.True(verdict.IsAllowed);
        Assert.Equal(new UninstallLaunch(Path.Combine(_temp.Path, "Tool", "setup.exe"), "/uninstall"), launch);
    }

    /// <summary>Removed by code, never by <c>/I</c>, which opens a maintenance dialog.</summary>
    [Fact]
    public void AWindowsInstallerProductIsRemovedByItsCode()
    {
        _installer.With(Guid.Parse(ProductKey), InstallerProductState.Installed);
        var key = _registry.With(UninstallScope.Machine64, ProductKey,
            ("DisplayName", "Tool"), ("WindowsInstaller", 1), ("UninstallString", $"MsiExec.exe /I{ProductKey}"));

        var (_, launch) = Policy(key);

        Assert.Equal(new UninstallLaunch(Msiexec, $"/x {ProductKey.ToLowerInvariant()}"), launch);
    }

    [Fact]
    public void ABareNameIsRunByTheFullPathItWasFoundAtAndTheQuestionShowsIt()
    {
        var key = _registry.With(UninstallScope.CurrentUser, "Tool", ("DisplayName", "Tool"), ("UninstallString", "winget uninstall --id Tool"));

        var (verdict, launch) = Policy(key);

        Assert.Equal(new UninstallLaunch(Winget, "uninstall --id Tool"), launch);
        Assert.Contains(Winget, verdict.Reason, StringComparison.Ordinal);
    }

    /// <summary>Never handed on as a bare name, which the shell looks for in the current folder first.</summary>
    [Fact]
    public void ABareNameThatIsNowhereWindowsKeepsProgramsIsRefused()
    {
        var key = _registry.With(UninstallScope.Machine64, "Tool", ("DisplayName", "Tool"), ("UninstallString", "remover.exe /x"));

        var (verdict, launch) = Policy(key);

        Assert.False(verdict.IsAllowed);
        Assert.Null(launch);
        Assert.Contains("remover.exe", verdict.Reason, StringComparison.Ordinal);
    }

    /// <summary>
    /// The uninstaller starts as the account signed in, which is not the one whose own entry was read.
    /// A machine-wide program is the same program for both.
    /// </summary>
    [Theory]
    [InlineData(UninstallScope.CurrentUser, false)]
    [InlineData(UninstallScope.Machine64, true)]
    [InlineData(UninstallScope.Machine32, true)]
    public void AnUninstallerThatStartsAsAnotherAccountIsRunOnlyForAMachineWideProgram(UninstallScope scope, bool allowed)
    {
        var key = _registry.With(scope, "Tool",
            ("DisplayName", "Tool"), ("UninstallString", $"\"{StandingFile("Tool", "setup.exe")}\""));

        Assert.True(Policy(key).Verdict.IsAllowed);
        Assert.Equal(allowed, UninstallPolicy.MayUninstall(Current(key), Means with { StartsAsAnotherAccount = true }).Verdict.IsAllowed);
    }

    [Fact]
    public void AStaleEntryIsNotUninstalledButRemoved()
    {
        var key = _registry.With(UninstallScope.CurrentUser, "Gone",
            ("DisplayName", "Gone"), ("UninstallString", $"\"{Path.Combine(_temp.Path, "Gone", "setup.exe")}\""));

        var (verdict, launch) = Policy(key);

        Assert.False(verdict.IsAllowed);
        Assert.Null(launch);
        Assert.Contains("Remove the entry instead", verdict.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEntryThatSetsNoRemoveIsRefused()
    {
        var uninstaller = StandingFile("Tool", "setup.exe");
        var key = _registry.With(UninstallScope.CurrentUser, "Tool", ("DisplayName", "Tool"), ("NoRemove", 1), ("UninstallString", $"\"{uninstaller}\""));

        Assert.False(Policy(key).Verdict.IsAllowed);
    }

    [Fact]
    public void AnotherAccountsProductIsRefused()
    {
        _installer.With(Guid.Parse(ProductKey), InstallerProductState.OtherAccount);
        var key = _registry.With(UninstallScope.Machine64, ProductKey, ("DisplayName", "Theirs"), ("WindowsInstaller", 1));

        Assert.False(Policy(key).Verdict.IsAllowed);
    }

    [Fact]
    public void AnEntryWithNoCommandIsRefused()
    {
        var key = _registry.With(UninstallScope.CurrentUser, "Tool", ("DisplayName", "Tool"), ("InstallLocation", StandingFolder("Tool")));

        Assert.False(Policy(key).Verdict.IsAllowed);
    }

    [Fact]
    public async Task AnEntryTheUninstallerRemovedIsReportedGone()
    {
        var key = Installed("Tool");
        var chosen = Current(key);
        var prepared = Uninstaller.Prepare(chosen).Prepared!;
        _launcher.WhileRunning = _ => _registry.Remove(key);

        var report = await Uninstaller.UninstallAsync(prepared, TestContext.Current.CancellationToken);

        Assert.Equal(AfterUninstall.EntryGone, report.After);
        Assert.Single(_launcher.Started);
    }

    [Fact]
    public async Task AnEntryLeftBehindWithItsProgramGoneIsReportedNowStale()
    {
        var key = Installed("Tool");
        var chosen = Current(key);
        var prepared = Uninstaller.Prepare(chosen).Prepared!;
        _launcher.WhileRunning = l => _paths.Remove(l.FileName);

        var report = await Uninstaller.UninstallAsync(prepared, TestContext.Current.CancellationToken);

        Assert.Equal(AfterUninstall.NowStale, report.After);
        Assert.Contains("can now be removed", report.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEntryStillInstalledSaysSoWithoutClaimingFailure()
    {
        var key = Installed("Tool");
        var chosen = Current(key);
        var prepared = Uninstaller.Prepare(chosen).Prepared!;

        var report = await Uninstaller.UninstallAsync(prepared, TestContext.Current.CancellationToken);

        Assert.Equal(AfterUninstall.StillInstalled, report.After);
        Assert.Contains("finish after they exit", report.Summary, StringComparison.Ordinal);
    }

    /// <summary>The command confirmed is the command that runs.</summary>
    [Fact]
    public async Task ACommandThatChangedAfterConfirmationIsNotRun()
    {
        var key = Installed("Tool");
        var chosen = Current(key);
        var prepared = Uninstaller.Prepare(chosen).Prepared!;
        Installed("Tool", "/other");

        var report = await Uninstaller.UninstallAsync(prepared, TestContext.Current.CancellationToken);

        Assert.Equal(AfterUninstall.NotRun, report.After);
        Assert.Empty(_launcher.Started);
    }

    /// <summary>A cancel that comes while the entry is read again keeps the uninstaller from starting.</summary>
    [Fact]
    public async Task ACancelBeforeTheLaunchStartsNothing()
    {
        var key = Installed("Tool");
        var prepared = Uninstaller.Prepare(Current(key)).Prepared!;
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        var report = await Uninstaller.UninstallAsync(prepared, cancel.Token);

        Assert.Equal(AfterUninstall.NotRun, report.After);
        Assert.Empty(_launcher.Started);
        Assert.Contains("cancelled before it started", report.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUninstallerThatDidNotStartReportsWhy()
    {
        var key = Installed("Tool");
        var chosen = Current(key);
        var prepared = Uninstaller.Prepare(chosen).Prepared!;
        _launcher.Outcome = new LaunchOutcome(false, "The administrator prompt was declined.");

        var report = await Uninstaller.UninstallAsync(prepared, TestContext.Current.CancellationToken);

        Assert.Equal(AfterUninstall.NotRun, report.After);
        Assert.Equal("The administrator prompt was declined.", report.Summary);
    }

    [Fact]
    public void TheConfirmationNamesTheCommand()
    {
        var key = Installed("Tool");
        var (_, launch) = Policy(key);

        var prompt = InstalledAppsPrompt.ForUninstall([new PreparedUninstall(Current(key), launch!)]);

        Assert.Equal([launch!.Display], prompt.Items);
        Assert.Equal("Uninstall 'Tool'?", prompt.Title);
    }

    [Fact]
    public void ARefusedUninstallerIsNotRun()
    {
        var entry = Current(Installed("Tool")) with
        {
            Command = new ProgramCommand("x", @"C:\x.exe", string.Empty, PathPresence.Refused),
            Standing = new StandingVerdict(EntryStanding.Unproven, "Because."),
        };

        Assert.False(UninstallPolicy.MayUninstall(entry, Means).Verdict.IsAllowed);
    }
}
