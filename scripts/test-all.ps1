# Run from an isolated Windows test environment. Includes the original host discovery probes.
$ErrorActionPreference = 'Stop'
$oldTemp, $oldTmp = $env:TEMP, $env:TMP
$work = New-Item -ItemType Directory -Path (Join-Path $oldTemp ([IO.Path]::GetRandomFileName()))
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $env:TEMP = $env:TMP = $work.FullName
    & ./scripts/test.ps1
    if ($LASTEXITCODE) { throw "Original tests failed ($LASTEXITCODE)" }
    $sources = Get-ChildItem src/*.cs -File | Where-Object Name -ne 'Program.cs'
    & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /platform:x64 "/out:$work/contracts.exe" /utf8output (Resolve-Path qa/Contracts.cs).Path (Resolve-Path qa/LanguageTests.cs).Path $sources.FullName
    if ($LASTEXITCODE) { throw "Contracts compilation failed ($LASTEXITCODE)" }
    & "$work/contracts.exe" --offline-ui-test
    if ($LASTEXITCODE) { throw "Contracts failed ($LASTEXITCODE)" }
    & dotnet run --project qa/LogTests.csproj -p:UseSharedCompilation=false
    if ($LASTEXITCODE) { throw "Log tests failed ($LASTEXITCODE)" }
    & dotnet run --project qa/HudTests.csproj -p:UseSharedCompilation=false
    if ($LASTEXITCODE) { throw "HUD tests failed ($LASTEXITCODE)" }
    $win32 = & dotnet run --project qa/Win32Tests.csproj -p:UseSharedCompilation=false
    $win32
    if ($LASTEXITCODE -or !($win32 -match '^SUMMARY: passed=[1-9][0-9]* failed=0$')) { throw "Win32 tests failed ($LASTEXITCODE)" }
} finally {
    $env:TEMP, $env:TMP = $oldTemp, $oldTmp
    Pop-Location
    if ($work.Parent.FullName -ne (Get-Item -LiteralPath $oldTemp).FullName) { throw 'Unexpected temporary path' }
    Remove-Item -LiteralPath $work.FullName -Recurse -Force
}
