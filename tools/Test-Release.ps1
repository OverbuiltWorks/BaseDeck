#Requires -Version 5.1
<#
.SYNOPSIS
  Tries a setup file: installs, starts, updates, uninstalls, and checks that nothing is left. Nothing real is touched.

.DESCRIPTION
  Everything runs with --demo: a simulated headset, no registry, and all folders inside a new temporary folder, which this
  script makes and removes. The Start menu, the installed apps and an installed BaseDeck are neither read nor changed.

.EXAMPLE
  .\tools\Test-Release.ps1 -Setup .\release\1.1.0\files\BaseDeck-1.1.0-setup.exe
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Setup)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'
$Setup = (Resolve-Path -LiteralPath $Setup).ProviderPath
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo($Setup).ProductVersion
$temp = Join-Path ([IO.Path]::GetTempPath()) "BaseDeck-test-$([guid]::NewGuid().ToString('N'))"
[void](New-Item -ItemType Directory -Path $temp)
$old = $env:TEMP, $env:TMP
$started = @()
function Assert($Condition, [string]$What) { if (-not $Condition) { throw "Not as expected: $What" }; Write-Host "ok  $What" }
function Start-Program([string]$File, [string[]]$Options) {
    # Not Start-Process: that asks "do you want to run this file?" about the download marked below, and nobody is there to answer.
    $p = [Diagnostics.Process]::Start((New-Object Diagnostics.ProcessStartInfo -Property @{ FileName = $File; Arguments = "$Options"; UseShellExecute = $false }))
    $script:started += $p
    $p
}
function Start-Quiet([string]$File, [string[]]$Options, [int]$Seconds = 120) {
    $p = Start-Program $File $Options
    if (-not $p.WaitForExit($Seconds * 1000)) { throw "$(Split-Path $File -Leaf) $Options didn't finish within $Seconds seconds." }
    $p.ExitCode
}
function Wait-Until([scriptblock]$Condition, [int]$Seconds = 60) {
    for ($clock = [Diagnostics.Stopwatch]::StartNew(); $clock.Elapsed.TotalSeconds -lt $Seconds; Start-Sleep -Milliseconds 100) { if (& $Condition) { return $true } }
    $false
}
function Get-Running { Get-Process -Name BaseDeck* | Where-Object { $_.Path -like "*\$(Split-Path $temp -Leaf)\*" } }
function Test-Marked([string]$File) { [bool](Get-Item -LiteralPath $File -Stream Zone.Identifier -ErrorAction SilentlyContinue) }

try {
    # The programs started below get this as their temporary folder, and the demo keeps everything there.
    $env:TEMP = $env:TMP = $temp
    $demo = Join-Path $temp 'BaseDeck-demo'
    $installed = Join-Path $demo 'Programs\BaseDeck\BaseDeck.exe'
    $desktop = Join-Path $demo 'Desktop\BaseDeck.lnk'
    $shortcut = Join-Path $demo 'Start Menu\BaseDeck.lnk'

    # As it comes from a browser: with the mark that says so.
    $download = Join-Path $temp (Split-Path $Setup -Leaf)
    Copy-Item -LiteralPath $Setup -Destination $download
    Set-Content -LiteralPath $download -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3"

    # Traps beside it, as another download could be: wrong files with the names of Windows' own libraries (copies of a harmless one).
    foreach ($trap in 'cabinet', 'cryptsp', 'cryptbase', 'version', 'uxtheme', 'profapi') { Copy-Item -LiteralPath "$env:SystemRoot\System32\winmm.dll" -Destination (Join-Path $temp "$trap.dll") }

    $clock = [Diagnostics.Stopwatch]::StartNew()
    Assert ((Start-Quiet $download '--demo', '--quiet') -eq 0) "installs without questions ($([int]$clock.Elapsed.TotalSeconds) s)"
    Assert ((Test-Path -LiteralPath $installed) -and (Test-Path -LiteralPath $desktop) -and -not (Test-Path -LiteralPath $shortcut)) 'program and Desktop shortcut are there (Start menu unchecked by default)'
    Assert ([Diagnostics.FileVersionInfo]::GetVersionInfo($installed).ProductVersion -eq $version) "version $version, the same in the setup file and in the program"
    Assert (-not (Test-Marked $installed) -and -not (Test-Marked "$(Split-Path $installed)\BaseDeck.dll")) 'installed files are not marked as downloaded'
    Assert (-not (Get-ChildItem -LiteralPath $temp -Filter 'BaseDeck-setup-*')) 'the setup file cleaned up'

    $run = Start-Program $installed '--demo', '--minimized'
    Assert (Wait-Until { (Get-ChildItem -LiteralPath $demo -Filter 'headset-before-*.json') }) 'it starts and finds the simulated headset'
    Remove-Item -Path (Join-Path $demo 'headset-before-*.json')   # it is made again when the program is ready
    Assert ((Start-Quiet $download '--demo', '--quiet') -eq 0) 'installs again over the running program'
    Assert ($run.WaitForExit(20000)) 'which was closed for it'

    # A silent update must not leave the user without the program. With administrator rights it isn't started again.
    $admin = (New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if ($admin) { [void](Start-Program $installed '--demo', '--minimized') }
    Assert (Wait-Until { (Get-ChildItem -LiteralPath $demo -Filter 'headset-before-*.json') }) 'and runs again afterwards'
    Assert (@(Get-Running).Count -eq 1) 'once'

    # The installer takes a free name for "it has closed", and then moves the files away: a process that hadn't ended yet could crash.
    $run = @(Get-Running)[0]
    $name = 'BaseDeck.Demo.' + $demo.Replace('\', '/')
    $running = [Threading.Mutex]::OpenExisting($name); $running.Dispose()
    $quit = [Threading.EventWaitHandle]::OpenExisting("$name.Quit"); [void]$quit.Set(); $quit.Dispose()
    for ($closed = $false; -not $closed; ) { try { $running = [Threading.Mutex]::OpenExisting($name); $running.Dispose() } catch [Threading.WaitHandleCannotBeOpenedException] { $closed = $true; $ended = $run.HasExited } }
    Assert $ended 'when it is closed, its name is free only after its process has ended'
    Remove-Item -Path (Join-Path $demo 'headset-before-*.json')
    [void](Start-Program $installed '--demo', '--minimized')
    Assert (Wait-Until { (Get-ChildItem -LiteralPath $demo -Filter 'headset-before-*.json') }) 'it starts once more'
    Assert ((Start-Quiet $installed '--demo', '--uninstall', '--quiet') -eq 0) 'uninstalls while it runs'
    Assert (Wait-Until { -not (Get-Running) } 20) 'which was closed for it too'
    Assert (Wait-Until { -not (Get-ChildItem -LiteralPath (Join-Path $demo 'Programs') -Force) }) 'no program files are left'
    Assert (-not (Test-Path -LiteralPath $desktop) -and -not (Test-Path -LiteralPath $shortcut)) 'no shortcuts are left'
    $log = Join-Path $demo 'error.log'
    Assert (-not (Test-Path -LiteralPath $log)) "no errors were logged$(if (Test-Path -LiteralPath $log) { ":`n" + (Get-Content -LiteralPath $log -Raw) })"
    Assert (Get-ChildItem -LiteralPath $demo -Filter 'headset-before-*.json') 'the backup of the headset was kept: only the user deletes data'

    # A damaged download must not install anything.
    $bytes = [IO.File]::ReadAllBytes($Setup)
    $bytes[[int]($bytes.Length / 2)] = $bytes[[int]($bytes.Length / 2)] -bxor 1
    $damaged = Join-Path $temp 'damaged.exe'
    [IO.File]::WriteAllBytes($damaged, $bytes)
    Assert ((Start-Quiet $damaged '--demo', '--quiet') -eq 1) 'a damaged download is refused'
    Assert ((Get-Content -LiteralPath (Join-Path $temp 'BaseDeck-setup.log') -Raw) -match 'damaged or incomplete') 'and says why'
    Assert (-not (Test-Path -LiteralPath $installed)) 'and installs nothing'
    Write-Host 'The setup file works.'
}
catch {
    # What the programs wrote down goes away with the folder.
    foreach ($log in (Join-Path $temp 'BaseDeck-setup.log'), (Join-Path $temp 'BaseDeck-demo\error.log')) { if (Test-Path -LiteralPath $log) { Write-Host "$(Split-Path $log -Leaf):`n$(Get-Content -LiteralPath $log -Raw)" } }
    throw
}
finally {
    $env:TEMP, $env:TMP = $old
    foreach ($p in $started) { if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force } }
    Get-Running | Stop-Process -Force
    # The uninstaller's helper lives in this folder for a few seconds more.
    for ($i = 0; $i -lt 80 -and (Test-Path -LiteralPath $temp); $i++) { try { Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction Stop } catch { Start-Sleep -Milliseconds 250 } }
}
