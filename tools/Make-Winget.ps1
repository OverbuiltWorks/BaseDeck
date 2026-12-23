#Requires -Version 5.1
<#
.SYNOPSIS
  Fills in the three winget manifests for a release that is already public. Submits and installs nothing.

.DESCRIPTION
  -Files is the folder with the files exactly as they were published (signed ones have other checksums than unsigned ones).
  The result goes into a pull request for https://github.com/microsoft/winget-pkgs, see docs/releasing.md.

.EXAMPLE
  .\tools\Make-Winget.ps1 -Files .\release\1.1.0\files -Owner OWNER -Repo REPO -Output .\release\1.1.0-winget
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Files,
    [Parameter(Mandatory)][string]$Owner,
    [Parameter(Mandatory)][string]$Repo,
    [Parameter(Mandatory)][string]$Output,
    [string]$Date = (Get-Date -Format 'yyyy-MM-dd')
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'
$templates = Join-Path (Split-Path $PSScriptRoot -Parent) 'packaging\winget'
$Files = (Resolve-Path -LiteralPath $Files).ProviderPath
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
if (Test-Path -LiteralPath $Output) { throw "$Output already exists. Choose a new folder." }
function Get-Setup([string]$Pattern) {
    $found = @(Get-ChildItem -LiteralPath $Files -File | Where-Object Name -match $Pattern)
    if ($found.Count -ne 1) { throw "Exactly one file like $Pattern must be in $Files." }
    $found[0]
}
$x64 = Get-Setup '^BaseDeck-\d+\.\d+\.\d+-setup\.exe$'
$version = $x64.VersionInfo.ProductVersion

# The layout of the winget repository, so that the folder can be copied there as it is.
$id = "$Owner.BaseDeck"
$folder = (New-Item -ItemType Directory -Path (Join-Path $Output "manifests\$($Owner.Substring(0, 1).ToLowerInvariant())\$Owner\BaseDeck\$version")).FullName
$values = [ordered]@{
    '{{ID}}' = $id; '{{VERSION}}' = $version; '{{DATE}}' = $Date; 'OWNER' = $Owner; 'REPO' = $Repo
    '{{X64}}' = (Get-FileHash -LiteralPath $x64.FullName).Hash
}
foreach ($t in @{ 'version.yaml' = "$id.yaml"; 'installer.yaml' = "$id.installer.yaml"; 'locale.en-US.yaml' = "$id.locale.en-US.yaml" }.GetEnumerator()) {
    $text = [IO.File]::ReadAllText((Join-Path $templates $t.Key))
    foreach ($v in $values.GetEnumerator()) { $text = $text -creplace [regex]::Escape($v.Key), $v.Value }
    [IO.File]::WriteAllText((Join-Path $folder $t.Value), $text)
}
if (Get-Command winget -ErrorAction SilentlyContinue) {
    & winget validate --manifest $folder --disable-interactivity | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'winget found a mistake in the manifests.' }
}
else { Write-Warning 'winget is not on this PC, so the manifests were not checked.' }
$folder
