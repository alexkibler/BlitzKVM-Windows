param(
    [string]$Dotnet = 'dotnet',
    [string]$Go = 'go',
    [string]$FfmpegArchive,
    [string]$FfmpegDirectory,
    [string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repo 'artifacts/app-win-x64' }
$OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)
& $Dotnet publish (Join-Path $repo 'windows/BlitzKvm.App/BlitzKvm.App.csproj') -c Release -r win-x64 --self-contained true -o $OutputDirectory --nologo
if ($LASTEXITCODE -ne 0) { throw "Windows publish failed with exit code $LASTEXITCODE" }
& (Join-Path $PSScriptRoot 'build-engine.ps1') -Go $Go -OutputDirectory $OutputDirectory
& (Join-Path $PSScriptRoot 'prepare-native.ps1') -Archive $FfmpegArchive -FfmpegDirectory $FfmpegDirectory -OutputDirectory $OutputDirectory
& (Join-Path $PSScriptRoot 'collect-licenses.ps1') -Go $Go -OutputDirectory $OutputDirectory
Copy-Item -LiteralPath (Join-Path $repo 'README_WINDOWS.md') -Destination $OutputDirectory
Write-Output "Windows x64 app is ready: $(Join-Path $OutputDirectory 'BlitzKvm.App.exe')"
