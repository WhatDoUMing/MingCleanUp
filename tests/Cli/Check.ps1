[CmdletBinding()]
param([ValidateSet('Release','Debug')][string]$Configuration = 'Release')

$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$cli = Join-Path $project "src\Cli\bin\$Configuration\net10.0-windows\MingCleanUp.Cli.dll"
$parent = if ($env:MINGCLEANUP_SAMPLE_PARENT) { $env:MINGCLEANUP_SAMPLE_PARENT } else { Split-Path -Parent $project }
$parent = (Resolve-Path -LiteralPath $parent).Path
$fixture = Join-Path $parent ("mc-cli-" + [guid]::NewGuid().ToString("N") + " " + [char]0x660E)
$bytecode = Join-Path $fixture '__pycache__'
$backup = Join-Path $fixture 'private.bak'
$large = Join-Path $fixture 'sample folder.iso'
$cache = Join-Path $bytecode 'sample.cpython-312.pyc'
if (Test-Path -LiteralPath $fixture) { throw 'Fixture exists' }

function Invoke-AnalysisCli([string[]]$Arguments, [int]$ExitCode = 0) {
    $stdout = @(dotnet $cli @Arguments)
    if ($LASTEXITCODE -ne $ExitCode) { throw "Unexpected CLI exit code $LASTEXITCODE" }
    if ($stdout.Count -ne 1) { throw 'Expected a single JSON document on stdout' }
    $stdout[0] | ConvertFrom-Json
}

try {
    [void][IO.Directory]::CreateDirectory($bytecode)
    [IO.File]::WriteAllText($backup, 'synthetic-backup-only')
    [IO.File]::WriteAllText($cache, 'synthetic-cache-only')
    $before = (Get-FileHash -LiteralPath $backup).Hash
    $help = Invoke-AnalysisCli @('help')
    if (!$help.readOnly -or $help.schemaVersion -ne 1) { throw 'Unversioned help' }
    $schema = Invoke-AnalysisCli @('schema')
    if ($schema.properties.items.items.properties.tier.enum.Count -ne 3) { throw 'Suggestion schema mismatch' }
    Write-Host 'PASS    machine-readable discovery and analysis schema'
    $summary = Invoke-AnalysisCli @('scan', '--root', $fixture, '--json')
    $asText = $summary | ConvertTo-Json -Depth 8
    if (!$summary.readOnly -or $summary.scannedFiles -ne 2 -or $summary.items.Count -ne 2 -or
        $asText -match 'mc-cli-|private|sample|__pycache__|synthetic|[A-Z]:\\') { throw 'Unexpected default disclosure' }
    Write-Host 'PASS    local scan with no paths, names or contents by default'
    $page = Invoke-AnalysisCli @('scan', '--root', $fixture, '--limit', '1')
    $second = Invoke-AnalysisCli @('scan', '--root', $fixture, '--offset', '1', '--limit', '1')
    if ($page.nextOffset -ne 1 -or $second.nextOffset -or $page.items[0].format -eq $second.items[0].format) { throw 'Pagination' }
    $named = Invoke-AnalysisCli @('scan', '--root', $fixture, '--names', '--category', 'residue')
    if ($named.items.Count -ne 1 -or $named.items[0].name -ne 'private.bak' -or
        $named.items[0].limit -ne 'keep' -or $named.relativePaths) { throw 'Name opt-in or locked classification failed' }
    $paths = Invoke-AnalysisCli @('scan', '--root', $fixture, '--relative-paths', '--deep', '--category', 'cache')
    if (!$paths.deep -or $paths.relativePaths.F01 -ne '__pycache__\sample.cpython-312.pyc' -or
        $paths.items[0].limit -ne 'rebuild') { throw 'Relative paths, explicit deep scan or cache limit failed' }
    Write-Host 'PASS    pagination, filters, opt-in names and relative paths, review limits'
    foreach ($bad in @(@('delete', '--root', $fixture), @('scan', '--root', $fixture, '--apply'),
        @('scan', '--root', $fixture, '--limit', '2000000'), @('scan', '--root', $fixture, '--category', '5'),
        @('scan', '--root', '.'), @('scan', '--root', $project), @('scan', '--names'))) {
        $failure = Invoke-AnalysisCli $bad 2
        if ($failure.error -ne 'invalid_arguments') { throw 'Invalid command not rejected' }
    }
    if ($before -ne (Get-FileHash -LiteralPath $backup).Hash -or
        (Get-ChildItem -LiteralPath $fixture -Recurse -File -Force).Count -ne 2 -or
        [IO.File]::ReadAllText($cache) -ne 'synthetic-cache-only') { throw 'Sample changed' }
    Write-Host 'PASS    CLI refuses unsupported operations and protected scopes, fixtures unchanged'
    $stream = [IO.File]::Create($large)
    try { $stream.SetLength(2 * 1048576) } finally { $stream.Dispose() }
    $merged = Invoke-AnalysisCli @('scan', '--root', $fixture, '--category', 'projects', '--large-mib', '1')
    if ($merged.matched -ne 1 -or $merged.items[0].category -ne 'Large') { throw 'Project view did not include large files' }
    if ($Configuration -eq 'Release') {
        $out = @(& (Join-Path $project 'mingcleanup.cmd') scan --root "$fixture" --category projects --large-mib 1 2>&1)
        if ($LASTEXITCODE -ne 0 -or $out.Count -ne 1 -or ($out[0] | ConvertFrom-Json).matched -ne 1) {
            throw 'Command launcher output is not clean JSON'
        }
        Write-Host 'PASS    command launcher returns just JSON to external agents'
    }
} finally {
    if ((Split-Path -Parent $fixture) -eq $parent -and (Split-Path -Leaf $fixture) -match '^mc-cli-[a-f0-9]{32} \u660E$') {
        foreach ($item in @($cache, $backup, $large)) {
            if (Test-Path -LiteralPath $item -PathType Leaf) { Remove-Item -LiteralPath $item }
        }
        foreach ($dir in @($bytecode, $fixture)) {
            if (Test-Path -LiteralPath $dir -PathType Container) { [IO.Directory]::Delete($dir) }
        }
    }
}
