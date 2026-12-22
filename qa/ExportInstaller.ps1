# Export pinned installer inputs without shell text conversion or local checkout changes.
function Export-InstallerInput([string]$Repository,[string]$Destination,[string]$Commit) {
    if ($Commit -cnotin @('c0448b3','ba07761','c01aa5f')) { throw 'Unexpected baseline' }
    $archive = Join-Path $Destination "$Commit.zip"
    $root = Join-Path $Destination $Commit
    git -C $Repository archive --format=zip "--output=$archive" $Commit installer/PetitPlanetFpsUnlocker.iss installer/RuntimeCheck.cs
    if ($LASTEXITCODE) { throw "Cannot export $Commit" }
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $root)
    foreach ($relative in @('installer\PetitPlanetFpsUnlocker.iss','installer\RuntimeCheck.cs')) {
        $file=Join-Path $root $relative
        if (!(Get-Item -LiteralPath $file).Length) { throw "Empty $relative" }
        $file
    }
}
