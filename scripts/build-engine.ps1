param(
    [string]$Configuration = 'Debug',
    [string]$OutputDirectory,
    [string]$Go = 'go'
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repo "windows/BlitzKvm.App/bin/$Configuration/net10.0-windows" }
$OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
$oldOs, $oldArch, $oldCgo = $env:GOOS, $env:GOARCH, $env:CGO_ENABLED
try {
    $env:GOOS = 'windows'; $env:GOARCH = 'amd64'; $env:CGO_ENABLED = '0'
    & $Go -C (Join-Path $repo 'third_party/blitzkvm') build -trimpath -o (Join-Path $OutputDirectory 'blitzkvm-engine.exe') ./cmd/blitzkvm-engine
    if ($LASTEXITCODE -ne 0) { throw "Engine build failed with exit code $LASTEXITCODE" }
} finally { $env:GOOS = $oldOs; $env:GOARCH = $oldArch; $env:CGO_ENABLED = $oldCgo }
Write-Output "Engine built in $OutputDirectory"
