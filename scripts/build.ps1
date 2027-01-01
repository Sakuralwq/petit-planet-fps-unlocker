param(
    [string]$OutputPath = "",
    [switch]$SkipFpsAgentBuild
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/version.ps1"

$repoRoot = Split-Path -Parent $PSScriptRoot
$distDir = Join-Path $repoRoot 'dist'

if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path $distDir 'PetitPlanetFpsUnlocker-Lite.exe'
}

$outputDir = Split-Path -Parent $OutputPath
if (-not [string]::IsNullOrWhiteSpace($outputDir) -and -not (Test-Path $outputDir)) {
    New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
}

Push-Location $repoRoot
try {
    # Build the shared Minimal FPS agent and regenerate its compressed embedded resource first.
    if (-not $SkipFpsAgentBuild) {
        & "$PSScriptRoot/build-fps-agent.ps1" | Out-Host
    }
    # Rebuild std with original abort profile, matching rust-src required.
    $oldBootstrap,$oldFlags=$env:RUSTC_BOOTSTRAP,$env:RUSTFLAGS
    try {
        $env:RUSTC_BOOTSTRAP='1'
        $env:RUSTFLAGS='-C target-feature=+crt-static -C link-arg=/NODEFAULTLIB:libucrt.lib -C link-arg=ucrt.lib -Zlocation-detail=none -C link-arg=/MAP:target/lite.map'
        & cargo build '-Zbuild-std=std,panic_abort' '-Zbuild-std-features=' --target x86_64-pc-windows-msvc --profile release-lite --locked -p pp-lite
    } finally { $env:RUSTC_BOOTSTRAP,$env:RUSTFLAGS=$oldBootstrap,$oldFlags }
    if ($LASTEXITCODE -ne 0) {
        throw "Rust Lite build failed ($LASTEXITCODE)"
    }
    $built = Join-Path $repoRoot 'target\x86_64-pc-windows-msvc\release-lite\PetitPlanetFpsUnlocker-Lite.exe'
    if (-not (Test-Path -LiteralPath $built)) {
        throw "Expected built Lite binary missing: $built"
    }
    if ([IO.Path]::GetFullPath($built) -ine [IO.Path]::GetFullPath($OutputPath)) {
        Copy-Item -LiteralPath $built -Destination $OutputPath -Force
    }
} finally {
    Pop-Location
}

$bytes = [IO.File]::ReadAllBytes($OutputPath)
if ($bytes.Length -lt 4096 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) {
    throw "Invalid PE output: $OutputPath"
}
$peOff = [BitConverter]::ToInt32($bytes, 0x3C)
$machine = [BitConverter]::ToUInt16($bytes, $peOff + 4)
if ($machine -ne 0x8664) {
    throw "Lite binary must be x64 (got 0x$($machine.ToString('X4')))"
}

$binary = Get-Item -LiteralPath $OutputPath
if (!$binary.Length -or $binary.VersionInfo.ProductVersion -cne $displayVersion -or
    $binary.VersionInfo.FileVersion -cne $fileVersion) {
    throw "Unexpected native version metadata on $OutputPath (FileVersion=$($binary.VersionInfo.FileVersion), ProductVersion=$($binary.VersionInfo.ProductVersion))"
}

Write-Host "Lite built (native Rust/Win32): $OutputPath ($($binary.Length) B)" -ForegroundColor Green
