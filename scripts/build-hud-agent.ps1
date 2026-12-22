param(
    [Parameter(Mandatory)][string]$OutputPath,
    [string]$Gcc = $env:MINGW_GCC
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$src = Join-Path $root 'src\HudAgent\PetitPlanetHudAgent.c'
if (!(Test-Path -LiteralPath $src)) { throw "Missing HUD agent source: $src" }

if ([string]::IsNullOrWhiteSpace($Gcc)) {
    $candidates = @(
        (Join-Path $root 'dist\.toolchain\w64devkit\bin\x86_64-w64-mingw32-gcc.exe'),
        (Join-Path $root 'dist\.toolchain\w64devkit\bin\gcc.exe')
    )
    foreach ($c in $candidates) {
        if (Test-Path -LiteralPath $c) { $Gcc = $c; break }
    }
    if ([string]::IsNullOrWhiteSpace($Gcc)) {
        $found = Get-Command x86_64-w64-mingw32-gcc, gcc -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($found) { $Gcc = $found.Source }
    }
}
if ([string]::IsNullOrWhiteSpace($Gcc) -or !(Test-Path -LiteralPath $Gcc)) {
    throw "No x64 MinGW GCC compiler found. Set MINGW_GCC to x86_64-w64-mingw32-gcc.exe."
}

$outDir = Split-Path -Parent $OutputPath
if (![string]::IsNullOrWhiteSpace($outDir) -and !(Test-Path -LiteralPath $outDir)) {
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
}

& $Gcc -O2 -shared -s -Wall -Wextra -Werror -static-libgcc '-Wl,--no-undefined' -o $OutputPath $src -luser32 -lpsapi -ladvapi32 -lkernel32
if ($LASTEXITCODE) { throw "HUD agent compilation failed ($LASTEXITCODE)" }

$bytes = [IO.File]::ReadAllBytes($OutputPath)
if ($bytes.Length -lt 1024 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) {
    throw "Invalid PE output: $OutputPath"
}
$peOff = [BitConverter]::ToInt32($bytes, 0x3C)
$machine = [BitConverter]::ToUInt16($bytes, $peOff + 4)
if ($machine -ne 0x8664) {
    throw "HUD agent must be x64 (got 0x$($machine.ToString('X4')))"
}
Write-Host "HUD agent built: $OutputPath ($($bytes.Length) B)" -ForegroundColor Green
