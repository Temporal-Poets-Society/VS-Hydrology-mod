# The registry against one game install: builds the mod and this test against -Game, then runs it there.
# -Record writes that version's IL hashes; use it only after the changed bodies were read (tests\KIT.md).
param(
    [string] $Game = $(if ($env:VINTAGE_STORY) { $env:VINTAGE_STORY } else { Join-Path $env:APPDATA 'Vintagestory-1.23.0-pre.5' }),
    [switch] $Record
)
$ErrorActionPreference = 'Stop'
$Game = (Resolve-Path -LiteralPath $Game).Path
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
& dotnet build (Join-Path $root 'Hydrology.csproj') -c Debug -nologo -v:q "-p:VintageStoryPath=$Game"
if ($LASTEXITCODE -ne 0) { Write-Host 'Mod build failed'; exit 2 }
& dotnet build (Join-Path $PSScriptRoot 'RegistryTests.csproj') -c Debug -nologo -v:q "-p:VintageStoryPath=$Game"
if ($LASTEXITCODE -ne 0) { Write-Host 'Registry build failed'; exit 2 }
$testArgs = @('-Game', $Game)
if ($Record) { $testArgs += '-Record' }
& dotnet (Join-Path $PSScriptRoot 'bin/Debug/net8.0/RegistryTests.dll') @testArgs
exit $LASTEXITCODE
