[CmdletBinding()]
param(
    [ValidateSet('all', 'unit', 'regression')]
    [string]$Suite = 'all',
    [string]$Filter,
    [switch]$List,
    [string]$Results = '.build/test-results.json',
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'
$previousCliHome = $env:DOTNET_CLI_HOME
$previousPackages = $env:NUGET_PACKAGES
$previousTelemetry = $env:DOTNET_CLI_TELEMETRY_OPTOUT
$exitCode = 2
Push-Location -LiteralPath $PSScriptRoot
try {
    # Keep SDK state local and avoid background build servers in restricted environments.
    if ([string]::IsNullOrWhiteSpace($env:DOTNET_CLI_HOME)) {
        # Changing CLI_HOME also changes NuGet's default cache. Preserve the user's existing cache.
        if ([string]::IsNullOrWhiteSpace($env:NUGET_PACKAGES)) {
            $env:NUGET_PACKAGES = Join-Path ([Environment]::GetFolderPath('UserProfile')) '.nuget/packages'
        }
        $env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot '.build/dotnet'
    }
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $project = Join-Path $PSScriptRoot 'WhatIfGa.Tests/WhatIfGa.Tests.csproj'
    $buildArguments = @('build', $project, '--nologo', '--verbosity', 'minimal', '--disable-build-servers', '-m:1', '-p:UseSharedCompilation=false')
    if ($NoRestore) { $buildArguments += '--no-restore' }
    & dotnet @buildArguments
    $exitCode = $LASTEXITCODE
    if ($exitCode -eq 0) {
        $testArguments = @('run', '--project', $project, '--no-build', '--no-restore', '--', '--suite', $Suite)
        if ($Filter) { $testArguments += @('--filter', $Filter) }
        if ($List) { $testArguments += '--list' }
        elseif ($Results) { $testArguments += @('--results', $Results) }
        & dotnet @testArguments
        $exitCode = $LASTEXITCODE
    }
}
finally {
    Pop-Location
    $env:DOTNET_CLI_HOME = $previousCliHome
    $env:NUGET_PACKAGES = $previousPackages
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = $previousTelemetry
}
exit $exitCode
