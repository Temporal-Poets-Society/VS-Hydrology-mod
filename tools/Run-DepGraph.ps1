# K3, size and cycle numbers (plan 2026-12-11 section 2): runs Earth's tools/DepGraph from a pinned Earth commit on this
# repository and prints five numbers beside tests/depgraph-baseline.json. It reports; it does not enforce: exit 0, unless
# the tool cannot run or reports a problem not listed in depgraph.config.json's expectedConditionals (exit 2).
param(
    [string] $Earth = 'C:\VS mods\Earth',
    [string] $EarthCommit = 'ec05cfd4',
    [string] $WorkRoot = 'C:\VS mods\work\hy-kit'
)
$ErrorActionPreference = 'Stop'
# every failure of the tool or the script exits 2 (exit 1 is never used)
trap { Write-Output "FAILED: $_"; exit 2 }
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$toolDir = Join-Path $WorkRoot 'depgraph-tool'
$outDir = Join-Path $WorkRoot 'depgraph-out'
$config = Join-Path $repo 'depgraph.config.json'

foreach ($d in @($toolDir, $outDir)) { if (Test-Path -LiteralPath $d) { Remove-Item -LiteralPath $d -Recurse -Force } }
New-Item -ItemType Directory -Force -Path $toolDir | Out-Null
$tar = Join-Path $WorkRoot 'depgraph-tool.tar'
& git -C $Earth archive --format=tar -o $tar $EarthCommit tools/DepGraph
if ($LASTEXITCODE -ne 0) { throw "git archive of Earth $EarthCommit tools/DepGraph failed" }
& (Join-Path $env:SystemRoot 'System32\tar.exe') -xf $tar -C $toolDir
if ($LASTEXITCODE -ne 0) { throw 'tar failed' }
Remove-Item -LiteralPath $tar

$game = if ($env:VINTAGE_STORY) { $env:VINTAGE_STORY } else { Join-Path $env:APPDATA 'Vintagestory-1.23.0-pre.5' }
# (Windows PowerShell turns the tool's stderr into errors; read it as text)
$ErrorActionPreference = 'Continue'
$output = & dotnet run -c Release --project (Join-Path $toolDir 'tools\DepGraph\DepGraph.csproj') -- $repo --config $config --game $game --out $outDir 2>&1
$toolExit = $LASTEXITCODE
$ErrorActionPreference = 'Stop'
$output | ForEach-Object { "$_" } | Where-Object { $_ -notmatch '^PROBLEM |^FAIL: problems' } | Write-Output
if ($toolExit -ne 0 -and $toolExit -ne 1) { Write-Output "DepGraph failed (exit $toolExit)"; exit 2 }

# the tool exits 1 on any #if; the expected ones are counted per file and directive, not by line, so moved lines still match
$prefix = 'PROBLEM conditional compilation, which the tool does not evaluate (it parses without symbols): '
$expected = @{}
foreach ($e in @((Get-Content -Raw -LiteralPath $config | ConvertFrom-Json).expectedConditionals)) { $expected["$($e.file) $($e.directive)"] = [int] $e.count }
$problems = @($output | ForEach-Object { "$_" } | Where-Object { $_ -like 'PROBLEM *' })
$unexpected = @($problems | Where-Object { -not $_.StartsWith($prefix) })
$seen = @{}
$lines = @{}
foreach ($p in $problems | Where-Object { $_.StartsWith($prefix) }) {
    if ($p.Substring($prefix.Length) -notmatch '^(?<file>.+):\d+ (?<directive>.+)$') { $unexpected += $p; continue }
    $key = "$($Matches.file) $($Matches.directive)"
    $seen[$key] = 1 + [int] $seen[$key]
    $lines[$key] = @($lines[$key]) + $p
}
foreach ($key in $seen.Keys) {
    $allowed = if ($expected.ContainsKey($key)) { $expected[$key] } else { 0 }
    if ($seen[$key] -gt $allowed) { $unexpected += "$($seen[$key]) of '$key', $allowed expected: " + (@($lines[$key] | Where-Object { $_ }) -join '; ') }
}
foreach ($key in $expected.Keys) {
    $n = [int] $seen[$key]
    if ($n -lt $expected[$key]) { Write-Output "NOTE $n of '$key', $($expected[$key]) expected: lower the count in depgraph.config.json" }
}
foreach ($p in $unexpected) { Write-Output "UNEXPECTED $p" }
if ($unexpected.Count -gt 0 -or ($toolExit -eq 1 -and $problems.Count -eq 0)) { Write-Output 'DepGraph reported problems outside the expected list'; exit 2 }

$all = (Get-Content -Raw -LiteralPath (Join-Path $outDir 'depgraph.json') | ConvertFrom-Json).All
$base = Get-Content -Raw -LiteralPath (Join-Path $repo 'tests\depgraph-baseline.json') | ConvertFrom-Json
$rows = @(
    @('TypesOver800', $all.BigTypes, 'types over 800 lines'),
    @('LargestCycleTypes', $all.LargestComponent, 'largest cycle, types'),
    @('LargestCycleLines', $all.LargestComponentLines, 'largest cycle, lines'),
    @('Edges', $all.Edges, 'edges'),
    @('LinesInTypes', $all.TypeLines, 'lines in types')
)
Write-Output ''
Write-Output ('{0,-22} {1,9} {2,9} {3,7}' -f 'number', 'baseline', 'now', 'change')
foreach ($r in $rows) {
    $b = $base.($r[0]); $n = $r[1]
    Write-Output ('{0,-22} {1,9} {2,9} {3,7}' -f $r[2], $b, $n, ('{0:+#;-#;0}' -f ($n - $b)))
}
exit 0
