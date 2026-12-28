# K1: compare two probe files (run.ps1 -Probe). A line is "<case>\t<old hash>[\t<extended hash>]"; the extended column
# is compared only when both files have it. Prints each case that differs, with the columns that differ, or that only one
# file has; exit 1 if any, 2 if a file cannot be read.
# -Added <names>: the cases a fix declares new (comma-separated or an array). Then the common cases must be equal and the
# cases found only in B must be exactly these names; a case only in A, an unlisted new case or a listed one missing fails.
param([Parameter(Mandatory)] [string] $A, [Parameter(Mandatory)] [string] $B, [string[]] $Added = @())
$ErrorActionPreference = 'Stop'
trap { Write-Output "FAILED: $_"; exit 2 }
function Read-Probe([string] $path) {
    $map = [System.Collections.Generic.Dictionary[string, string[]]]::new()  # case-sensitive, in file order
    foreach ($line in Get-Content -LiteralPath $path) { $parts = $line -split "`t"; $map[$parts[0]] = @($parts | Select-Object -Skip 1) }
    ,$map  # (the comma keeps PowerShell from unrolling the dictionary)
}
# a single "a,b" argument (as powershell -File passes it) is split too
$declared = [System.Collections.Generic.HashSet[string]]::new()
foreach ($item in $Added) { foreach ($n in $item -split ',') { if ($n.Trim()) { [void]$declared.Add($n.Trim()) } } }
$left = Read-Probe $A
$right = Read-Probe $B
$diff = 0
foreach ($name in $left.Keys) {
    if (-not $right.ContainsKey($name)) { Write-Output "DIFF $name (only in $A)"; $diff++; continue }
    if ($declared.Contains($name)) { Write-Output "DIFF $name (declared added, but also in $A)"; $diff++ }
    $l = $left[$name]; $r = $right[$name]
    $cols = @()
    if ($l[0] -cne $r[0]) { $cols += 'old' }
    if ($l.Count -gt 1 -and $r.Count -gt 1 -and $l[1] -cne $r[1]) { $cols += 'extended' }
    if ($cols.Count -gt 0) { Write-Output "DIFF $name ($($cols -join ', '))"; $diff++ }
}
$new = 0
foreach ($name in $right.Keys) {
    if ($left.ContainsKey($name)) { continue }
    if ($declared.Contains($name)) { Write-Output "ADDED $name"; $new++ }
    else { Write-Output "DIFF $name (only in $B)"; $diff++ }
}
foreach ($name in $declared) { if (-not $right.ContainsKey($name)) { Write-Output "DIFF $name (declared added, missing from $B)"; $diff++ } }
Write-Output "$($left.Count) and $($right.Count) cases; $diff differ; $new added of $($declared.Count) declared"
if ($diff -gt 0) { exit 1 }
