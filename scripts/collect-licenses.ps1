param(
    [string]$Go = 'go',
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$engineRoot = Join-Path $repo 'third_party/blitzkvm'
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$licenseDirectory = Join-Path $OutputDirectory 'licenses'
New-Item -ItemType Directory -Force $licenseDirectory | Out-Null
$text = [Text.StringBuilder]::new()
function Add-License([string]$Heading, [string[]]$Files) {
    if (-not $Files.Count) { throw "No license found: $Heading" }
    [void]$text.AppendLine("`n## $Heading`n")
    foreach ($file in $Files) { [void]$text.AppendLine([IO.File]::ReadAllText($file)) }
}

# Match the Windows helper's actual dependency graph, not every module in go.sum.
$oldOs, $oldArch, $oldCgo = $env:GOOS, $env:GOARCH, $env:CGO_ENABLED
try {
    $env:GOOS = 'windows'; $env:GOARCH = 'amd64'; $env:CGO_ENABLED = '0'
    $goroot = (& $Go -C $engineRoot env GOROOT).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Could not resolve Go toolchain' }
    $version = (& $Go -C $engineRoot env GOVERSION).Trim()
    Add-License "Go runtime $version" @((Join-Path $goroot 'LICENSE'), (Join-Path $goroot 'PATENTS'))
    $template = '{{with .Module}}{{if not .Main}}{{.Path}}{{"\t"}}{{.Version}}{{"\t"}}{{.Dir}}{{end}}{{end}}'
    $modules = & $Go -C $engineRoot list -deps -f $template ./cmd/blitzkvm-engine
    if ($LASTEXITCODE -ne 0) { throw 'Could not resolve linked Go module licenses' }
    foreach ($line in ($modules | Where-Object { $_ } | Sort-Object -Unique)) {
        $parts = $line -split "`t", 3
        if ($parts.Count -ne 3) { throw 'Invalid Go dependency metadata' }
        $files = @(Get-ChildItem -LiteralPath $parts[2] -File | Where-Object { $_.Name -match '^(LICENSE|LICENCE|COPYING|NOTICE|PATENTS)' } | Sort-Object Name | ForEach-Object FullName)
        Add-License "$($parts[0]) $($parts[1])" $files
    }
} finally { $env:GOOS = $oldOs; $env:GOARCH = $oldArch; $env:CGO_ENABLED = $oldCgo }
[IO.File]::WriteAllText((Join-Path $licenseDirectory 'Go-DEPENDENCIES.txt'), $text.ToString())

# Read resolved packages from restore metadata; no package paths enter the notices.
$assets = Get-Content (Join-Path $repo 'windows/BlitzKvm.App/obj/project.assets.json') -Raw | ConvertFrom-Json
$roots = @($assets.packageFolders.PSObject.Properties.Name)
$text.Clear() | Out-Null
$fallback = @{
    'concentus' = 'Concentus-BSD.txt'; 'ffmpeg.autogen' = 'FFmpeg.AutoGen-MIT.txt'
    'naudio.core' = 'NAudio-MIT.txt'; 'naudio.wasapi' = 'NAudio-MIT.txt'
    'vortice.direct3d11' = 'Vortice.Windows-MIT.txt'; 'vortice.dxgi' = 'Vortice.Windows-MIT.txt'
    'vortice.d3dcompiler' = 'Vortice.Windows-MIT.txt'; 'vortice.directx' = 'Vortice.Windows-MIT.txt'
    'vortice.mathematics' = 'Vortice.Windows-MIT.txt'
    'sharpgen.runtime' = 'SharpGen-MIT.txt'; 'sharpgen.runtime.com' = 'SharpGen-MIT.txt'
}
function Find-Package([string]$RelativePath) {
    foreach ($root in $roots) { $candidate = Join-Path $root $RelativePath; if (Test-Path -LiteralPath $candidate) { return $candidate } }
    throw "Package not in restore cache: $RelativePath"
}
foreach ($entry in ($assets.libraries.PSObject.Properties | Sort-Object Name)) {
    if ($entry.Value.type -ne 'package') { continue }
    $directory = Find-Package $entry.Value.path
    $files = @(Get-ChildItem -LiteralPath $directory -File | Where-Object { $_.Name -match '^(LICENSE|LICENCE|COPYING|NOTICE|THIRD.PARTY)' } | Sort-Object Name | ForEach-Object FullName)
    if (-not $files.Count) {
        $id = ($entry.Name -split '/')[0].ToLowerInvariant()
        if (-not $fallback.ContainsKey($id)) { throw "Review new package license: $($entry.Name)" }
        $files = @((Join-Path $repo "windows/licenses/$($fallback[$id])"))
    }
    Add-License $entry.Name $files
}
# Self-contained framework packs are not libraries in project.assets.json.
$configPath = Join-Path $OutputDirectory 'BlitzKvm.App.runtimeconfig.json'
if (Test-Path -LiteralPath $configPath) {
    $config = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
    foreach ($framework in $config.runtimeOptions.includedFrameworks) {
        $directory = Find-Package "$($framework.name.ToLowerInvariant()).runtime.win-x64/$($framework.version)"
        $files = @(Get-ChildItem -LiteralPath $directory -File | Where-Object { $_.Name -match '^(LICENSE|THIRD.PARTY)' } | Sort-Object Name | ForEach-Object FullName)
        Add-License "$($framework.name) $($framework.version) runtime" $files
    }
}
[IO.File]::WriteAllText((Join-Path $licenseDirectory 'Dotnet-DEPENDENCIES.txt'), $text.ToString())
Write-Output 'Collected linked Go, resolved NuGet and self-contained runtime notices.'
