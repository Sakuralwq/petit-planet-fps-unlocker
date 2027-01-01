param([Parameter(Mandatory)][string]$Stage,[Parameter(Mandatory)][string]$Work)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$inputProjection=Join-Path $Stage 'Microsoft.Windows.SDK.NET.dll'
$inputSha='0EC371D93798852E36461C8ADDDBEADCE0F963A04752F0B64E54FE19C1C834A7'
if((Get-FileHash -LiteralPath $inputProjection).Hash -cne $inputSha){throw 'Unexpected Windows SDK input. Revalidate SDK version before updating the pin.'}
$signature=Get-AuthenticodeSignature -LiteralPath $inputProjection
if($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '^CN=Microsoft Corporation,'){throw 'Invalid Windows SDK publisher'}
Write-Host "Verified Microsoft Windows SDK input $inputSha"
$archive=& "$PSScriptRoot/prepare-linker.ps1" -Offline
Expand-Archive -LiteralPath $archive -DestinationPath "$Work/il"
$tool="$Work/il/tools/net/illink.dll"
$out="$Work/linked"
$packs=if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{"$HOME/.nuget/packages"}
$fx=dotnet --list-runtimes | Where-Object {$_ -match '^Microsoft.NETCore.App 10\.'} | Select-Object -Last 1
if($fx -notmatch '^Microsoft.NETCore.App (\S+) \[(.*)\]'){throw 'Missing .NET 10'}
$runtime=Join-Path $Matches[2] $Matches[1]
$assets=Get-Content -Raw (Join-Path $root 'src/WinUI/obj/project.assets.json') | ConvertFrom-Json -AsHashtable
$web=@($assets.libraries.Keys | Where-Object {$_ -like 'Microsoft.Web.WebView2/*'})
if($web.Count -ne 1){throw 'Expected one locked WebView2 dependency'}
$package=$assets.libraries[$web[0]]
$projection=@($package.files | Where-Object {$_ -match '^lib_manual/net8.0-windows[^/]+/Microsoft.Web.WebView2.Core.Projection.dll$'})
if($projection.Count -ne 1){throw "WebView2 projection missing in $($web[0])"}
$webPath=Split-Path (Join-Path $packs $package.path $projection[0]) -Parent
if(!(Test-Path (Join-Path $webPath 'Microsoft.Web.WebView2.Core.Projection.dll'))){throw 'Missing WebView2 cache'}
Write-Host "Resolved $($web[0]) via project.assets.json"
$params=@('-d',$webPath,'-d',$stage,'-d',$runtime,
    '-x',"$PSScriptRoot/sdk-roots.xml",'--trim-mode','skip','--action','skip','--action','link','Microsoft.Windows.SDK.NET',
    '--deterministic','--skip-unresolved','false','-out',$out)
foreach($dll in Get-ChildItem $stage -Filter *.dll){
    if($dll.Name -in 'Microsoft.Windows.SDK.NET.dll','Microsoft.WindowsAppRuntime.Bootstrap.dll','petit_planet_core.dll','PetitPlanetHudAgent.dll','PetitPlanetMultiAgent.dll','PetitPlanetFpsAgent.dll'){continue}
    $params+=@('-a',$dll.FullName,'all','--action','copy',$dll.BaseName)
}
dotnet $tool @params
if ($LASTEXITCODE) {throw 'Failed to link SDK projection'}
$file='Microsoft.Windows.SDK.NET.dll'
if([Reflection.AssemblyName]::GetAssemblyName("$stage/$file").FullName -cne [Reflection.AssemblyName]::GetAssemblyName("$out/$file").FullName){throw 'Projection assembly identity changed'}
Copy-Item -LiteralPath "$out/$file" -Destination "$stage/$file" -Force
