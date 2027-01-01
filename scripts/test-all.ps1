# Run full Rust + C# ABI interop & QA test suites in an isolated temp directory.
$ErrorActionPreference = 'Stop'
$oldTemp, $oldTmp = $env:TEMP, $env:TMP
$work = New-Item -ItemType Directory -Path (Join-Path $oldTemp ([IO.Path]::GetRandomFileName()))
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $env:TEMP = $env:TMP = $work.FullName
    & ./scripts/test.ps1
    if ($LASTEXITCODE) { throw "Rust workspace checks/tests failed ($LASTEXITCODE)" }

    & cargo rustc --release --locked -p pp-ffi --lib --crate-type cdylib
    if ($LASTEXITCODE) { throw "Rust core DLL release build failed ($LASTEXITCODE)" }

    & cargo build --release --locked -p pp-hud-agent
    if ($LASTEXITCODE) { throw "Rust HUD agent DLL release build failed ($LASTEXITCODE)" }

    & cargo build --release --locked -p pp-multi-agent
    if ($LASTEXITCODE) { throw "Rust multi-instance agent DLL release build failed ($LASTEXITCODE)" }

    & "$PSScriptRoot/build-fps-agent.ps1" | Out-Host

    $logs = & dotnet run --project qa/LogTests.csproj -p:UseSharedCompilation=false
    $logs
    if ($LASTEXITCODE -or !($logs -match "^PASS ")) { throw "Log tests failed ($LASTEXITCODE)" }

    $win32 = & dotnet run --project qa/Win32Tests.csproj -p:UseSharedCompilation=false
    $win32
    if ($LASTEXITCODE -or !($win32 -match '^SUMMARY: passed=[1-9][0-9]* failed=0$')) { throw "Win32 tests failed ($LASTEXITCODE)" }

    $abi = & dotnet run --project qa/AbiInteropTests.csproj -p:UseSharedCompilation=false
    $abi
    if ($LASTEXITCODE -or !($abi -match '^SUMMARY: passed=[1-9][0-9]* failed=0$')) { throw "ABI interop tests failed ($LASTEXITCODE)" }

    $ui = & dotnet run --project qa/ui/UiStateAndI18nTests.csproj -p:UseSharedCompilation=false
    $ui
    if ($LASTEXITCODE -or !($ui -match '^SUMMARY: passed=[1-9][0-9]* failed=0$')) { throw "UI state/i18n tests failed ($LASTEXITCODE)" }

    & ./qa/PathCases.ps1
    if ($LASTEXITCODE) { throw "Installer RuntimeCheck path/uninsNNN tests failed ($LASTEXITCODE)" }
} finally {
    $env:TEMP, $env:TMP = $oldTemp, $oldTmp
    Pop-Location
    if ($work.Parent.FullName -ne (Get-Item -LiteralPath $oldTemp).FullName) { throw 'Unexpected temporary path' }
    Remove-Item -LiteralPath $work.FullName -Recurse -Force
}
