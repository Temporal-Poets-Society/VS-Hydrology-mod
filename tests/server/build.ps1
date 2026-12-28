# Builds the server test helpers (wateraudit, fakeriverquery, fakecylinder, reverttest) against one game install.
# With -Tag each goes to <helper>\bin\<Tag>\mod (mkrun.py: GAME_TAG=<Tag>), so builds for several games sit side by side;
# without it, to <helper>\bin\mod as before. Exit 2 on a failed build.
param(
    [string] $Game = $(if ($env:VINTAGE_STORY) { $env:VINTAGE_STORY } else { Join-Path $env:APPDATA 'Vintagestory-1.23.0-pre.5' }),
    [string] $Tag = '',
    [string[]] $Helpers = @('wateraudit', 'fakeriverquery', 'fakecylinder', 'reverttest')
)
$ErrorActionPreference = 'Stop'
$Game = (Resolve-Path -LiteralPath $Game).Path
foreach ($h in $Helpers) {
    $proj = Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot $h) -Filter '*.csproj' | Select-Object -First 1
    if (-not $proj) { Write-Host "no project in $h"; exit 2 }
    & dotnet build $proj.FullName -c Release -nologo -v:q "-p:VintageStoryPath=$Game" "-p:GameTag=$Tag"
    if ($LASTEXITCODE -ne 0) { Write-Host "$h did not build against $Game"; exit 2 }
    $out = if ($Tag) { Join-Path $PSScriptRoot "$h\bin\$Tag\mod" } else { Join-Path $PSScriptRoot "$h\bin\mod" }
    Write-Host "$h -> $out"
}
exit 0
