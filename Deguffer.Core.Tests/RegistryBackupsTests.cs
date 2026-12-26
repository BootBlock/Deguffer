using System.Text;
using Deguffer.Core.InstalledApps;
using Deguffer.Core.Safety;
using Deguffer.Testing;
using Microsoft.Win32;

namespace Deguffer.Core.Tests;

/// <summary>
/// The backups §7.3 takes with <c>reg.exe</c>. The round trip runs the real tool against a scratch
/// key under <c>HKEY_CURRENT_USER</c>, because the arguments are only right if Windows' own tool
/// accepts them; a fake would be asserting its own reply.
/// </summary>
public sealed class RegistryBackupsTests : IDisposable
{
    private static readonly string RegExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "reg.exe");

    private string AdministratorFolder => _temp.CreateDirectory("administrator");

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Folder => Path.Combine(_temp.Path, "backups");

    [Fact]
    public async Task AKeyExportedAndDeletedComesBackOnImport()
    {
        using var scratch = new ScratchKey();
        using (var entry = scratch.Key.CreateSubKey("Tool"))
        {
            entry.SetValue("DisplayName", "Tool \"Pro\" \\ Edition");
            entry.SetValue("EstimatedSize", 42, RegistryValueKind.DWord);
            entry.CreateSubKey("Child").Dispose();
        }

        var backups = new RegistryBackups(RealToolRunner.In(_temp.CreateDirectory("tools")), Folder, RegExe, AdministratorFolder, TimeProvider.System);
        var keyPath = $@"HKEY_CURRENT_USER\{scratch.Path}\Tool";

        var exported = await backups.ExportAsync(keyPath, "Tool", TestContext.Current.CancellationToken);
        Assert.True(exported.Succeeded, exported.Message);

        var file = Assert.Single(backups.List(TestContext.Current.CancellationToken));
        Assert.Equal(keyPath, file.KeyPath);
        Assert.Equal("Tool \"Pro\" \\ Edition", file.DisplayName);

        scratch.Key.DeleteSubKeyTree("Tool");
        var imported = await backups.ImportAsync(file, TestContext.Current.CancellationToken);
        Assert.True(imported.Succeeded, imported.Message);

        using var restored = scratch.Key.OpenSubKey("Tool");
        Assert.NotNull(restored);
        Assert.Equal(42, restored.GetValue("EstimatedSize"));
        Assert.Equal(["Child"], restored.GetSubKeyNames());
    }

    [Fact]
    public async Task AMissingKeyIsAFailedBackupWithNoFile()
    {
        var backups = new RegistryBackups(RealToolRunner.In(_temp.CreateDirectory("tools")), Folder, RegExe, AdministratorFolder, TimeProvider.System);

        var exported = await backups.ExportAsync(@"HKEY_CURRENT_USER\Software\Deguffer.Tests.Missing\Nothing", "Nothing", TestContext.Current.CancellationToken);

        Assert.False(exported.Succeeded);
        Assert.Empty(backups.List(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AKeyNameWithAQuotationMarkIsRefusedWithoutRunningAnything()
    {
        // reg.exe answers, so an export that ran anyway fails the assertion rather than the fake.
        var runner = new FakeProcessRunner().Responding(RegExe, "export", string.Empty);
        var backups = new RegistryBackups(runner, Folder, RegExe, AdministratorFolder, TimeProvider.System);

        var exported = await backups.ExportAsync(new UninstallKey(UninstallScope.CurrentUser, "Odd\"Name"), TestContext.Current.CancellationToken);

        Assert.False(exported.Succeeded);
        Assert.Empty(runner.Invocations);
    }

    /// <summary>
    /// The backup folder is writable by anything running as the user. A copy that could be
    /// rewritten between the check and the import would let an elevated restore write whatever
    /// that process put there.
    /// </summary>
    [Fact]
    public async Task TheCopyBeingImportedCannotBeRewrittenOrReplaced()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(
            Path.Combine(Folder, "tool.reg"),
            "Windows Registry Editor Version 5.00\r\n\r\n[HKEY_CURRENT_USER\\Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\Tool]\r\n\"DisplayName\"=\"Tool\"\r\n",
            Encoding.Unicode);
        var runner = new FakeProcessRunner();
        var backups = new RegistryBackups(runner, Folder, RegExe, AdministratorFolder, TimeProvider.System);
        var attempts = new List<string>();
        runner.Replying(RegExe, arguments =>
        {
            var copy = arguments.Split('"')[1];
            attempts.Add(Refused(() => File.WriteAllText(copy, "[HKEY_LOCAL_MACHINE\\SOFTWARE\\Other]")) ? "write refused" : "write allowed");
            attempts.Add(Refused(() => File.Delete(copy)) ? "delete refused" : "delete allowed");
            return null;
        });

        var imported = await backups.ImportAsync(Assert.Single(backups.List(TestContext.Current.CancellationToken)), TestContext.Current.CancellationToken);

        Assert.True(imported.Succeeded, imported.Message);
        Assert.Equal(["write refused", "delete refused"], attempts);
        Assert.Single(Directory.EnumerateFiles(Folder));
    }

    /// <summary>
    /// An import into the machine-wide key needs administrator rights, and nothing else here does. An
    /// export never has them, because it writes in a folder the user's programs may change.
    /// </summary>
    [Theory]
    [InlineData(UninstallScope.Machine64, ToolRights.Administrator)]
    [InlineData(UninstallScope.Machine32, ToolRights.Administrator)]
    [InlineData(UninstallScope.CurrentUser, ToolRights.Ordinary)]
    public async Task OnlyAnImportOfAMachineWideEntryHasAdministratorRights(UninstallScope scope, ToolRights import)
    {
        var key = new UninstallKey(scope, "Tool");
        var runner = new FakeProcessRunner();
        string? copy = null;
        runner.Replying(RegExe, arguments =>
        {
            copy = arguments.Split('"')[1];

            if (arguments.StartsWith("export", StringComparison.Ordinal))
            {
                File.WriteAllText(
                    arguments.Split('"')[3],
                    $"Windows Registry Editor Version 5.00\r\n\r\n[{key.PhysicalPath}]\r\n\"DisplayName\"=\"Tool\"\r\n",
                    Encoding.Unicode);
            }

            return null;
        });
        var backups = new RegistryBackups(runner, Folder, RegExe, AdministratorFolder, TimeProvider.System);

        await backups.ExportAsync(key, TestContext.Current.CancellationToken);
        await backups.ImportAsync(Assert.Single(backups.List(TestContext.Current.CancellationToken)), TestContext.Current.CancellationToken);

        Assert.Equal([ToolRights.Ordinary, import], runner.Invocations.Select(call => call.Run.Rights));

        // Read from where the user's programs cannot put another file, and gone again afterwards.
        Assert.Equal(import is ToolRights.Administrator ? AdministratorFolder : Folder, Path.GetDirectoryName(copy));
        Assert.False(File.Exists(copy));
    }

    private static bool Refused(Action change)
    {
        try
        {
            change();
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    [Fact]
    public async Task TwoBackupsInOneSecondGetTwoFiles()
    {
        var runner = new FakeProcessRunner();
        var backups = new RegistryBackups(runner, Folder, RegExe, AdministratorFolder, new ManualTimeProvider());
        runner.Replying(RegExe, arguments =>
        {
            File.WriteAllText(arguments.Split('"')[3], "x", Encoding.Unicode);
            return null;
        });

        var key = new UninstallKey(UninstallScope.CurrentUser, "Tool");
        var first = await backups.ExportAsync(key, TestContext.Current.CancellationToken);
        var second = await backups.ExportAsync(key, TestContext.Current.CancellationToken);

        Assert.NotEqual(first.Path, second.Path);
    }

    [Theory]
    [InlineData(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Tool", UninstallScope.Machine64)]
    [InlineData(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Tool", UninstallScope.Machine32)]
    [InlineData(@"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Tool", UninstallScope.CurrentUser)]
    public void ABackupNamesTheEntryItRestores(string keyPath, UninstallScope scope)
    {
        var file = new RegistryBackupFile("x.reg", keyPath, null, DateTimeOffset.UnixEpoch, IsConfined: true);

        Assert.Equal(new UninstallKey(scope, "Tool"), file.Key);
    }

    [Theory]
    [InlineData(@"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")]
    [InlineData(@"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Tool\Child")]
    [InlineData(@"HKEY_CURRENT_USER\Software\Other\Tool")]
    public void AFileThatNamesNoSingleEntryRestoresNone(string keyPath)
    {
        Assert.Null(new RegistryBackupFile("x.reg", keyPath, null, DateTimeOffset.UnixEpoch, IsConfined: true).Key);
    }
}
