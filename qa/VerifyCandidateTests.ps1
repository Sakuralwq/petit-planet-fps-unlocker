# Positive and negative regression tests for scripts/verify-candidate.ps1 (P2-1).
param(
    [Parameter(Mandatory)][string]$RepoRoot,
    [Parameter(Mandatory)][string]$BaseCandidateDir,
    [Parameter(Mandatory)][string]$BaseCommit
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$verifier = Join-Path $RepoRoot 'scripts\verify-candidate.ps1'
$utf8NoBom = [Text.UTF8Encoding]::new($false)
$work = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ('pp-vc-tests-' + [Guid]::NewGuid().ToString('N'))) -Force
$passed = 0
$failed = 0

function Run-Verifier([string[]]$vArgs) {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $out = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $verifier @vArgs 2>&1
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $prev
    }
    return @{ Code = $code; Text = ($out | ForEach-Object { $_.ToString() }) -join "`n" }
}

function Assert-Fail([string]$name, [string[]]$vArgs, [string]$expectedPattern = '') {
    $res = Run-Verifier $vArgs
    if ($res.Code -eq 0) {
        $script:failed++
        Write-Host "FAIL (expected failure, got 0): $name :: $($res.Text)"
        return
    }
    if ($expectedPattern -and $res.Text -notmatch $expectedPattern) {
        $script:failed++
        Write-Host "FAIL (wrong error): $name :: expected='$expectedPattern' got='$($res.Text)'"
        return
    }
    $script:passed++
    Write-Host "PASS (rejected): $name"
}

function Assert-Pass([string]$name, [string[]]$vArgs, [string]$expectedPattern = '') {
    $res = Run-Verifier $vArgs
    if ($res.Code -ne 0) {
        $script:failed++
        Write-Host "FAIL (expected 0, got $($res.Code)): $name :: $($res.Text)"
        return
    }
    if ($expectedPattern -and $res.Text -notmatch $expectedPattern) {
        $script:failed++
        Write-Host "FAIL (missing expected output): $name :: expected='$expectedPattern' got='$($res.Text)'"
        return
    }
    $script:passed++
    Write-Host "PASS (accepted): $name"
}

function Clone-Candidate([string]$label) {
    $dst = Join-Path $work $label
    Copy-Item -LiteralPath $BaseCandidateDir -Destination $dst -Recurse
    return $dst
}

function Rewrite-Manifest([string]$dir) {
    # Compute recursive SHA256SUMS.txt directly so negative tests reach -Verify (not blocked early by -WriteManifest).
    $fullRoot = [IO.Path]::GetFullPath($dir).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    $lines = Get-ChildItem -LiteralPath $dir -Recurse -File -Force |
        Where-Object { $_.FullName.Substring($fullRoot.Length).Replace('\', '/') -cne 'SHA256SUMS.txt' } |
        ForEach-Object {
            $rel = $_.FullName.Substring($fullRoot.Length).Replace('\', '/')
            $h = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            "$h  $rel"
        } | Sort-Object
    [IO.File]::WriteAllText((Join-Path $dir 'SHA256SUMS.txt'), ($lines -join "`n") + "`n", $utf8NoBom)
}

function Make-SyntheticComplete([string]$dir, [string]$commit) {
    $setupHash = (Get-FileHash -LiteralPath (Join-Path $dir 'PetitPlanetFpsUnlocker-v1.0.4-v3-Setup-x64.exe') -Algorithm SHA256).Hash.ToLowerInvariant()
    $zipHash   = (Get-FileHash -LiteralPath (Join-Path $dir 'PetitPlanetFpsUnlocker-v1.0.4-v3-x64.zip') -Algorithm SHA256).Hash.ToLowerInvariant()
    $liteHash  = (Get-FileHash -LiteralPath (Join-Path $dir 'PetitPlanetFpsUnlocker-v1.0.4-v3-Lite-x64.exe') -Algorithm SHA256).Hash.ToLowerInvariant()
    $hashes = @{ 'v3-Setup' = $setupHash; 'v3-ZIP' = $zipHash; 'v3-Lite' = $liteHash }

    # Ensure sizes-v3-vs-v1.csv matches $commit prefix
    $sizesPath = Join-Path $dir 'Performance\sizes-v3-vs-v1.csv'
    $short7 = $commit.Substring(0, 7)
    $sText = [IO.File]::ReadAllText($sizesPath, $utf8NoBom)
    $sText = [regex]::Replace($sText, '(?m)^v3-[0-9a-f]{7,40},', "v3-$short7,")
    [IO.File]::WriteAllText($sizesPath, $sText, $utf8NoBom)

    # Synthetic provenance is confined to disposable verifier fixtures.
    foreach ($table in 'uia-vs-nouia-v3','idle-60s-v3','cold-start-v3-vs-v1','wakeups-v3') {
        $path = Join-Path $dir "Performance\$table.csv"
        $data = Import-Csv $path -Encoding UTF8
        foreach ($row in $data) {
            $channel = ($row.Variant -split '-')[0..1] -join '-'
            if ($table -like 'uia-*') {
                $channel = 'v3-ZIP'
                $at = @{baseline=0;'wave1-0s'=5;'wave1-30s'=35;'wave2-0s'=40;'wave2-60s'=100}
                $row | Add-Member -Force NoteProperty ActualSec $at[$row.Stage]
            }
            if ($table -like 'idle-*') { $row | Add-Member -Force NoteProperty ActualSec $row.ElapsedSec }
            $row | Add-Member -Force NoteProperty Collector PerfProbeR2
            $row | Add-Member -Force NoteProperty CollectionMode formal
            $row | Add-Member -Force NoteProperty SourceCommit $commit
            $row | Add-Member -Force NoteProperty ArtifactSHA256 $hashes[$channel]
        }
        $data | Export-Csv $path -Encoding UTF8 -NoTypeInformation
    }

    # Full runtime-states-v3.csv with SourceCommit & ArtifactSHA256
    $rt = New-Object 'System.Collections.Generic.List[string]'
    [void]$rt.Add('Variant,State,WorkingSetMB,PrivateWsMB,PrivateBytesMB,CpuMs,Threads,Handles,Gdi,User,IoReadOps,IoWriteOps,IoReadBytes,IoWriteBytes,Note,SourceCommit,ArtifactSHA256,Collector,CollectionMode')
    foreach ($v in @('v3-Setup','v3-ZIP','v3-Lite')) {
        $ah = $hashes[$v]
        $isLite = ($v -eq 'v3-Lite')
        $ws = if ($isLite) { '51.0' } else { '155.0' }
        $pws = if ($isLite) { '11.8' } else { '44.5' }
        $pb = if ($isLite) { '30.2' } else { '105.0' }
        foreach ($st in @('idle-initial','idle-10s','minimized-5s','tray-hidden-10s','waiting-for-game','in-game')) {
            [void]$rt.Add("$v,$st,$ws,$pws,$pb,200.0,24,500,50,50,100,20,10000,4000,formal,$commit,$ah,PerfProbeR2,formal")
        }
        if ($isLite) {
            [void]$rt.Add("$v,hud-toggle,N/A,N/A,N/A,N/A,N/A,N/A,N/A,N/A,N/A,N/A,N/A,N/A,NOT_APPLICABLE_LITE_NO_HUD,$commit,$ah,PerfProbeR2,formal")
        } else {
            [void]$rt.Add("$v,hud-toggle,$ws,$pws,$pb,210.0,24,500,50,50,100,20,10000,4000,formal,$commit,$ah,PerfProbeR2,formal")
        }
        [void]$rt.Add("$v,post-app-exit,0,0,0,0,0,0,0,0,0,0,0,0,lingeringProcesses=0;exitCode=0;normal,$commit,$ah,PerfProbeR2,formal")
    }
    [IO.File]::WriteAllText((Join-Path $dir 'Performance\runtime-states-v3.csv'), ($rt -join "`n") + "`n", $utf8NoBom)

    # Full long-soak-v3.csv reaching 1800s for ALL 3 channels, formal non-EventPipe mode
    $ls = New-Object 'System.Collections.Generic.List[string]'
    [void]$ls.Add('Variant,Mode,ElapsedSec,TraceLines,WorkingSetMB,PrivateWsMB,PrivateBytesMB,CpuMs,Threads,Handles,Gdi,User,IoWriteOps,SourceCommit,ArtifactSHA256,Collector,CollectionMode,ActualSec')
    foreach ($v in @('v3-Setup','v3-ZIP','v3-Lite')) {
        $ah = $hashes[$v]
        $isLite = ($v -eq 'v3-Lite')
        $ws = if ($isLite) { '51.0' } else { '155.0' }
        $pws = if ($isLite) { '11.8' } else { '44.5' }
        $pb = if ($isLite) { '30.2' } else { '105.0' }
        foreach ($sec in (0..30 | ForEach-Object { $_*60 })) {
            [void]$ls.Add("$v,formal-in-game,$sec,0,$ws,$pws,$pb,200.0,24,500,50,50,20,$commit,$ah,PerfProbeR2,formal,$sec")
        }
    }
    [IO.File]::WriteAllText((Join-Path $dir 'Performance\long-soak-v3.csv'), ($ls -join "`n") + "`n", $utf8NoBom)
    Rewrite-Manifest $dir
}

try {
    # 1. Positive offline check
    Assert-Fail 'legacy-unbound' @('-CandidateDir',$BaseCandidateDir,'-Verify','-Mode','Full','-ExpectedCommit',$BaseCommit) 'provenance'

    # 2. Portable / WriteManifest / omitted ExpectedCommit with -RequireCompleteAcceptance
    Assert-Fail 'complete-with-portable' @('-CandidateDir', $BaseCandidateDir, '-Verify', '-Mode', 'Portable', '-ExpectedCommit', $BaseCommit, '-RequireCompleteAcceptance') 'Full'
    Assert-Fail 'complete-with-writemanifest' @('-CandidateDir', $BaseCandidateDir, '-WriteManifest', '-Mode', 'Full', '-ExpectedCommit', $BaseCommit, '-RequireCompleteAcceptance') 'Verify'
    Assert-Fail 'complete-without-commit' @('-CandidateDir', $BaseCandidateDir, '-Verify', '-Mode', 'Full', '-RequireCompleteAcceptance') 'ExpectedCommit'

    # 3. Synthetic valid complete acceptance fixture MUST pass (and warn CSV != L3)
    $dOk = Clone-Candidate 'ok-complete'
    Make-SyntheticComplete $dOk $BaseCommit
    Assert-Pass 'complete-synthetic-valid' @('-CandidateDir', $dOk, '-Verify', '-Mode', 'Full', '-ExpectedCommit', $BaseCommit, '-RequireCompleteAcceptance') 'does NOT replace'

    $offline = Clone-Candidate 'offline'
    Make-SyntheticComplete $offline $BaseCommit
    foreach ($file in Get-ChildItem "$offline/Performance" -Filter '*.csv') {
        $body = [IO.File]::ReadAllText($file.FullName)
        if ($body -notmatch 'CollectionMode') { continue }
        $body = $body.Replace('v3-Lite,formal-in-game','v3-Lite,offline-tray-hidden').Replace('formal-in-game','offline-multi-wave-tray-fg-eventpipe').Replace('formal','offline')
        [IO.File]::WriteAllText($file.FullName,$body,$utf8NoBom)
    }
    Rewrite-Manifest $offline
    Assert-Pass 'offline-synthetic' @('-CandidateDir',$offline,'-Verify','-Mode','Full','-ExpectedCommit',$BaseCommit) 'offline-only'

    foreach ($case in 'idle-59-60','idle-gap','idle-span','idle-order','idle-source','uia-hash','uia-commit','uia-mode','uia-time','uia-stage','uia-source','soak-time','exit-code') {
        $table = switch -Wildcard ($case) {
            'idle-*' { 'idle-60s' }
            'uia-*' { 'uia-vs-nouia' }
            'soak-*' { 'long-soak' }
            'exit-*' { 'runtime-states' }
        }
        $path = "$dOk/Performance/$table-v3.csv"
        $original = [IO.File]::ReadAllBytes($path)
        $data = @(Import-Csv $path)
        $reason = 'provenance'
        switch ($case) {
            'idle-59-60' { $data[0].ElapsedSec=59; $data[1].ElapsedSec=60; $data=$data[0,1]+$data[5..($data.Count-1)]; $reason='idle schedule' }
            'idle-gap' { $data[1].ActualSec=14; $data[2].ActualSec=31; $reason='idle interval' }
            'idle-span' { $data[4].ActualSec=59.99; $reason='idle span' }
            'idle-order' { $data[1].ElapsedSec=30; $reason='idle schedule' }
            'idle-source' { $data[0].Collector='unknown' }
            'uia-hash' { $data[1].ArtifactSHA256='0'*64 }
            'uia-commit' { $data[2].SourceCommit='0'*40 }
            'uia-mode' { $data[3].CollectionMode='offline' }
            'uia-time' { $data[4].ActualSec=99; $reason='UIA interval' }
            'uia-stage' { $data[3].Stage='extra'; $reason='stage order' }
            'uia-source' { $data[0].Collector='' }
            'soak-time' { $data[30].ActualSec=1799; $reason='reach' }
            'exit-code' { ($data | Where-Object State -eq post-app-exit)[0].Note='lingeringProcesses=0;exitCode=1;normal'; $reason='normal exit' }
        }
        $data | Export-Csv $path -NoTypeInformation -Encoding UTF8
        Rewrite-Manifest $dOk
        Assert-Fail $case @('-CandidateDir',$dOk,'-Verify','-Mode','Full','-ExpectedCommit',$BaseCommit,'-RequireCompleteAcceptance') $reason
        [IO.File]::WriteAllBytes($path,$original)
    }

    # 4. Simulate omitting all game states from an otherwise valid fixture.
    $dDel = Clone-Candidate 'del-unmeasured'
    Make-SyntheticComplete $dDel $BaseCommit
    $rtDel = Join-Path $dDel 'Performance\runtime-states-v3.csv'
    $kept = @(Get-Content -LiteralPath $rtDel -Encoding UTF8 | Where-Object { $_ -notmatch ',(waiting-for-game|in-game|hud-toggle),' })
    [IO.File]::WriteAllText($rtDel, ($kept -join "`n") + "`n", $utf8NoBom)
    Rewrite-Manifest $dDel
    Assert-Fail 'complete-deleted-all-unmeasured' @('-CandidateDir', $dDel, '-Verify', '-Mode', 'Full', '-ExpectedCommit', $BaseCommit, '-RequireCompleteAcceptance') 'missing required Variant'

    # 5. Missing one channel (v3-Setup missing in-game)
    $dMiss = Clone-Candidate 'missing-one-channel'
    Make-SyntheticComplete $dMiss $BaseCommit
    $rtMiss = Join-Path $dMiss 'Performance\runtime-states-v3.csv'
    $keptMiss = @(Get-Content -LiteralPath $rtMiss -Encoding UTF8 | Where-Object { $_ -notmatch '^v3-Setup,in-game,' })
    [IO.File]::WriteAllText($rtMiss, ($keptMiss -join "`n") + "`n", $utf8NoBom)
    Rewrite-Manifest $dMiss
    Assert-Fail 'complete-missing-setup-ingame' @('-CandidateDir', $dMiss, '-Verify', '-Mode', 'Full', '-ExpectedCommit', $BaseCommit, '-RequireCompleteAcceptance')

    # 6. Missing Lite NOT_APPLICABLE hud-toggle row
    $dLiteHud = Clone-Candidate 'missing-lite-hud-na'
    Make-SyntheticComplete $dLiteHud $BaseCommit
    $rtLH = Join-Path $dLiteHud 'Performance\runtime-states-v3.csv'
    $keptLH = @(Get-Content -LiteralPath $rtLH -Encoding UTF8 | Where-Object { $_ -notmatch '^v3-Lite,hud-toggle,' })
    [IO.File]::WriteAllText($rtLH, ($keptLH -join "`n") + "`n", $utf8NoBom)
    Rewrite-Manifest $dLiteHud
    Assert-Fail 'complete-missing-lite-hud-na' @('-CandidateDir', $dLiteHud, '-Verify', '-Mode', 'Full', '-ExpectedCommit', $BaseCommit, '-RequireCompleteAcceptance')

    # 7. Duplicate row in runtime-states
    $dDup = Clone-Candidate 'dup-row'
    Make-SyntheticComplete $dDup $BaseCommit
    $rtDup = Join-Path $dDup 'Performance\runtime-states-v3.csv'
    $dupLine = (Get-Content -LiteralPath $rtDup -Encoding UTF8 | Where-Object { $_ -match '^v3-ZIP,in-game,' } | Select-Object -First 1)
    [IO.File]::AppendAllText($rtDup, $dupLine + "`n", $utf8NoBom)
    Rewrite-Manifest $dDup
    Assert-Fail 'complete-duplicate-row' @('-CandidateDir', $dDup, '-Verify', '-Mode', 'Full', '-ExpectedCommit', $BaseCommit, '-RequireCompleteAcceptance')

    # 8. Fake / spoofed variant row
    $dFake = Clone-Candidate 'fake-row'
    Make-SyntheticComplete $dFake $BaseCommit
    $rtFake = Join-Path $dFake 'Performance\runtime-states-v3.csv'
    $ahFake = (Get-FileHash -LiteralPath (Join-Path $dFake 'PetitPlanetFpsUnlocker-v1.0.4-v3-x64.zip') -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::AppendAllText($rtFake, "v3-Spoof,in-game,155.0,44.5,105.0,100.0,20,400,50,50,1,1,1,1,formal,$BaseCommit,$ahFake`n", $utf8NoBom)
    Rewrite-Manifest $dFake
    Assert-Fail 'complete-spoof-variant' @('-CandidateDir', $dFake, '-Verify', '-Mode', 'Full', '-ExpectedCommit', $BaseCommit, '-RequireCompleteAcceptance')

    # 9. Old commit in runtime-states SourceCommit
    $dOld = Clone-Candidate 'old-commit'
    Make-SyntheticComplete $dOld $BaseCommit
    $rtOld = Join-Path $dOld 'Performance\runtime-states-v3.csv'
    $oldTxt = [IO.File]::ReadAllText($rtOld, $utf8NoBom).Replace($BaseCommit, 'bc8e57f000000000000000000000000000000000')
    [IO.File]::WriteAllText($rtOld, $oldTxt, $utf8NoBom)
    Rewrite-Manifest $dOld
    Assert-Fail 'complete-old-commit' @('-CandidateDir', $dOld, '-Verify', '-Mode', 'Full', '-ExpectedCommit', $BaseCommit, '-RequireCompleteAcceptance')

    # 10. Wrong ArtifactSHA256
    $dBadArt = Clone-Candidate 'bad-artifact-hash'
    Make-SyntheticComplete $dBadArt $BaseCommit
    $lsBad = Join-Path $dBadArt 'Performance\long-soak-v3.csv'
    $zipH = (Get-FileHash -LiteralPath (Join-Path $dBadArt 'PetitPlanetFpsUnlocker-v1.0.4-v3-x64.zip') -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText($lsBad, [IO.File]::ReadAllText($lsBad, $utf8NoBom).Replace($zipH, ('0' * 64)), $utf8NoBom)
    Rewrite-Manifest $dBadArt
    Assert-Fail 'complete-bad-artifact-sha' @('-CandidateDir', $dBadArt, '-Verify', '-Mode', 'Full', '-ExpectedCommit', $BaseCommit, '-RequireCompleteAcceptance')

    # 11. Short soak duration (< 1800s)
    $dShort = Clone-Candidate 'short-soak'
    Make-SyntheticComplete $dShort $BaseCommit
    $lsShort = Join-Path $dShort 'Performance\long-soak-v3.csv'
    [IO.File]::WriteAllText($lsShort, [IO.File]::ReadAllText($lsShort, $utf8NoBom).Replace(',1800,', ',1740,'), $utf8NoBom)
    Rewrite-Manifest $dShort
    Assert-Fail 'complete-short-soak' @('-CandidateDir', $dShort, '-Verify', '-Mode', 'Full', '-ExpectedCommit', $BaseCommit, '-RequireCompleteAcceptance')

    # 12. Disallowed EventPipe mode in long-soak
    $dEp = Clone-Candidate 'eventpipe-soak'
    Make-SyntheticComplete $dEp $BaseCommit
    $lsEp = Join-Path $dEp 'Performance\long-soak-v3.csv'
    [IO.File]::WriteAllText($lsEp, [IO.File]::ReadAllText($lsEp, $utf8NoBom).Replace(',formal-in-game,', ',multi-wave-tray-fg-eventpipe,'), $utf8NoBom)
    Rewrite-Manifest $dEp
    Assert-Fail 'complete-eventpipe-mode' @('-CandidateDir', $dEp, '-Verify', '-Mode', 'Full', '-ExpectedCommit', $BaseCommit, '-RequireCompleteAcceptance')

    # 13. Missing required table (wakeups-v3.csv absent)
    $dNoWk = Clone-Candidate 'missing-wakeups'
    Make-SyntheticComplete $dNoWk $BaseCommit
    Remove-Item -LiteralPath (Join-Path $dNoWk 'Performance\wakeups-v3.csv') -Force
    Rewrite-Manifest $dNoWk
    Assert-Fail 'complete-missing-wakeups' @('-CandidateDir', $dNoWk, '-Verify', '-Mode', 'Full', '-ExpectedCommit', $BaseCommit, '-RequireCompleteAcceptance')

    # 14. Missing v3-Setup series in long-soak
    $dNoSetupSoak = Clone-Candidate 'missing-setup-soak'
    Make-SyntheticComplete $dNoSetupSoak $BaseCommit
    $lsNS = Join-Path $dNoSetupSoak 'Performance\long-soak-v3.csv'
    $keptNS = @(Get-Content -LiteralPath $lsNS -Encoding UTF8 | Where-Object { $_ -notmatch '^v3-Setup,' })
    [IO.File]::WriteAllText($lsNS, ($keptNS -join "`n") + "`n", $utf8NoBom)
    Rewrite-Manifest $dNoSetupSoak
    Assert-Fail 'complete-missing-setup-soak' @('-CandidateDir', $dNoSetupSoak, '-Verify', '-Mode', 'Full', '-ExpectedCommit', $BaseCommit, '-RequireCompleteAcceptance')

    # 15. Old commit in sizes-v3-vs-v1.csv
    $dOldSz = Clone-Candidate 'old-commit-sizes'
    Make-SyntheticComplete $dOldSz $BaseCommit
    $szOld = Join-Path $dOldSz 'Performance\sizes-v3-vs-v1.csv'
    [IO.File]::WriteAllText($szOld, [IO.File]::ReadAllText($szOld, $utf8NoBom).Replace("v3-$($BaseCommit.Substring(0,7)),", 'v3-bc8e57f,'), $utf8NoBom)
    Rewrite-Manifest $dOldSz
    Assert-Fail 'complete-old-commit-sizes' @('-CandidateDir', $dOldSz, '-Verify', '-Mode', 'Full', '-ExpectedCommit', $BaseCommit, '-RequireCompleteAcceptance')

    foreach ($case in @('unknown-mode','offline-runtime','false-exit','old-idle','offline-startup','bad-wakeups')) {
        $dir = Clone-Candidate $case
        Make-SyntheticComplete $dir $BaseCommit
        $rt = Join-Path $dir 'Performance/runtime-states-v3.csv'
        $ls = Join-Path $dir 'Performance/long-soak-v3.csv'
        switch ($case) {
            'old-idle' { $file=Join-Path $dir 'Performance/idle-60s-v3.csv'; [IO.File]::WriteAllText($file,[IO.File]::ReadAllText($file).Replace($BaseCommit,('0'*40)),$utf8NoBom) }
            'offline-startup' { $file=Join-Path $dir 'Performance/cold-start-v3-vs-v1.csv'; [IO.File]::WriteAllText($file,[IO.File]::ReadAllText($file).Replace('formal','offline'),$utf8NoBom) }
            'bad-wakeups' { $file=Join-Path $dir 'Performance/wakeups-v3.csv'; [IO.File]::WriteAllText($file,[IO.File]::ReadAllText($file).Replace($zipH,('0'*64)),$utf8NoBom) }
            'unknown-mode' { [IO.File]::WriteAllText($ls,[IO.File]::ReadAllText($ls).Replace('formal-in-game','unknown'),$utf8NoBom) }
            'offline-runtime' { [IO.File]::WriteAllText($rt,[IO.File]::ReadAllText($rt).Replace(',formal,',',offline,'),$utf8NoBom) }
            'false-exit' { [IO.File]::WriteAllText($rt,[IO.File]::ReadAllText($rt).Replace('lingeringProcesses=0','lingeringProcesses=01'),$utf8NoBom) }
        }
        Rewrite-Manifest $dir
        Assert-Fail $case @('-CandidateDir',$dir,'-Verify','-Mode','Full','-ExpectedCommit',$BaseCommit,'-RequireCompleteAcceptance')
    }
    Write-Host "SUMMARY: passed=$passed failed=$failed"
    if ($failed -gt 0) { exit 1 }
} finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
}
