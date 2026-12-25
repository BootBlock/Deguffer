<#
.SYNOPSIS
    Fails when a published copy of Deguffer does not name itself, its commit or its lines of code.

.DESCRIPTION
    Windows shows the description of the executable as the program's name. The commit in its version is
    what a bug report names the build by. The debug symbols give the entries in crash.log their line
    numbers. The release workflow runs this on each package.

.PARAMETER Folder
    The published folder.

.PARAMETER Commit
    The commit the package was built from.
#>
param([Parameter(Mandatory)][string]$Folder, [Parameter(Mandatory)][string]$Commit)

$ErrorActionPreference = 'Stop'
$faults = [Collections.Generic.List[string]]::new()

$program = (Get-Item -LiteralPath (Join-Path $Folder 'Deguffer.App.exe')).VersionInfo
if ($program.FileDescription -cne 'Deguffer') { $faults.Add("Deguffer.App.exe describes itself as '$($program.FileDescription)', and not as 'Deguffer'.") }

# From the assembly, because that is where the program reads its own version.
$version = (Get-Item -LiteralPath (Join-Path $Folder 'Deguffer.App.dll')).VersionInfo.ProductVersion
if (-not $version.EndsWith("+$Commit")) { $faults.Add("Deguffer.App.dll has the version '$version', which does not name the commit $Commit.") }

foreach ($name in 'Deguffer.App.pdb', 'Deguffer.Core.pdb') {
    $file = Get-Item -LiteralPath (Join-Path $Folder $name) -ErrorAction Ignore
    if (-not $file -or $file.Length -eq 0) { $faults.Add("$name is absent or empty.") }
}

if ($faults.Count -gt 0) {
    $faults | ForEach-Object { Write-Output "::error title=The package does not say what it is::$_" }
    exit 1
}

Write-Output "The program is '$($program.FileDescription)' $version, with its debug symbols."
