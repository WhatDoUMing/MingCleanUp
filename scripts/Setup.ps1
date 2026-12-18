[CmdletBinding()]
param(
    [ValidateSet('auto','codex','doubao','dsh','chat','local')]
    [string]$Agent = 'auto',
    [switch]$Offline,
    [switch]$VerifyOnly
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
# A parent agent may have inherited PowerShell 7 module paths in Windows PowerShell.
if ($PSVersionTable.PSEdition -eq 'Desktop') {
    foreach ($module in @('Microsoft.PowerShell.Utility','Microsoft.PowerShell.Security')) {
        Import-Module -Name "$PSHOME\Modules\$module\$module.psd1" -ErrorAction Stop
    }
}
$project = Split-Path -Parent $PSScriptRoot
$tools = Join-Path $project '.tools'
$private = Join-Path $tools 'dotnet'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'

function Test-MingSdk([string]$HostFile) {
    if (!$HostFile -or !(Test-Path -LiteralPath $HostFile -PathType Leaf)) { return $false }
    $versions = @(& $HostFile --list-sdks)
    return $LASTEXITCODE -eq 0 -and [bool]($versions -match '^10\.0\.\d+\s+\[')
}

function Receive-MingSdk([string]$Url, [string]$File) {
    $request = [Net.HttpWebRequest]::CreateHttp($Url)
    $request.Timeout = 30000
    $request.ReadWriteTimeout = 45000
    $request.AllowAutoRedirect = $false
    $response = $request.GetResponse()
    try {
        if ([int]$response.StatusCode -ne 200) { throw 'Expected a complete SDK archive.' }
        $output = [IO.File]::Open($File, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
        try {
            $inputStream = $response.GetResponseStream()
            $buffer = New-Object byte[] 131072
            $timer = [Diagnostics.Stopwatch]::StartNew()
            while (($count = $inputStream.Read($buffer, 0, $buffer.Length)) -gt 0) {
                $output.Write($buffer, 0, $count)
                if ($timer.Elapsed.TotalSeconds -ge 20) {
                    $amount = [Math]::Floor($output.Position / 1MB)
                    $total = if ($response.ContentLength -gt 0) { ' / ' + [Math]::Ceiling($response.ContentLength / 1MB) } else { '' }
                    [Console]::Error.WriteLine("SDK download: $amount$total MiB")
                    $timer.Restart()
                }
            }
        } finally { $output.Dispose() }
    } finally { $response.Dispose() }
}

function Install-MingSdk {
    if ($Offline) { throw 'No .NET 10 SDK found. Retry without -Offline or install the Windows .NET 10 SDK first.' }
    $machine = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
    $arch = switch ($machine) {
        'AMD64' { 'x64' }
        'ARM64' { 'arm64' }
        'x86' { 'x86' }
        default { throw 'Unsupported Windows CPU architecture.' }
    }
    [Console]::Error.WriteLine("Getting the Windows $arch .NET 10 SDK from Microsoft for this folder only.")
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $server = 'https://builds.dotnet.microsoft.com/dotnet'
    $storage = 'https://dotnetcli.blob.core.windows.net/dotnet'
    $metadata = 'release-metadata/10.0/releases.json'
    try { $feed = Invoke-RestMethod -UseBasicParsing -Uri "$storage/$metadata" -TimeoutSec 25 }
    catch { $feed = Invoke-RestMethod -UseBasicParsing -Uri "$server/$metadata" -TimeoutSec 30 }
    $version = $feed.'latest-sdk'
    if ($version -notmatch '^10\.0\.\d+$') { throw 'No stable .NET 10 SDK in the release feed.' }
    $sdk = $feed.releases | Where-Object { $_.sdk.version -eq $version } | Select-Object -First 1 -ExpandProperty sdk
    $package = $sdk.files | Where-Object { $_.rid -eq "win-$arch" -and $_.name -eq "dotnet-sdk-win-$arch.zip" } | Select-Object -First 1
    $archive = "Sdk/$version/dotnet-sdk-$version-win-$arch.zip"
    $url = "$server/$archive"
    if ($package.url -cne $url -or $package.hash -notmatch '^[a-fA-F0-9]{128}$') { throw 'Unexpected SDK metadata.' }
    [void][IO.Directory]::CreateDirectory($tools)
    $stage = Join-Path $tools ('sdk-' + [guid]::NewGuid().ToString('N'))
    $download = "$stage.zip"
    if ((Test-Path -LiteralPath $stage) -or (Test-Path -LiteralPath $download)) { throw 'SDK staging path occupied.' }
    $extracting = $false
    try {
        foreach ($source in @("$storage/$archive", $url)) {
            try {
                Receive-MingSdk $source $download
                if ((Get-FileHash -LiteralPath $download -Algorithm SHA512).Hash -ne $package.hash) {
                    throw 'SDK SHA-512 verification failed.'
                }
                break
            } catch {
                if ($source -eq $url) { throw }
                if (Test-Path -LiteralPath $download -PathType Leaf) { Remove-Item -LiteralPath $download }
                [Console]::Error.WriteLine('Retrying from the Microsoft builds server.')
            }
        }
        [Console]::Error.WriteLine("SHA-512 verified. Extracting .NET $version.")
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $extracting = $true
        [IO.Compression.ZipFile]::ExtractToDirectory($download, $stage)
        $hostFile = Join-Path $stage 'dotnet.exe'
        $signature = Get-AuthenticodeSignature -LiteralPath $hostFile
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '(^|, )O=Microsoft Corporation(,|$)') {
            throw 'Microsoft signature check failed. Do not use the staged SDK.'
        }
        if (!(Test-MingSdk $hostFile)) { throw 'The downloaded SDK failed its self-check.' }
        $resolved = (Resolve-Path -LiteralPath $stage).Path
        if ((Split-Path -Parent $resolved) -ne $tools -or (Split-Path -Parent $private) -ne $tools -or
            (Get-Item -LiteralPath $resolved -Force).Attributes -band [IO.FileAttributes]::ReparsePoint -or
            (Test-Path -LiteralPath $private)) { throw 'SDK target changed. No existing SDK was replaced.' }
        [IO.Directory]::Move($resolved, $private)
        $extracting = $false
        [Console]::Error.WriteLine("Verified local .NET SDK $version.")
    } finally {
        if (Test-Path -LiteralPath $download -PathType Leaf) { Remove-Item -LiteralPath $download }
        if ($extracting -and (Test-Path -LiteralPath $stage -PathType Container)) {
            $created = (Resolve-Path -LiteralPath $stage).Path
            if ($created -eq $stage -and (Split-Path -Parent $created) -eq $tools -and
                (Split-Path -Leaf $created) -match '^sdk-[a-f0-9]{32}$' -and
                !((Get-Item -LiteralPath $tools -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -and
                !((Get-Item -LiteralPath $created -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -and
                !(Get-ChildItem -LiteralPath $created -Force -Recurse -Attributes ReparsePoint | Select-Object -First 1)) {
                Remove-Item -LiteralPath $created -Recurse -Force
            }
        }
    }
}

Push-Location -LiteralPath $project
try {
    foreach ($folder in @($tools, $private)) {
        if ((Test-Path -LiteralPath $folder) -and
            ((Get-Item -LiteralPath $folder -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Use a fresh extraction without links under .tools.'
        }
    }
    if (Test-Path -LiteralPath $private) {
        if (!(Test-MingSdk (Join-Path $private 'dotnet.exe'))) {
            throw 'Existing .tools\dotnet is incomplete. Please use a fresh extraction.'
        }
    } else {
        $found = Get-Command dotnet.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if (!$found -or !(Test-MingSdk $found.Source)) { Install-MingSdk }
    }
    $flags = @()
    if ($VerifyOnly) { $flags += '--dry-run' }
    & (Join-Path $project 'mingcleanup.cmd') install --agent $Agent @flags
    exit $LASTEXITCODE
} catch {
    [Console]::Error.WriteLine("MingCleanUp setup failed. " + $_.Exception.Message)
    exit 1
} finally {
    Pop-Location
}
