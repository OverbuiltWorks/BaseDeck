#Requires -Version 5.1
<#
.SYNOPSIS
  Builds and Azure Artifact-signs a complete BaseDeck Windows release (program + portable zip + setup.exe + SHA256SUMS.txt).

.DESCRIPTION
  Automates Make-Release.ps1's 3-stage signing flow using Azure Artifact Signing (signtool.exe + Azure.CodeSigning.Dlib.dll).
  Requires an active Azure CLI sign-in (`az login --scope https://codesigning.azure.net/.default`).

  Environment variables (optional overrides):
    BASEDECK_SIGN_METADATA   Path to Azure Artifact Signing metadata JSON (default: C:\keys\metadata.json)
    BASEDECK_SIGN_DLIB       Path to Azure.CodeSigning.Dlib.dll
    BASEDECK_SIGNTOOL        Path to signtool.exe
    BASEDECK_SIGN_TIMESTAMP  RFC-3161 timestamp server (default: http://timestamp.acs.microsoft.com)

.EXAMPLE
  .\tools\Sign-Azure.ps1 -Output .\release\1.1.0-signed
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Output,
    [ValidateSet('x64', 'arm64')][string[]]$Architecture = @('x64')
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'

$makeRelease = Join-Path $PSScriptRoot 'Make-Release.ps1'

function Resolve-SignTool {
    if ($env:BASEDECK_SIGNTOOL -and (Test-Path -LiteralPath $env:BASEDECK_SIGNTOOL)) { return $env:BASEDECK_SIGNTOOL }
    $kitsRoot = 'C:\Program Files (x86)\Windows Kits\10\bin'
    if (Test-Path -LiteralPath $kitsRoot) {
        $found = Get-ChildItem -LiteralPath $kitsRoot -Directory | Sort-Object Name -Descending |
            ForEach-Object { Join-Path $_.FullName 'x64\signtool.exe' } |
            Where-Object { Test-Path -LiteralPath $_ } |
            Select-Object -First 1
        if ($found) { return $found }
    }
    throw 'signtool.exe was not found. Install the Windows SDK signing tools or set BASEDECK_SIGNTOOL.'
}

function Resolve-Dlib {
    if ($env:BASEDECK_SIGN_DLIB -and (Test-Path -LiteralPath $env:BASEDECK_SIGN_DLIB)) { return $env:BASEDECK_SIGN_DLIB }
    if ($env:LOCALAPPDATA) {
        $clientToolsDlib = Join-Path $env:LOCALAPPDATA 'Microsoft\MicrosoftArtifactSigningClientTools\Azure.CodeSigning.Dlib.dll'
        if (Test-Path -LiteralPath $clientToolsDlib) { return $clientToolsDlib }
    }
    $nugetRoot = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
    $searchRoots = @(
        (Join-Path $nugetRoot 'microsoft.artifactsigning.client'),
        (Join-Path $nugetRoot 'microsoft.trusted.signing.client'),
        'C:\keys'
    )
    foreach ($dir in $searchRoots) {
        if (Test-Path -LiteralPath $dir) {
            $hit = Get-ChildItem -LiteralPath $dir -Recurse -Filter 'Azure.CodeSigning.Dlib.dll' -ErrorAction SilentlyContinue |
                Where-Object { $_.FullName -match 'x64' -or $_.DirectoryName -eq 'C:\keys' } |
                Sort-Object FullName -Descending |
                Select-Object -First 1
            if ($hit) { return $hit.FullName }
        }
    }
    throw 'Azure.CodeSigning.Dlib.dll was not found. Install Microsoft Artifact Signing Client Tools or set BASEDECK_SIGN_DLIB.'
}

function Resolve-Metadata {
    foreach ($candidate in @($env:BASEDECK_SIGN_METADATA, 'C:\keys\metadata.json')) {
        if ($candidate -and (Test-Path -LiteralPath $candidate)) { return $candidate }
    }
    throw 'Azure Artifact Signing metadata JSON was not found. Set BASEDECK_SIGN_METADATA (e.g. C:\keys\metadata.json).'
}

$signtool = Resolve-SignTool
$dlib = Resolve-Dlib
$metadata = Resolve-Metadata
$timestamp = if ($env:BASEDECK_SIGN_TIMESTAMP) { $env:BASEDECK_SIGN_TIMESTAMP } else { 'http://timestamp.acs.microsoft.com' }

function Invoke-AzureSign([string[]]$Files) {
    foreach ($file in $Files) {
        Write-Host "Signing $file ..."
        & $signtool sign /v /fd SHA256 /tr $timestamp /td SHA256 /dlib $dlib /dmdf $metadata $file | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "signtool failed for $file (exit $LASTEXITCODE). Ensure 'az login --scope https://codesigning.azure.net/.default' is active." }
        $sig = Get-AuthenticodeSignature -LiteralPath $file
        if ($sig.Status -ne 'Valid') { throw "Authenticode verification failed for $file ($($sig.Status): $($sig.StatusMessage))." }
        if (-not $sig.TimeStamperCertificate) { throw "RFC-3161 timestamp verification failed for $file (missing TimeStamperCertificate)." }
    }
}

$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)

Write-Host '=== Stage 1: Build program ==='
& $makeRelease -Output $Output -Architecture $Architecture -Stage Program

Write-Host '=== Stage 1b: Azure-sign program binaries ==='
$progFiles = @(Get-ChildItem -LiteralPath (Join-Path $Output 'unsigned\program') -Recurse -File | Where-Object { $_.Extension -in '.exe', '.dll' } | ForEach-Object { $_.FullName })
Invoke-AzureSign $progFiles

Write-Host '=== Stage 2: Build portable zip & setup.exe ==='
& $makeRelease -Output $Output -Architecture $Architecture -Stage Setup -Signed (Join-Path $Output 'unsigned\program')

Write-Host '=== Stage 2b: Azure-sign setup.exe ==='
$setupFiles = @(Get-ChildItem -LiteralPath (Join-Path $Output 'unsigned\setup') -Filter '*.exe' -File | ForEach-Object { $_.FullName })
Invoke-AzureSign $setupFiles

Write-Host '=== Stage 3: Finalize checksums & verify ==='
& $makeRelease -Output $Output -Architecture $Architecture -Stage Finish -Signed (Join-Path $Output 'unsigned\setup')

Write-Host "Signed release ready at $Output\files"
