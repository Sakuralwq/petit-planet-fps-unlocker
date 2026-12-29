param(
    [Parameter(Mandatory)][string]$OutputPath
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/version.ps1"

$root = Split-Path -Parent $PSScriptRoot
$outDir = Split-Path -Parent $OutputPath
if (![string]::IsNullOrWhiteSpace($outDir) -and !(Test-Path -LiteralPath $outDir)) {
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
}

Push-Location $root
try {
    & cargo build --release --locked -p pp-hud-agent
    if ($LASTEXITCODE) { throw "Rust HUD agent build failed ($LASTEXITCODE)" }
    $built = Join-Path $root 'target\release\PetitPlanetHudAgent.dll'
    if (!(Test-Path -LiteralPath $built)) { throw "Missing built HUD agent: $built" }
    if ([IO.Path]::GetFullPath($built) -ine [IO.Path]::GetFullPath($OutputPath)) {
        Copy-Item -LiteralPath $built -Destination $OutputPath -Force
    }
} finally {
    Pop-Location
}

$bytes = [IO.File]::ReadAllBytes($OutputPath)
if ($bytes.Length -lt 1024 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) {
    throw "Invalid PE output: $OutputPath"
}
$peOff = [BitConverter]::ToInt32($bytes, 0x3C)
$machine = [BitConverter]::ToUInt16($bytes, $peOff + 4)
if ($machine -ne 0x8664) {
    throw "HUD agent must be x64 (got 0x$($machine.ToString('X4')))"
}
$info = (Get-Item -LiteralPath $OutputPath).VersionInfo
if ($info.ProductVersion -cne $displayVersion -or $info.FileVersion -cne $fileVersion) {
    throw "HUD agent version mismatch (File=$($info.FileVersion), Product=$($info.ProductVersion))"
}
Write-Host "HUD agent built (Rust): $OutputPath ($($bytes.Length) B)" -ForegroundColor Green
