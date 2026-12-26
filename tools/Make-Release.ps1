#Requires -Version 5.1
<#
.SYNOPSIS
  Builds the downloads into a new folder. Publishes nothing and needs no administrator rights.

.DESCRIPTION
  In <Output>\files, for the download page:

  BaseDeck-<version>-setup.exe           installs with a double-click; includes .NET
  BaseDeck-<version>-portable.zip        the same program as a folder, to run without installing
  SHA256SUMS.txt                         checksums for the download page

  The other folders are the way there: "program" holds the program as it is packed (tools\Make-Msix.ps1 uses it too), and
  "unsigned" the files that code signing has to sign, in two steps, because the setup file contains the signed program:

    Make-Release.ps1 -Output out -Stage Program                   makes out\unsigned\program
    Make-Release.ps1 -Output out -Stage Setup  -Signed <folder>   takes those back signed, makes out\unsigned\setup
    Make-Release.ps1 -Output out -Stage Finish -Signed <folder>   takes the signed setup files, makes the checksums

  Without -Stage all three run at once and nothing is signed.

.EXAMPLE
  .\tools\Make-Release.ps1 -Output .\release\1.1.0
.EXAMPLE
  .\tools\Make-Release.ps1 -Output .\release\try -Architecture x64, arm64
  Also makes the two files for PCs with an ARM processor, which aren't published yet.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Output,
    [ValidateSet('x64', 'arm64')][string[]]$Architecture = @('x64'),
    [ValidateSet('All', 'Program', 'Setup', 'Finish')][string]$Stage = 'All',
    [string]$Signed
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'

# The downloads carry .NET with them, so they must carry one without known security holes. Raise this with each .NET update.
$minimumRuntime = [version]'10.0.16'

$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\BaseDeck\BaseDeck.csproj'
$setupProject = Join-Path $root 'src\Setup\Setup.csproj'
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
if ($Signed) { $Signed = (Resolve-Path -LiteralPath $Signed).ProviderPath }
if ($Stage -in 'All', 'Program') { if (Test-Path -LiteralPath $Output) { throw "$Output already exists. Choose a new folder." } }
elseif (-not (Test-Path -LiteralPath $Output)) { throw "$Output doesn't exist. Start with -Stage Program." }

function Invoke-Dotnet {
    & dotnet @args | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) failed." }
}
function Get-Property([string]$Name) {
    $value = & dotnet msbuild $project "-getProperty:$Name" -nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet msbuild failed: $value" }
    "$value".Trim()
}

$version = Get-Property 'Version'
$program = Join-Path $Output 'program'
$files = Join-Path $Output 'files'
$ownFiles = 'BaseDeck.exe', 'BaseDeck.dll'   # everything else in the program comes signed from Microsoft
function Get-Suffix([string]$Arch) { if ($Arch -eq 'x64') { '' } else { "-$Arch" } }

function Copy-Signed([string]$From, [string]$To) {
    if (-not (Test-Path -LiteralPath $From)) { throw "$From is missing from the signed files." }
    # Also refuses one that was changed after it was signed. A test certificate is allowed: Windows calls that UnknownError.
    $signature = Get-AuthenticodeSignature -LiteralPath $From
    if (-not $signature.SignerCertificate -or $signature.Status -in 'NotSigned', 'HashMismatch') { throw "$From isn't signed correctly: $($signature.StatusMessage)" }
    if ((Get-Item -LiteralPath $From).VersionInfo.ProductVersion -ne $version) { throw "$From isn't version $version." }
    Copy-Item -LiteralPath $From -Destination $To -Force
}

# ---- 1. The program ------------------------------------------------------------------------------

# Who built it, and where, is nobody's business. The debug data in BaseDeck.dll is compressed: searching the file as it is finds nothing there.
function Assert-Impersonal([string]$File) {
    $latin1 = [Text.Encoding]::GetEncoding(28591)
    $bytes = [IO.File]::ReadAllBytes($File)
    $raw = $latin1.GetString($bytes)
    $texts = @($raw, $raw.Replace("`0", ''))
    for ($at = $raw.IndexOf('MPDB', [StringComparison]::Ordinal); $at -ge 0; $at = $raw.IndexOf('MPDB', $at + 4, [StringComparison]::Ordinal)) {
        # The mark, the size when unpacked, and the packed data.
        $unpacked = New-Object IO.MemoryStream
        $packed = New-Object IO.Compression.DeflateStream((New-Object IO.MemoryStream($bytes, ($at + 8), ($bytes.Length - $at - 8))), [IO.Compression.CompressionMode]::Decompress)
        try { $packed.CopyTo($unpacked) } catch [IO.InvalidDataException] { continue } finally { $packed.Dispose() }   # the same four letters somewhere else
        $texts += $latin1.GetString($unpacked.ToArray())
    }
    if ($File -like '*.dll' -and -not ($texts | Where-Object { $_.StartsWith('BSJB', [StringComparison]::Ordinal) })) { throw "The debug data of $File wasn't found, so it can't be checked." }
    $private = @(':\\{1,2}Users\\', 'githubusercontent')
    if ("$env:USERNAME".Length -ge 3 -and $env:USERNAME -notin 'user', 'admin', 'administrator', 'runner', 'owner') { $private += [regex]::Escape($env:USERNAME) }
    foreach ($p in $private) { if ($texts -match $p) { throw "$File contains the name of a user, a folder of this PC or the address of the source: '$p' was found in it." } }
}

function New-Program([string]$Arch) {
    $folder = Join-Path $program "$Arch\BaseDeck"
    # A folder with .NET in it. A single file would start more slowly and unpack parts of itself to a temporary folder.
    Invoke-Dotnet publish $project -c Release -v quiet --nologo -o $folder "-p:RuntimeIdentifier=win-$Arch" --self-contained true -p:PublishSingleFile=false
    $licenses = (New-Item -ItemType Directory -Path (Join-Path $folder 'licenses')).FullName
    Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $licenses 'BaseDeck-LICENSE.txt')
    Copy-Item -LiteralPath (Join-Path $root 'THIRD-PARTY-NOTICES.txt') -Destination (Join-Path $licenses 'BaseDeck-THIRD-PARTY-NOTICES.txt')
    $more = Join-Path $root 'src\BaseDeck\THIRD-PARTY-NOTICES.txt'
    if (Test-Path -LiteralPath $more) { Copy-Item -LiteralPath $more -Destination (Join-Path $licenses 'BaseDeck-THIRD-PARTY-NOTICES-2.txt') }

    $packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
    $config = Get-Content -LiteralPath (Join-Path $folder 'BaseDeck.runtimeconfig.json') -Raw | ConvertFrom-Json
    foreach ($f in $config.runtimeOptions.includedFrameworks) {
        if ([version]$f.version -lt $minimumRuntime) { throw "This includes $($f.name) $($f.version), but $minimumRuntime is the oldest allowed." }
        $texts = @(Get-ChildItem -LiteralPath (Join-Path $packages "$($f.name.ToLowerInvariant()).runtime.win-$Arch\$($f.version)") -File | Where-Object Name -match '^(LICENSE|THIRD-?PARTY-?NOTICES)')
        if ($texts.Count -eq 0) { throw "The license of $($f.name) wasn't found." }
        foreach ($t in $texts) { Copy-Item -LiteralPath $t.FullName -Destination (Join-Path $licenses "$($f.name)-$($t.Name)") }
        Write-Host "$Arch includes $($f.name) $($f.version)"
    }
    # The installer copies and removes exactly these.
    $names = Get-ChildItem -LiteralPath $folder -Recurse -File | ForEach-Object { $_.FullName.Substring($folder.Length + 1) } | Sort-Object
    [IO.File]::WriteAllLines((Join-Path $folder 'BaseDeck.files'), [string[]]$names)

    $toSign = (New-Item -ItemType Directory -Force -Path (Join-Path $Output "unsigned\program\$Arch")).FullName
    foreach ($f in $ownFiles) {
        $file = Get-Item -LiteralPath (Join-Path $folder $f)
        if ($file.VersionInfo.ProductVersion -ne $version) { throw "$f says it is version $($file.VersionInfo.ProductVersion), not $version." }
        Assert-Impersonal $file.FullName
        Copy-Item -LiteralPath $file.FullName -Destination $toSign
    }
}

# ---- 2. Zip and setup file -----------------------------------------------------------------------

$readme = @"
BaseDeck $version (portable)
Lightweight control app for the SteelSeries Arctis Nova Pro Wireless.
Not affiliated with or endorsed by SteelSeries.

1. Extract the full zip (right-click it and choose Extract All).
2. Run BaseDeck.exe inside the BaseDeck folder. Nothing is installed; settings and presets are stored in %LOCALAPPDATA%\BaseDeck.

If you'd rather install it later, click "Install on this PC" under Settings in the app.
"@ -replace "`r?`n", "`r`n"

function New-Zip([string]$Folder, [string]$Zip, [DateTimeOffset]$Date) {
    # The same files give the same zip: sorted, with one date, and with the slashes the format asks for.
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::Open($Zip, 'Create')
    try {
        foreach ($f in Get-ChildItem -LiteralPath $Folder -Recurse -File | Sort-Object FullName) {
            $entry = $archive.CreateEntry($f.FullName.Substring($Folder.Length + 1).Replace('\', '/'), 'Optimal')
            $entry.LastWriteTime = $Date
            $to = $entry.Open()
            try { $from = [IO.File]::OpenRead($f.FullName); try { $from.CopyTo($to) } finally { $from.Dispose() } } finally { $to.Dispose() }
        }
    }
    finally { $archive.Dispose() }
}

function New-Setup([string]$Arch) {
    $folder = Join-Path $program $Arch
    if ($Signed) { foreach ($f in $ownFiles) { Copy-Signed (Join-Path $Signed "$Arch\$f") (Join-Path $folder "BaseDeck\$f") } }
    [void](New-Item -ItemType Directory -Force -Path $files)
    [IO.File]::WriteAllText((Join-Path $folder 'Read me first.txt'), $readme)
    $commit = try { & git -C $root log -1 --format=%cI 2>$null } catch { }   # not from a source zip
    $date = if ($commit) { [DateTimeOffset]::Parse($commit) } else { [DateTimeOffset]::Now }
    $zip = Join-Path $files "BaseDeck-$version$(Get-Suffix $Arch)-portable.zip"
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }   # this step may be repeated
    New-Zip $folder $zip $date

    if (-not ('BaseDeck.SetupFile.Payload' -as [type])) { Add-Type -IgnoreWarnings -Path (Join-Path $root 'src\Setup\Payload.cs') }
    $work = (New-Item -ItemType Directory -Force -Path (Join-Path $Output "work\$Arch")).FullName
    $payload = Join-Path $work 'payload'
    if (Test-Path -LiteralPath $payload) { Remove-Item -LiteralPath $payload }
    [BaseDeck.SetupFile.Payload]::Pack((Join-Path $folder 'BaseDeck'), $payload)
    Set-Content -LiteralPath "$payload.sha256" -Encoding Ascii -Value (Get-FileHash -LiteralPath $payload -Algorithm SHA256).Hash.ToLowerInvariant()
    Invoke-Dotnet build $setupProject -t:Rebuild -c Release -v quiet --nologo -o (Join-Path $work 'setup') "-p:Payload=$payload" "-p:For=$Arch"
    $toSign = (New-Item -ItemType Directory -Force -Path (Join-Path $Output 'unsigned\setup')).FullName
    Copy-Item -LiteralPath (Join-Path $work 'setup\BaseDeck-setup.exe') -Destination (Join-Path $toSign "BaseDeck-$version$(Get-Suffix $Arch)-setup.exe")
    Remove-Item -LiteralPath $payload, "$payload.sha256"
}

# ---- 3. The setup files as they came back, and the checksums -------------------------------------

function Complete-Release {
    foreach ($setup in Get-ChildItem -LiteralPath (Join-Path $Output 'unsigned\setup') -Filter *.exe) {
        if ($Signed) { Copy-Signed (Join-Path $Signed $setup.Name) (Join-Path $files $setup.Name) }
        else { Copy-Item -LiteralPath $setup.FullName -Destination $files }
    }
    $sums = Get-ChildItem -LiteralPath $files -File | Where-Object Name -ne 'SHA256SUMS.txt' | Sort-Object Name | Get-FileHash -Algorithm SHA256 |
        ForEach-Object { "$($_.Hash.ToLowerInvariant())  $(Split-Path $_.Path -Leaf)" }
    # For sha256sum too, which wants plain line ends.
    [IO.File]::WriteAllText((Join-Path $files 'SHA256SUMS.txt'), ($sums -join "`n") + "`n")
    Get-ChildItem -LiteralPath $files -File | ForEach-Object { '{0,-42} {1,8:N1} MB' -f $_.Name, ($_.Length / 1MB) }
}

if ($Stage -in 'All', 'Program') {
    $runtime = Get-Property 'BundledNETCoreAppPackageVersion'
    if ([version]($runtime -split '-')[0] -lt $minimumRuntime) {
        throw "This PC's .NET SDK would put .NET $runtime into the downloads, but $minimumRuntime is the oldest allowed. Install the newest .NET 10 SDK: https://dotnet.microsoft.com/download/dotnet/10.0"
    }
    foreach ($a in $Architecture) { New-Program $a }
}
if ($Stage -in 'All', 'Setup') { foreach ($a in Get-ChildItem -LiteralPath $program -Directory) { New-Setup $a.Name } }
if ($Stage -in 'All', 'Finish') { Complete-Release }
