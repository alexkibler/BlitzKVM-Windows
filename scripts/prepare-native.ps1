param([string]$Archive, [string]$FfmpegDirectory, [string]$Configuration = 'Debug', [string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$output = if ($OutputDirectory) { [System.IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $repo "windows/BlitzKvm.App/bin/$Configuration/net10.0-windows" }
if ($FfmpegDirectory) {
    # Redistributable path: minimal LGPL build from scripts/build-ffmpeg.sh, shipped with its corresponding source.
    $dist = [System.IO.Path]::GetFullPath($FfmpegDirectory)
    $required = 'bin/avcodec-62.dll', 'bin/avutil-60.dll', 'bin/swscale-9.dll', 'licenses/BUILD-INFO.txt', 'licenses/COPYING.LGPLv2.1', 'source/build-ffmpeg.sh'
    foreach ($item in $required) { if (-not (Test-Path -LiteralPath (Join-Path $dist $item))) { throw "FFmpeg build is incomplete: missing $item" } }
    if (-not (Get-ChildItem -LiteralPath (Join-Path $dist 'source') -Filter 'ffmpeg-*.tar.xz')) { throw 'FFmpeg build has no corresponding source tarball' }
    New-Item -ItemType Directory -Force $output | Out-Null
    # Drop DLLs a previous full archive may have left; the minimal build does not provide them.
    foreach ($stale in 'avdevice-62.dll', 'avfilter-11.dll', 'avformat-62.dll', 'swresample-6.dll') { Remove-Item -LiteralPath (Join-Path $output $stale) -ErrorAction SilentlyContinue }
    Get-ChildItem -LiteralPath (Join-Path $dist 'bin') -Filter '*.dll' | Copy-Item -Destination $output
    $licenses = Join-Path $output 'licenses/FFmpeg'; $source = Join-Path $output 'source/FFmpeg'
    $outputPrefix = $output.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    foreach ($target in $licenses, $source) {
        $resolvedTarget = [IO.Path]::GetFullPath($target)
        if (-not $resolvedTarget.StartsWith($outputPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'FFmpeg cleanup must stay inside the selected output directory' }
    }
    Remove-Item -LiteralPath $licenses, $source -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force $licenses, $source | Out-Null
    Copy-Item -Path (Join-Path $dist 'licenses/*') -Destination $licenses
    Copy-Item -Path (Join-Path $dist 'source/*') -Destination $source
    Write-Output "Copied minimal FFmpeg DLLs, licence and corresponding source to $output"
    return
}
Write-Warning 'Using the third-party FFmpeg archive: local review only, not redistributable. Use -FfmpegDirectory with a scripts/build-ffmpeg.sh build for packages others receive.'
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
New-Item -ItemType Directory -Force $output | Out-Null
Get-ChildItem -LiteralPath (Join-Path $dist 'bin') -Filter '*.dll' | Copy-Item -Destination $output
$licenses = Join-Path $output 'licenses/FFmpeg'
New-Item -ItemType Directory -Force $licenses | Out-Null
Copy-Item -LiteralPath (Join-Path $dist 'LICENSE.txt') -Destination $licenses
Write-Output "Copied FFmpeg 8.1 shared DLLs to $output"
