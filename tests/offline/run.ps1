# -Probe <file>: also write the probe's hashes per named case (K1); compare two files with Compare-Probe.ps1
param([string] $Probe)
$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$runRoot = Join-Path $projectRoot 'testruns/issue20'
New-Item -ItemType Directory -Force -Path $runRoot | Out-Null
$names = @('APPDATA', 'DOTNET_CLI_HOME', 'NUGET_PACKAGES', 'DOTNET_CLI_TELEMETRY_OPTOUT', 'DOTNET_GENERATE_ASPNET_CERTIFICATE', 'DOTNET_ADD_GLOBAL_TOOLS_TO_PATH')
$saved = @{}
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
try {
    # No user NuGet settings or caches are needed: this project has no package dependencies.
    $env:APPDATA = Join-Path $runRoot 'appdata'
    $env:DOTNET_CLI_HOME = Join-Path $runRoot 'dotnet'
    # (SU-0015) a first run in a new DOTNET_CLI_HOME otherwise adds <that folder>\.dotnet\tools to the user's Windows PATH for good
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
    $env:NUGET_PACKAGES = Join-Path $runRoot 'packages'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $config = Join-Path $runRoot 'NuGet.Config'
    Set-Content -LiteralPath $config -Value '<configuration><packageSources><clear /></packageSources></configuration>'
    $project = Join-Path $PSScriptRoot 'Issue20.csproj'
    & dotnet restore $project --configfile $config
    if ($LASTEXITCODE -ne 0) { throw 'Offline restore failed' }
    & dotnet build $project -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Offline build failed' }
    $probeArgs = @()
    if ($Probe) { $probeArgs = @('--probe', $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Probe)) }
    & dotnet (Join-Path $PSScriptRoot 'bin/Release/net8.0/Issue20.dll') @probeArgs
    $testExit = $LASTEXITCODE
    if ($testExit -ne 0) { throw "Offline tests failed (exit $testExit)" }
} finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
}
