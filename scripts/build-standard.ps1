param(
    [string]$OutputPath,
    [switch]$RequireHudAgent,
    [switch]$SkipFpsAgentBuild
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/version.ps1"
$root = Split-Path -Parent $PSScriptRoot
if (!$OutputPath) { $OutputPath = Join-Path $root 'dist\Standard' }
if (!(Test-Path -LiteralPath $OutputPath)) {
    New-Item -ItemType Directory -Path $OutputPath -Force | Out-Null
}

# Use encoded arguments so profiles with spaces are mapped in their entirety.
$oldEncoded=$env:CARGO_ENCODED_RUSTFLAGS
try {
    $flags=@('-C','target-feature=+crt-static','-C','link-arg=/NODEFAULTLIB:libucrt.lib','-C','link-arg=ucrt.lib')
    foreach($origin in @($env:USERPROFILE,$env:CARGO_HOME,$root)){
        if($origin){$flags+="--remap-path-prefix=$origin=/source"}
    }
    $env:CARGO_ENCODED_RUSTFLAGS=$flags -join [char]31
# 0. Build the shared Minimal FPS agent (sibling DLL in Standard, embedded in Lite).
if (-not $SkipFpsAgentBuild) {
    & "$PSScriptRoot/build-fps-agent.ps1" -OutputDirectory (Join-Path $root 'target\release') | Out-Host
}
$fpsAgent = Join-Path $root 'target\release\PetitPlanetFpsAgent.dll'
$hudStage = Join-Path $root 'target\release\PetitPlanetHudAgent.dll'
& "$PSScriptRoot/build-hud-agent.ps1" -OutputPath $hudStage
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

foreach ($agent in $fpsAgent,$multiAgent,$hudStage) {
    $binary = Get-Item -LiteralPath $agent
    $bytes = [IO.File]::ReadAllBytes($agent)
    if ($binary.VersionInfo.ProductVersion -cne $displayVersion -or $binary.VersionInfo.FileVersion -cne $fileVersion -or
        [BitConverter]::ToUInt16($bytes,[BitConverter]::ToInt32($bytes,60)+4) -ne 0x8664) { throw "Bad component: $agent" }
}
$priorMulti,$priorHud=$env:PP_BOUND_MULTI,$env:PP_BOUND_HUD
try {
    $env:PP_BOUND_MULTI=(Get-FileHash $multiAgent).Hash
    $env:PP_BOUND_HUD=(Get-FileHash $hudStage).Hash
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

 } finally { $env:PP_BOUND_MULTI,$env:PP_BOUND_HUD=$priorMulti,$priorHud }
} finally { $env:CARGO_ENCODED_RUSTFLAGS=$oldEncoded }
# 3. Restore and build WinUI 3 Standard Edition
$project = Join-Path $root 'src\WinUI\Standard.csproj'
$nuget=if($env:CARGO_NET_OFFLINE -eq 'true'){'offline.config'}else{'NuGet.Config'}
& dotnet restore $project --locked-mode --configfile (Join-Path $PSScriptRoot $nuget)
if ($LASTEXITCODE) { throw "Windows App SDK restore failed ($LASTEXITCODE)" }
& dotnet build $project --no-restore -c Release -o $OutputPath
if ($LASTEXITCODE) { throw "Standard build failed ($LASTEXITCODE)" }

# Standard.csproj stages the core and HUD once via CopyToOutputDirectory.
# Verify those copies below, including an incremental build into an existing directory.
foreach ($source in $coreDll, $hudStage, $multiAgent, $fpsAgent) {
    if (Test-Path -LiteralPath $source) {
        $copy = Join-Path $OutputPath (Split-Path -Leaf $source)
        if ((Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $copy).Hash) {
            throw "Stale native output: $copy"
        }
    }
}


foreach ($file in 'PetitPlanetFpsUnlocker.exe','PetitPlanetFpsUnlocker.dll','PetitPlanetFpsUnlocker.deps.json','PetitPlanetFpsUnlocker.runtimeconfig.json','PetitPlanetFpsUnlocker.pri','petit_planet_core.dll') {
    $item = Get-Item -LiteralPath (Join-Path $OutputPath $file)
    if (!$item.Length) { throw "Empty output $file" }
}
if ($RequireHudAgent) {
    $hudItem = Get-Item -LiteralPath (Join-Path $OutputPath 'PetitPlanetHudAgent.dll')
    if (!$hudItem.Length) { throw "Empty output PetitPlanetHudAgent.dll" }
    $fpsItem = Get-Item -LiteralPath (Join-Path $OutputPath 'PetitPlanetFpsAgent.dll')
    if (!$fpsItem.Length -or $fpsItem.VersionInfo.ProductVersion -cne $displayVersion -or $fpsItem.VersionInfo.FileVersion -cne $fileVersion) {
        throw 'Unexpected FPS agent metadata'
    }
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
