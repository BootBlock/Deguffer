using System.ComponentModel;
using System.Runtime.InteropServices;
using Deguffer.Core.InstalledApps;
using Deguffer.Core.Safety;
using Deguffer.Core.Starting;
using Deguffer.Testing;
using Microsoft.Win32.SafeHandles;

namespace Deguffer.Core.Tests;

/// <summary>
/// Where a program, a document or an uninstaller is opened from, and what is said of it. Nothing is
/// opened: the shell is Windows', and what it opens would appear on the desktop.
/// </summary>
public sealed class ShellStarterTests
{
    private const int FileNotFound = 2;
    private const int AccessDenied = 5;
    private const int Cancelled = 1223;

    private static readonly ShellStart Setup = new(@"C:\Tools\setup.exe", "/x", @"C:\Windows\System32", AfterStart.Watched);

    [Theory]
    [InlineData(false, false, "here")]
    [InlineData(true, false, "desktop")]
    [InlineData(true, true, "here")]
    public async Task AnAdministratorsDegufferOpensEverythingFromTheOrdinaryDesktop(bool elevated, bool desktopElevated, string from)
    {
        var asked = new List<(string From, ShellStart Start)>();
        var rights = new OrdinaryRights(elevated, () => desktopElevated, () => new SafeAccessTokenHandle());
        var starter = new ShellStarter(rights, Opening("here"), Opening("desktop"));

        await starter.RunAsync(Setup, TestContext.Current.CancellationToken);

        Assert.Equal([(from, Setup)], asked);

        Func<ShellStart, CancellationToken, Task<ShellStartOutcome>> Opening(string place) => (start, _) =>
        {
            asked.Add((place, start));
            return Task.FromResult<ShellStartOutcome>(new ShellStartOutcome.Opened());
        };
    }

    /// <summary>A file that has gone, which is the one thing the real shell can be asked for without opening anything.</summary>
    [Fact]
    public async Task ARefusalIsInWindowsOwnWordsAndNoOther()
    {
        var gone = new ShellStart(@"C:\Deguffer.Tests.gone.txt", string.Empty, @"C:\", AfterStart.LeftRunning);

        Assert.Equal(
            new ShellStartOutcome.Refused(new Win32Exception(FileNotFound).Message),
            await ShellExecution.RunAsync(gone, TestContext.Current.CancellationToken));
    }

    /// <summary>Refused rather than opened from here, which would hand over the administrator rights.</summary>
    [Fact]
    public async Task WithNoOrdinaryDesktopNothingIsOpened()
    {
        var relay = new DesktopRelay(@"C:\Nowhere\Deguffer.App.exe", @"C:\Windows", () => null);

        var refused = Assert.IsType<ShellStartOutcome.Refused>(await relay.RunAsync(Setup, TestContext.Current.CancellationToken));

        Assert.Equal(DesktopRelay.NoDesktop, refused.Reason);
    }

    /// <summary>Read back by Windows' own rules, because the second Deguffer's runtime splits its line by them.</summary>
    [Theory]
    [InlineData(@"C:\Program Files\Tool\unins000.exe", "", AfterStart.Watched)]
    [InlineData(@"C:\Tools\setup.exe", "/uninstall \"C:\\Program Files\\Tool\\\" --keep=\"a b\"", AfterStart.Watched)]
    [InlineData(@"C:\Tools\setup.exe", @"trailing\", AfterStart.LeftRunning)]
    [InlineData(@"C:\Tools\setup.exe", "\\\"\\\\\" %PATH% ^& \"\"", AfterStart.LeftRunning)]
    [InlineData(@"C:\", "", AfterStart.LeftRunning)]
    public void ARequestIsReadBackExactlyAsItWasMade(string file, string arguments, AfterStart after)
    {
        var start = new ShellStart(file, arguments, @"C:\", after);

        var read = Split($"\"Deguffer.App.exe\" {RelayRequest.CommandLineFor(start)}");

        Assert.Equal(start, RelayRequest.From([.. read.Skip(1)]));
    }

    [Fact]
    public void ARequestForPropertiesIsReadBackAsOne()
    {
        var start = new ShellStart(@"C:\Tools\setup.exe", "", @"C:\Windows", AfterStart.LeftRunning) { Verb = ShellVerb.Properties };

        Assert.Equal(start, RelayRequest.From([.. Split($"\"Deguffer.App.exe\" {RelayRequest.CommandLineFor(start)}").Skip(1)]));
    }

    [Theory]
    [InlineData]
    [InlineData("--explore")]
    [InlineData("--open", @"C:\Tools\setup.exe")]
    [InlineData("--open", @"C:\Tools\setup.exe", @"C:\", "", "more")]
    public void AnyOtherCommandLineOpensTheWindow(params string[] arguments) => Assert.Null(RelayRequest.From(arguments));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-1)]
    [InlineData(3010)]
    [InlineData(-1073741819)]
    public void AWatchedProgramsExitCodeIsPassedOn(int code) =>
        Assert.Equal(new ShellStartOutcome.Exited(code), RelayReply.Read(RelayReply.ForExit(code), AfterStart.Watched));

    [Fact]
    public void TheSecondDeguffersOwnAnswersAreToldFromAnExitCode()
    {
        Assert.Equal(new ShellStartOutcome.Opened(), RelayReply.Read(RelayReply.ForOpened, AfterStart.Watched));
        Assert.Equal(new ShellStartOutcome.Exited(null), RelayReply.Read(RelayReply.ForExit(null), AfterStart.Watched));
        Assert.Equal(new ShellStartOutcome.Declined(), RelayReply.Read(RelayReply.ForError(Cancelled), AfterStart.Watched));
        Assert.Equal(
            new ShellStartOutcome.Refused(new Win32Exception(AccessDenied).Message), RelayReply.Read(RelayReply.ForError(AccessDenied), AfterStart.Watched));
        Assert.IsType<ShellStartOutcome.Refused>(RelayReply.Read(RelayReply.ForError(-2147467259), AfterStart.Watched));
    }

    /// <summary>
    /// A second Deguffer never has administrator rights where this one started it. One that has them was
    /// started by another program, and opens nothing.
    /// </summary>
    [Theory]
    [InlineData(ShellVerb.Open)]
    [InlineData(ShellVerb.Properties)]
    public void ASecondDegufferWithAdministratorRightsOpensNothing(ShellVerb verb)
    {
        // A file that is not there, so a request that was served anyway shows nothing either.
        var start = new ShellStart(@"C:\Deguffer.Tests.gone.txt", string.Empty, @"C:\", AfterStart.LeftRunning) { Verb = verb };

        Assert.Equal(RelayReply.ForError(AccessDenied), RelayedStart.Serve(start, isElevated: true));
    }

    /// <summary>A crash of the second Deguffer is not a program that ran.</summary>
    [Fact]
    public void ASecondDegufferThatFailedOpenedNothing()
    {
        const int unhandledException = unchecked((int)0xE0434352);
        const int couldNotStart = unchecked((int)0xC0000142);

        Assert.IsType<ShellStartOutcome.Refused>(RelayReply.Read(unhandledException, AfterStart.Watched));
        Assert.IsType<ShellStartOutcome.Refused>(RelayReply.Read(unhandledException, AfterStart.LeftRunning));

        // What was not to be watched has no exit code, so any code but its own answers is a failure.
        Assert.IsType<ShellStartOutcome.Refused>(RelayReply.Read(couldNotStart, AfterStart.LeftRunning));
        Assert.IsType<ShellStartOutcome.Refused>(RelayReply.Read(0, AfterStart.LeftRunning));
        Assert.IsType<ShellStartOutcome.Opened>(RelayReply.Read(RelayReply.ForOpened, AfterStart.LeftRunning));
    }

    [Fact]
    public async Task AnUninstallerIsWatchedFromWindowsOwnFolder()
    {
        var shell = new FakeShellStarter();
        var launch = new UninstallLaunch(@"C:\Tools\setup.exe", "/x");

        await new ShellUninstallLauncher(shell, @"C:\Windows\System32").RunAsync(launch, TestContext.Current.CancellationToken);

        Assert.Equal([Setup], shell.Opened);
    }

    [Fact]
    public async Task WhatCameOfAnUninstallerIsSaid()
    {
        Assert.Equal(new LaunchOutcome(true, "The uninstaller exited with code 3."), await SaidOf(new ShellStartOutcome.Exited(3)));
        Assert.Equal(new LaunchOutcome(true, "The uninstaller exited."), await SaidOf(new ShellStartOutcome.Exited(null)));
        Assert.True((await SaidOf(new ShellStartOutcome.Opened())).Started);
        Assert.False((await SaidOf(new ShellStartOutcome.Declined())).Started);
        Assert.Equal(new LaunchOutcome(false, "Windows could not start the uninstaller: No."), await SaidOf(new ShellStartOutcome.Refused("No.")));
    }

    private static Task<LaunchOutcome> SaidOf(ShellStartOutcome outcome) =>
        new ShellUninstallLauncher(new FakeShellStarter { Outcome = outcome }, @"C:\Windows\System32")
            .RunAsync(new UninstallLaunch(@"C:\Tools\setup.exe", ""), TestContext.Current.CancellationToken);

    private static string[] Split(string line)
    {
        var list = CommandLineToArgvW(line, out var count);

        try
        {
            return [.. Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(list, i * nint.Size))!)];
        }
        finally
        {
            Marshal.FreeHGlobal(list);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CommandLineToArgvW(string line, out int count);
}
