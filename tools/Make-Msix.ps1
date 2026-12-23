#Requires -Version 5.1
<#
.SYNOPSIS
  Makes the package for the Microsoft Store from the program that Make-Release.ps1 built. Installs and uploads nothing.

.DESCRIPTION
  Needs the Windows SDK (makeappx.exe and makepri.exe). The package isn't signed: the Store does that.
  Identity, Publisher and PublisherName come from Partner Center > your app > Product identity, exactly as they are there.
  Without them the package is good enough to look at, but the Store won't take it. See docs/store.md.

.EXAMPLE
  .\tools\Make-Msix.ps1 -Program .\release\1.1.0\program -Output .\release\1.1.0-store
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Program,
    [Parameter(Mandatory)][string]$Output,
    [string]$Identity = 'PARTNER.CENTER.NAME',
    [string]$Publisher = 'CN=00000000-0000-0000-0000-000000000000',
    [string]$PublisherName = 'PUBLISHER'
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$Program = (Resolve-Path -LiteralPath $Program).ProviderPath
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
if (Test-Path -LiteralPath $Output) { throw "$Output already exists. Choose a new folder." }

$sdk = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\10.*\x64\makeappx.exe" -ErrorAction SilentlyContinue | Sort-Object { [version]$_.Directory.Parent.Name } | Select-Object -Last 1
if (-not $sdk) { throw 'makeappx.exe was not found. Install the Windows SDK: https://developer.microsoft.com/windows/downloads/windows-sdk/' }
function Invoke-Sdk([string]$Tool) {
    $text = & (Join-Path $sdk.DirectoryName $Tool) @args
    if ($LASTEXITCODE -ne 0) { throw "$Tool $($args[0]) failed:`n$(($text -join "`n").Replace("`0", ''))" }
}

# ---- Pictures, all drawn from the app's own icon --------------------------------------------------

Add-Type -AssemblyName System.Drawing
function Get-LargestIcon {
    # The largest picture in the .ico is a PNG; .NET's own Icon class doesn't read those.
    $b = [IO.File]::ReadAllBytes((Join-Path $root 'src\BaseDeck\Assets\BaseDeck.ico'))
    $best = 0..([BitConverter]::ToUInt16($b, 4) - 1) | ForEach-Object { 6 + 16 * $_ } | Sort-Object { [BitConverter]::ToInt32($b, $_ + 8) } | Select-Object -Last 1
    $data = New-Object IO.MemoryStream(, $b[[BitConverter]::ToInt32($b, $best + 12)..([BitConverter]::ToInt32($b, $best + 12) + [BitConverter]::ToInt32($b, $best + 8) - 1)])
    New-Object Drawing.Bitmap $data
}
function New-Logo([string]$Name, [int]$Width, [int]$Height, [double]$Part) {
    # The icon in the middle, on nothing. $Part: how much of the height it takes.
    $to = New-Object Drawing.Bitmap $Width, $Height
    $g = [Drawing.Graphics]::FromImage($to)
    $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
    $size = [int]($Height * $Part)
    $edge = New-Object Drawing.Imaging.ImageAttributes
    $edge.SetWrapMode('TileFlipXY')   # or the outermost pixels get darker
    $g.DrawImage($icon, (New-Object Drawing.Rectangle ([int](($Width - $size) / 2)), ([int](($Height - $size) / 2)), $size, $size), 0, 0, $icon.Width, $icon.Height, 'Pixel', $edge)
    $g.Dispose()
    $to.Save((Join-Path $assets "$Name.png"), [Drawing.Imaging.ImageFormat]::Png)
    $to.Dispose()
}

$icon = Get-LargestIcon
$assets = (New-Item -ItemType Directory -Path (Join-Path $Output 'work\pictures\Assets')).FullName
foreach ($scale in 100, 125, 150, 200, 400) {
    function Get-Scaled([int]$Pixels) { [int][Math]::Round($Pixels * $scale / 100, [MidpointRounding]::AwayFromZero) }
    New-Logo "StoreLogo.scale-$scale" (Get-Scaled 50) (Get-Scaled 50) 1
    New-Logo "Square44x44Logo.scale-$scale" (Get-Scaled 44) (Get-Scaled 44) 1
    New-Logo "Square150x150Logo.scale-$scale" (Get-Scaled 150) (Get-Scaled 150) 0.6
    New-Logo "Wide310x150Logo.scale-$scale" (Get-Scaled 310) (Get-Scaled 150) 0.6
}
# For the taskbar and lists; without the "unplated" ones Windows puts a coloured square behind the icon.
foreach ($size in 16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256) {
    foreach ($form in '', '_altform-unplated', '_altform-lightunplated') { New-Logo "Square44x44Logo.targetsize-$size$form" $size $size 1 }
}
$icon.Dispose()

# ---- One package per processor type, and the bundle with them -------------------------------------

$template = [IO.File]::ReadAllText((Join-Path $root 'packaging\msix\AppxManifest.xml'))
$packages = (New-Item -ItemType Directory -Path (Join-Path $Output 'packages')).FullName
foreach ($arch in Get-ChildItem -LiteralPath $Program -Directory) {
    $from = Join-Path $arch.FullName 'BaseDeck'
    $version = (Get-Item -LiteralPath (Join-Path $from 'BaseDeck.exe')).VersionInfo.ProductVersion
    $layout = Join-Path $Output "work\$($arch.Name)"
    Copy-Item -LiteralPath $from -Destination $layout -Recurse
    Remove-Item -LiteralPath (Join-Path $layout 'BaseDeck.files')   # only for the own installer
    Copy-Item -LiteralPath $assets -Destination $layout -Recurse
    $manifest = $template
    foreach ($v in @{ IDENTITY = $Identity; PUBLISHER = $Publisher; PUBLISHERNAME = $PublisherName; VERSION = $version; ARCHITECTURE = $arch.Name }.GetEnumerator()) {
        $manifest = $manifest.Replace("{{$($v.Key)}}", [Security.SecurityElement]::Escape($v.Value))
    }
    [IO.File]::WriteAllText((Join-Path $layout 'AppxManifest.xml'), $manifest)
    # The index that lets Windows pick the right picture size.
    $config = Join-Path $Output 'work\priconfig.xml'
    Invoke-Sdk makepri.exe createconfig /cf $config /dq en-us /pv 10.0.0 /o
    # One index instead of one per scale: those would need packages of their own.
    $xml = [xml][IO.File]::ReadAllText($config)
    $xml.resources.RemoveChild($xml.resources.packaging) | Out-Null
    $xml.Save($config)
    Invoke-Sdk makepri.exe new /pr (Split-Path $assets) /cf $config /in $Identity /of (Join-Path $layout 'resources.pri') /o
    Invoke-Sdk makeappx.exe pack /d $layout /p (Join-Path $packages "BaseDeck-$version-$($arch.Name).msix") /h SHA256 /o
}
$bundle = Join-Path $Output "BaseDeck-$version.msixbundle"
Invoke-Sdk makeappx.exe bundle /d $packages /p $bundle /bv "$version.0" /o
Get-Item -LiteralPath $bundle | ForEach-Object { '{0}: {1:N1} MB, for the Microsoft Store' -f $_.FullName, ($_.Length / 1MB) }
if ($Identity -eq 'PARTNER.CENTER.NAME') { Write-Warning 'Made without the identity from Partner Center: only to look at.' }
