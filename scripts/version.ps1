# AssemblyInfo & Cargo.toml own the release identity. Verify all native & managed inputs before compiling.
$source = Get-Content -Raw "$PSScriptRoot/../src/AssemblyInfo.cs"
if ($source -cnotmatch 'const string Version = "(\d+\.\d+\.\d+)";') { throw 'Version missing in AssemblyInfo.cs' }
$version = $Matches[1]
$fileVersion = "$version.0"
$displayVersion = $version
$prefix = "PetitPlanetFpsUnlocker-v$version"

$cargoToml = Get-Content -Raw "$PSScriptRoot/../Cargo.toml"
if ($cargoToml -cnotmatch '(?m)^version\s*=\s*"(\d+\.\d+\.\d+)"') { throw 'Workspace version missing in Cargo.toml' }
$cargoVersion = $Matches[1]

$liteManifest = ([xml](Get-Content -Raw "$PSScriptRoot/../crates/pp-lite/resources/lite.manifest")).assembly.assemblyIdentity.version

if ($cargoVersion -cne $version -or
    $liteManifest -cne $fileVersion -or
    ([xml](Get-Content -Raw "$PSScriptRoot/../src/app.manifest")).assembly.assemblyIdentity.version -cne $fileVersion -or
    ([xml](Get-Content -Raw "$PSScriptRoot/../src/WinUI/Standard.csproj")).Project.PropertyGroup.Version -cne $version -or
    (Get-Content "$PSScriptRoot/启动说明.txt" -TotalCount 1 -Encoding UTF8) -cne "PetitPlanetFpsUnlocker · $displayVersion") {
    throw "Version drift detected (expected $version / $fileVersion)"
}
