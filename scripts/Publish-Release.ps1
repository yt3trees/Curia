[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64',
    [string]$Configuration = 'Release',
    [string]$OutputDir = '',
    [switch]$Zip
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $root 'dist\Curia'
}
$out = [IO.Path]::GetFullPath($OutputDir)

$running = Get-Process -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($out, [StringComparison]::OrdinalIgnoreCase) }
if ($running) {
    $names = ($running | ForEach-Object { "$($_.Name) (PID $($_.Id))" }) -join ', '
    throw "Application is still running from the output directory. Close it and retry: $names"
}

if (Test-Path -LiteralPath $out) {
    Remove-Item -LiteralPath $out -Recurse -Force
}
New-Item -ItemType Directory -Path $out -Force | Out-Null

$projects = @(
    'Curia.csproj'
    'Updater/Curia.Updater.csproj'
)

foreach ($project in $projects) {
    Write-Host "==> publish $project ($Runtime)" -ForegroundColor Cyan
    & dotnet publish (Join-Path $root $project) `
        -c $Configuration `
        -r $Runtime `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=None `
        -o $out
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed: $project"
    }
}

$license = Join-Path $root 'LICENSE'
if (Test-Path -LiteralPath $license -PathType Leaf) {
    Copy-Item -LiteralPath $license -Destination (Join-Path $out 'LICENSE.txt')
}

if ($Zip) {
    $zipDir = Join-Path $root 'dist'
    if (-not (Test-Path -LiteralPath $zipDir)) {
        New-Item -ItemType Directory -Path $zipDir -Force | Out-Null
    }
    $zipPath = Join-Path $zipDir "Curia-$Runtime.zip"
    if (Test-Path -LiteralPath $zipPath) {
        Remove-Item -LiteralPath $zipPath -Force
    }
    Write-Host "==> zip $zipPath" -ForegroundColor Cyan
    Compress-Archive -Path "$out\*" -DestinationPath $zipPath
}

Write-Host ''
Write-Host "Published: $(Join-Path $out 'Curia.exe')" -ForegroundColor Green
