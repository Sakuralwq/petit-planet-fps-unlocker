# Five-locale real-window P2-01 visibility refresh driver.
# Uses offline --offline-ui-test with PP_UI_P201_TEST=1; never accesses a game process.
# Pure ASCII script using Unicode escapes so Windows PowerShell 5.1 reads it consistently on any locale.
param(
    [Parameter(Mandatory)][string]$Exe,
    [string]$CsvOut
)
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition 'using System;using System.Runtime.InteropServices;public static class P201Win { [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr wp, IntPtr lp); }'

function Unesc([string]$s) { return [regex]::Unescape($s) }

$cases = @(
    @{ Locale = 'zh-CN'; Hidden = (Unesc '\u4e0d\u53ef\u89c1'); Visible = (Unesc '\u53ef\u89c1') },
    @{ Locale = 'en';    Hidden = 'Hidden';                     Visible = 'Visible' },
    @{ Locale = 'zh-TW'; Hidden = (Unesc '\u4e0d\u53ef\u898b'); Visible = (Unesc '\u53ef\u898b') },
    @{ Locale = 'ja';    Hidden = (Unesc '\u975e\u8868\u793a'); Visible = (Unesc '\u8868\u793a') },
    @{ Locale = 'ko';    Hidden = (Unesc '\uc228\uae40');       Visible = (Unesc '\ud45c\uc2dc\ub428') }
)

function Parse-Snap([string]$line) {
    if ($line -notmatch 'p201-snap-(\d+)-(.*)$') {
        throw "Unexpected p201-snap line: $line"
    }
    return [pscustomobject]@{
        RenderCount = [int]$Matches[1]
        Seen = $Matches[2].Trim()
    }
}

$exeFull = [IO.Path]::GetFullPath($Exe)
if (-not (Test-Path -LiteralPath $exeFull -PathType Leaf)) { throw "Missing executable: $exeFull" }

$oldTemp, $oldTmp, $oldP201 = $env:TEMP, $env:TMP, $env:PP_UI_P201_TEST
$results = New-Object System.Collections.Generic.List[object]

try {
    foreach ($c in $cases) {
        $sub = New-Item -ItemType Directory -Path (Join-Path $oldTemp ('pp-p201-' + [Guid]::NewGuid().ToString('N')))
        $proc = $null
        try {
            $env:TEMP = $env:TMP = $sub.FullName
            $env:PP_UI_P201_TEST = '1'
            $sharedDir = New-Item -ItemType Directory -Path "$($sub.FullName)\PP-UI-103\shared"
            $cfgPath = Join-Path $sharedDir.FullName 'config.ini'
            $tracePath = "$($sub.FullName)\PP-UI-103\ui.trace"
            $ini = "TargetFps=165`r`nAutoAttach=False`r`nAutoClose=False`r`nBackgroundFps=30`r`nReduceBackground=True`r`nMinimizeToTrayOnClose=False`r`nMainLanguage=$($c.Locale)`r`n"
            [IO.File]::WriteAllText($cfgPath, $ini, [Text.UTF8Encoding]::new($false))

            $proc = Start-Process -FilePath $exeFull -ArgumentList '--offline-ui-test' -PassThru -WindowStyle Normal
            for ($i = 0; $i -lt 150; $i++) {
                $proc.Refresh()
                if ($proc.HasExited) { throw "P2-01 $($c.Locale) exited early ($($proc.ExitCode))" }
                if ($proc.MainWindowHandle -ne [IntPtr]::Zero -and (Test-Path -LiteralPath $tracePath)) { break }
                Start-Sleep -Milliseconds 100
            }
            if ($proc.MainWindowHandle -eq [IntPtr]::Zero) { throw "P2-01 $($c.Locale) window handle missing" }
            Start-Sleep -Milliseconds 1000

            $hwnd = $proc.MainWindowHandle
            function Get-TraceLines {
                for ($try = 0; $try -lt 8; $try++) {
                    try {
                        $fs = New-Object IO.FileStream($tracePath, [IO.FileMode]::Open, [IO.FileAccess]::Read, ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
                        try {
                            $sr = New-Object IO.StreamReader($fs, [Text.UTF8Encoding]::new($false))
                            try {
                                $raw = $sr.ReadToEnd()
                                if ($raw.Length -eq 0) { return @() }
                                return @($raw -split "`r?`n" | Where-Object { $_.Length -gt 0 })
                            } finally { $sr.Dispose() }
                        } finally { $fs.Dispose() }
                    } catch [IO.IOException] {
                        if ($try -eq 7) { throw }
                        Start-Sleep -Milliseconds 40
                    }
                }
            }
            function Request-Snap([int]$minSnapCount) {
                [void][P201Win]::PostMessage($hwnd, 0x806A, [IntPtr]1, [IntPtr]::Zero)
                $deadline = (Get-Date).AddSeconds(6)
                while ((Get-Date) -lt $deadline) {
                    $snaps = @(Get-TraceLines | Where-Object { $_ -match ' p201-snap-' })
                    if ($snaps.Count -ge $minSnapCount) { return (Parse-Snap $snaps[-1]) }
                    Start-Sleep -Milliseconds 80
                }
                throw "P2-01 $($c.Locale) timed out waiting for p201-snap #$minSnapCount"
            }

            $snap0 = Request-Snap 1
            $visStartLines = @(Get-TraceLines | Where-Object { $_ -match ' p201-tick-Visible-False-' }).Count
            $deadline = (Get-Date).AddSeconds(20)
            while ((Get-Date) -lt $deadline) {
                $cur = @(Get-TraceLines | Where-Object { $_ -match ' p201-tick-Visible-False-' }).Count
                if (($cur - $visStartLines) -ge 11) { break }
                Start-Sleep -Milliseconds 250
            }
            $visEndLines = @(Get-TraceLines | Where-Object { $_ -match ' p201-tick-Visible-False-' }).Count
            $stableVisTicks = $visEndLines - $visStartLines
            $snap1 = Request-Snap 2
            $stableVisRenders = $snap1.RenderCount - $snap0.RenderCount

            # Flip Visible -> NotVisible
            $flipHidBefore = @(Get-TraceLines | Where-Object { $_ -match ' p201-flip-NotVisible ' }).Count
            [void][P201Win]::PostMessage($hwnd, 0x806A, [IntPtr]0, [IntPtr]::Zero)
            $flipHidOk = $false
            $deadline = (Get-Date).AddSeconds(6)
            while ((Get-Date) -lt $deadline) {
                $lines = Get-TraceLines
                if ((@($lines | Where-Object { $_ -match ' p201-flip-NotVisible ' }).Count -gt $flipHidBefore) -and
                    (@($lines | Where-Object { $_ -match ' p201-tick-NotVisible-True-' }).Count -ge 1)) { $flipHidOk = $true; break }
                Start-Sleep -Milliseconds 120
            }
            if (-not $flipHidOk) { throw "P2-01 $($c.Locale) timed out waiting for p201-flip-NotVisible and tick" }
            Start-Sleep -Milliseconds 350
            $snap2 = Request-Snap 3
            $flipToHiddenRenders = $snap2.RenderCount - $snap1.RenderCount

            $hidStartLines = @(Get-TraceLines | Where-Object { $_ -match ' p201-tick-NotVisible-False-' }).Count
            $deadline = (Get-Date).AddSeconds(20)
            while ((Get-Date) -lt $deadline) {
                $cur = @(Get-TraceLines | Where-Object { $_ -match ' p201-tick-NotVisible-False-' }).Count
                if (($cur - $hidStartLines) -ge 11) { break }
                Start-Sleep -Milliseconds 250
            }
            $hidEndLines = @(Get-TraceLines | Where-Object { $_ -match ' p201-tick-NotVisible-False-' }).Count
            $stableHidTicks = $hidEndLines - $hidStartLines
            $snap3 = Request-Snap 4
            $stableHidRenders = $snap3.RenderCount - $snap2.RenderCount

            # Flip NotVisible -> Visible
            $flipVisBefore = @(Get-TraceLines | Where-Object { $_ -match ' p201-flip-Visible ' }).Count
            [void][P201Win]::PostMessage($hwnd, 0x806A, [IntPtr]0, [IntPtr]::Zero)
            $flipVisOk = $false
            $deadline = (Get-Date).AddSeconds(6)
            while ((Get-Date) -lt $deadline) {
                $lines = Get-TraceLines
                if ((@($lines | Where-Object { $_ -match ' p201-flip-Visible ' }).Count -gt $flipVisBefore) -and
                    (@($lines | Where-Object { $_ -match ' p201-tick-Visible-True-' }).Count -ge 1)) { $flipVisOk = $true; break }
                Start-Sleep -Milliseconds 120
            }
            if (-not $flipVisOk) { throw "P2-01 $($c.Locale) timed out waiting for p201-flip-Visible and tick" }
            Start-Sleep -Milliseconds 350
            $snap4 = Request-Snap 5
            $flipToVisibleRenders = $snap4.RenderCount - $snap3.RenderCount

            [void]$proc.CloseMainWindow()
            if (-not $proc.WaitForExit(8000)) { throw "P2-01 $($c.Locale) did not exit cleanly" }
            $exitCode = $proc.ExitCode

            $row = [pscustomobject]@{
                Locale = $c.Locale
                StableVisTicks = $stableVisTicks
                StableVisRenders = $stableVisRenders
                FlipToHiddenRenders = $flipToHiddenRenders
                SeenHidden = $snap2.Seen
                StableHidTicks = $stableHidTicks
                StableHidRenders = $stableHidRenders
                FlipToVisibleRenders = $flipToVisibleRenders
                SeenVisible = $snap4.Seen
                ExitCode = $exitCode
            }
            [void]$results.Add($row)

            # Note: Trace format strips model/UI tokens after the seen text (e.g., "Hidden model=165 UI=165").
            $seenHidClean = ($snap2.Seen -replace '\s+model=\d+\s+UI=-?\d+$', '').Trim()
            $seenVisClean = ($snap4.Seen -replace '\s+model=\d+\s+UI=-?\d+$', '').Trim()
            $row.SeenHidden = $seenHidClean
            $row.SeenVisible = $seenVisClean

            if ($stableVisTicks -lt 11 -or $stableVisRenders -ne 0 -or
                $flipToHiddenRenders -ne 1 -or $seenHidClean -cne $c.Hidden -or
                $stableHidTicks -lt 11 -or $stableHidRenders -ne 0 -or
                $flipToVisibleRenders -ne 1 -or $seenVisClean -cne $c.Visible -or
                $exitCode -ne 0) {
                throw "FAIL P2-01 $($c.Locale): visTicks=$stableVisTicks visR=$stableVisRenders flipH=$flipToHiddenRenders seenH='$seenHidClean' (exp '$($c.Hidden)') hidTicks=$stableHidTicks hidR=$stableHidRenders flipV=$flipToVisibleRenders seenV='$seenVisClean' (exp '$($c.Visible)') exit=$exitCode"
            }
            "PASS P2-01 $($c.Locale): visTicks=$stableVisTicks visR=$stableVisRenders flipH=$flipToHiddenRenders seenH=$seenHidClean hidTicks=$stableHidTicks hidR=$stableHidRenders flipV=$flipToVisibleRenders seenV=$seenVisClean exit=$exitCode"
        } finally {
            if ($proc) {
                try { if (-not $proc.HasExited) { $proc.Kill(); $proc.WaitForExit() } } catch {}
                try { $proc.Dispose() } catch {}
            }
            $env:TEMP, $env:TMP, $env:PP_UI_P201_TEST = $oldTemp, $oldTmp, $oldP201
            if ($sub -and (Test-Path -LiteralPath $sub.FullName)) {
                Remove-Item -LiteralPath $sub.FullName -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
    }

    if ($CsvOut) {
        $csvDir = Split-Path -Parent ([IO.Path]::GetFullPath($CsvOut))
        if ($csvDir -and -not (Test-Path -LiteralPath $csvDir)) { New-Item -ItemType Directory -Path $csvDir -Force | Out-Null }
        $header = 'Locale,StableVisTicks,StableVisRenders,FlipToHiddenRenders,SeenHidden,StableHidTicks,StableHidRenders,FlipToVisibleRenders,SeenVisible,ExitCode'
        $lines = @($header) + @($results | ForEach-Object {
            "$($_.Locale),$($_.StableVisTicks),$($_.StableVisRenders),$($_.FlipToHiddenRenders),$($_.SeenHidden),$($_.StableHidTicks),$($_.StableHidRenders),$($_.FlipToVisibleRenders),$($_.SeenVisible),$($_.ExitCode)"
        })
        [IO.File]::WriteAllText([IO.Path]::GetFullPath($CsvOut), ($lines -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
        "Wrote P2-01 CSV: $CsvOut"
    }
} finally {
    $env:TEMP, $env:TMP, $env:PP_UI_P201_TEST = $oldTemp, $oldTmp, $oldP201
}
