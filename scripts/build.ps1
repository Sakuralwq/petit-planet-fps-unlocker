param(
    [string]$OutputPath = ""
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/version.ps1"

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) {
    throw "未找到 64 位 C# 编译器: $csc"
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$srcDir = Join-Path $repoRoot 'src'
$distDir = Join-Path $repoRoot 'dist'

if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path $distDir 'PetitPlanetFpsUnlocker-Lite.exe'
}

$outputDir = Split-Path -Parent $OutputPath
if (-not [string]::IsNullOrWhiteSpace($outputDir) -and -not (Test-Path $outputDir)) {
    New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
}

& $csc `
    /nologo `
    /warn:4 `
    /target:winexe `
    /platform:x64 `
    /optimize+ `
    /utf8output `
    "/win32icon:$(Join-Path $srcDir 'WinUI/Assets/Farm.ico')" `
    "/win32manifest:$(Join-Path $srcDir 'app.manifest')" `
    "/out:$OutputPath" `
    /reference:System.dll `
    /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll `
    (Join-Path $srcDir 'AssemblyInfo.cs') `
    (Join-Path $srcDir 'Localization.cs') `
    (Join-Path $srcDir 'DiagLogger.cs') `
    (Join-Path $srcDir 'Program.cs') `
    (Join-Path $srcDir 'SessionCommands.cs') `
    (Join-Path $srcDir 'WindowsPlatform.cs') `
    (Join-Path $srcDir 'UiContract.cs') `
    (Join-Path $srcDir 'AppConfig.cs') `
    (Join-Path $srcDir 'NativeMethods.cs') `
    (Join-Path $srcDir 'LaunchFiles.cs') `
    (Join-Path $srcDir 'ImageVerifier.cs') `
    (Join-Path $srcDir 'ModuleQuery.cs') `
    (Join-Path $srcDir 'GameDiscovery.cs') `
    (Join-Path $srcDir 'DisplayManager.cs') `
    (Join-Path $srcDir 'WindowVisibility.cs') `
    (Join-Path $srcDir 'OptionsForm.cs') `
    (Join-Path $srcDir 'FpsUnlockerEngine.cs') `
    (Join-Path $srcDir 'MainForm.cs')

if ($LASTEXITCODE -ne 0) {
    throw "编译失败，退出码: $LASTEXITCODE"
}

Write-Host "编译成功: $OutputPath" -ForegroundColor Green

$binary = Get-Item -LiteralPath $OutputPath
if (!$binary.Length -or $binary.VersionInfo.ProductVersion -cne $displayVersion -or
    $binary.VersionInfo.FileVersion -cne $fileVersion -or
    [Reflection.AssemblyName]::GetAssemblyName($binary.FullName).Version.ToString() -cne $fileVersion) {
    throw 'Unexpected assembly metadata'
}
