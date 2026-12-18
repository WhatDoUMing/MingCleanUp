[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ProjectRoot,
    [Parameter(Mandatory)][string]$Preview,
    [Parameter(Mandatory)][string[]]$Inputs
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$folder = Get-Item -LiteralPath $ProjectRoot -Force
if (!$folder.PSIsContainer -or $folder.PSProvider.Name -ne 'FileSystem' -or
    $folder.FullName -notmatch '^[A-Za-z]:\\' -or $null -eq $folder.Parent) {
    throw 'Choose a local project folder, not a drive root.'
}
$root = $folder.FullName.TrimEnd('\')
if ([IO.DriveInfo]::new($root.Substring(0, 3)).DriveType -ne [IO.DriveType]::Fixed) {
    throw 'Choose a project on a local fixed drive.'
}

function Assert-LocalRecordItem([System.IO.FileSystemInfo]$Item) {
    if ($Item.Attributes -band 0x441400) { throw "Linked or offline path: $($Item.Name)" }
}

for ($dir = $folder; $null -ne $dir; $dir = $dir.Parent) { Assert-LocalRecordItem $dir }

function Get-RecordedFile([string]$Relative) {
    if ([string]::IsNullOrWhiteSpace($Relative) -or [IO.Path]::IsPathRooted($Relative) -or
        $Relative.Contains(':') -or $Relative -match '(^|[\\/])(\.{1,2})?([\\/]|$)|[ .]([\\/]|$)') {
        throw 'Every preview and input must use a simple project-relative path.'
    }
    $path = $root
    foreach ($part in ($Relative -split '[\\/]')) {
        $path = [IO.Path]::Combine($path, $part)
        $item = Get-Item -LiteralPath $path -Force
        Assert-LocalRecordItem $item
    }
    if ($item.PSIsContainer) { throw "Expected a file: $Relative" }
    [pscustomobject]@{
        RelativePath = $Relative.Replace('\', '/')
        Sha256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
    }
}

$entry = Get-RecordedFile $Preview
if ($entry.RelativePath -notmatch '\.(png|jpe?g|webp|gif|bmp|tiff?|mp4|webm|mov|avi|mkv)$') {
    throw 'Only supported preview formats can be recorded.'
}
$seen = @{}
$seen[$entry.RelativePath] = $true
$dependencies = @(foreach ($source in $Inputs) {
    $dep = Get-RecordedFile $source
    if ($seen.ContainsKey($dep.RelativePath)) { throw 'Duplicate input or self-reference.' }
    $seen[$dep.RelativePath] = $true
    $dep
})
if (!$dependencies.Count) { throw 'At least one input is required.' }
$entry | Add-Member -NotePropertyName Inputs -NotePropertyValue $dependencies
$file = Join-Path $root '.mingcleanup-previews.json'
$temp = "$file.$([Guid]::NewGuid().ToString('N')).tmp"
$guard = [IO.FileStream]::new("$file.lock", [IO.FileMode]::CreateNew, [IO.FileAccess]::Write,
    [IO.FileShare]::None, 4096, [IO.FileOptions]::DeleteOnClose)
$created = $false
try {
    $existing = Test-Path -LiteralPath $file
    $identity = 'MingCleanUp.RecordPreview/1'
    $records = @()
    if ($existing) {
        $manifest = Get-Item -LiteralPath $file -Force
        Assert-LocalRecordItem $manifest
        if ($manifest.Length -gt 4MB) { throw 'Existing manifest is too large.' }
        $record = [IO.File]::ReadAllText($file) | ConvertFrom-Json
        if ($record.Version -ne 1 -or $record.Writer -ne $identity -or $record.ProjectRoot -ne $root) {
            throw 'Existing file was not created by this recorder for this project.'
        }
        $records = @($record.Previews)
        if (@($records | Where-Object { $_.RelativePath -eq $entry.RelativePath }).Count) {
            throw 'This preview is already recorded. Use a new filename for a new iteration.'
        }
    }
    $json = [ordered]@{ Version = 1; Writer = $identity; ProjectRoot = $root; Previews = @($records) + @($entry) } |
        ConvertTo-Json -Depth 8
    $data = [Text.Encoding]::UTF8.GetBytes($json)
    if ($data.Length -gt 4MB) { throw 'New manifest would exceed 4 MiB.' }
    $stream = [IO.File]::Open($temp, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    $created = $true
    try {
        $stream.Write($data, 0, $data.Length)
        $stream.Flush($true)
    } finally { $stream.Dispose() }
    if ($existing) {
        [IO.File]::Replace($temp, $file, [System.Management.Automation.Language.NullString]::Value)
    } else {
        [IO.File]::Move($temp, $file)
    }
    $created = $false
    Write-Output $file
} finally {
    if ($created) { [IO.File]::Delete($temp) }
    $guard.Dispose()
}
