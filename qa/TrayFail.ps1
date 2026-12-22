# Offline real-window test for P2-3: when tray icon creation fails, close-to-tray MUST keep window visible and warn.
param([Parameter(Mandatory)][string]$Exe)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TfWin {
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr wp, IntPtr lp);
}
'@
$oldTemp, $oldTmp, $oldForce = $env:TEMP, $env:TMP, $env:PP_UI_FORCE_TRAY_FAIL
$work = New-Item -ItemType Directory -Path (Join-Path $oldTemp ('pp-trayfail-' + [Guid]::NewGuid().ToString('N'))) -Force
$p = $null; $p2 = $null
try {
    $env:TEMP = $env:TMP = $work.FullName
    $env:PP_UI_FORCE_TRAY_FAIL = '1'
    $shared = New-Item -ItemType Directory -Path (Join-Path $work.FullName 'PP-UI-103\shared') -Force
    $cfg = Join-Path $shared.FullName 'config.ini'
    $trace = Join-Path $work.FullName 'PP-UI-103\ui.trace'
    [IO.File]::WriteAllText($cfg, "TargetFps=165`r`nAutoAttach=False`r`nMinimizeToTrayOnClose=True`r`nMainLanguage=en`r`n", [Text.UTF8Encoding]::new($false))
    $p = Start-Process -FilePath $Exe -ArgumentList '--offline-ui-test' -PassThru -WindowStyle Normal
    for ($i = 0; $i -lt 100; $i++) {
        $p.Refresh()
        if ($p.HasExited) { throw "Exited early ($($p.ExitCode))" }
        if ($p.MainWindowHandle -ne [IntPtr]::Zero -and (Test-Path -LiteralPath $trace)) { break }
        Start-Sleep -Milliseconds 100
    }
    Start-Sleep -Milliseconds 900
    $hwnd = $p.MainWindowHandle
    if ($hwnd -eq [IntPtr]::Zero) { throw 'MainWindowHandle is zero' }
    if (-not [TfWin]::IsWindowVisible($hwnd)) { throw 'Window not visible after startup' }
    # Trigger close-to-tray (WM_CLOSE) while tray creation is forced to fail!
    [void][TfWin]::PostMessageW($hwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
    Start-Sleep -Milliseconds 700
    $p.Refresh()
    if ($p.HasExited) { throw 'App exited instead of staying visible on tray failure' }
    if (-not [TfWin]::IsWindowVisible($hwnd)) { throw 'FAIL P2-3: window was HIDDEN despite tray icon creation failure!' }
    $traceTxt = Get-Content -LiteralPath $trace -Raw
    if ($traceTxt -notmatch ' tray-fallback ') { throw "FAIL P2-3: expected tray-fallback trace, got: $traceTxt" }
    Write-Host 'PASS P2-3 real-window close-to-tray keeps window visible & logs tray-fallback when tray creation fails'
    # Duplicate launch wakes/restores window cleanly
    $p2 = Start-Process -FilePath $Exe -ArgumentList '--offline-ui-test' -PassThru -WindowStyle Normal
    for ($i = 0; $i -lt 80; $i++) {
        $p2.Refresh()
        if ($p2.MainWindowHandle -ne [IntPtr]::Zero -or $p2.HasExited) { break }
        Start-Sleep -Milliseconds 80
    }
    Start-Sleep -Milliseconds 300
    $traceTxt2 = Get-Content -LiteralPath $trace -Raw
    if ($traceTxt2 -notmatch ' restore ') { throw 'FAIL P2-3: duplicate launch did not signal restore' }
    Write-Host 'PASS P2-3 duplicate launch wakes window cleanly while tray is unavailable'
    [void]$p2.CloseMainWindow(); [void]$p2.WaitForExit(5000)
    # Trigger explicit tray-exit hook (0x8069) to exit cleanly
    [void][TfWin]::PostMessageW($hwnd, 0x8069, [IntPtr]::Zero, [IntPtr]::Zero)
    if (-not $p.WaitForExit(8000) -or $p.ExitCode -ne 0) { throw "Clean exit failed (exit=$($p.ExitCode))" }
    Write-Host 'PASS P2-3 clean exit via Quit after tray failure'
} finally {
    if ($p2) { try { if (-not $p2.HasExited) { $p2.Kill(); [void]$p2.WaitForExit(3000) } } catch {}; $p2.Dispose() }
    if ($p)  { try { if (-not $p.HasExited)  { $p.Kill();  [void]$p.WaitForExit(3000) } } catch {}; $p.Dispose() }
    $env:TEMP, $env:TMP, $env:PP_UI_FORCE_TRAY_FAIL = $oldTemp, $oldTmp, $oldForce
    if (Test-Path -LiteralPath $work.FullName) { Remove-Item -LiteralPath $work.FullName -Recurse -Force -ErrorAction SilentlyContinue }
}
