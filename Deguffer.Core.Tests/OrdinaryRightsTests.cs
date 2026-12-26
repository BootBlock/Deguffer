using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Deguffer.Core.Safety;
using Deguffer.Testing;
using Microsoft.Win32.SafeHandles;

namespace Deguffer.Core.Tests;

/// <summary>
/// Which rights a tool gets while Deguffer has administrator rights. These start real processes,
/// because the token is what Windows gives the child, and only the child can say what it received.
///
/// <para>The suite is not always an administrator, so the token handed over here is marked: it is made
/// as the real one is, and then lowered once more, to a level no other process in the suite has.</para>
/// </summary>
public sealed class OrdinaryRightsTests : IDisposable
{
    private const string MediumLevel = "S-1-16-8192";
    private const string MarkedLevel = "S-1-16-4096";

    private static readonly string System32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
    private static readonly string Cmd = Path.Combine(System32, "cmd.exe");
    private static readonly string WhoAmI = Path.Combine(System32, "whoami.exe");

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, null, true)]
    public void TheUsersProgramsHaveFewerRightsOnlyWhereDegufferAloneIsAnAdministrator(bool elevated, bool? desktopElevated, bool less)
    {
        var made = 0;
        var rights = new OrdinaryRights(elevated, () => desktopElevated, () =>
        {
            made++;
            return Marked();
        });

        Assert.Equal(less, rights.AreLess);
        Assert.Equal(less, rights.Token is not null);
        Assert.Equal(less ? 1 : 0, made);
    }

    /// <summary>The token is one an ordinary program has: not an administrator's, at the ordinary level.</summary>
    [Fact]
    public async Task AToolStartsWithoutAdministratorRightsAndItsOutputIsRead()
    {
        var outcome = await Runner(ReducedToken.OfThisProcess).RunAsync(
            WhoAmI, "/groups /fo csv", ToolRun.Query, TestContext.Current.CancellationToken);

        Assert.True(outcome.Succeeded, outcome.Message);
        Assert.Contains(MediumLevel, outcome.StandardOutput, StringComparison.Ordinal);

        // Listed for an administrator's account only, and then for denying alone.
        var administrators = outcome.StandardOutput.Split('\n').SingleOrDefault(line => line.Contains("S-1-5-32-544", StringComparison.Ordinal));
        Assert.True(administrators?.Contains("Enabled group", StringComparison.OrdinalIgnoreCase) is not true, administrators);
    }

    /// <summary>What such a tool makes belongs to the account, so the account's own programs can change it afterwards.</summary>
    [Fact]
    public async Task WhatTheToolMakesBelongsToTheAccount()
    {
        var file = Path.Combine(_temp.Path, "made.txt");

        var outcome = await Runner(ReducedToken.OfThisProcess).RunAsync(
            Cmd, $"/d /c echo made> \"{file}\"", ToolRun.Query, TestContext.Current.CancellationToken);

        Assert.True(outcome.Succeeded, outcome.Message);
        using var self = WindowsIdentity.GetCurrent();
        Assert.Equal(self.User, new FileInfo(file).GetAccessControl().GetOwner(typeof(SecurityIdentifier)));
    }

    [Fact]
    public async Task EveryToolThatDoesNotAskForMoreIsGivenTheReducedToken()
    {
        var outcome = await Runner(Marked).RunAsync(WhoAmI, "/groups", ToolRun.Query, TestContext.Current.CancellationToken);

        Assert.True(outcome.Succeeded, outcome.Message);
        Assert.Contains(MarkedLevel, outcome.StandardOutput, StringComparison.Ordinal);
    }

    /// <summary>A shim's interpreter is started with the token, and so is the tool beneath it.</summary>
    [Fact]
    public async Task TheToolBeneathAShimIsGivenItToo()
    {
        var shim = Path.Combine(_temp.Path, "tool.cmd");
        await File.WriteAllTextAsync(shim, $"@\"{WhoAmI}\" /groups", TestContext.Current.CancellationToken);

        var outcome = await Runner(Marked).RunAsync(shim, string.Empty, ToolRun.Query, TestContext.Current.CancellationToken);

        Assert.True(outcome.Succeeded, outcome.Message);
        Assert.Contains(MarkedLevel, outcome.StandardOutput, StringComparison.Ordinal);
    }

    /// <summary>
    /// What a run sets and unsets reaches the tool whichever rights and environment it starts with, because
    /// it can be what keeps a tool from doing more than was asked.
    /// </summary>
    [Theory]
    [InlineData(ToolRights.Ordinary)]
    [InlineData(ToolRights.Administrator)]
    public async Task TheVariablesARunSetsAndUnsetsHoldWithEitherRights(ToolRights rights)
    {
        var run = ToolRun.Query.With(rights).Setting("DEGUFFER_SET_TEST", "set").Without(new HashSet<string> { "ProgramData" });

        var outcome = await Runner(Marked).RunAsync(Cmd, "/d /c set", run, TestContext.Current.CancellationToken);

        Assert.True(outcome.Succeeded, outcome.Message);
        Assert.Contains("DEGUFFER_SET_TEST=set", outcome.StandardOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("ProgramData=", outcome.StandardOutput, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Never started with Deguffer's own rights instead.</summary>
    [Fact]
    public async Task ATokenWindowsWouldNotMakeIsAFailedRun()
    {
        var marker = Path.Combine(_temp.Path, "ran.txt");

        var outcome = await Runner(() => throw new Win32Exception(5)).RunAsync(
            Cmd, $"/d /c echo ran> \"{marker}\"", ToolRun.Query, TestContext.Current.CancellationToken);

        Assert.False(outcome.Succeeded);
        Assert.False(File.Exists(marker));
    }

    /// <summary>
    /// A Windows tool that keeps administrator rights runs in Windows' own folder, and reads nothing the
    /// user's programs may have set or put there.
    /// </summary>
    [Fact]
    public async Task AnAdministratorsToolKeepsTheRightsAndIsGivenNothingOfTheUsers()
    {
        const string planted = "DEGUFFER_ADMINISTRATOR_TEST";
        Environment.SetEnvironmentVariable(planted, "planted");

        try
        {
            var outcome = await Runner(Marked).RunAsync(
                Cmd,
                $"/d /c \"set & cd & {WhoAmI} /groups\"",
                ToolRun.Query.With(ToolRights.Administrator),
                TestContext.Current.CancellationToken);

            Assert.True(outcome.Succeeded, outcome.Message);

            var lines = outcome.StandardOutput.Split('\n', StringSplitOptions.TrimEntries);
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            Assert.DoesNotContain(MarkedLevel, outcome.StandardOutput, StringComparison.Ordinal);
            Assert.DoesNotContain(planted, outcome.StandardOutput, StringComparison.Ordinal);
            Assert.DoesNotContain(profile, outcome.StandardOutput, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(System32, lines, StringComparer.OrdinalIgnoreCase);
            Assert.Contains(lines, line => line.StartsWith("TEMP=", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Environment.SetEnvironmentVariable(planted, null);
        }
    }

    /// <summary>A program's own name proves nothing: the same file anywhere else is refused, and does not run.</summary>
    [Fact]
    public async Task AProgramOutsideWindowsOwnFolderIsNeverGivenAdministratorRights()
    {
        var copy = Path.Combine(_temp.Path, "cmd.exe");
        var marker = Path.Combine(_temp.Path, "ran.txt");
        File.Copy(Cmd, copy);

        var outcome = await Runner(Marked).RunAsync(
            copy, $"/d /c echo ran> \"{marker}\"", ToolRun.Query.With(ToolRights.Administrator), TestContext.Current.CancellationToken);

        Assert.False(outcome.Succeeded);
        Assert.Contains(copy, outcome.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(marker));
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\Dism.exe", true)]
    [InlineData(@"c:\windows\system32\reg.exe", true)]
    [InlineData(@"C:\Windows\System32\spool\tool.exe", false)]
    [InlineData(@"C:\Windows\System32\..\Temp\tool.exe", false)]
    [InlineData(@"C:\Windows\System32x\tool.exe", false)]
    public void OnlyAToolDirectlyInTheSystemFolderIsWindowsOwn(string program, bool holds) =>
        Assert.Equal(holds, new AdministratorSurroundings(FixedSystemDirectories.Standard).Holds(program));

    /// <summary>The folder only administrators can open, and what Windows gives its services where it has none.</summary>
    [Theory]
    [InlineData(true, "SystemTemp")]
    [InlineData(false, "Temp")]
    public void AnAdministratorsToolGetsTheTemporaryFolderWindowsKeepsToItself(bool has, string expected)
    {
        var windows = _temp.CreateDirectory("Windows");

        if (has)
        {
            _temp.CreateDirectory(Path.Combine("Windows", "SystemTemp"));
        }

        var variables = new AdministratorSurroundings(FixedSystemDirectories.Standard with { WindowsDirectory = windows }).Variables;

        Assert.Equal(Path.Combine(windows, expected), variables["TEMP"]);
        Assert.Equal(Path.Combine(windows, expected), variables["TMP"]);
    }

    private ProcessRunner Runner(Func<SafeAccessTokenHandle> reduce) => new(
        _temp.CreateDirectory("tools"), () => ToolJob.Lifetime, new OrdinaryRights(isElevated: true, () => false, reduce));

    /// <summary>The real token, lowered once more so that the child that got it can be told from one that did not.</summary>
    private static SafeAccessTokenHandle Marked()
    {
        var token = ReducedToken.OfThisProcess();
        var level = new SecurityIdentifier(MarkedLevel);
        var bytes = new byte[level.BinaryLength];
        level.GetBinaryForm(bytes, 0);

        // A TOKEN_MANDATORY_LABEL: a pointer to the identifier, then SE_GROUP_INTEGRITY.
        var size = 2 * nint.Size;
        var label = Marshal.AllocHGlobal(size + bytes.Length);

        try
        {
            Marshal.Copy(bytes, 0, label + size, bytes.Length);
            Marshal.WriteIntPtr(label, label + size);
            Marshal.WriteIntPtr(label, nint.Size, 0x20);

            Assert.True(TokenNative.SetTokenInformation(token, TokenNative.TokenIntegrityLevel, label, size + bytes.Length));
        }
        finally
        {
            Marshal.FreeHGlobal(label);
        }

        return token;
    }
}
