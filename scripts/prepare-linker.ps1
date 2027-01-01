param([switch]$Offline,[string]$CacheDirectory=(Join-Path (Split-Path $PSScriptRoot -Parent) 'target'))
$ErrorActionPreference='Stop'
$version='10.0.0'
$archive=Join-Path $CacheDirectory "illink-$version.zip"
$hash='B48B3CB567F4B0924C50803F83EC15DF37B0E4C11AFBA0A244A2DD310BEB72B3'
if(!(Test-Path -LiteralPath $archive)){
    if($Offline){throw 'Required ILLink cache missing. Run scripts/prepare-linker.ps1 before offline packaging.'}
    New-Item -ItemType Directory -Force $CacheDirectory | Out-Null
    Invoke-WebRequest -UseBasicParsing "https://api.nuget.org/v3-flatcontainer/microsoft.net.illink.tasks/$version/microsoft.net.illink.tasks.$version.nupkg" -OutFile $archive
}
if((Get-FileHash $archive).Hash -cne $hash){throw 'ILLink package digest mismatch'}
Write-Host "Verified ILLink $version $hash"
return $archive
