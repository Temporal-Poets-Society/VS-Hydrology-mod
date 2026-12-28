# K2, byte identity (plan 2026-12-11 section 2): builds two revisions from git archive copies and compares Hydrology.dll.
# Prints IDENTICAL (exit 0) or DIFFERENT (exit 1); a failed build exits 2. Both build against -Game
# (default VINTAGE_STORY or %APPDATA%\Vintagestory-1.23.0-pre.5), whatever their own csproj defaults to. The copies go under C:\VS mods\work\hy-kit and are removed afterwards.
param(
    [Parameter(Mandatory)] [string] $Base,
    [Parameter(Mandatory)] [string] $Candidate,
    [string] $Game = $(if ($env:VINTAGE_STORY) { $env:VINTAGE_STORY } else { Join-Path $env:APPDATA 'Vintagestory-1.23.0-pre.5' }),
    [string] $WorkRoot = 'C:\VS mods\work\hy-kit'
)
$ErrorActionPreference = 'Stop'
trap { Write-Output "FAILED: $_"; exit 2 }
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$root = Join-Path $WorkRoot ('compare-build-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))

function Build-Rev([string] $rev, [string] $name) {
    $dir = Join-Path $root $name
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $tar = Join-Path $root "$name.tar"
    & git -C $repo archive --format=tar -o $tar $rev
    if ($LASTEXITCODE -ne 0) { throw "git archive $rev failed" }
    & (Join-Path $env:SystemRoot 'System32\tar.exe') -xf $tar -C $dir
    if ($LASTEXITCODE -ne 0) { throw "tar of $rev failed" }
    # PathMap keeps the folder name out of the assembly, so only the source decides the bytes
    & dotnet build (Join-Path $dir 'Hydrology.csproj') -c Debug -p:DebugType=none "-p:VintageStoryPath=$Game" "-p:PathMap=$dir=/src/" -nologo -v:q | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "build of $rev failed" }
    $dll = Join-Path $dir 'bin\Debug\mod\Hydrology.dll'
    $sha = (Get-FileHash -Algorithm SHA256 -LiteralPath $dll).Hash
    Write-Host ("{0,-10} {1}  {2}" -f $name, $sha, $rev)
    $sha
}

try {
    $a = Build-Rev $Base 'base'
    $b = Build-Rev $Candidate 'candidate'
} catch {
    Write-Output "FAILED: $_"; $failed = $true
} finally {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
if ($failed) { exit 2 }
if ($a -eq $b) { Write-Output 'IDENTICAL'; exit 0 }
Write-Output 'DIFFERENT'; exit 1
