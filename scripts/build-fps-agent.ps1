param(
    [string]$OutputDirectory = ""
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $root 'target\release'
}
if (!(Test-Path -LiteralPath $OutputDirectory)) {
    New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
}
Push-Location $root
try {
    & cargo build --profile release-lite --locked -p pp-fps-agent --features minimal
    if ($LASTEXITCODE) { throw "Rust FPS agent build failed ($LASTEXITCODE)" }
} finally { Pop-Location }
$built = Join-Path $root 'target\release-lite\PetitPlanetFpsAgent.dll'
if (!(Test-Path -LiteralPath $built)) { throw "Missing built FPS agent: $built" }
if ([IO.Path]::GetFullPath($built) -ine [IO.Path]::GetFullPath((Join-Path $OutputDirectory 'PetitPlanetFpsAgent.dll'))) {
    Copy-Item -LiteralPath $built -Destination (Join-Path $OutputDirectory 'PetitPlanetFpsAgent.dll') -Force
}
$res = Join-Path $root 'crates\pp-win32\resources'
if (!(Test-Path -LiteralPath $res)) { New-Item -ItemType Directory -Path $res -Force | Out-Null }
& python -P (Join-Path $PSScriptRoot 'pack-fps-agent.py') $built (Join-Path $res 'fps_agent.bin') (Join-Path $res 'fps_agent.sha256')
if ($LASTEXITCODE) { throw "FPS agent packing failed ($LASTEXITCODE)" }
$bytes = [IO.File]::ReadAllBytes($built)
if ($bytes.Length -lt 1024 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) { throw 'Invalid FPS agent PE' }
$peOff = [BitConverter]::ToInt32($bytes, 0x3C)
if ([BitConverter]::ToUInt16($bytes, $peOff + 4) -ne 0x8664) { throw 'FPS agent must be x64' }
$blob = [IO.File]::ReadAllBytes((Join-Path $res 'fps_agent.bin'))
Write-Host "FPS agent built: $built ($($bytes.Length) B), embedded blob $($blob.Length) B" -ForegroundColor Green
