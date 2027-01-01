# Real-window UIA regression test for UI changes:
# 1. HudCard always-visible (no HudExpander), Diagnostics expander preserved, no auto-connect
# 2. Live 5-language switching on BOTH existing and newly created dynamic MultiInstance rows (after InitLanguage)
# 3. Forbidden experimental/internal terminology absence across visible UIA tree
# Uses an isolated LOCALAPPDATA (real non-Demo startup, no game process) so user config is never touched.
param(
    [Parameter(Mandatory)][string]$Exe
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

$exeFull = [IO.Path]::GetFullPath($Exe)
if (-not (Test-Path -LiteralPath $exeFull -PathType Leaf)) { throw "Missing executable: $exeFull" }

$isoRoot = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ('pp-multi-ui-' + [Guid]::NewGuid().ToString('N')))
$cfgDir = New-Item -ItemType Directory -Path (Join-Path $isoRoot.FullName 'PetitPlanetFpsUnlocker')
$cfgPath = Join-Path $cfgDir.FullName 'config.ini'
[IO.File]::WriteAllText($cfgPath, "TargetFps=165`r`nAutoAttach=False`r`nAutoClose=False`r`nMinimizeToTrayOnClose=False`r`nMainLanguage=zh-CN`r`nUnlockMultiInstance=True`r`nMultiInstanceCount=2`r`n", [Text.UTF8Encoding]::new($false))

$oldLocal = $env:LOCALAPPDATA
$proc = $null
try {
    $env:LOCALAPPDATA = $isoRoot.FullName
    $proc = Start-Process -FilePath $exeFull -WindowStyle Normal -PassThru
    for ($i = 0; $i -lt 150; $i++) {
        Start-Sleep -Milliseconds 100
        $proc.Refresh()
        if ($proc.HasExited) { throw "App exited early ($($proc.ExitCode))" }
        if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { break }
    }
    if ($proc.MainWindowHandle -eq [IntPtr]::Zero) { throw "Missing window handle" }
    Start-Sleep -Milliseconds 1200

    $win = [Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
    function Find-Id([string]$id) {
        $cond = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
        $win.FindFirst('Descendants', $cond)
    }
    function Wait-Id([string]$id, [int]$timeoutMs = 3000) {
        $sw = [Diagnostics.Stopwatch]::StartNew()
        while ($sw.ElapsedMilliseconds -lt $timeoutMs) {
            $el = Find-Id $id
            if ($null -ne $el) { return $el }
            Start-Sleep -Milliseconds 100
        }
        return $null
    }
    function Invoke-Id([string]$id) {
        $el = Wait-Id $id 2000
        if (-not $el -and $id -like 'Nav*') {
            $tp = Wait-Id 'TogglePaneButton' 1000
            if ($tp) {
                $pat = $null
                if ($tp.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern, [ref]$pat)) { $pat.Invoke(); Start-Sleep -Milliseconds 300 }
            }
            $el = Wait-Id $id 2000
        }
        if (-not $el) { throw "Control not found: $id" }
        foreach ($patId in 10010, 10000, 10015, 10018) {
            $pat = $null
            if ($el.TryGetCurrentPattern([Windows.Automation.AutomationPattern]::LookupById($patId), [ref]$pat)) {
                switch ($patId) {
                    10000 { $pat.Invoke() }
                    10010 { $pat.Select() }
                    10015 { $pat.Toggle() }
                    10018 { $pat.DoDefaultAction() }
                }
                Start-Sleep -Milliseconds 300
                return
            }
        }
        throw "No pattern for $id"
    }
    function Select-ComboIndex([string]$id, [int]$idx) {
        $box = Wait-Id $id 2500
        if (-not $box) { throw "Missing combo: $id" }
        $ec = $box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
        $ec.Expand()
        Start-Sleep -Milliseconds 300
        $items = $box.FindAll('Descendants', [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem))
        if ($idx -ge $items.Count) { throw "Combo $id index $idx out of range ($($items.Count))" }
        $items[$idx].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 350
        try { $ec.Collapse() } catch {}
        Start-Sleep -Milliseconds 250
    }
    function Assert-Cond([bool]$cond, [string]$msg) {
        if (-not $cond) { throw "FAIL: $msg" }
        Write-Host "PASS: $msg"
    }

    # 1. Navigate to Game page: check HudCard always visible, HudExpander absent, Attach disabled in multi mode
    Invoke-Id 'NavGame'
    Start-Sleep -Milliseconds 500
    Assert-Cond ($null -eq (Find-Id 'HudExpander')) "HudExpander completely removed from UIA tree"
    $hudHeading = $win.FindFirst('Descendants', [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, '游戏界面'))
    Assert-Cond ($null -ne $hudHeading -and $hudHeading.Current.ControlType.ProgrammaticName -eq 'ControlType.Text') "Game HUD card heading is plain non-collapsible Text (not Expander)"
    $hudConnect = Wait-Id 'HudConnect' 2500
    $hudToggle = Wait-Id 'HudToggle' 2500
    $hudRestore = Wait-Id 'HudRestore' 2500
    $hudBox = Wait-Id 'HudHotkeyBox' 2500
    $hudClear = Wait-Id 'HudHotkeyClear' 2500
    $hudReset = Wait-Id 'HudHotkeyReset' 2500
    $hudStatus = Wait-Id 'HudStatusText' 2500
    $hudHkStatus = Wait-Id 'HudHotkeyStatus' 2500
    Assert-Cond ($null -ne $hudConnect -and $null -ne $hudToggle -and $null -ne $hudRestore -and $null -ne $hudBox -and $null -ne $hudClear -and $null -ne $hudReset -and $null -ne $hudStatus -and $null -ne $hudHkStatus) "All HudCard controls immediately visible without expanding"
    Assert-Cond (-not $hudConnect.Current.IsEnabled -and -not $hudToggle.Current.IsEnabled -and -not $hudRestore.Current.IsEnabled) "HudCard buttons stay disabled when idle (no auto-connect)"
    Assert-Cond (-not (Wait-Id 'Attach').Current.IsEnabled) "Attach button disabled in multi-instance mode"

    # Scan all visible text on Game page for forbidden terms
    $forbidden = @('实验','實驗','実験','실험','experimental','HudExpander','解除多开限制','guard-event','多开代理','PetitPlanetHudAgent')
    $allEls = $win.FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition)
    foreach ($el in $allEls) {
        $n = $el.Current.Name
        if ($n) {
            foreach ($f in $forbidden) {
                if ($n.IndexOf($f, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                    throw "FAIL: Forbidden term '$f' found in Game UIA Name: '$n'"
                }
            }
        }
    }
    Write-Host "PASS: Zero forbidden experimental/internal terms in Game page UIA tree (zh-CN)"

    Assert-Cond ($null -eq (Find-Id 'MultiRowTitle1')) 'Game page contains no instance rows'
    Invoke-Id 'GoToRate'
    Assert-Cond ($null -ne (Wait-Id 'MultiHeading')) 'Jump to instance management'
    # Verify initial 2 rows in zh-CN (created BEFORE labelsBound == true!)
    Assert-Cond ((Wait-Id 'MultiRowTitle1').Current.Name -match '主实例') "Row 1 title localized (zh-CN)"
    Assert-Cond ((Wait-Id 'MultiRowStatus1').Current.Name -eq (Wait-Id 'MultiRowStatus2').Current.Name) "Row 1 and Row 2 idle FPS status consistent (zh-CN)"
    Assert-Cond ((Wait-Id 'MultiTargetLabel1').Current.Name -eq '目标帧率') "Row 1 visible target label (zh-CN)"
    Assert-Cond ((Wait-Id 'MultiTarget2').Current.Name -match '实例 2 目标帧率') "Row 2 target accessibility name (zh-CN)"
    Assert-Cond ((Wait-Id 'MultiApply2').Current.Name -match '设定帧率') "Row 2 apply button (zh-CN)"

    # 2. Check Diagnostics expander on PageLogs is preserved!
    Invoke-Id 'NavLogs'
    Start-Sleep -Milliseconds 350
    $diag = Wait-Id 'Diagnostics'
    Assert-Cond ($null -ne $diag) "PageLogs Diagnostics expander preserved"

    # 3. Switch language to English (index 2 in Language combo)
    Invoke-Id 'NavPrefs'
    Start-Sleep -Milliseconds 350
    Select-ComboIndex 'Language' 2

    # Check PageHome & PageRate dynamically rendered labels flushed cleanly to English
    Invoke-Id 'NavHome'
    Start-Sleep -Milliseconds 350
    $stHomeEn = (Wait-Id 'StateLine').Current.Name
    $ssHomeEn = (Wait-Id 'SessionState').Current.Name
    $limHomeEn = (Wait-Id 'Limit').Current.Name
    $launchEn = (Wait-Id 'Launch').Current.Name
    Assert-Cond (($stHomeEn -match 'Multi-instance ready') -and ($ssHomeEn -eq $stHomeEn) -and ($limHomeEn -eq 'Not verified') -and ($launchEn -eq 'Launch & unlock')) "PageHome dynamic labels translated to English: $stHomeEn | $limHomeEn | $launchEn"

    Invoke-Id 'NavGame'
    Start-Sleep -Milliseconds 450

    $msEn = (Wait-Id 'MultiStatusText').Current.Name
    $hsEn = (Wait-Id 'HudStatusText').Current.Name
    $hkEn = (Wait-Id 'HudHotkeyStatus').Current.Name
    Invoke-Id 'GoToRate'
    # Verify EXISTING rows 1 & 2 (created in zh-CN before labelsBound) translated cleanly to English
    $t1En = (Wait-Id 'MultiRowTitle1').Current.Name
    $t2En = (Wait-Id 'MultiRowTitle2').Current.Name
    $lbl1En = (Wait-Id 'MultiTargetLabel1').Current.Name
    $a1En = (Wait-Id 'MultiApply1').Current.Name
    $c2En = (Wait-Id 'MultiClose2').Current.Name
    $tg2En = (Wait-Id 'MultiTarget2').Current.Name
    Assert-Cond (($t1En -match 'Instance 1') -and ($t2En -match 'Instance 2') -and ($lbl1En -eq 'Target FPS') -and ($a1En -match 'Set FPS') -and ($c2En -match 'Close') -and ($tg2En -match 'Instance 2 target FPS')) "Existing rows 1-2 translated to English: $t1En | $lbl1En | $a1En | $c2En | $tg2En"
    Assert-Cond (($msEn -notmatch '[\u4e00-\u9fff]') -and ($hsEn -notmatch '[\u4e00-\u9fff]') -and ($hkEn -notmatch '[\u4e00-\u9fff]')) "No raw Chinese leaked in Multi/HUD status (en)"

    # 4. While in English (AFTER InitLanguage!), change MultiCount from 2 -> 4 (index 3) to create BRAND-NEW rows 3 & 4!
    Invoke-Id 'NavGame'
    Select-ComboIndex 'MultiCount' 3
    Invoke-Id 'GoToRate'
    Start-Sleep -Milliseconds 400
    $t3En = (Wait-Id 'MultiRowTitle3').Current.Name
    $t4En = (Wait-Id 'MultiRowTitle4').Current.Name
    $lbl4En = (Wait-Id 'MultiTargetLabel4').Current.Name
    $a4En = (Wait-Id 'MultiApply4').Current.Name
    $c4En = (Wait-Id 'MultiClose4').Current.Name
    $tg4En = (Wait-Id 'MultiTarget4').Current.Name
    $st4En = (Wait-Id 'MultiRowStatus4').Current.Name
    Assert-Cond (($t3En -match 'Instance 3') -and ($t4En -match 'Instance 4') -and ($lbl4En -eq 'Target FPS') -and ($a4En -match 'Set FPS') -and ($c4En -match 'Close') -and ($tg4En -match 'Instance 4 target FPS') -and ($st4En -notmatch '[\u4e00-\u9fff]')) "Newly created rows 3-4 translated immediately in English: $t4En | $lbl4En | $a4En | $tg4En | $st4En"

    # 5. Switch through zh-TW (3), ja (4), ko (5), and back to zh-CN (1) checking BOTH old row 1 and new row 4!
    $langExpect = @(
        @{ Idx = 3; Tag = 'zh-TW'; Label = '目標影格速率'; Title4 = '實例 4'; Target4 = '實例 4 目標幀率'; Apply4 = '設定實例 4 幀率' },
        @{ Idx = 4; Tag = 'ja';    Label = '目標 FPS'; Title4 = 'インスタンス 4'; Target4 = 'インスタンス 4 の目標 FPS'; Apply4 = 'インスタンス 4 の FPS を設定' },
        @{ Idx = 5; Tag = 'ko';    Label = '목표 FPS'; Title4 = '인스턴스 4'; Target4 = '인스턴스 4 목표 FPS'; Apply4 = '인스턴스 4 FPS 설정' },
        @{ Idx = 1; Tag = 'zh-CN'; Label = '目标帧率'; Title4 = '实例 4'; Target4 = '实例 4 目标帧率'; Apply4 = '实例 4 设定帧率' }
    )
    foreach ($le in $langExpect) {
        Invoke-Id 'NavPrefs'
        Start-Sleep -Milliseconds 300
        Select-ComboIndex 'Language' $le.Idx
        Invoke-Id 'NavRate'
        Start-Sleep -Milliseconds 400
        $rl1 = (Wait-Id 'MultiTargetLabel1').Current.Name
        $rl4 = (Wait-Id 'MultiTargetLabel4').Current.Name
        $rt4 = (Wait-Id 'MultiRowTitle4').Current.Name
        $rtg4 = (Wait-Id 'MultiTarget4').Current.Name
        $ra4 = (Wait-Id 'MultiApply4').Current.Name
        $rs1 = (Wait-Id 'MultiRowStatus1').Current.Name
        $rs4 = (Wait-Id 'MultiRowStatus4').Current.Name
        Assert-Cond (($rl1 -eq $le.Label) -and ($rl4 -eq $le.Label) -and ($rt4 -eq $le.Title4) -and ($rtg4 -eq $le.Target4) -and ($ra4 -match [regex]::Escape($le.Apply4))) "Live switch to $($le.Tag) updated old+new rows cleanly: label='$rl1/$rl4' title='$rt4' target='$rtg4' apply='$ra4'"
        if ($le.Tag -eq 'ko') {
            Assert-Cond (($rs1 -notmatch '[\u4e00-\u9fff]') -and ($rs4 -notmatch '[\u4e00-\u9fff]')) "No raw Chinese in ko row status"
        }
    }

    Invoke-Id 'NavGame'
    Select-ComboIndex 'MultiCount' 9
    Invoke-Id 'GoToRate'
    Assert-Cond ($null -ne (Wait-Id 'MultiRowTitle10')) 'Rate page shows all ten rows'
    Invoke-Id 'NavGame'
    Assert-Cond ($null -ne (Wait-Id 'HudConnect')) 'Game page still has HUD'
    Invoke-Id 'MultiUnlock'
    Start-Sleep -Milliseconds 350
    $offText = (Wait-Id 'MultiStatusText').Current.Name
    Assert-Cond ($offText -ceq '多开已关闭') "Multi-off concise status verified: '$offText'"

    # 7. Real-window Notice (InfoBar) + ActionButton ("查看详情") + conflict/draft/post-resolution re-translation
    function Get-NoticeMap() {
        $bar = Find-Id 'Notice'
        $result = @{ Open = $false; Title = ''; Message = '' }
        if ($null -eq $bar) { return $result }
        $nodes = $bar.FindAll('Descendants', [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Text))
        foreach ($n in $nodes) {
            $aid = $n.Current.AutomationId
            if ($aid -in @('Title', 'Message') -and -not [string]::IsNullOrWhiteSpace($n.Current.Name)) {
                $result[$aid] = $n.Current.Name
                $result.Open = $true
            }
        }
        return $result
    }
    Set-ItemProperty -LiteralPath $cfgPath -Name IsReadOnly -Value $true
    Invoke-Id 'NavPerf'
    Start-Sleep -Milliseconds 350
    Invoke-Id 'AutoClose'
    Start-Sleep -Milliseconds 500
    Set-ItemProperty -LiteralPath $cfgPath -Name IsReadOnly -Value $false

    $detailsCn = Wait-Id 'Details' 2500
    Assert-Cond ($null -ne $detailsCn -and $detailsCn.Current.Name -ceq '查看详情') "Notice ActionButton visible in zh-CN: '$($detailsCn.Current.Name)'"

    # Overwrite lastRawMessage with KeepDraft warning, then run a partial save (Preset120 -> SaveNow)
    # so Notice switches to the '配置未保存' conflict banner with the original save failure.
    Invoke-Id 'Details'
    Start-Sleep -Milliseconds 400
    Invoke-Id 'Draft'
    Start-Sleep -Milliseconds 400
    Invoke-Id 'NavRate'
    Start-Sleep -Milliseconds 300
    Invoke-Id 'Preset120'
    Start-Sleep -Milliseconds 800
    $nConflictCn = Get-NoticeMap
    Assert-Cond ($nConflictCn.Open -and $nConflictCn.Title -ceq '配置未保存' -and $nConflictCn.Message -match '保存共享配置失败' -and $nConflictCn.Message -notmatch '另存到配置目录') "Conflict Notice after KeepDraft + partial save shows exact conflict title & failure (zh-CN): '$($nConflictCn.Title) | $($nConflictCn.Message)'"

    # Switch zh-CN -> en -> ja -> zh-CN: conflict Notice MUST preserve exact '配置未保存' title + save failure
    # (never reverting to 'Notice'/'お知らせ'/'提示' or stale KeepDraft message)!
    Invoke-Id 'NavPrefs'
    Start-Sleep -Milliseconds 300
    Select-ComboIndex 'Language' 2
    Start-Sleep -Milliseconds 400
    $detailsEn = Wait-Id 'Details' 2500
    $nConflictEn = Get-NoticeMap
    Assert-Cond ($null -ne $detailsEn -and $detailsEn.Current.Name -ceq 'Details' -and $nConflictEn.Open -and $nConflictEn.Title -ceq 'Settings not saved' -and $nConflictEn.Message -match 'Could not save shared settings' -and $nConflictEn.Message -notmatch 'Saved a copy' -and $nConflictEn.Message -notmatch '[\u4e00-\u9fff]') "Conflict Notice & ActionButton preserved across zh-CN -> en: btn='$($detailsEn.Current.Name)' text='$($nConflictEn.Title) | $($nConflictEn.Message)'"

    Select-ComboIndex 'Language' 4
    Start-Sleep -Milliseconds 400
    $detailsJa = Wait-Id 'Details' 2500
    $nConflictJa = Get-NoticeMap
    Assert-Cond ($null -ne $detailsJa -and $detailsJa.Current.Name -ceq '詳細' -and $nConflictJa.Open -and $nConflictJa.Title -ceq '設定が保存されていません' -and $nConflictJa.Message -match '共有設定を保存できません' -and $nConflictJa.Message -notmatch 'コピーを保存' -and $nConflictJa.Message -notmatch 'Settings not saved') "Conflict Notice & ActionButton preserved across en -> ja: btn='$($detailsJa.Current.Name)' text='$($nConflictJa.Title) | $($nConflictJa.Message)'"

    Select-ComboIndex 'Language' 1
    Start-Sleep -Milliseconds 400
    $detailsBackCn = Wait-Id 'Details' 2500
    $nConflictBackCn = Get-NoticeMap
    Assert-Cond ($null -ne $detailsBackCn -and $detailsBackCn.Current.Name -ceq '查看详情' -and $nConflictBackCn.Open -and $nConflictBackCn.Title -ceq '配置未保存' -and $nConflictBackCn.Message -match '保存共享配置失败' -and $nConflictBackCn.Message -notmatch '[\u3040-\u30ff]') "Conflict Notice & ActionButton preserved across ja -> zh-CN: btn='$($detailsBackCn.Current.Name)' text='$($nConflictBackCn.Title) | $($nConflictBackCn.Message)'"

    # Resolve pending retry via Details -> RetrySave: Notice must close AND STAY CLOSED after language switches!
    Invoke-Id 'Details'
    Start-Sleep -Milliseconds 500
    Invoke-Id 'RetrySave'
    Start-Sleep -Milliseconds 500
    $nResolved = Get-NoticeMap
    Assert-Cond (-not $nResolved.Open -and $null -eq (Find-Id 'Details')) "Conflict resolution closed Notice cleanly"

    Invoke-Id 'NavPrefs'
    Start-Sleep -Milliseconds 300
    Select-ComboIndex 'Language' 2
    Start-Sleep -Milliseconds 400
    $nAfterResEn = Get-NoticeMap
    Assert-Cond (-not $nAfterResEn.Open -and $null -eq (Find-Id 'Details')) "Resolved Notice stayed closed across zh-CN -> en language switch (no phantom re-open)"

    # 8. LogView Feedback (LogStatus) re-translates cleanly across en -> ja -> zh-CN without key drift
    Invoke-Id 'NavLogs'
    Start-Sleep -Milliseconds 500
    $logEn = (Wait-Id 'LogStatus' 2500).Current.Name
    Assert-Cond ($logEn -match '^\d+ entries$') "LogView Feedback localized cleanly in en: '$logEn'"

    Invoke-Id 'NavPrefs'
    Start-Sleep -Milliseconds 300
    Select-ComboIndex 'Language' 4
    Start-Sleep -Milliseconds 400
    Invoke-Id 'NavLogs'
    Start-Sleep -Milliseconds 500
    $logJa = (Wait-Id 'LogStatus' 2500).Current.Name
    Assert-Cond ($logJa -match '^\d+ 件$') "LogView Feedback localized cleanly after en -> ja: '$logJa'"

    Invoke-Id 'NavPrefs'
    Start-Sleep -Milliseconds 300
    Select-ComboIndex 'Language' 1
    Start-Sleep -Milliseconds 400
    Invoke-Id 'NavLogs'
    Start-Sleep -Milliseconds 500
    $logCn = (Wait-Id 'LogStatus' 2500).Current.Name
    Assert-Cond ($logCn -match '^\d+ 条$') "LogView Feedback localized cleanly after ja -> zh-CN: '$logCn'"

    [void]$proc.CloseMainWindow()
    if (-not $proc.WaitForExit(8000)) { throw "App did not exit cleanly" }
    Assert-Cond ($proc.ExitCode -eq 0) "Clean exit code 0"
}
finally {
    if ($proc) {
        try { if (-not $proc.HasExited) { $proc.Kill(); [void]$proc.WaitForExit(3000) } } catch {}
        try { $proc.Dispose() } catch {}
    }
    $env:LOCALAPPDATA = $oldLocal
    if (Test-Path -LiteralPath $cfgPath) {
        try { Set-ItemProperty -LiteralPath $cfgPath -Name IsReadOnly -Value $false -ErrorAction SilentlyContinue } catch {}
    }
    if (Test-Path -LiteralPath $isoRoot.FullName) {
        Remove-Item -LiteralPath $isoRoot.FullName -Recurse -Force -ErrorAction SilentlyContinue
    }
}
Write-Host "ALL MULTI-UI SMOKE CHECKS PASSED"
