param([string]$OutputPath)
$ErrorActionPreference = 'Stop'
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

$binary = Get-Item -LiteralPath (Join-Path $OutputPath "PetitPlanetFpsUnlocker.dll")
if (!$binary.Length -or $binary.VersionInfo.ProductVersion -cne '1.0.3' -or
    $binary.VersionInfo.FileVersion -cne '1.0.3.0' -or
    [Reflection.AssemblyName]::GetAssemblyName($binary.FullName).Version.ToString() -cne '1.0.3.0') {
    throw 'Unexpected assembly metadata'
}
