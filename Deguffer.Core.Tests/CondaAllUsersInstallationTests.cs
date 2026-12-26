using System.Security.AccessControl;
using System.Security.Principal;
using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// A conda found in <c>C:\ProgramData</c>, where any account can create a folder, is started only where no
/// account but an administrator could have put it there or changed it.
/// </summary>
public sealed class CondaAllUsersInstallationTests : IDisposable
{
    private const string Kept = "O:BAD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)";

    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly FakeSystemDirectories _system;

    public CondaAllUsersInstallationTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path);
        _system = new FakeSystemDirectories(_temp.Path);
    }

    public void Dispose() => _temp.Dispose();

    /// <summary>A conda installed under <paramref name="root"/>, with a package cache that holds something.</summary>
    private static string Install(string root, string product)
    {
        var prefix = Path.Combine(root, product);
        var conda = Path.Combine(prefix, "Scripts", "conda.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(conda)!);
        File.WriteAllBytes(conda, []);
        Directory.CreateDirectory(Path.Combine(prefix, "pkgs"));
        File.WriteAllBytes(Path.Combine(prefix, "pkgs", "payload.bin"), new byte[4096]);
        return conda;
    }

    /// <summary>
    /// A conda in a folder with the access Windows gives a new one in <c>C:\ProgramData</c>, where every user may
    /// add files. Written out, because a test run as an administrator makes a folder nobody else may change.
    /// </summary>
    private string Plant(string product)
    {
        var conda = Install(_system.ProgramData, product);
        var folder = new DirectoryInfo(Path.Combine(_system.ProgramData, product));
        var security = folder.GetAccessControl(AccessControlSections.Access);
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories,
            InheritanceFlags.ContainerInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        folder.SetAccessControl(security);
        return conda;
    }

    /// <summary>conda's two answers, given by <paramref name="conda"/> alone.</summary>
    private static FakeProcessRunner Answering(string conda)
    {
        var prefix = Path.GetDirectoryName(Path.GetDirectoryName(conda))!;

        static string Quote(string path) => "\"" + path.Replace("\\", "\\\\", StringComparison.Ordinal) + "\"";

        return new FakeProcessRunner()
            .Responding(conda, "info --json", "{ \"root_prefix\": " + Quote(prefix) + ", \"pkgs_dirs\": [" + Quote(Path.Combine(prefix, "pkgs")) + "], \"envs_dirs\": [] }")
            .Responding(conda, "--dry-run", "{ \"success\": true, \"tarballs\": { \"total_size\": 1000 }, \"packages\": { \"total_size\": 9000 } }");
    }

    private CondaCacheProvider CreateProvider(FakeProcessRunner runner, MachineWideProgram? machineWide = null) =>
        new(_environment, runner, FakeProcessInspector.NothingRunning, systemDirectories: _system, machineWide: machineWide);

    /// <summary>
    /// The real check, over the access list a folder another account made would have.
    /// </summary>
    [Fact]
    public async Task ACondaAnOrdinaryAccountPutThereIsNeverStarted()
    {
        var planted = Plant("anaconda3");
        var runner = Answering(planted);
        var provider = CreateProvider(runner);

        await EarlyStartProof.StartsNothingAsync(provider, runner);
        Assert.Empty(await provider.DiscoverToolRootsAsync(TestContext.Current.CancellationToken));
        await provider.CleanedPlacesAsync(TestContext.Current.CancellationToken);
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(runner.Invocations);
        Assert.Empty(plan.Steps);
    }

    /// <summary>The row stays, names the program and says that it was not started, rather than "not installed".</summary>
    [Fact]
    public async Task TheRowSaysWhereCondaIsAndThatItWasNotStarted()
    {
        var planted = Plant("anaconda3");
        var provider = CreateProvider(Answering(planted));

        Assert.True(await provider.IsPresentAsync(TestContext.Current.CancellationToken));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.WasNotExamined);
        var note = Assert.Single(plan.Notes);
        Assert.Contains(planted, note.Message, StringComparison.Ordinal);
        Assert.Contains("did not start it", note.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACondaOnlyAdministratorsCanChangeIsStarted()
    {
        var conda = Install(_system.ProgramData, "anaconda3");
        var machineWide = new MachineWideProgram(static _ => new RawSecurityDescriptor(Kept));

        var plan = await CreateProvider(Answering(conda), machineWide).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(conda, Assert.Single(plan.Steps.OfType<RunCommandStep>()).FileName);
    }

    /// <summary>
    /// <c>conda.exe</c> only starts Python, so one file another account can change anywhere in the
    /// installation is enough to refuse it, a file left there before the folder was corrected included.
    /// </summary>
    [Theory]
    [InlineData("python.exe")]
    [InlineData(@"Scripts\conda-script.py")]
    [InlineData(@"DLLs\_ssl.pyd")]
    [InlineData(@"Library\bin\libcrypto.dll")]
    [InlineData(@"Lib\os.py")]
    [InlineData(@"Lib\site-packages")]
    [InlineData(@"Lib\site-packages\added.pth")]
    [InlineData(@"Lib\site-packages\conda\__init__.py")]
    [InlineData(@"Lib\site-packages\conda\base\context.pyd")]
    [InlineData(@"Library\ssl\openssl.cnf")]
    [InlineData(@"Lib\envs\activate.py")]
    public async Task ACondaThatLoadsWhatAnotherAccountCanChangeIsNotStarted(string loaded)
    {
        var conda = Install(_system.ProgramData, "anaconda3");
        var weak = Path.Combine(_system.ProgramData, "anaconda3", loaded);
        Directory.CreateDirectory(Path.HasExtension(weak) ? Path.GetDirectoryName(weak)! : weak);

        if (Path.HasExtension(weak))
        {
            File.WriteAllBytes(weak, []);
        }

        var asked = LongPath.Extended(weak);
        var runner = Answering(conda);
        var provider = CreateProvider(runner, new MachineWideProgram(path =>
            path.Equals(asked, StringComparison.OrdinalIgnoreCase) ? null : new RawSecurityDescriptor(Kept)));

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(runner.Invocations);
        Assert.Empty(plan.Steps);
    }

    /// <summary>The package cache and the environments may be open to every account, because conda runs nothing from them.</summary>
    [Fact]
    public async Task AnInstallationWhoseEnvironmentsAreOpenToOthersIsStarted()
    {
        var conda = Install(_system.ProgramData, "anaconda3");
        Directory.CreateDirectory(Path.Combine(_system.ProgramData, "anaconda3", "envs"));
        var machineWide = new MachineWideProgram(path =>
            path.EndsWith("envs", StringComparison.Ordinal) || path.EndsWith("pkgs", StringComparison.Ordinal)
                ? null
                : new RawSecurityDescriptor(Kept));

        var plan = await CreateProvider(Answering(conda), machineWide).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Single(plan.Steps);
    }

    /// <summary>An installation replaced after the preview is judged again before the clean, and not started.</summary>
    [Fact]
    public async Task ACondaThatChangedHandsAfterThePreviewIsNotCleanedWith()
    {
        var conda = Install(_system.ProgramData, "anaconda3");
        var kept = true;
        var runner = Answering(conda);
        var provider = CreateProvider(runner, new MachineWideProgram(_ => kept ? new RawSecurityDescriptor(Kept) : null));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        kept = false;
        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.False(Assert.Single(result.Steps).Succeeded);
        Assert.DoesNotContain(runner.Invocations, call => call.Arguments.EndsWith("--yes", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(_system.ProgramData, "anaconda3", "pkgs", "payload.bin")));
    }

    /// <summary>A folder another account made does not hide the installation administrators keep.</summary>
    [Fact]
    public async Task APlantedCondaDoesNotShadowTheRealInstallation()
    {
        var planted = Install(_system.ProgramData, "anaconda3");
        var conda = Install(_system.ProgramData, "miniforge3");
        var machineWide = new MachineWideProgram(path =>
            path.Contains("anaconda3", StringComparison.Ordinal) ? null : new RawSecurityDescriptor(Kept));
        var runner = Answering(conda);

        var plan = await CreateProvider(runner, machineWide).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(conda, Assert.Single(plan.Steps.OfType<RunCommandStep>()).FileName);
        Assert.DoesNotContain(runner.Invocations, call => call.FileName == planted);
    }

    /// <summary>The user's own installation is their own choice, so it is asked nothing about.</summary>
    [Fact]
    public async Task TheUsersOwnInstallationIsStartedWithoutTheCheck()
    {
        Install(_system.ProgramData, "anaconda3");
        var own = Install(_environment.LocalAppData, "miniforge3");
        var machineWide = new MachineWideProgram(static _ => throw new InvalidOperationException("No access list is read."));

        var plan = await CreateProvider(Answering(own), machineWide).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(own, Assert.Single(plan.Steps.OfType<RunCommandStep>()).FileName);
    }
}
