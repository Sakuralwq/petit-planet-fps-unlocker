param(
    [Parameter(Mandatory)][string]$ZipExe,
    [Parameter(Mandatory)][string]$LiteExe,
    [Parameter(Mandatory)][string]$PerfDir,
    [Parameter(Mandatory)][ValidateSet('Soak','Short','Compare','Light','Runtime','LiteRestore')][string]$Suite,
    [int]$SoakSec=1860,
    [int]$SoakIntervalSec=60
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
. "$PSScriptRoot/PerfChecks.ps1"
$probe="$PSScriptRoot\probe\bin\Release\net10.0-windows\PerfProbeR2.exe"
$epExe="$PSScriptRoot\gc\bin\Release\net10.0-windows\EventPipeGc.exe"
[void](New-Item -ItemType Directory -Path $perfDir -Force)
$utf8NoBom = [Text.UTF8Encoding]::new($false)
$origTemp = $env:TEMP
$origTmp = $env:TMP

$source = Get-OfflineSource $ZipExe $LiteExe
if ($Suite -eq 'Soak' -and ($SoakIntervalSec -ne 60 -or $SoakSec -lt 120 -or $SoakSec%60)) { throw 'Expected whole minutes, minimum two' }

function Log([string]$msg) {
    $ts = (Get-Date).ToString('HH:mm:ss')
    Write-Host "[$ts] $msg"
}

function Parse-ProbeSingle([int]$TargetPid) {
    $line = (& $probe probe-pid $TargetPid | Select-Object -Last 1).ToString()
    if ($LASTEXITCODE) { throw "probe failed" }
    $map = @{}
    foreach ($part in ($line -split ',')) {
        $kv = $part -split '=', 2
        if ($kv.Count -eq 2) { $map[$kv[0].Trim()] = $kv[1].Trim() }
    }
    return $map
}

function Parse-ProbeSnapshot([int]$TargetPid, [int]$WinSec) {
    $lines = & $probe snapshot $TargetPid $WinSec 2>&1 | ForEach-Object { $_.ToString() }
    if ($LASTEXITCODE) { throw "snapshot failed" }
    $res = @{ Sec=$WinSec; CpuDelta=0; IoR=0; IoW=0; Ts=0; Te=0; Exited=0; Surv=0; NewC=0; TotC=0 }
    foreach ($ln in $lines) {
        if ($ln -match 'WindowSec=([\d.]+) Threads=(\d+)->(\d+)\(exited=(\d+)\)') {
            $res.Sec = $Matches[1]; $res.Ts = $Matches[2]; $res.Te = $Matches[3]; $res.Exited = $Matches[4]
        } elseif ($ln -match 'CpuDeltaMs=([\d.-]+) IoROpsDelta=(\d+) IoWOpsDelta=(\d+)') {
            $res.CpuDelta = $Matches[1]; $res.IoR = $Matches[2]; $res.IoW = $Matches[3]
        } elseif ($ln -match 'CtxSw: surviving=(\d+) new=(\d+) total=(\d+)') {
            $res.Surv = $Matches[1]; $res.NewC = $Matches[2]; $res.TotC = $Matches[3]
        }
    }
    return $res
}

function Count-Trace([string]$TracePath) {
    if (-not (Test-Path -LiteralPath $TracePath)) { return 0 }
    return (Get-Content -LiteralPath $TracePath -ErrorAction SilentlyContinue | Measure-Object).Count
}

function New-Iso([bool]$MinToTray) {
    $root = New-Item -ItemType Directory -Path (Join-Path $origTemp ('pp-v3perf-' + [Guid]::NewGuid().ToString('N'))) -Force
    $shared = New-Item -ItemType Directory -Path (Join-Path $root.FullName 'PP-UI-103\shared') -Force
    $ini = "TargetFps=165`r`nAutoAttach=False`r`nAutoClose=False`r`nBackgroundFps=30`r`nReduceBackground=False`r`nMinimizeOnLaunch=False`r`nMinimizeToTrayOnClose=$MinToTray`r`nMainLanguage=zh-CN`r`n"
    [IO.File]::WriteAllBytes((Join-Path $shared.FullName 'config.ini'), $utf8NoBom.GetBytes($ini))
    return @{ Root=$root.FullName; Trace=(Join-Path $root.FullName 'PP-UI-103\ui.trace') }
}

function Start-IsoApp([string]$Bin, $Iso) {
    $env:TEMP = $Iso.Root
    $env:TMP = $Iso.Root
    try {
        $p = Start-Process -FilePath $Bin -ArgumentList '--offline-ui-test' -PassThru
    } finally {
        $env:TEMP = $origTemp
        $env:TMP = $origTmp
    }
    try {
        for ($i = 0; $i -lt 150; $i++) {
            $p.Refresh()
            if ($p.HasExited) { throw "$Bin exited early ($($p.ExitCode))" }
            if ($p.MainWindowHandle -ne [IntPtr]::Zero) { break }
            Start-Sleep -Milliseconds 50
        }
        if ($p.MainWindowHandle -eq [IntPtr]::Zero) { throw "$Bin missing HWND" }
        return $p
    } catch { Stop-IsoApp $p $null; throw }
}

function Stop-IsoApp($Proc, $Iso) {
    if ($Proc) {
        try { if (-not $Proc.HasExited) { Write-Warning "Cleanup only, no exit evidence for PID $($Proc.Id)"; $Proc.Kill(); [void]$Proc.WaitForExit(5000) } } catch {}
        try { $Proc.Dispose() } catch {}
    }
    $env:TEMP = $origTemp; $env:TMP = $origTmp
    if ($Iso -and (Test-Path -LiteralPath $Iso.Root)) {
        Remove-Item -LiteralPath $Iso.Root -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Hide-ToTray($Proc, [string]$Variant) {
    Hide-TestWindow $Proc.MainWindowHandle ($Variant -like '*-Lite')
}

if ($Suite -in 'Light','LiteRestore') {
    if (Test-Path "$PerfDir/light.csv") { throw 'Use fresh output for Light' }
    $groups = if ($Suite -eq 'LiteRestore') { 'LiteRestore' } else { 'LiteIdle','Idle','WaveOff','WaveOn' }
    foreach ($group in $groups) {
        Log "BEGIN $group"
        $isLite = $group -like 'Lite*'
        $bin = if ($isLite) { $LiteExe } else { $ZipExe }
        $iso = New-Iso $true
        $p = $ep = $null
        try {
            $p = Start-IsoApp $bin $iso
            Start-Sleep -Seconds 3
            $h = $p.MainWindowHandle
            Hide-TestWindow $h $isLite
            $gc = "$PerfDir/light-gc.csv"
            if ($group -eq 'WaveOn') {
                if (Test-Path $gc) { throw 'Use fresh output for GC' }
                $ep = Start-Process $epExe -ArgumentList ('{0} 35 2 "{1}"' -f $p.Id,$gc) -WindowStyle Hidden -PassThru
            }
            Start-Sleep -Seconds 2
            $timer = [Diagnostics.Stopwatch]::StartNew()
            foreach ($sec in 0,5,10,15,20,25,30) {
                $delay = 1000*$sec - $timer.ElapsedMilliseconds
                if ($delay -gt 0) { Start-Sleep -Milliseconds $delay }
                if ($p.HasExited -or ($ep -and $ep.HasExited) -or [SoakWin]::IsWindowVisible($h)) { throw 'Lost tray state or collector' }
                $actual = $timer.ElapsedMilliseconds
                if ($actual -gt 1000*$sec+500) { throw "Late sample $group $sec" }
                $s = Parse-ProbeSingle $p.Id
                $types = & $probe handle-types $p.Id | Select-Object -Last 1
                if ($LASTEXITCODE -or $types -notmatch '^TOTAL=\d+;') { throw 'Missing handle breakdown' }
                [pscustomobject]@{
                    SourceCommit=$source.Commit; ArtifactSHA256=$(if ($isLite) { $source['v3-Lite'] } else { $source['v3-ZIP'] })
                    CollectionMode='offline-light'; Collector='PerfProbeR2'
                    Group=$group; PlannedSec=$sec; ActualMs=$actual; Handles=$s.Handles; CpuMs=$s.CPUms
                    WS=$s.WS; PrivateWS=$s.PrivWS; PrivateBytes=$s.PrivBytes; Threads=$s.Threads
                    Gdi=$s.GDI; User=$s.User; Types=$types
                } | Export-Csv "$PerfDir/light.csv" -Append -NoTypeInformation
                if ($group -in 'WaveOff','WaveOn','LiteRestore' -and $sec -in 0,10,20) {
                    Write-Host "WAVE after $sec"
                    Restore-TestWindow $h $iso.Root
                    if (!$isLite) { Invoke-PageWalk $h } else { Start-Sleep -Milliseconds 1000 }
                    Hide-TestWindow $h $isLite
                }
            }
            if ($ep) { Confirm-GcCapture $ep $gc 32 2 10000 }
            Restore-TestWindow $h $iso.Root
            Exit-TestApp $p $h $isLite $iso.Root
            Log "PASS $group"
        } finally {
            if ($ep) {
                if (!$ep.HasExited) { Write-Warning 'Aborted collector cleanup'; $ep.Kill(); $ep.WaitForExit() }
                $ep.Dispose()
            }
            Stop-IsoApp $p $iso
        }
    }
    return
}

if ($Suite -in 'Short','Compare') {
    # 2. cold-start-v3-vs-v1.csv (n=5 each)
    $coldLines = New-Object 'System.Collections.Generic.List[string]'
    [void]$coldLines.Add('Variant,Run,HwndMs,FirstTraceMs,ResponsiveMs')
    foreach ($entry in @(@{V='v3-ZIP';B=$zipExe;L=$false}, @{V='v3-Lite';B=$liteExe;L=$true})) {
        for ($run = 1; $run -le 5; $run++) {
            $iso = New-Iso $false
            $p = $null
            try {
                $env:TEMP = $iso.Root; $env:TMP = $iso.Root
                $sw = [Diagnostics.Stopwatch]::StartNew()
                $psi = New-Object Diagnostics.ProcessStartInfo
                $psi.FileName = $entry.B
                $psi.Arguments = '--offline-ui-test'
                $psi.UseShellExecute = $false
                $p = [Diagnostics.Process]::Start($psi)
                $env:TEMP = $origTemp; $env:TMP = $origTmp
                $hwndMs = -1.0; $traceMs = -1.0
                while ($sw.ElapsedMilliseconds -lt 15000) {
                    $p.Refresh()
                    if ($p.HasExited) { throw "cold start exited $($p.ExitCode)" }
                    if ($hwndMs -lt 0 -and $p.MainWindowHandle -ne [IntPtr]::Zero) { $hwndMs = $sw.Elapsed.TotalMilliseconds }
                    if (-not $entry.L -and $traceMs -lt 0 -and (Test-Path -LiteralPath $iso.Trace)) { $traceMs = $sw.Elapsed.TotalMilliseconds }
                    if ($hwndMs -ge 0 -and ($entry.L -or $traceMs -ge 0)) { break }
                    Start-Sleep -Milliseconds 5
                }
                if ($hwndMs -lt 0) { throw "cold start timeout" }
                $ftStr = if ($entry.L) { '-1' } else { '{0:F1}' -f $traceMs }
                if (!$p.WaitForInputIdle(5000) -or !$p.Responding) { throw 'window not responsive' }
                $ready = $sw.Elapsed.TotalMilliseconds
                [void]$coldLines.Add(("{0},{1},{2:F1},{3},{4:F1}" -f $entry.V, $run, $hwndMs, $ftStr, $ready))
                Start-Sleep -Milliseconds 250
                Exit-TestApp $p $p.MainWindowHandle $false $null $true
            } finally { Stop-IsoApp $p $iso }
        }
        Log "Completed cold-start 5x for $($entry.V)"
    }
    [IO.File]::WriteAllText("$perfDir\cold-start-v3-vs-v1.csv", ($coldLines -join "`n") + "`n", $utf8NoBom)
    Set-OfflineSource "$perfDir/cold-start-v3-vs-v1.csv" $source
    Log "Wrote cold-start-v3-vs-v1.csv"

}

if ($Suite -ne 'Soak') {
    # 3. runtime-states-v3.csv
    $rtLines = New-Object 'System.Collections.Generic.List[string]'
    [void]$rtLines.Add('Variant,State,WorkingSetMB,PrivateWsMB,PrivateBytesMB,CpuMs,Threads,Handles,Gdi,User,IoReadOps,IoWriteOps,IoReadBytes,IoWriteBytes,Note')
    foreach ($entry in @(@{V='v3-ZIP';B=$zipExe;L=$false}, @{V='v3-Lite';B=$liteExe;L=$true})) {
        $iso = New-Iso $true
        $p = $null
        try {
            $p = Start-IsoApp $entry.B $iso
            Start-Sleep -Seconds 2
            $s0 = Parse-ProbeSingle $p.Id
            [void]$rtLines.Add("$($entry.V),idle-initial,$($s0.WS),$($s0.PrivWS),$($s0.PrivBytes),$($s0.CPUms),$($s0.Threads),$($s0.Handles),$($s0.GDI),$($s0.User),$($s0.IoROps),$($s0.IoWOps),$($s0.IoRBytes),$($s0.IoWBytes),")
            Start-Sleep -Seconds 10
            $s1 = Parse-ProbeSingle $p.Id
            [void]$rtLines.Add("$($entry.V),idle-10s,$($s1.WS),$($s1.PrivWS),$($s1.PrivBytes),$($s1.CPUms),$($s1.Threads),$($s1.Handles),$($s1.GDI),$($s1.User),$($s1.IoROps),$($s1.IoWOps),$($s1.IoRBytes),$($s1.IoWBytes),")
            $hwnd = $p.MainWindowHandle
            [void][SoakWin]::ShowWindow($hwnd, 6)
            Start-Sleep -Seconds 5
            $iconic = [SoakWin]::IsIconic($hwnd)
            if (!$iconic) { throw "Not minimized" }
            $s2 = Parse-ProbeSingle $p.Id
            [void]$rtLines.Add("$($entry.V),minimized-5s,$($s2.WS),$($s2.PrivWS),$($s2.PrivBytes),$($s2.CPUms),$($s2.Threads),$($s2.Handles),$($s2.GDI),$($s2.User),$($s2.IoROps),$($s2.IoWOps),$($s2.IoRBytes),$($s2.IoWBytes),iconic=$iconic")
            if (![SoakWin]::IsWindowVisible($hwnd)) { Restore-TestWindow $hwnd $iso.Root }
            else {
                [void][SoakWin]::ShowWindow($hwnd, 9)
                Confirm-Step unminimize { [SoakWin]::IsWindowVisible($hwnd) -and ![SoakWin]::IsIconic($hwnd) }
            }
            Start-Sleep -Seconds 1
            Hide-ToTray $p $entry.V
            Start-Sleep -Seconds 10
            $vis = [SoakWin]::IsWindowVisible($hwnd)
            if ($vis) { throw "Not hidden" }
            $s3 = Parse-ProbeSingle $p.Id
            [void]$rtLines.Add("$($entry.V),tray-hidden-10s,$($s3.WS),$($s3.PrivWS),$($s3.PrivBytes),$($s3.CPUms),$($s3.Threads),$($s3.Handles),$($s3.GDI),$($s3.User),$($s3.IoROps),$($s3.IoWOps),$($s3.IoRBytes),$($s3.IoWBytes),vis=$vis")
            Restore-TestWindow $hwnd $iso.Root
            Exit-TestApp $p $hwnd $entry.L $iso.Root
            [void]$rtLines.Add("$($entry.V),post-app-exit,0,0,0,0,0,0,0,0,0,0,0,0,lingeringProcesses=0;exitCode=0;normal")
        } finally { Stop-IsoApp $p $iso }
        Log "Completed runtime-states for $($entry.V)"
    }
    [IO.File]::WriteAllText("$perfDir\runtime-states-v3.csv", ($rtLines -join "`n") + "`n", $utf8NoBom)
    Set-OfflineSource "$perfDir/runtime-states-v3.csv" $source
    Log "Wrote runtime-states-v3.csv"
    if ($Suite -in 'Compare','Runtime') { return }
    # 4. idle-60s-v3.csv (0,15,30,45,60s)
    $idleLines = New-Object 'System.Collections.Generic.List[string]'
    [void]$idleLines.Add('Variant,ElapsedSec,TraceLines,WorkingSetMB,PrivateWsMB,PrivateBytesMB,CpuMs,Threads,Handles,Gdi,User,IoWriteOps,ActualSec')
    foreach ($entry in @(@{V='v3-ZIP';B=$zipExe}, @{V='v3-Lite';B=$liteExe})) {
        $iso = New-Iso $false
        $p = $null
        try {
            $p = Start-IsoApp $entry.B $iso
            Start-Sleep -Seconds 3
            $clock = [Diagnostics.Stopwatch]::StartNew()
            foreach ($sec in @(0,15,30,45,60)) {
                $delay = 1000*$sec + 20 - $clock.ElapsedMilliseconds
                if ($delay -gt 0) { Start-Sleep -Milliseconds $delay }
                if (!$sec) { $clock.Restart(); $at=0 } else { $at=$clock.ElapsedMilliseconds/1000 }
                $s = Parse-ProbeSingle $p.Id
                $tl = Count-Trace $iso.Trace
                [void]$idleLines.Add("$($entry.V),$sec,$tl,$($s.WS),$($s.PrivWS),$($s.PrivBytes),$($s.CPUms),$($s.Threads),$($s.Handles),$($s.GDI),$($s.User),$($s.IoWOps),$at")
            }
            Exit-TestApp $p $p.MainWindowHandle $false $null $true
        } finally { Stop-IsoApp $p $iso }
        Log "Completed idle-60s for $($entry.V)"
    }
    [IO.File]::WriteAllText("$perfDir\idle-60s-v3.csv", ($idleLines -join "`n") + "`n", $utf8NoBom)
    Set-OfflineSource "$perfDir/idle-60s-v3.csv" $source
    Log "Wrote idle-60s-v3.csv"

    # 5. wakeups-v3.csv (30s windows matching v2!)
    $wkLines = New-Object 'System.Collections.Generic.List[string]'
    [void]$wkLines.Add('Variant,Mode,WindowSec,TraceDelta,CpuDeltaMs,IoReadOpsDelta,IoWriteOpsDelta,ThreadsStart,ThreadsEnd,ExitedThreads,SurvivingCtxSwDelta,NewThreadCtxSw,ObservedCtxSwDelta,Notes')
    foreach ($entry in @(@{V='v3-ZIP';B=$zipExe}, @{V='v3-Lite';B=$liteExe})) {
        foreach ($mode in @('foreground-idle','tray-hidden')) {
            $iso = New-Iso ($mode -eq 'tray-hidden')
            $p = $null
            try {
                $p = Start-IsoApp $entry.B $iso
                Start-Sleep -Seconds 3
                $hwnd = $p.MainWindowHandle
                if ($mode -eq 'tray-hidden') {
                    Hide-ToTray $p $entry.V
                    Start-Sleep -Seconds 2
                }
                $vis = [SoakWin]::IsWindowVisible($hwnd)
                $t0 = Count-Trace $iso.Trace
                $snap = Parse-ProbeSnapshot $p.Id 30
                $t1 = Count-Trace $iso.Trace
                $note = "vis=$vis;NtQuerySystemInformation5_nonETW"

                [void]$wkLines.Add("$($entry.V),$mode,$($snap.Sec),$($t1-$t0),$($snap.CpuDelta),$($snap.IoR),$($snap.IoW),$($snap.Ts),$($snap.Te),$($snap.Exited),$($snap.Surv),$($snap.NewC),$($snap.TotC),$note")
                if ($mode -eq "tray-hidden") { Restore-TestWindow $hwnd $iso.Root }
                Exit-TestApp $p $hwnd ($mode -eq "tray-hidden" -and $entry.V -like "*-Lite") $iso.Root ($mode -ne "tray-hidden")
            } finally { Stop-IsoApp $p $iso }
        }
        Log "Completed wakeups 30s for $($entry.V)"
    }
    [IO.File]::WriteAllText("$perfDir\wakeups-v3.csv", ($wkLines -join "`n") + "`n", $utf8NoBom)
    Set-OfflineSource "$perfDir/wakeups-v3.csv" $source
    Log "Wrote wakeups-v3.csv"

    # 6. uia-vs-nouia-v3.csv
    $uiaLines = New-Object 'System.Collections.Generic.List[string]'
    [void]$uiaLines.Add('Group,Stage,TraceLines,WorkingSetMB,PrivateWsMB,PrivateBytesMB,CpuMs,Threads,Handles,Gdi,User,IoReadOps,IoWriteOps,ActualSec')
    foreach ($grp in @('ZeroUIA','HighUIA')) {
        $iso = New-Iso $false
        $p = $null
        try {
            $p = Start-IsoApp $zipExe $iso
            Start-Sleep -Seconds 3
            $hwnd = $p.MainWindowHandle
            $clock = [Diagnostics.Stopwatch]::StartNew()
            $s = Parse-ProbeSingle $p.Id
            [void]$uiaLines.Add("$grp,baseline,$(Count-Trace $iso.Trace),$($s.WS),$($s.PrivWS),$($s.PrivBytes),$($s.CPUms),$($s.Threads),$($s.Handles),$($s.GDI),$($s.User),$($s.IoROps),$($s.IoWOps),0")
            # Wave 1
            if ($grp -eq 'ZeroUIA') {
                for ($i = 0; $i -lt 50; $i++) {
                    $fpsV = if ($i % 2 -eq 0) { 120 } else { 240 }
                    Set-TestPreset $hwnd $fpsV $iso.Trace
                    Start-Sleep -Milliseconds 35
                }
                Start-Sleep -Milliseconds 500
            } else {
                for ($w = 0; $w -lt 5; $w++) { Invoke-PageWalk $hwnd ($w -eq 2) }
            }
            $at = $clock.ElapsedMilliseconds/1000
            $s = Parse-ProbeSingle $p.Id
            [void]$uiaLines.Add("$grp,wave1-0s,$(Count-Trace $iso.Trace),$($s.WS),$($s.PrivWS),$($s.PrivBytes),$($s.CPUms),$($s.Threads),$($s.Handles),$($s.GDI),$($s.User),$($s.IoROps),$($s.IoWOps),$at")
            Start-Sleep -Seconds 30
            $at = $clock.ElapsedMilliseconds/1000
            $s = Parse-ProbeSingle $p.Id
            [void]$uiaLines.Add("$grp,wave1-30s,$(Count-Trace $iso.Trace),$($s.WS),$($s.PrivWS),$($s.PrivBytes),$($s.CPUms),$($s.Threads),$($s.Handles),$($s.GDI),$($s.User),$($s.IoROps),$($s.IoWOps),$at")
            # Wave 2
            if ($grp -eq 'ZeroUIA') {
                for ($i = 0; $i -lt 50; $i++) {
                    $fpsV = if ($i % 2 -eq 0) { 120 } else { 240 }
                    Set-TestPreset $hwnd $fpsV $iso.Trace
                    Start-Sleep -Milliseconds 35
                }
                Start-Sleep -Milliseconds 500
            } else {
                for ($w = 0; $w -lt 5; $w++) { Invoke-PageWalk $hwnd ($w -eq 2) }
            }
            $at = $clock.ElapsedMilliseconds/1000
            $s = Parse-ProbeSingle $p.Id
            [void]$uiaLines.Add("$grp,wave2-0s,$(Count-Trace $iso.Trace),$($s.WS),$($s.PrivWS),$($s.PrivBytes),$($s.CPUms),$($s.Threads),$($s.Handles),$($s.GDI),$($s.User),$($s.IoROps),$($s.IoWOps),$at")
            Start-Sleep -Seconds 60
            $at = $clock.ElapsedMilliseconds/1000
            $s = Parse-ProbeSingle $p.Id
            [void]$uiaLines.Add("$grp,wave2-60s,$(Count-Trace $iso.Trace),$($s.WS),$($s.PrivWS),$($s.PrivBytes),$($s.CPUms),$($s.Threads),$($s.Handles),$($s.GDI),$($s.User),$($s.IoROps),$($s.IoWOps),$at")
            Exit-TestApp $p $p.MainWindowHandle $false $null $true
        } finally { Stop-IsoApp $p $iso }
        Log "Completed uia-vs-nouia $grp"
    }
    [IO.File]::WriteAllText("$perfDir\uia-vs-nouia-v3.csv", ($uiaLines -join "`n") + "`n", $utf8NoBom)
    Set-OfflineSource "$perfDir/uia-vs-nouia-v3.csv" $source
    Log "Wrote uia-vs-nouia-v3.csv"

    return
}
Log "Starting ${SoakSec}s multi-wave soak (interval=${SoakIntervalSec}s) on v3-ZIP and v3-Lite ..."
$soakLines = New-Object 'System.Collections.Generic.List[string]'
[void]$soakLines.Add('Variant,Mode,ElapsedSec,TraceLines,WorkingSetMB,PrivateWsMB,PrivateBytesMB,CpuMs,Threads,Handles,Gdi,User,IoWriteOps,ActualSec')
$gcCsv = "$perfDir\soak-gc-v3.csv"

$isoZ = New-Iso $true
$isoL = New-Iso $true
$pZ = $null; $pL = $null; $pEp = $null
try {
    $pZ = Start-IsoApp $zipExe $isoZ
    $pL = Start-IsoApp $liteExe $isoL
    Start-Sleep -Seconds 4
    $hZ = $pZ.MainWindowHandle
    $hL = $pL.MainWindowHandle

    # Start passive EventPipeGc reader on v3-ZIP (reports every 30s to soak-gc-v3.csv)
    if (Test-Path $gcCsv) { throw "Use fresh GC output" }
    $epArgs = "$($pZ.Id) $($SoakSec + 35) 30 `"$gcCsv`""
    $pEp = Start-Process -FilePath $epExe -ArgumentList $epArgs -PassThru -WindowStyle Hidden
    Start-Sleep -Seconds 2

    $steps = [int]($SoakSec / $SoakIntervalSec)
    $modeZ = 'offline-multi-wave-tray-fg-eventpipe'
    $modeL = 'offline-tray-hidden'
    # Hide Lite right away; keep Main in fg for 0..60s baseline then hide to tray at t=60
    Hide-ToTray $pL 'v3-Lite'
    Start-Sleep -Milliseconds 500
    if ($pL.HasExited) { throw "Lite exited after SC_CLOSE!" }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    for ($step = 0; $step -le $steps; $step++) {
        $elapsed = $step * $SoakIntervalSec
        if ($step -gt 0) {
            $rem = $elapsed * 1000 + 250 - $sw.ElapsedMilliseconds
            if ($rem -gt 0) { Start-Sleep -Milliseconds $rem }
            # Every 180s starting at t=360s, perform a UIA multi-page wave on Main, then hide back to tray!
            if ($elapsed -ge 360 -and $elapsed -le ($SoakSec - 120) -and ($elapsed % 180 -eq 0)) {
                Restore-TestWindow $hZ $isoZ.Root
                Start-Sleep -Milliseconds 350
                Invoke-PageWalk $hZ (($elapsed % 360) -eq 0)
                Start-Sleep -Milliseconds 300
                Hide-ToTray $pZ 'v3-ZIP'
                Start-Sleep -Milliseconds 300
            } elseif ($elapsed -eq 60) {
                Hide-ToTray $pZ 'v3-ZIP'
            }
            $targetMs = $elapsed * 1000
            $rem = $targetMs - $sw.ElapsedMilliseconds
            if ($rem -gt 0) { Start-Sleep -Milliseconds $rem }
        }
        $pZ.Refresh(); $pL.Refresh()
        if ($pZ.HasExited -or $pL.HasExited) {
            throw "Soak process exited unexpectedly! Z=$($pZ.HasExited) L=$($pL.HasExited) at ${elapsed}s"
        }
        $atZ = $sw.ElapsedMilliseconds/1000
        if ($pEp.HasExited) { throw "GC exited during soak" }
        $sZ = Parse-ProbeSingle $pZ.Id
        $atL = $sw.ElapsedMilliseconds/1000
        if (!$step) { $zeroZ=$atZ; $zeroL=$atL }
        $sL = Parse-ProbeSingle $pL.Id
        [void]$soakLines.Add("v3-ZIP,$modeZ,$elapsed,$(Count-Trace $isoZ.Trace),$($sZ.WS),$($sZ.PrivWS),$($sZ.PrivBytes),$($sZ.CPUms),$($sZ.Threads),$($sZ.Handles),$($sZ.GDI),$($sZ.User),$($sZ.IoWOps),$($atZ-$zeroZ)")
        [void]$soakLines.Add("v3-Lite,$modeL,$elapsed,$(Count-Trace $isoL.Trace),$($sL.WS),$($sL.PrivWS),$($sL.PrivBytes),$($sL.CPUms),$($sL.Threads),$($sL.Handles),$($sL.GDI),$($sL.User),$($sL.IoWOps),$($atL-$zeroL)")
        # Flush progressively so progress survives any interruption
        [IO.File]::WriteAllText("$perfDir\long-soak-v3.csv", ($soakLines -join "`n") + "`n", $utf8NoBom)
        if ($elapsed % 300 -eq 0 -or $elapsed -eq $SoakSec) {
            Log "Soak t=${elapsed}s/${SoakSec}s | ZIP WS=$($sZ.WS) PrivWS=$($sZ.PrivWS) PB=$($sZ.PrivBytes) CPU=$($sZ.CPUms) T=$($sZ.Threads) H=$($sZ.Handles) G=$($sZ.GDI) U=$($sZ.User) | Lite WS=$($sL.WS) PrivWS=$($sL.PrivWS) H=$($sL.Handles)"
        }
    }
    Confirm-GcCapture $pEp $gcCsv ($SoakSec+3) 30 45000
    Restore-TestWindow $hZ $isoZ.Root
    Exit-TestApp $pZ $hZ
    Restore-TestWindow $hL $isoL.Root
    Exit-TestApp $pL $hL $true $isoL.Root
    Set-OfflineSource "$perfDir/long-soak-v3.csv" $source
    Log "Soak COMPLETE (${SoakSec}s). Wrote long-soak-v3.csv and soak-gc-v3.csv"
} finally {
    if ($pEp) { try { if (-not $pEp.HasExited) { Write-Warning 'GC timeout cleanup'; $pEp.Kill(); [void]$pEp.WaitForExit(3000) } } catch {}; try { $pEp.Dispose() } catch {} }
    Stop-IsoApp $pZ $isoZ
    Stop-IsoApp $pL $isoL
}
