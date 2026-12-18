$ErrorActionPreference = 'Stop'
$tool = Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'scripts\Record-Preview.ps1'
$parent = if ($env:MINGCLEANUP_SAMPLE_PARENT) {
    (Resolve-Path -LiteralPath $env:MINGCLEANUP_SAMPLE_PARENT).Path
} else { Join-Path $PSScriptRoot '.fixtures' }
$run = Join-Path $parent ('mc-recorder-' + [Guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $run) { throw 'Recorder fixture path occupied' }
$null = New-Item -ItemType Directory -Path $run
$files = @('preview-v1.png', 'preview-v2.png', 'input.psd', 'render.py', 'package.json')
try {
    foreach ($file in $files) { [IO.File]::WriteAllText((Join-Path $run $file), $file) }
    $manifest = & $tool -ProjectRoot $run -Preview 'preview-v1.png' -Inputs 'input.psd'
    $null = & $tool -ProjectRoot $run -Preview 'preview-v2.png' -Inputs 'input.psd','render.py'
    $data = [IO.File]::ReadAllText($manifest) | ConvertFrom-Json
    if ($data.Previews.Count -ne 2 -or $data.Previews[0].Inputs.Count -ne 1 -or $data.Previews[1].Inputs.Count -ne 2 -or
        $data.Previews[0].Sha256 -ne (Get-FileHash -LiteralPath (Join-Path $run 'preview-v1.png')).Hash) { throw 'Invalid recorded evidence' }
    $hash = (Get-FileHash -LiteralPath $manifest).Hash
    foreach ($inputPath in @('input.psd', '..\outside.psd', 'preview-v1.png', 'input.psd:stream')) {
        $rejected = $false
        try { & $tool -ProjectRoot $run -Preview 'preview-v1.png' -Inputs $inputPath } catch { $rejected = $true }
        if (!$rejected -or (Get-FileHash -LiteralPath $manifest).Hash -ne $hash) { throw 'Invalid preview record accepted' }
    }
    $reader = Join-Path (Split-Path -Parent $PSScriptRoot) 'Services\bin\Release\net10.0-windows\MingCleanUp.Tests.dll'
    dotnet $reader --read-recording $manifest
    if ($LASTEXITCODE -ne 0) { throw 'Recorder to analyzer integration failed' }
    Write-Output 'Recorder checks passed.'
} finally {
    foreach ($file in $files + @('.mingcleanup-previews.json')) {
        $owned = Join-Path $run $file
        if (Test-Path -LiteralPath $owned -PathType Leaf) { Remove-Item -LiteralPath $owned }
    }
    [IO.Directory]::Delete($run)
}
