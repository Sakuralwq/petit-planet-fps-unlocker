param(
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$ProbeExe,
    [Parameter(Mandatory)][string]$CsvOut,
    [ValidateRange(1,10000)][int]$Waves = 100,
    [switch]$LogsOnly,
    [ValidateRange(0,60)][int]$SettleSec=15
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/PerfChecks.ps1"
$origTemp, $origTmp = $env:TEMP, $env:TMP
$utf8NoBom = [Text.UTF8Encoding]::new($false)
$rows = New-Object 'System.Collections.Generic.List[string]'
[void]$rows.Add('Scenario,Wave,WorkingSetMB,PrivateWsMB,PrivateBytesMB,CpuMs,Threads,Handles,Gdi,User,IoWriteOps,TopTypes')

function Sample-Proc([int]$procId, [string]$scen, [int]$wave) {
    $line = (& $ProbeExe probe-pid $procId | Select-Object -Last 1).ToString()
    if ($LASTEXITCODE) { throw "Process probe failed" }
    $m = @{}
    foreach ($kvp in ($line -split ',')) { $kv = $kvp -split '=', 2; if ($kv.Count -eq 2) { $m[$kv[0].Trim()] = $kv[1].Trim() } }
    $ht = (& $ProbeExe handle-types $procId | Select-Object -Last 1).ToString()
    if ($LASTEXITCODE -or $ht -notmatch "^TOTAL=\d+;") { throw "Handle probe failed" }
    [void]$rows.Add("$scen,$wave,$($m.WS),$($m.PrivWS),$($m.PrivBytes),$($m.CPUms),$($m.Threads),$($m.Handles),$($m.GDI),$($m.User),$($m.IoWOps),`"$ht`"")
    [IO.File]::WriteAllText($CsvOut, ($rows -join "`n") + "`n", $utf8NoBom)
    Write-Host "[$scen w=$wave] WS=$($m.WS) PrivWS=$($m.PrivWS) PB=$($m.PrivBytes) T=$($m.Threads) H=$($m.Handles) G=$($m.GDI) U=$($m.User)"
    if ($wave -eq 0 -or $wave -eq $Waves -or $wave -eq ($Waves + $SettleSec)) {
        Write-Host "  TYPES: $ht"
    }
}

function Run-Scenario([string]$name, [int]$nWaves, [scriptblock]$step) {
    $iso = New-Item -ItemType Directory -Path (Join-Path $origTemp ('pp-h100-' + [Guid]::NewGuid().ToString('N'))) -Force
    $shared = New-Item -ItemType Directory -Path (Join-Path $iso.FullName 'PP-UI-103\shared') -Force
    [IO.File]::WriteAllBytes((Join-Path $shared.FullName 'config.ini'), $utf8NoBom.GetBytes("TargetFps=165`r`nAutoAttach=False`r`nAutoClose=False`r`nBackgroundFps=30`r`nReduceBackground=False`r`nMinimizeToTrayOnClose=True`r`nMainLanguage=zh-CN`r`n"))
    $p = $null
    try {
        $env:TEMP = $env:TMP = $iso.FullName
        $p = Start-Process -FilePath $Exe -ArgumentList '--offline-ui-test' -PassThru
        $env:TEMP = $origTemp; $env:TMP = $origTmp
        for ($i = 0; $i -lt 150; $i++) { $p.Refresh(); if ($p.MainWindowHandle -ne [IntPtr]::Zero) { break }; Start-Sleep -Milliseconds 50 }
        Start-Sleep -Seconds 3
        $h = $p.MainWindowHandle
        if (!$h.ToInt64()) { throw 'missing window' }
        $win = if ($name -ne 'ZeroUIA') { [Windows.Automation.AutomationElement]::FromHandle($h) }
        $script:actionCounts = @{}
        Sample-Proc $p.Id $name 0
        for ($w = 1; $w -le $nWaves; $w++) {
            Write-Host "BEGIN $name $w"
            & $step $h $win $w
            if ($w -in @(1, 5, 10, 25, 50, 75, $nWaves)) {
                Sample-Proc $p.Id $name $w
            }
        }
        for ($t=15; $t -le $SettleSec; $t+=15) {
            Start-Sleep -Seconds 15
            Sample-Proc $p.Id $name ($nWaves + $t)
        }
        foreach ($action in ($script:actionCounts.Keys | Sort-Object)) {
            Write-Host "COUNT $name $action=$($script:actionCounts[$action])"
        }
        Exit-TestApp $p $h
    } finally {
        if ($p) { try { if (-not $p.HasExited) { Write-Warning 'Aborted wave cleanup'; $p.Kill(); [void]$p.WaitForExit(5000) } } catch {}; $p.Dispose() }
        $env:TEMP = $origTemp; $env:TMP = $origTmp
        Remove-Item -LiteralPath $iso.FullName -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if (!$LogsOnly) {
    Run-Scenario 'ZeroUIA' $Waves {
        param($h,$win,$w)
        $fpsV = if ($w % 2 -eq 0) { 120 } else { 240 }
        Set-TestPreset $h $fpsV "$($iso.FullName)/PP-UI-103/ui.trace"
        Hide-TestWindow $h $false
        Restore-TestWindow $h $iso.FullName
    }
    Run-Scenario 'DisplayOnly' $Waves {
        param($h,$win,$w)
        Invoke-El $win NavDisplay sel
        Invoke-El $win NavHome sel
    }
    Run-Scenario 'LangPopupOnly' $Waves {
        param($h,$win,$w)
        if ($w -eq 1) { Invoke-El $win NavPrefs sel }
        Invoke-El $win Language ec
    }
    Run-Scenario 'FullUIA_NoEventPipe' $Waves {
        param($h,$win,$w)
        Invoke-PageWalk $h
        Hide-TestWindow $h $false
        Restore-TestWindow $h $iso.FullName
    }
}
Run-Scenario 'LogsOnly' $Waves {
    param($h,$win,$w)
    Invoke-El $win NavLogs sel
    Invoke-El $win NavHome sel
}
Write-Host "COMPLETE $([IO.Path]::GetFileName($CsvOut))"
