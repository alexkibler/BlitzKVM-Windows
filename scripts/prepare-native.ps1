param([string]$Archive, [string]$Configuration = 'Debug', [string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$expected = '7f94eabdb39b346b705bd10a1f72c4327a7c7c026cbd5c20a2b0f019a30b5f59'
$native = Join-Path $repo 'windows/native'
if (-not $Archive) {
    New-Item -ItemType Directory -Force $native | Out-Null
    $Archive = Join-Path $native 'ffmpeg-8.1-shared.zip'
    if (-not (Test-Path -LiteralPath $Archive)) {
        Invoke-WebRequest 'https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/latest/ffmpeg-n8.1-latest-win64-lgpl-shared-8.1.zip' -OutFile $Archive
    }
}
if ((Get-FileHash -LiteralPath $Archive -Algorithm SHA256).Hash.ToLowerInvariant() -ne $expected) {
    throw 'FFmpeg archive differs from the tested build. Use the documented pinned archive or deliberately review/update its hash and ABI; do not bypass this check.'
}
Expand-Archive -LiteralPath $Archive -DestinationPath $native -Force
$dist = Join-Path $native 'ffmpeg-n8.1-latest-win64-lgpl-shared-8.1'
$output = if ($OutputDirectory) { [System.IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $repo "windows/BlitzKvm.App/bin/$Configuration/net10.0-windows" }
New-Item -ItemType Directory -Force $output | Out-Null
Get-ChildItem -LiteralPath (Join-Path $dist 'bin') -Filter '*.dll' | Copy-Item -Destination $output
$licenses = Join-Path $output 'licenses/FFmpeg'
New-Item -ItemType Directory -Force $licenses | Out-Null
Copy-Item -LiteralPath (Join-Path $dist 'LICENSE.txt') -Destination $licenses
Write-Output "Copied FFmpeg 8.1 shared DLLs to $output"
