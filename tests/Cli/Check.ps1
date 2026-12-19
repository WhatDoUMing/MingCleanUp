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
$unknown = Join-Path $fixture 'private.unknown'
$large = Join-Path $fixture 'sample folder.iso'
$cache = Join-Path $bytecode 'sample.cpython-312.pyc'
$steamApps = Join-Path $fixture 'steamapps'
$common = Join-Path $steamApps 'common'
$game = Join-Path $common 'Game Sample'
$gameCache = Join-Path $game 'GPUCache'
$asset = Join-Path $game 'world.pak'
$render = Join-Path $gameCache 'cache.bin'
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
        @('scan', '--root', '.'), @('scan', '--root', $project), @('scan', '--names'),
        @('install', '--agent', 'unknown'), @('agent', 'use', 'codex', '--include-names'),
        @('agent', 'use', 'chat', '--allow-analysis'), @('agent', 'use', 'local', '--dry-run'),
        @('install', '--agent', 'auto', '--allow-analysis'), @('handoff', 'invalid', 'request'),
        @('agent', 'use', 'local', '--allow-analysis'), @('agent', 'use', 'dsh', '--api-key', 'test'),
        @('inventory', '--root', $fixture, '--limit', '2'), @('serve', '--root', $fixture, '--relative-paths'))) {
        $failure = Invoke-AnalysisCli $bad 2
        if ($failure.error -ne 'invalid_arguments') { throw 'Invalid command not rejected' }
    }
    if ($before -ne (Get-FileHash -LiteralPath $backup).Hash -or
        (Get-ChildItem -LiteralPath $fixture -Recurse -File -Force).Count -ne 2 -or
        [IO.File]::ReadAllText($cache) -ne 'synthetic-cache-only') { throw 'Sample changed' }
    Write-Host 'PASS    CLI refuses unsupported operations and protected scopes, fixtures unchanged'
    [IO.File]::WriteAllText($unknown, 'secret data')
    $catalog = Invoke-AnalysisCli @('inventory', '--root', $fixture)
    if (!$catalog.readOnly -or $catalog.schemaVersion -ne 2 -or $catalog.inventory.total -ne 3 -or $catalog.items.Count -ne 3 -or
        !($catalog.inventory.groups | Where-Object category -eq 'Other') -or
        ($catalog | ConvertTo-Json -Depth 10) -match 'private|mc-cli-|secret data|sample|[A-Z]:\\') { throw 'Full catalog missing or not sanitized' }
    $stats = Invoke-AnalysisCli @('inventory', '--root', $fixture, '--summary-only')
    if ($stats.items -or $stats.inventory.files -ne 3) { throw 'Inventory summary mismatch' }
    $namedInventory = Invoke-AnalysisCli @('inventory', '--root', $fixture, '--names')
    if (!($namedInventory.items | Where-Object name -eq 'private.unknown')) { throw 'Missing explicit name field' }
    Write-Host 'PASS    full CLI inventory includes uncategorized files with exact counts and optional basenames'
    $messages = @(
        '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}'
        '{"jsonrpc":"2.0","method":"notifications/initialized"}'
        '{"jsonrpc":"2.0","id":2,"method":"tools/list"}'
        '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"inventory","arguments":{}}}'
        '{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"inspect","arguments":{"count":3}}}'
        '{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"delete","arguments":{}}}'
    )
    $reply = @($messages | dotnet $cli serve --root $fixture | ForEach-Object { $_ | ConvertFrom-Json })
    if ($LASTEXITCODE -ne 0 -or $reply.Count -ne 5 -or $reply[1].result.tools.Count -ne 2 -or
        ($reply[2].result.content[0].text | ConvertFrom-Json).total -ne 3 -or
        ($reply[3].result.content[0].text | ConvertFrom-Json).files.Count -ne 3 -or
        !$reply[4].result.isError -or [IO.File]::ReadAllText($unknown) -ne 'secret data') { throw 'Invalid MCP service or permission boundary' }
    Write-Host 'PASS    external agent queries one read-only snapshot via MCP, no write tool available'
    $stream = [IO.File]::Create($large)
    try { $stream.SetLength(2 * 1048576) } finally { $stream.Dispose() }
    $merged = Invoke-AnalysisCli @('scan', '--root', $fixture, '--category', 'projects', '--large-mib', '1')
    if ($merged.matched -ne 1 -or $merged.items[0].category -ne 'Large') { throw 'Project view did not include large files' }
    [void][IO.Directory]::CreateDirectory($gameCache)
    $stream = [IO.File]::Create($asset)
    try { $stream.SetLength(3 * 1048576) } finally { $stream.Dispose() }
    [IO.File]::WriteAllText($render, 'cache')
    $software = Invoke-AnalysisCli @('scan', '--root', $fixture, '--category', 'software', '--large-mib', '1')
    $apps = Invoke-AnalysisCli @('scan', '--root', $fixture, '--category', 'projects', '--large-mib', '1')
    $junk = Invoke-AnalysisCli @('scan', '--root', $game, '--category', 'cache')
    if ($software.matched -ne 1 -or $software.items[0].category -ne 'Software' -or
        $software.items[0].miB -ne 3 -or $software.items[0].limit -ne 'keep' -or $software.items[0].name -or
        $apps.matched -ne 1 -or $apps.items[0].limit -ne 'review' -or
        $junk.matched -ne 1 -or $junk.items[0].limit -ne 'review' -or $junk.items[0].category -ne 'Cache') {
        throw 'Installed games, large project files and unverified caches were not separated'
    }
    Write-Host 'PASS    software CLI lists game directories without exposing names or counting caches as program files'
    if ($Configuration -eq 'Release') {
        $out = @(& (Join-Path $project 'mingcleanup.cmd') scan --root "$fixture" --category projects --large-mib 1 2>&1)
        if ($LASTEXITCODE -ne 0 -or $out.Count -ne 1 -or ($out[0] | ConvertFrom-Json).matched -ne 1) {
            throw 'Command launcher output is not clean JSON'
        }
        Write-Host 'PASS    command launcher returns just JSON to external agents'
        $check = @(& (Join-Path $project 'setup.cmd') chat -Offline -VerifyOnly)
        if ($LASTEXITCODE -ne 0 -or $check.Count -ne 1) { throw 'Setup verification failed' }
        $preview = $check[0] | ConvertFrom-Json
        if (!$preview.readOnly -or $preview.saved -or $preview.current.mode -ne 'chat' -or $preview.current.autoAnalyze) {
            throw 'Setup should report chat mode without authorizing or writing'
        }
        Write-Host 'PASS    offline setup can validate chat without a key, authorization or profile writes'
    }
} finally {
    if ((Split-Path -Parent $fixture) -eq $parent -and (Split-Path -Leaf $fixture) -match '^mc-cli-[a-f0-9]{32} \u660E$') {
        foreach ($item in @($cache, $backup, $large, $unknown, $asset, $render)) {
            if (Test-Path -LiteralPath $item -PathType Leaf) { Remove-Item -LiteralPath $item }
        }
        foreach ($dir in @($gameCache, $game, $common, $steamApps, $bytecode, $fixture)) {
            if (Test-Path -LiteralPath $dir -PathType Container) { [IO.Directory]::Delete($dir) }
        }
    }
}
