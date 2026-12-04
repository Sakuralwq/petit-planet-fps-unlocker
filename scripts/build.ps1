param(
    [string]$OutputPath = ""
)

$ErrorActionPreference = 'Stop'

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) {
    throw "未找到 64 位 C# 编译器: $csc"
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$srcDir = Join-Path $repoRoot 'src'
$distDir = Join-Path $repoRoot 'dist'

if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    if (-not (Test-Path $distDir)) {
        New-Item -ItemType Directory -Path $distDir | Out-Null
    }
    $OutputPath = Join-Path $distDir 'PetitPlanetFpsUnlocker.exe'
}

& $csc `
    /nologo `
    /target:winexe `
    /platform:x64 `
    /optimize+ `
    /utf8output `
    "/win32manifest:$(Join-Path $srcDir 'app.manifest')" `
    "/out:$OutputPath" `
    /reference:System.dll `
    /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll `
    (Join-Path $srcDir 'Program.cs') `
    (Join-Path $srcDir 'AppConfig.cs') `
    (Join-Path $srcDir 'NativeMethods.cs') `
    (Join-Path $srcDir 'FpsUnlockerEngine.cs') `
    (Join-Path $srcDir 'MainForm.cs')

if ($LASTEXITCODE -ne 0) {
    throw "编译失败，退出码: $LASTEXITCODE"
}

Write-Host "编译成功: $OutputPath" -ForegroundColor Green
