$ErrorActionPreference = 'Stop'

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) {
    throw "未找到 64 位 C# 编译器: $csc"
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$srcDir = Join-Path $repoRoot 'src'
$testDir = Join-Path $repoRoot 'tests'
$distDir = Join-Path $repoRoot 'dist'

if (-not (Test-Path $distDir)) {
    New-Item -ItemType Directory -Path $distDir -Force | Out-Null
}

$testExe = Join-Path $distDir 'PetitPlanetFpsUnlocker.Tests.exe'

try {
    & $csc `
        /nologo `
        /warn:4 `
        /target:exe `
        /platform:x64 `
        /optimize+ `
        /utf8output `
        "/out:$testExe" `
        /reference:System.dll `
        (Join-Path $testDir 'SelfTests.cs') `
        (Join-Path $srcDir 'AssemblyInfo.cs') `
        (Join-Path $srcDir 'DiagLogger.cs') `
        (Join-Path $srcDir 'AppConfig.cs') `
        (Join-Path $srcDir 'NativeMethods.cs') `
        (Join-Path $srcDir 'FpsUnlockerEngine.cs')

    if ($LASTEXITCODE -ne 0) {
        throw "测试程序编译失败，退出码: $LASTEXITCODE"
    }

    & $testExe
    if ($LASTEXITCODE -ne 0) {
        throw "自动化测试未通过，退出码: $LASTEXITCODE"
    }
}
finally {
    if (Test-Path $testExe) {
        Remove-Item $testExe -Force -ErrorAction SilentlyContinue
    }
}
