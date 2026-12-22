param(
    [string]$OutputPath,
    [switch]$RequireHudAgent
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/version.ps1"
$root = Split-Path -Parent $PSScriptRoot
if (!$OutputPath) { $OutputPath = Join-Path $root 'dist\Standard' }
$project = Join-Path $root 'src\WinUI\Standard.csproj'
& dotnet restore $project --locked-mode --configfile (Join-Path $PSScriptRoot 'NuGet.Config')
if ($LASTEXITCODE) { throw "Windows App SDK restore failed ($LASTEXITCODE)" }
& dotnet build $project --no-restore -c Release -o $OutputPath
if ($LASTEXITCODE) { throw "Standard build failed ($LASTEXITCODE)" }
foreach ($extension in 'exe','dll','deps.json','runtimeconfig.json','pri') {
    $item = Get-Item -LiteralPath (Join-Path $OutputPath "PetitPlanetFpsUnlocker.$extension")
    if (!$item.Length) { throw "Empty output $extension" }
}

$hudOut = Join-Path $OutputPath 'PetitPlanetHudAgent.dll'
if ($RequireHudAgent) {
    & "$PSScriptRoot/build-hud-agent.ps1" -OutputPath $hudOut
} else {
    try {
        & "$PSScriptRoot/build-hud-agent.ps1" -OutputPath $hudOut
    } catch {
        Write-Warning "HUD agent DLL skipped: $($_.Exception.Message)"
    }
}

$binary = Get-Item -LiteralPath (Join-Path $OutputPath "PetitPlanetFpsUnlocker.dll")
if (!$binary.Length -or $binary.VersionInfo.ProductVersion -cne $displayVersion -or
    $binary.VersionInfo.FileVersion -cne $fileVersion -or
    [Reflection.AssemblyName]::GetAssemblyName($binary.FullName).Version.ToString() -cne $fileVersion) {
    throw 'Unexpected assembly metadata'
}
