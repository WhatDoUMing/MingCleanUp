[CmdletBinding()]
param([switch]$Capture)

$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $project
try {
    $env:DOTNET_NOLOGO = '1'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
    $private = Join-Path $project '.tools\dotnet'
    if (Test-Path -LiteralPath (Join-Path $private 'dotnet.exe')) {
        $env:DOTNET_ROOT = $private
        $env:DOTNET_CLI_HOME = Join-Path $project '.tools\home'
        $env:NUGET_PACKAGES = Join-Path $project '.tools\packages'
        $env:Path = "$private;$env:Path"
    }
    dotnet build MingCleanUp.slnx -c Release --nologo -v:minimal
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }

    $suites = [ordered]@{
        Analysis = 'MingCleanUp.Analysis.Tests'
        Services = 'MingCleanUp.Tests'
        Review = 'ReviewChecks'
        Ui = 'MingCleanUp.UiTests'
    }
    foreach ($key in $suites.Keys) {
        $base = Join-Path $project "tests\$key\bin\Release\net10.0-windows"
        $program = Join-Path $base ($suites[$key] + '.dll')
        $options = @()
        if ($Capture -and $key -eq 'Review') { $options = @('--capture') }
        Write-Host "[$key]"
        dotnet $program @options
        if ($LASTEXITCODE -ne 0) { throw "$key checks failed." }
    }
    Write-Host '[Recorder]'
    & (Join-Path $project 'tests\Recorder\Check.ps1')
    Write-Host '[CLI]'
    & (Join-Path $project 'tests\Cli\Check.ps1')
    $services = Join-Path $project 'tests\Services\bin\Release\net10.0-windows\MingCleanUp.Tests.dll'
    $cli = Join-Path $project 'src\Cli\bin\Release\net10.0-windows\MingCleanUp.Cli.dll'
    dotnet $services --handoff-cli $cli
    if ($LASTEXITCODE -ne 0) { throw 'Chat CLI handoff failed.' }
    Write-Host 'All six suites passed.'
} finally {
    Pop-Location
}
