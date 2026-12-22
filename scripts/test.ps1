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

$buildDir = Join-Path $distDir ("tests-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $buildDir -ErrorAction Stop | Out-Null
$testExe = Join-Path $buildDir 'PetitPlanetFpsUnlocker.Tests.exe'
$probeExe = Join-Path $buildDir 'Fixture.exe'

try {
    $ilasm = Join-Path (Split-Path $csc) "ilasm.exe"
    & $ilasm /nologo /quiet /x64 /pe64 /exe "/output:$probeExe" "$testDir\Fixture.il"
    if ($LASTEXITCODE) { throw "Probe compilation failed" }
    & $csc `
        /nologo `
        /warn:4 `
        /target:exe `
        /platform:x64 `
        /optimize+ `
        /utf8output `
        "/out:$testExe" `
        /reference:System.dll `
        /reference:System.Drawing.dll `
        /reference:System.Windows.Forms.dll `
        (Join-Path $testDir 'SelfTests.cs') `
        (Join-Path $testDir 'V4Tests.cs') `
        (Join-Path $testDir 'SharedTests.cs') `
        (Join-Path $testDir 'R3Tests.cs') `
        (Join-Path $testDir 'R2Tests.cs') `
        (Join-Path $testDir 'V5Tests.cs') `
        (Join-Path $srcDir 'AssemblyInfo.cs') `
        (Join-Path $srcDir 'Localization.cs') `
        (Join-Path $srcDir 'DiagLogger.cs') `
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
        (Join-Path $srcDir 'MainForm.cs') `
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
    if (Test-Path -LiteralPath $probeExe) {
        Remove-Item -LiteralPath $probeExe -Force
    }
    [IO.Directory]::Delete($buildDir, $false)
}
