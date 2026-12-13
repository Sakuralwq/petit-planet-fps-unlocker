# Run only after reviewing the commit, local build and full test results.
param(
    [Parameter(Mandatory)][ValidatePattern('^v[0-9]+\.[0-9]+\.[0-9]+$')][string]$Tag,
    [Parameter(Mandatory)][string]$Product,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ExpectedHash,
    [Parameter(Mandatory)][long]$ExpectedSize
)
$ErrorActionPreference = 'Stop'
$repo = 'Sakuralwq/petit-planet-fps-unlocker'
$name = 'PetitPlanetFpsUnlocker.exe'
$file = Get-Item -LiteralPath (Join-Path $Product $name)
$sum = Get-Item -LiteralPath ($file.FullName + '.sha256')
if ($ExpectedSize -le 0 -or $file.Length -ne $ExpectedSize -or
    $file.VersionInfo.ProductVersion -cne $Tag.Substring(1) -or
    $file.VersionInfo.FileVersion -cne ($Tag.Substring(1) + '.0')) { throw 'Version or size mismatch' }
$hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
$line = "$hash  $name`n"
if ($hash -cne $ExpectedHash -or $sum.Length -ne $line.Length -or
    [IO.File]::ReadAllText($sum.FullName) -cne $line) { throw 'Checksum mismatch' }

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
    gh release create $Tag --repo $repo --verify-tag --draft --title "PetitPlanet FPS Unlocker $Tag" --notes-file .github/RELEASE_BODY.md $file.FullName $sum.FullName
    if ($LASTEXITCODE) { throw 'Draft creation failed. Inspect remote state before retrying.' }
} finally {
    Pop-Location
}
