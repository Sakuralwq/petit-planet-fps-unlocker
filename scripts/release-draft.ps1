# Local verification never requires GitHub access.
[CmdletBinding(DefaultParameterSetName='Draft')]
param(
    [Parameter(Mandatory)][string]$Product,
    [Parameter(Mandatory,ParameterSetName='Check')][switch]$VerifyOnly,
    [Parameter(Mandatory,ParameterSetName='Draft')][string]$Tag,
    [ValidatePattern('^[a-f0-9]{64}$')][string]$ExpectedHash,
    [long]$ExpectedLiteSize,
    [switch]$IncludeSetup,
    [long]$ExpectedZipSize
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$repo = 'Sakuralwq/petit-planet-fps-unlocker'
. "$PSScriptRoot/version.ps1"
if (!$VerifyOnly -and $Tag -cne "v$version") {throw 'Release tag mismatch'}
$names = @("$prefix-x64.zip","$prefix-Lite-x64.exe")
if (!$VerifyOnly -or $IncludeSetup) {
    $setup = Get-Item -LiteralPath (Join-Path $Product "$prefix-Setup-x64.exe")
    if (!$setup.Length -or $setup.VersionInfo.ProductVersion.Trim() -cne $displayVersion -or $setup.VersionInfo.FileVersion.Trim() -cne $displayVersion) { throw 'Setup metadata mismatch' }
    $names += $setup.Name
}
$names += 'SHA256SUMS.txt'
$assets = foreach ($name in $names) { (Get-Item -LiteralPath (Join-Path $Product $name)).FullName }
if (@(Get-ChildItem -LiteralPath $Product -Force).Count -ne $names.Count) { throw 'Unexpected files' }
$lines = foreach ($path in ($assets[0..($assets.Count-2)] | Sort-Object { [IO.Path]::GetFileName($_).ToLowerInvariant() } -Descending)) {
    $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $([IO.Path]::GetFileName($path))"
}
$expected = ($lines -join "`n") + "`n"
if ([IO.File]::ReadAllText($assets[-1]) -cne $expected -or (Get-Item $assets[-1]).Length -ne $expected.Length) { throw 'Checksum mismatch' }
$sum = (Get-FileHash -LiteralPath $assets[-1]).Hash.ToLowerInvariant()
if ($ExpectedHash -and $sum -cne $ExpectedHash) { throw 'Untrusted checksum manifest' }
function Assert-Version($path, $managed) {
    $info = (Get-Item -LiteralPath $path).VersionInfo
    if ($info.ProductVersion -cne $displayVersion -or $info.FileVersion -cne $fileVersion) { throw "Version mismatch $path (File=$($info.FileVersion), Product=$($info.ProductVersion))" }
    if ($managed -and [Reflection.AssemblyName]::GetAssemblyName($path).Version.ToString() -cne $fileVersion) { throw 'Assembly version mismatch' }
}
# v1.1.1 Lite is a native x64 Rust + Win32 executable (no managed assembly header).
Assert-Version $assets[1] $false
$liteBytes = [IO.File]::ReadAllBytes($assets[1])
$peOff = [BitConverter]::ToInt32($liteBytes, 0x3C)
if ($liteBytes[0] -ne 0x4D -or $liteBytes[1] -ne 0x5A -or [BitConverter]::ToUInt16($liteBytes, $peOff + 4) -ne 0x8664) {
    throw 'Lite binary is not valid x64 PE'
}
$temp = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
$zip = [IO.Compression.ZipFile]::OpenRead($assets[0])
try {
    $required = 'LICENSES.txt','启动说明.txt','petit_planet_core.dll','PetitPlanetHudAgent.dll','PetitPlanetMultiAgent.dll','PetitPlanetFpsAgent.dll','Assets/Farm.png','App.xbf','StandardWindow.xbf','LogView.xbf'
    foreach ($ext in 'exe','dll','pri','runtimeconfig.json','deps.json') { $required += "PetitPlanetFpsUnlocker.$ext" }
    $seen = @{}
    foreach ($entry in $zip.Entries) {
        if (!$entry.Length -or $seen.ContainsKey($entry.FullName)) { throw "Empty or duplicate entry $($entry.FullName)" }
        $seen[$entry.FullName] = $true
        if ($entry.FullName -notmatch '^(Assets/Farm\.png|LICENSES\.txt|启动说明\.txt|[\w.-]+\.(exe|dll|pri|xbf|deps\.json|runtimeconfig\.json))$' -or
            $entry.FullName -match 'probe|fixture|\.tests\.') { throw "Unexpected item $($entry.FullName)" }
    }
    foreach ($item in $required) {
        $ent = $zip.GetEntry($item)
        if (!$ent -or !$ent.Length) { throw "Missing $item" }
    }
    foreach ($checkItem in @(
        @{ Name='PetitPlanetFpsUnlocker.exe'; Managed=$false },
        @{ Name='PetitPlanetFpsUnlocker.dll'; Managed=$true },
        @{ Name='petit_planet_core.dll'; Managed=$false },
        @{ Name='PetitPlanetHudAgent.dll'; Managed=$false },
        @{ Name='PetitPlanetMultiAgent.dll'; Managed=$false },
        @{ Name='PetitPlanetFpsAgent.dll'; Managed=$false }
    )) {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry($checkItem.Name), $temp)
        try { Assert-Version $temp $checkItem.Managed } finally { Remove-Item -LiteralPath $temp }
    }
} finally { $zip.Dispose() }
"Verified $displayVersion SHA256SUMS.txt $sum"
if ($VerifyOnly) { return }
if (!$ExpectedHash -or $Tag -cne "v$version" -or $ExpectedLiteSize -le 0 -or $ExpectedZipSize -le 0 -or
    (Get-Item $assets[1]).Length -ne $ExpectedLiteSize -or (Get-Item $assets[0]).Length -ne $ExpectedZipSize) { throw 'Missing digest or size mismatch' }
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $changes = git status --porcelain
    if ($LASTEXITCODE -or $changes) { throw 'Working tree must be clean' }
    $head = git rev-parse HEAD
    if ($LASTEXITCODE) { throw 'Missing HEAD' }
    $remote = gh api "repos/$repo/commits/$Tag" --jq '.sha'
    if ($LASTEXITCODE -or $remote -cne $head) { throw 'Remote tag must resolve to HEAD' }
    # Listing as a maintainer also catches unpublished drafts. Fail closed on API errors.
    $tags = gh api --paginate "repos/$repo/releases?per_page=100" --jq '.[].tag_name'
    if ($LASTEXITCODE -or $tags -contains $Tag) { throw 'Release exists or lookup failed' }
    gh release create $Tag --repo $repo --verify-tag --draft --title "$Tag" --notes-file .github/RELEASE_BODY.md @assets
    if ($LASTEXITCODE) { throw 'Draft creation failed. Inspect remote state before retrying.' }
} finally {
    Pop-Location
}
