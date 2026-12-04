#Requires -Version 5.1
<#
.SYNOPSIS
  Builds the GitHub release notes for a FolderLatch version: the CHANGELOG section plus a "Download" section.
.DESCRIPTION
  Takes the body of the dated "## [X.Y.Z] - YYYY-MM-DD" section of CHANGELOG.md (up to the next "## [" heading,
  trimmed) and appends the "## Download" section with the exe's size and SHA-256. Fails if the version has no
  dated, non-empty section. Writes the notes (LF line ends) to the output.
  -Size and -Sha256 override the values read from -ExePath (for tests); the file must still exist unless both are given.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [string]$ExePath,
    [string]$ChangelogPath = (Join-Path $PSScriptRoot '..\..\CHANGELOG.md'),
    [Nullable[long]]$Size,
    [string]$Sha256
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $ChangelogPath -PathType Leaf)) { throw "CHANGELOG not found: $ChangelogPath" }
$lines = [System.IO.File]::ReadAllText((Resolve-Path -LiteralPath $ChangelogPath).Path, [System.Text.Encoding]::UTF8) -split "\r?\n"

$headingPattern = '^## \[' + [regex]::Escape($Version) + '\] - \d{4}-\d{2}-\d{2}\s*$'
$start = -1
for ($i = 0; $i -lt $lines.Count; $i++) {
    if ($lines[$i] -match $headingPattern) { $start = $i; break }
}
if ($start -lt 0) {
    throw "CHANGELOG.md has no dated section '## [$Version] - YYYY-MM-DD'. Date the section in a PR before tagging."
}
$end = $lines.Count
for ($i = $start + 1; $i -lt $lines.Count; $i++) {
    if ($lines[$i] -match '^## \[') { $end = $i; break }
}
$body = ''
if ($end -gt $start + 1) { $body = ($lines[($start + 1)..($end - 1)] -join "`n").Trim() }
if ([string]::IsNullOrWhiteSpace($body)) { throw "The CHANGELOG.md section for $Version is empty." }

if ($null -eq $Size -or [string]::IsNullOrEmpty($Sha256)) {
    if (-not $ExePath -or -not (Test-Path -LiteralPath $ExePath -PathType Leaf)) { throw "Exe not found: $ExePath" }
}
if ($null -eq $Size) { $Size = (Get-Item -LiteralPath $ExePath).Length }
if ([string]::IsNullOrEmpty($Sha256)) { $Sha256 = (Get-FileHash -LiteralPath $ExePath -Algorithm SHA256).Hash }
$Sha256 = $Sha256.ToUpperInvariant()
$sizeText = ([long]$Size).ToString('N0', [System.Globalization.CultureInfo]::GetCultureInfo('en-US'))

$notes = $body + "`n`n## Download`n`n" +
    "``FolderLatch.exe`` ($sizeText bytes), built by CI from the tagged commit.`n`n" +
    "SHA-256: ``$Sha256``"
$notes
