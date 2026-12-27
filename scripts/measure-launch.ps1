#requires -Version 7.4
<#
.SYNOPSIS
Records the launch of one or more builds of Deguffer, and prints when each reached each phase.

.DESCRIPTION
The app's launch marks (LaunchPhase) are off unless something records them. This turns them on for
the processes it starts, through the runtime's own event pipe, and leaves nothing turned on after.

Each build is started once in each round, in a random order, so a machine that grows busy part way
through slows every build alike. The window opens on a desktop of its own that is never shown, so
nothing appears on the screen and nothing takes the keyboard. Each process is ended rather than
closed, so it writes nothing back to the settings it read.

Measure published Release builds: a build that was not published is compiled as it runs. Publish each
to a folder of its own, named for what it holds, because the folder's name heads its column. One
launch of each build is made and thrown away first.

.EXAMPLE
./scripts/measure-launch.ps1 -Exe C:\builds\before\Deguffer.App.exe, C:\builds\after\Deguffer.App.exe

.PARAMETER Exe
The published executables to compare.

.PARAMETER Rounds
How many times to start each. Ten to look, twenty or more to decide.

.PARAMETER Seconds
How long to let each launch run before it is ended. It has to be longer than the slowest launch:
the table counts those that drew a frame, so raise it if any did not.
#>
param(
    [Parameter(Mandatory)][string[]]$Exe,
    [ValidateRange(1, 200)][int]$Rounds = 10,
    [ValidateRange(1, 60)][int]$Seconds = 3
)

$ErrorActionPreference = 'Stop'

Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

public static class UnseenLaunch
{
    private const string Desktop = "deguffer-measure-launch";
    private const uint GenericAll = 0x10000000;

    public static void Run(string executable, string folder, int milliseconds)
    {
        var desktop = CreateDesktopW(Desktop, IntPtr.Zero, IntPtr.Zero, 0, GenericAll, IntPtr.Zero);

        if (desktop == IntPtr.Zero)
        {
            throw new Win32Exception();
        }

        try
        {
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = Desktop };

            if (!CreateProcessW(executable, new StringBuilder("\"" + executable + "\""), IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, folder, ref startup, out var started))
            {
                throw new Win32Exception();
            }

            try
            {
                // Still running is what is wanted: a launch that ended by itself failed.
                if (WaitForSingleObject(started.Process, (uint)milliseconds) == 0)
                {
                    GetExitCodeProcess(started.Process, out var code);
                    throw new InvalidOperationException($"{executable} ended by itself with 0x{code:X8}.");
                }

                TerminateProcess(started.Process, 0);
                WaitForSingleObject(started.Process, 10000);
            }
            finally
            {
                CloseHandle(started.Thread);
                CloseHandle(started.Process);
            }
        }
        finally
        {
            CloseDesktop(desktop);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string Reserved;
        public string Desktop;
        public string Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, ReservedSize;
        public IntPtr ReservedBytes, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Started
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);

    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string application, StringBuilder command, IntPtr process, IntPtr thread, bool inherit, uint flags, IntPtr environment, string folder, ref StartupInfo startup, out Started started);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(IntPtr process, uint code);

    [DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint code);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
'@

$builds = @(foreach ($path in $Exe) {
    $file = Get-Item -LiteralPath $path
    [pscustomobject]@{ Name = $file.Directory.Name; Path = $file.FullName; Folder = $file.DirectoryName }
})

if (@($builds.Name | Select-Object -Unique).Count -ne $builds.Count) {
    throw 'Put each build in a folder of its own name: the name heads its column.'
}

# Outside the working tree, and removed at the end.
$traces = Join-Path ([IO.Path]::GetTempPath()) "deguffer-launch-$([guid]::NewGuid().ToString('N'))"
$settings = [ordered]@{
    DOTNET_EnableEventPipe          = '1'
    DOTNET_EventPipeConfig          = 'Deguffer-Shell:0xFFFFFFFFFFFFFFFF:4'
    DOTNET_EventPipeOutputStreaming = '1'
    DOTNET_EventPipeOutputPath      = ''
}
$before = @{}

foreach ($name in $settings.Keys) {
    $before[$name] = [Environment]::GetEnvironmentVariable($name)
}

# PowerShell hands $null to a string parameter as an empty string, which would leave a variable that
# was not set as one that is set to nothing.
function Restore-Environment {
    foreach ($name in $settings.Keys) {
        [Environment]::SetEnvironmentVariable($name, $before[$name] ?? [NullString]::Value)
    }
}

try {
    New-Item -ItemType Directory -Path $traces | Out-Null

    foreach ($name in $settings.Keys) {
        [Environment]::SetEnvironmentVariable($name, $settings[$name])
    }

    foreach ($round in 0..$Rounds) {
        foreach ($build in $builds | Get-Random -Count $builds.Count) {
            $env:DOTNET_EventPipeOutputPath = Join-Path $traces "$($build.Name)-$round.nettrace"
            [UnseenLaunch]::Run($build.Path, $build.Folder, $Seconds * 1000)
        }
    }

    Restore-Environment
    Remove-Item -Path (Join-Path $traces '*-0.nettrace')

    dotnet run (Join-Path $PSScriptRoot 'shell-trace.cs') -- $traces

    if ($LASTEXITCODE -ne 0) {
        throw "shell-trace.cs ended with $LASTEXITCODE."
    }
}
finally {
    Restore-Environment

    if (Test-Path -LiteralPath $traces) {
        Remove-Item -LiteralPath $traces -Recurse
    }
}
