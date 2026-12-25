<#
.SYNOPSIS
    Fails when a published copy of Deguffer lacks its licence, or the notices of a library it includes.

.DESCRIPTION
    Reads the libraries from Deguffer.App.deps.json, which the SDK writes, and not from what wrote the
    notices, so a fault in that step cannot hide itself. The release workflow runs it on each package.

.PARAMETER Folder
    The published folder.
#>
param([Parameter(Mandatory)][string]$Folder)

$ErrorActionPreference = 'Stop'
$faults = [Collections.Generic.List[string]]::new()

foreach ($name in 'LICENSE.txt', 'THIRD-PARTY-NOTICES.txt') {
    $file = Get-Item -LiteralPath (Join-Path $Folder $name) -ErrorAction Ignore
    if (-not $file -or $file.Length -eq 0) { $faults.Add("$name is absent or empty.") }
}

$checked = 0
if ($faults.Count -eq 0) {
    $listed = Get-Content -LiteralPath (Join-Path $Folder 'THIRD-PARTY-NOTICES.txt') | ForEach-Object Trim
    $libraries = (Get-Content -LiteralPath (Join-Path $Folder 'Deguffer.App.deps.json') -Raw | ConvertFrom-Json -AsHashtable).libraries

    foreach ($library in $libraries.Keys) {
        # A project is Deguffer's own code. A reference is an assembly out of a package that is listed too.
        if ($libraries[$library].type -notin 'package', 'runtimepack') { continue }

        $checked++
        $package = $library -replace '^runtimepack\.' -replace '/', ' '
        if ($package -notin $listed) { $faults.Add("THIRD-PARTY-NOTICES.txt does not list $package.") }
    }

    if ($checked -eq 0) { $faults.Add('Deguffer.App.deps.json names no package, so nothing was checked.') }
}

if ($faults.Count -gt 0) {
    $faults | ForEach-Object { Write-Output "::error title=Licences missing from the package::$_" }
    exit 1
}

Write-Output "The licence is present, and the notices list all $checked libraries."
