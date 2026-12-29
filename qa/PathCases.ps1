# Fixture-only checks. No setup launch, registry, or packaged dependencies.
$ErrorActionPreference='Stop'
$root=(New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid().ToString('N')))).FullName
$exe=Join-Path $root 'Check.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 "/out:$exe" "$PSScriptRoot\..\installer\RuntimeCheck.cs"
if ($LASTEXITCODE) { throw 'compile failed' }
function Assert-PathCase($mode,$path,$code,$name,[string]$stem='') {
    if (-not [string]::IsNullOrEmpty($stem)) { & $exe $mode $path $stem }
    else { & $exe $mode $path }
    if ($LASTEXITCODE -ne $code) { throw "$name expected $code got $LASTEXITCODE" }
    "PASS $name $code"
}
try {
    $d=Join-Path $root 'old folder'
    Assert-PathCase inspect-prev $d 31 missing
    Assert-PathCase fresh $d 0 original
    Assert-PathCase fresh "$root\new path" 0 alternate
    [void](New-Item $d -ItemType Directory)
    Assert-PathCase inspect-prev $d 32 empty
    Assert-PathCase fresh $d 0 emptyFresh
    Set-Content "$d\user.txt" sentinel
    $before=(Get-FileHash "$d\user.txt").Hash
    Assert-PathCase inspect-prev $d 33 occupied
    Assert-PathCase fresh $d 46 occupiedFresh
    Set-Content "$d\PetitPlanetFpsUnlocker.exe" stub
    Assert-PathCase upgrade $d 47 missingData
    Set-Content "$d\uninsFake.dat" stub
    Assert-PathCase inspect-prev $d 33 fakeData
    Set-Content "$d\unins000.dat" stub
    Assert-PathCase inspect-prev $d 33 missingUninstaller
    Set-Content "$d\unins001.exe" stub
    Assert-PathCase inspect-prev $d 33 mismatchedPair
    Set-Content "$d\unins000.exe" stub
    Assert-PathCase inspect-prev $d 30 completeMarkers
    Assert-PathCase upgrade $d 0 upgrade
    # M02: exact uninsNNN stem pairing & non-empty verification
    Assert-PathCase inspect-prev $d 30 stemMatch000 'unins000'
    Assert-PathCase upgrade $d 0 stemUpgrade000 'unins000'
    Assert-PathCase inspect-prev $d 33 stemMismatch001 'unins001'
    Assert-PathCase upgrade $d 47 stemUpgradeMismatch001 'unins001'
    Assert-PathCase inspect-prev $d 38 stemMalformedAlpha 'uninsABC'
    Assert-PathCase upgrade $d 12 stemMalformedTraversal '..\unins000'
    Set-Content "$d\unins001.dat" stub
    Assert-PathCase inspect-prev $d 30 stemMatch001BothPairs 'unins001'
    Assert-PathCase upgrade $d 0 stemUpgrade001BothPairs 'unins001'
    $dZero = Join-Path $root 'zero-unins'
    [void](New-Item $dZero -ItemType Directory)
    Set-Content "$dZero\PetitPlanetFpsUnlocker.exe" stub
    [IO.File]::WriteAllBytes("$dZero\unins000.exe", [byte[]]@())
    Set-Content "$dZero\unins000.dat" stub
    Assert-PathCase inspect-prev $dZero 33 zeroByteUninsExe 'unins000'
    Assert-PathCase upgrade $dZero 47 zeroByteUninsExeUpgrade 'unins000'
    Assert-PathCase fresh "$root\CON" 41 reserved
    Assert-PathCase fresh "$root\bad*\test" 41 wildcard
    Assert-PathCase fresh "$root\..\test" 41 traversal
    Assert-PathCase fresh ([IO.Path]::GetPathRoot($root)) 41 driveRoot
    Set-Content "$d\UnityPlayer.dll" stub
    Assert-PathCase fresh "$d\child" 45 gameChild
    if ((Get-FileHash "$d\user.txt").Hash -ne $before) { throw 'sentinel' }
    'PASS sentinel'
} finally {
    if ((Split-Path $root -Parent) -eq (Get-Item $env:TEMP).FullName) { Remove-Item -LiteralPath $root -Recurse -Force }
}
exit 0
