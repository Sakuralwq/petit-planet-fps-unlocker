# Local verification never requires GitHub access.
[CmdletBinding(DefaultParameterSetName='Draft')]
param(
    [Parameter(Mandatory)][string]$Product,
    [Parameter(Mandatory,ParameterSetName='Check')][switch]$VerifyOnly,
    [Parameter(Mandatory,ParameterSetName='Draft')][ValidateSet('v1.0.3')][string]$Tag,
    [ValidatePattern('^[a-f0-9]{64}$')][string]$ExpectedHash,
    [long]$ExpectedLiteSize,
    [long]$ExpectedZipSize
)
$ErrorActionPreference = 'Stop'
$repo = 'Sakuralwq/petit-planet-fps-unlocker'
$names = 'PetitPlanetFpsUnlocker-v1.0.3-WinUI-x64.zip','PetitPlanetFpsUnlocker-v1.0.3-Lite-x64.exe','SHA256SUMS.txt'
$assets = foreach ($name in $names) { (Get-Item -LiteralPath (Join-Path $Product $name)).FullName }
if (@(Get-ChildItem -LiteralPath $Product -Force).Count -ne 3) { throw 'Unexpected files' }
$lines = foreach ($path in $assets[0,1]) {
    $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $([IO.Path]::GetFileName($path))"
}
$expected = ($lines -join "`n") + "`n"
if ([IO.File]::ReadAllText($assets[2]) -cne $expected -or (Get-Item $assets[2]).Length -ne $expected.Length) { throw 'Checksum mismatch' }
$sum = (Get-FileHash -LiteralPath $assets[2]).Hash.ToLowerInvariant()
if ($ExpectedHash -and $sum -cne $ExpectedHash) { throw 'Untrusted checksum manifest' }
function Assert-Version($path, $managed) {
    $info = (Get-Item -LiteralPath $path).VersionInfo
    if ($info.ProductVersion -cne '1.0.3' -or $info.FileVersion -cne '1.0.3.0') { throw "Version mismatch $path" }
    if ($managed -and [Reflection.AssemblyName]::GetAssemblyName($path).Version.ToString() -cne '1.0.3.0') { throw 'Assembly version mismatch' }
}
Assert-Version $assets[1] $true
$temp = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
$zip = [IO.Compression.ZipFile]::OpenRead($assets[0])
try {
    $required = '启动说明.txt','Assets/Farm.ico','Assets/Farm.png','App.xbf','StandardWindow.xbf','LogView.xbf'
    foreach ($ext in 'exe','dll','pri','runtimeconfig.json','deps.json') { $required += "PetitPlanetFpsUnlocker.$ext" }
    foreach ($entry in $zip.Entries) {
        if ($entry.FullName -notmatch '^(Assets/Farm\.(ico|png)|启动说明\.txt|[\w.-]+\.(exe|dll|pri|xbf|deps\.json|runtimeconfig\.json))$' -or
            $entry.FullName -match 'probe|fixture|\.tests\.') { throw "Unexpected item $($entry.FullName)" }
    }
    foreach ($item in $required) {
        if (!$zip.GetEntry($item).Length) { throw "Missing $item" }
    }
    foreach ($ext in 'exe','dll') {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry("PetitPlanetFpsUnlocker.$ext"),$temp)
        try { Assert-Version $temp ($ext -eq 'dll') } finally { Remove-Item -LiteralPath $temp }
    }
} finally { $zip.Dispose() }
"Verified v1.0.3 SHA256SUMS.txt $sum"
if ($VerifyOnly) { return }
if (!$ExpectedHash -or $Tag -cne 'v1.0.3' -or $ExpectedLiteSize -le 0 -or $ExpectedZipSize -le 0 -or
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
    gh release create $Tag --repo $repo --verify-tag --draft --title "PetitPlanet FPS Unlocker $Tag" --notes-file .github/RELEASE_BODY.md @assets
    if ($LASTEXITCODE) { throw 'Draft creation failed. Inspect remote state before retrying.' }
} finally {
    Pop-Location
}
