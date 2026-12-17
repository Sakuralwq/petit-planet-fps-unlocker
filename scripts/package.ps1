param([string]$Product = "$PSScriptRoot/../dist/release")
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Product) { throw 'Choose a new release directory' }
$work = Join-Path (Split-Path -Parent $Product) ("build-" + [guid]::NewGuid().ToString('N'))
$std = Join-Path $work 'WinUI'
$lite = Join-Path $work 'PetitPlanetFpsUnlocker.exe'
& "$PSScriptRoot/build.ps1" -OutputPath $lite
& "$PSScriptRoot/build-standard.ps1" -OutputPath $std
Copy-Item -LiteralPath "$PSScriptRoot/启动说明.txt" -Destination $std
$dir = (New-Item -Type Directory -Path $Product).FullName
$names = 'PetitPlanetFpsUnlocker-v1.0.3-WinUI-x64.zip','PetitPlanetFpsUnlocker-v1.0.3-Lite-x64.exe'
[IO.Compression.ZipFile]::CreateFromDirectory($std,(Join-Path $dir $names[0]))
Copy-Item -LiteralPath $lite -Destination (Join-Path $dir $names[1])
$lines = foreach ($name in $names) {
    $hash = (Get-FileHash -LiteralPath (Join-Path $dir $name) -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $name"
}
[IO.File]::WriteAllText((Join-Path $dir 'SHA256SUMS.txt'), ($lines -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
& "$PSScriptRoot/release-draft.ps1" -Product $dir -VerifyOnly
