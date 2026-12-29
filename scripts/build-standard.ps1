param(
    [string]$OutputPath,
    [switch]$RequireHudAgent
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/version.ps1"
$root = Split-Path -Parent $PSScriptRoot
if (!$OutputPath) { $OutputPath = Join-Path $root 'dist\Standard' }
if (!(Test-Path -LiteralPath $OutputPath)) {
    New-Item -ItemType Directory -Path $OutputPath -Force | Out-Null
}

# 1. Build shared Rust C ABI core (`petit_planet_core.dll`)
# Invoke `cargo rustc --crate-type cdylib` so Cargo enables full `lto = "fat"` (Cargo suppresses
# fat LTO whenever `rlib` is co-emitted, while `Cargo.toml` keeps `rlib` for `cargo test`).
Push-Location $root
try {
    & cargo rustc --release --locked -p pp-ffi --lib --crate-type cdylib
    if ($LASTEXITCODE) { throw "Rust core DLL build failed ($LASTEXITCODE)" }
} finally {
    Pop-Location
}
$coreDll = Join-Path $root 'target\release\petit_planet_core.dll'
if (!(Test-Path -LiteralPath $coreDll)) { throw "Missing Rust core DLL: $coreDll" }

# 2. Build Main-only Rust HUD agent (`PetitPlanetHudAgent.dll`)
$hudStage = Join-Path $root 'target\release\PetitPlanetHudAgent.dll'
if ($RequireHudAgent) {
    & "$PSScriptRoot/build-hud-agent.ps1" -OutputPath $hudStage
} else {
    try {
        & "$PSScriptRoot/build-hud-agent.ps1" -OutputPath $hudStage
    } catch {
        Write-Warning "HUD agent DLL skipped: $($_.Exception.Message)"
    }
}

# 3. Restore and build WinUI 3 Standard Edition
# 2b. Build Main-only opt-in multi-account agent (`PetitPlanetMultiAgent.dll`).
Push-Location $root
try {
    & cargo build --release --locked -p pp-multi-agent
    if ($LASTEXITCODE) { throw "Rust multi-instance agent build failed ($LASTEXITCODE)" }
} finally {
    Pop-Location
}
$multiAgent = Join-Path $root 'target\release\PetitPlanetMultiAgent.dll'
if (!(Test-Path -LiteralPath $multiAgent)) { throw "Missing Rust multi-instance agent DLL: $multiAgent" }

# 3. Restore and build WinUI 3 Standard Edition
$project = Join-Path $root 'src\WinUI\Standard.csproj'
& dotnet restore $project --locked-mode --configfile (Join-Path $PSScriptRoot 'NuGet.Config')
if ($LASTEXITCODE) { throw "Windows App SDK restore failed ($LASTEXITCODE)" }
& dotnet build $project --no-restore -c Release -o $OutputPath
if ($LASTEXITCODE) { throw "Standard build failed ($LASTEXITCODE)" }

# Standard.csproj stages the core and HUD once via CopyToOutputDirectory.
# Verify those copies below, including an incremental build into an existing directory.
foreach ($source in $coreDll, $hudStage) {
    if (Test-Path -LiteralPath $source) {
        $copy = Join-Path $OutputPath (Split-Path -Leaf $source)
        if ((Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $copy).Hash) {
            throw "Stale native output: $copy"
        }
    }
}
Copy-Item -LiteralPath $multiAgent -Destination (Join-Path $OutputPath 'PetitPlanetMultiAgent.dll') -Force

foreach ($file in 'PetitPlanetFpsUnlocker.exe','PetitPlanetFpsUnlocker.dll','PetitPlanetFpsUnlocker.deps.json','PetitPlanetFpsUnlocker.runtimeconfig.json','PetitPlanetFpsUnlocker.pri','petit_planet_core.dll') {
    $item = Get-Item -LiteralPath (Join-Path $OutputPath $file)
    if (!$item.Length) { throw "Empty output $file" }
}
if ($RequireHudAgent) {
    $hudItem = Get-Item -LiteralPath (Join-Path $OutputPath 'PetitPlanetHudAgent.dll')
    if (!$hudItem.Length) { throw "Empty output PetitPlanetHudAgent.dll" }
}
$multiItem = Get-Item -LiteralPath (Join-Path $OutputPath 'PetitPlanetMultiAgent.dll')
if (!$multiItem.Length -or $multiItem.VersionInfo.ProductVersion -cne $displayVersion -or $multiItem.VersionInfo.FileVersion -cne $fileVersion) {
    throw 'Unexpected multi-instance agent metadata'
}

$coreBin = Get-Item -LiteralPath (Join-Path $OutputPath 'petit_planet_core.dll')
if ($coreBin.VersionInfo.ProductVersion -cne $displayVersion -or $coreBin.VersionInfo.FileVersion -cne $fileVersion) {
    throw 'Unexpected core DLL metadata'
}

$binary = Get-Item -LiteralPath (Join-Path $OutputPath "PetitPlanetFpsUnlocker.dll")
if (!$binary.Length -or $binary.VersionInfo.ProductVersion -cne $displayVersion -or
    $binary.VersionInfo.FileVersion -cne $fileVersion -or
    [Reflection.AssemblyName]::GetAssemblyName($binary.FullName).Version.ToString() -cne $fileVersion) {
    throw 'Unexpected assembly metadata'
}
