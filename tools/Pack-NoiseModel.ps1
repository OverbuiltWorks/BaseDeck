<#
.SYNOPSIS
  Makes src\BaseDeck\Sound\noise-model.bin out of rnn_data.c from RNNoise v0.1.
.DESCRIPTION
  Only needed to check or repeat how that file was made. rnn_data.c is at
  https://raw.githubusercontent.com/xiph/rnnoise/v0.1/src/rnn_data.c (BSD licence, see THIRD-PARTY-NOTICES.txt).
  The fifteen arrays of signed bytes are written one after the other, in the order they have in the C file.
.EXAMPLE
  .\tools\Pack-NoiseModel.ps1 -Source C:\Temp\rnn_data.c
#>
param([Parameter(Mandatory)][string]$Source, [string]$Output)
$ErrorActionPreference = 'Stop'
if (-not $Output) { $Output = Join-Path $PSScriptRoot '..\src\BaseDeck\Sound\noise-model.bin' }

$expected = 'F0CDB52B30501AAB489F90FEDBC7A023C719D91B337DB2DA7F26FC3036556B95'
$hash = (Get-FileHash -LiteralPath $Source -Algorithm SHA256).Hash
if ($hash -ne $expected) { throw "This is not rnn_data.c from RNNoise v0.1: its SHA-256 is $hash." }

$bytes = [System.Collections.Generic.List[byte]]::new()
$text = [System.IO.File]::ReadAllText((Resolve-Path -LiteralPath $Source))
foreach ($m in [regex]::Matches($text, 'static const rnn_weight (\w+)\[(\d+)\] = \{([^}]*)\}')) {
    $values = [regex]::Matches($m.Groups[3].Value, '-?\d+')
    if ($values.Count -ne [int]$m.Groups[2].Value) { throw "$($m.Groups[1].Value) has $($values.Count) values instead of $($m.Groups[2].Value)." }
    foreach ($v in $values) { $bytes.Add([byte]([int]$v.Value -band 255)) }
}
if ($bytes.Count -ne 87503) { throw "Found $($bytes.Count) values instead of 87503." }
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
[System.IO.File]::WriteAllBytes($Output, $bytes.ToArray())
"$($bytes.Count) bytes written to $Output, SHA-256 $((Get-FileHash -LiteralPath $Output -Algorithm SHA256).Hash)"
