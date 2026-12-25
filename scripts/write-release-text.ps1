<#
.SYNOPSIS
    Writes the text of a release page, or fails when the version has no notes.

.DESCRIPTION
    The notes of each version are written for users and kept in docs/release-notes/<version>.md. The release
    workflow asks for them with -CheckOnly before it builds anything, so a version without notes is
    never published, and then writes the page from them.

.PARAMETER Version
    The version to publish, as Directory.Build.props declares it.

.PARAMETER CheckOnly
    Only ask whether the notes are there.

.PARAMETER Repository
    The owner and name of the repository on GitHub.

.PARAMETER Commit
    The commit the packages were built from.

.PARAMETER Run
    The id of the workflow run.

.PARAMETER PreviousTag
    The tag of the release before this one. Without it, the page has no link to the commits.

.PARAMETER Destination
    The file to write.
#>
[CmdletBinding(DefaultParameterSetName = 'Write')]
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory, ParameterSetName = 'Check')][switch]$CheckOnly,
    [Parameter(Mandatory, ParameterSetName = 'Write')][string]$Repository,
    [Parameter(Mandatory, ParameterSetName = 'Write')][string]$Commit,
    [Parameter(Mandatory, ParameterSetName = 'Write')][string]$Run,
    [Parameter(ParameterSetName = 'Write')][string]$PreviousTag,
    [Parameter(Mandatory, ParameterSetName = 'Write')][string]$Destination)

$ErrorActionPreference = 'Stop'

$relative = "docs/release-notes/$Version.md"
$file = Join-Path $PSScriptRoot ".." $relative
$notes = (Test-Path -LiteralPath $file) ? "$(Get-Content -LiteralPath $file -Raw)".Trim() : ''

if (-not $notes) {
    $others = @(Get-ChildItem (Split-Path $file) -Filter *.md -ErrorAction Ignore | ForEach-Object BaseName)
    $found = $others ? "The notes there are for $($others -join ', ')." : 'There are no notes there.'
    Write-Output "::error title=The version has no release notes::Directory.Build.props declares $Version, but $relative is absent or empty. $found Make the version and the name of the file match, as docs/releasing.md says, and land it on main."
    exit 1
}

if ($CheckOnly) {
    Write-Output "$relative has the notes of $Version."
    exit 0
}

$tag = "v$Version"
$site = "https://github.com/$Repository"
$guide = "$site/blob/$tag/README.md"

$text = @"
> [!WARNING]
> Deguffer deletes files and folders, and a removal may not be reversible. Read the [disclaimer]($guide) and back up anything you cannot afford to lose before you use it.

Download the zip for your processor. Extract it. Then run ``Deguffer.App.exe``. Deguffer needs no installation and includes its own .NET runtime. It runs on Windows 10 (version 1809 or later) and Windows 11. An Intel or AMD processor must have SSE4.2 and POPCNT.

Most Windows PCs need ``win-x64``. Choose ``win-arm64`` for an ARM processor, and ``win-x86`` only for 32-bit Windows.

The files are not code-signed. Windows SmartScreen may show a warning, and Smart App Control in Windows 11 may block Deguffer. [Windows warnings]($guide#windows-warnings) says what to do. ``SHA256SUMS.txt`` lists the SHA-256 checksum of each zip.

The [README of this version]($guide) describes what this version does.

$notes

## About this build

The MIT licence covers the code of Deguffer. The files of the Windows App SDK, Windows ML, Win2D and the Windows SDK are used under the Microsoft terms in the package. ``THIRD-PARTY-NOTICES.txt`` in the package has the licence of each component.

Built from commit $Commit by run $Run.
"@

if ($PreviousTag) { $text += "`n`n[Every commit since $PreviousTag]($site/compare/$PreviousTag...$tag)" }

# One kind of line ending, whichever one git gave this script and the notes.
Set-Content -LiteralPath $Destination -Value ($text -replace "`r`n", "`n") -Encoding utf8NoBOM
