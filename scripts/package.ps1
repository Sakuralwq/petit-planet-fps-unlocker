param(
    [string]$Product = "$PSScriptRoot/../dist/release",
    [switch]$PortableOnly,
    [switch]$KeepWork,
    [switch]$DenseZip,
    [string]$Iscc = $env:ISCC
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
. "$PSScriptRoot/version.ps1"
$null=& "$PSScriptRoot/prepare-linker.ps1" -Offline
$Product = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Product)
if (Test-Path -LiteralPath $Product) { throw 'Choose a new release directory' }
$work = (New-Item -ItemType Directory -Path (Join-Path (Split-Path $Product) ([IO.Path]::GetRandomFileName()))).FullName
try {
$stage = Join-Path $work 'Stage'
$lite = Join-Path $work 'PetitPlanetFpsUnlocker-Lite.exe'
# Build the shared FPS agent and embedded resource exactly once for this source tree.
& "$PSScriptRoot/build-fps-agent.ps1" -OutputDirectory (Join-Path $PSScriptRoot '..\target\release') | Out-Host
& "$PSScriptRoot/build.ps1" -OutputPath $lite -SkipFpsAgentBuild
& "$PSScriptRoot/check-lite-isolation.ps1" -LiteExe $lite
& "$PSScriptRoot/build-standard.ps1" -OutputPath $stage -RequireHudAgent -SkipFpsAgentBuild
& "$PSScriptRoot/link-sdk.ps1" -Stage $stage -Work $work
Copy-Item -LiteralPath "$PSScriptRoot/启动说明.txt" -Destination $stage
# Ship the redistribution terms for the pinned app-local Windows App SDK files.
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget/packages' }
$sdkVersion = ([xml](Get-Content -Raw "$PSScriptRoot/../src/WinUI/Standard.csproj")).Project.ItemGroup.PackageReference |
    Where-Object Include -eq 'Microsoft.WindowsAppSDK.Runtime' | Select-Object -ExpandProperty Version
$noticeSources = @(
    "$PSScriptRoot/../LICENSE"
    "$PSScriptRoot/../licenses/windows-rs-MIT.txt"
    "$PSScriptRoot/../licenses/rust-MIT.txt"
    "$PSScriptRoot/../installer/Languages/LICENSE.txt"
    "$packages/microsoft.windowsappsdk.runtime/$sdkVersion/license.txt"
    "$packages/microsoft.windowsappsdk.runtime/$sdkVersion/NOTICE.txt"
    "$packages/microsoft.windowsappsdk.winui/$sdkVersion/NOTICE.txt"
)
$terms = foreach ($notice in $noticeSources) { [IO.File]::ReadAllText($notice) }
[IO.File]::WriteAllText("$stage/LICENSES.txt", ($terms -join "`n`n"), [Text.UTF8Encoding]::new($false))
function Get-RelativePathCompat([string]$Root, [string]$FullPath) {
    $rootFull = [IO.Path]::GetFullPath($Root).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    $targetFull = [IO.Path]::GetFullPath($FullPath)
    if (-not $targetFull.StartsWith($rootFull, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Path outside root: $FullPath"
    }
    return $targetFull.Substring($rootFull.Length).Replace('\', '/')
}
function Get-Payload([string]$Root) {
    Get-ChildItem -LiteralPath $Root -Recurse -File -Force | ForEach-Object {
        $relative = Get-RelativePathCompat $Root $_.FullName
        if ($_.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or !$_.Length) { throw "Invalid payload $relative" }
        [pscustomobject]@{Path=$relative;Bytes=$_.Length;SHA256=(Get-FileHash -LiteralPath $_.FullName).Hash}
    } | Sort-Object Path
}
Get-ChildItem $stage -Recurse -File | ForEach-Object { $_.IsReadOnly = $true }
$payload = Get-Payload $stage
$delivery = (New-Item -ItemType Directory -Path $Product).FullName
$zip = "$delivery/$prefix-x64.zip"
# Prefer denser Deflate where supported, retaining Windows PowerShell 5.1 compatibility.
$compression = [IO.Compression.CompressionLevel]::Optimal
if ([Enum]::IsDefined([IO.Compression.CompressionLevel], 'SmallestSize')) {
    $compression = [IO.Compression.CompressionLevel]::SmallestSize
}
$zipInput = if ($DenseZip) { Join-Path $work 'standard.zip' } else { $zip }
$zipObj = [IO.Compression.ZipFile]::Open($zipInput, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($item in $payload) {
        $srcFile = Join-Path $stage ($item.Path.Replace('/', '\'))
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zipObj, $srcFile, $item.Path, $compression)
    }
} finally {
    $zipObj.Dispose()
}
$payload | Export-Csv "$work/Payload.csv" -NoTypeInformation -Encoding utf8
if ($DenseZip) {
    # Only the build machine needs Python. The output remains ordinary Deflate.
    & python -P "$PSScriptRoot/dense-zip.py" $zipInput "$work/Payload.csv" $zip
    if ($LASTEXITCODE -ne 0) { throw "Portable ZIP compression failed ($LASTEXITCODE)" }
}
Copy-Item -LiteralPath $lite -Destination "$delivery/$prefix-Lite-x64.exe"
function Write-Sums {
    foreach($pair in @(@("$prefix-Lite-x64.exe",655360),@("$prefix-x64.zip",8388608),@("$prefix-Setup-x64.exe",7340032))) {
        $file=Join-Path $delivery $pair[0]
        if((Test-Path -LiteralPath $file) -and (Get-Item -LiteralPath $file).Length -gt $pair[1]){throw "Release size exceeded: $file"}
    }
    $lines = Get-ChildItem $delivery -File | Where-Object Name -ne 'SHA256SUMS.txt' | Sort-Object @{Expression={$_.Name.ToLowerInvariant()};Descending=$true} | ForEach-Object {
        (Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant() + '  ' + $_.Name
    }
    [IO.File]::WriteAllText("$delivery/SHA256SUMS.txt",($lines -join "`n") + "`n",[Text.UTF8Encoding]::new($false))
}
Write-Sums
& "$PSScriptRoot/release-draft.ps1" -Product $delivery -VerifyOnly
# Read each entry through the decompressor. The ZIP is written in payload order.
# Keep the separate real extraction test in installer/portable QA.
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    if ($archive.Entries.Count -ne $payload.Count) { throw 'ZIP entry count mismatch' }
    for ($i = 0; $i -lt $payload.Count; $i++) {
        $entry = $archive.Entries[$i]
        $expected = $payload[$i]
        if (![string]::Equals($entry.FullName, $expected.Path, [StringComparison]::Ordinal) -or
            $entry.Length -ne $expected.Bytes) { throw "ZIP name or size mismatch at $i" }
        $stream = $entry.Open()
        try {
            $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash
            if ($hash -cne $expected.SHA256) { throw "ZIP hash mismatch at $i" }
        } finally { $stream.Dispose() }
    }
} finally { $archive.Dispose() }
if ($PortableOnly) { return }
if (!$Iscc) { throw 'Set ISCC to the compiler path. ZIP and Lite only.' }
$helper = Join-Path $work "RuntimeCheck.exe"
$manifest = Join-Path $work "managed-files.txt"
$manifestLines = $payload | ForEach-Object { "$($_.SHA256.ToLowerInvariant())  $($_.Path.Replace('/','\'))" }
[IO.File]::WriteAllText($manifest, ($manifestLines -join "`r`n") + "`r`n", [Text.UTF8Encoding]::new($true))
$installer = (Resolve-Path "$PSScriptRoot/../installer").Path
& "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /platform:x64 /target:winexe /optimize+ "/out:$helper" (Join-Path $installer "RuntimeCheck.cs")
if ($LASTEXITCODE) { throw 'Could not compile runtime helper' }
& $Iscc "/DHelper=$helper" "/DManifest=$manifest" "/DStage=$stage" "/DVersion=$version" "/O$work" (Join-Path $installer "PetitPlanetFpsUnlocker.iss")
if ($LASTEXITCODE) { throw "ISCC failed ($LASTEXITCODE)" }
if (Compare-Object $payload (Get-Payload $stage) -Property Path,Bytes,SHA256 -CaseSensitive) { throw 'Stage mutated' }
$setup = Get-Item "$work/$prefix-Setup-x64.exe"
if (!$setup.Length -or $setup.VersionInfo.ProductVersion.Trim() -cne $displayVersion -or $setup.VersionInfo.FileVersion.Trim() -cne $displayVersion) { throw 'Invalid Setup metadata' }
Copy-Item -LiteralPath $setup.FullName -Destination $delivery
Write-Sums
& "$PSScriptRoot/release-draft.ps1" -Product $delivery -VerifyOnly -IncludeSetup
if ($KeepWork) { "Frozen payload $stage" }
} finally {
    if (-not $KeepWork -and (Test-Path -LiteralPath $work)) {
        Get-ChildItem -LiteralPath $work -Recurse -File -Force -ErrorAction SilentlyContinue | ForEach-Object { $_.IsReadOnly = $false }
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}
