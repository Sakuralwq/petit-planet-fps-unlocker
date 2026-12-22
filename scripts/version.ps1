# AssemblyInfo owns the release identity. Verify native inputs before compiling.
$source = Get-Content -Raw "$PSScriptRoot/../src/AssemblyInfo.cs"
if ($source -cnotmatch 'const string Version = "(\d+\.\d+\.\d+)";') { throw 'Version missing' }
$version = $Matches[1]
$fileVersion = "$version.0"
$displayVersion = $version
$prefix = "PetitPlanetFpsUnlocker-v$version"
if (([xml](Get-Content -Raw "$PSScriptRoot/../src/app.manifest")).assembly.assemblyIdentity.version -cne $fileVersion -or
    ([xml](Get-Content -Raw "$PSScriptRoot/../src/WinUI/Standard.csproj")).Project.PropertyGroup.Version -cne $version -or
    (Get-Content "$PSScriptRoot/启动说明.txt" -TotalCount 1 -Encoding UTF8) -cne "PetitPlanetFpsUnlocker · $displayVersion") {
    throw 'Version drift in manifest, project or portable instructions'
}
