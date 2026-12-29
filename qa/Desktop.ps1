param([Parameter(Mandatory)][string]$Exe,[string]$SecondExe,[string]$Edition='Main',[string]$Scene,[string]$Theme='light',[string]$Language='zh-CN',[switch]$Inspect,[switch]$SwitchLanguages,[switch]$Interact,[switch]$Small,[switch]$Duplicate,[switch]$CheckLogsLocale)
$ErrorActionPreference='Stop'
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'scripts/version.ps1')
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$oldTemp,$oldTmp=$env:TEMP,$env:TMP
$oldScene,$oldTheme=$env:PP_UI_SCENE,$env:PP_UI_THEME
$folder=New-Item -ItemType Directory -Path (Join-Path $oldTemp ([IO.Path]::GetRandomFileName()))
$env:TEMP=$env:TMP=$folder.FullName
$dir=New-Item -ItemType Directory "$env:TEMP/PP-UI-103/shared"
$env:PP_UI_SCENE=$Scene
$env:PP_UI_THEME=$Theme
if($Small){"1,50,50,650,450" | Set-Content "$dir/winui.bounds"}
$cfg="$dir/config.ini"
"TargetFps=165`nAutoAttach=False`nMinimizeToTrayOnClose=False`nMainLanguage=$Language`nLiteLanguage=$(if($Language -eq "zh-CN"){"zh-CN"}else{"en"})" | Set-Content $cfg
if($CheckLogsLocale){
    $logSeed="[2026-12-21T01:02:03.000Z] [v$displayVersion] [WARN] [Test] stage=Runtime note=PRIVATE123`n[2026-12-21T01:02:03.000Z] [v$displayVersion] [WARN] [Test] stage=Runtime note=PRIVATE456`n[2026-12-21T01:02:04.000Z] [v$displayVersion] [INFO] [Test] Event=Exited; PID=1234; Confirmed process exit`n"
    [IO.File]::WriteAllText((Join-Path (Split-Path $dir -Parent) 'diagnostics.log'),$logSeed,[Text.UTF8Encoding]::new($false))
}
Add-Type -AssemblyName System.Windows.Forms
Add-Type -TypeDefinition 'using System;using System.Runtime.InteropServices;public static class TestControl { [DllImport("user32.dll", CharSet=CharSet.Unicode)]public static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr p, string s); }'
function Find-Control($id) {
    if($Edition -eq 'Lite'){
        if($id -match '^Preset(\d+)$'){$id=4000+[int]$Matches[1]}
        elseif($id -eq 'ExactFps'){$id=3002}
        elseif($id -eq 'FpsUp'){$id=3007}
        elseif($id -eq 'FpsDown'){$id=3008}
    }
    $condition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,[string]$id)
    $window.FindFirst('Descendants',$condition)
}
function Invoke-Control($id) {
    $c=Find-Control $id
    if(!$c -and $id -like "Nav*"){
        Invoke-Control TogglePaneButton
        Start-Sleep -Milliseconds 350
        $c=Find-Control $id
    }
    if(!$c){throw "missing $id"}
    if($Edition -eq 'Lite'){
        if($c.Current.ProcessId -ne $p.Id -or !$c.Current.NativeWindowHandle){throw 'wrong control'}
        [void][TestControl]::SendMessage($c.Current.NativeWindowHandle,245,0,$null)
        Start-Sleep -Milliseconds 200
        return
    }
    foreach($kind in 'Invoke','Toggle','SelectionItem','LegacyIAccessible'){
        $pat=$null
        if($c.TryGetCurrentPattern([Windows.Automation.AutomationPattern]::LookupById(@{Invoke=10000;Toggle=10015;SelectionItem=10010;LegacyIAccessible=10018}[$kind]),[ref]$pat)){
            switch($kind){'Invoke'{$pat.Invoke()}'Toggle'{$pat.Toggle()}'SelectionItem'{$pat.Select()}default{$pat.DoDefaultAction()}}
            Start-Sleep -Milliseconds 235
            return
        }
    }
    throw "No action $id"
}
function Show-Tree {
    foreach($item in $window.FindAll('Descendants',[Windows.Automation.Condition]::TrueCondition)){
        $c=$item.Current
        if($c.AutomationId -or $c.Name){
            "$($c.AutomationId) $($c.ControlType.ProgrammaticName) $($c.Name) $($c.BoundingRectangle) $($c.IsEnabled)"
        }
    }
}
function Get-Field($id){(Find-Control $id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)}
function Read-Target {Get-Content $cfg | Where-Object {$_ -match '^TargetFps='}}
$p=Start-Process $Exe -ArgumentList '--offline-ui-test' -WindowStyle Normal -PassThru
try {
    for($i=0;$i -lt 100;$i++){Start-Sleep -Milliseconds 100;$p.Refresh();if($p.MainWindowHandle -ne [IntPtr]::Zero){break}}
    if($p.MainWindowHandle -eq [IntPtr]::Zero){throw "startup failed $($p.ExitCode)"}
    Start-Sleep -Milliseconds 900
    $window=[Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
    if($p.MainWindowTitle -notlike "*$displayVersion*" -or $p.MainWindowTitle -match '\bv[12]\b'){
        throw "formal product UI title mismatch: '$($p.MainWindowTitle)' (expected $displayVersion without v1/v2)"
    }
    "$($p.MainWindowTitle) $Theme $Language $Scene"
    $second=$null
    if($Duplicate){
        if(!$SecondExe){$SecondExe=$Exe}
        $second=Start-Process $SecondExe -ArgumentList '--offline-ui-test' -WindowStyle Normal -PassThru
        for($i=0;$i -lt 80;$i++){Start-Sleep -Milliseconds 80;$second.Refresh();if($second.MainWindowHandle -ne [IntPtr]::Zero -or $second.HasExited){break}}
        if($second.MainWindowHandle -eq [IntPtr]::Zero -or $second.MainWindowTitle -like "*$displayVersion*"){throw 'expected duplicate prompt'}
        Start-Sleep -Milliseconds 300
        $traceFile="$env:TEMP/PP-UI-103/ui.trace"
        if(!(Test-Path -LiteralPath $traceFile)){throw "missing ui.trace after duplicate launch ($Edition)"}
        $traceText=Get-Content -LiteralPath $traceFile -Raw
        if($traceText -notmatch ' restore '){throw "first instance was not signaled to restore on duplicate launch ($Edition)"}
        if($p.HasExited){throw 'first instance exited on duplicate launch'}
        'duplicate prompt shown while first instance remained active'
    }
    if($Inspect){Show-Tree}
    if($Edition -eq 'Main'){
        function Describe-Focus {
            $el=[Windows.Automation.AutomationElement]::FocusedElement
            if(!$el){return '<null>'}
            $c=$el.Current
            return "id='$($c.AutomationId)' name='$($c.Name)' type='$($c.ControlType.ProgrammaticName)' cls='$($c.ClassName)' pid=$($c.ProcessId) focusable=$($c.IsKeyboardFocusable)"
        }
        $expectedLabel=@{'zh-CN'='侧栏';'zh-TW'='側邊欄';en='Sidebar';ja='サイドバー';ko='사이드바'}[$Language]
        $paneWidths=@()
        $paneStates=@()
        $focusTrace=@()
        for($i=0;$i -le 2;$i++){
            $toggle=Find-Control TogglePaneButton
            if(!$toggle -or $toggle.Current.Name -cne $expectedLabel){throw "unexpected sidebar label $($toggle.Current.Name)"}
            $navHome=Find-Control NavHome
            if($navHome){$paneWidths += [Math]::Round($navHome.Current.BoundingRectangle.Width,1)}
            else{$paneWidths += -1}
            $ec=$null
            if($toggle.TryGetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern,[ref]$ec)){
                $paneStates += $ec.Current.ExpandCollapseState.ToString()
            }else{$paneStates += 'no-ec'}
            $focused=[Windows.Automation.AutomationElement]::FocusedElement
            $focusTrace += "[$i] $(Describe-Focus)"
            if($i -gt 0 -and (!$focused -or $focused.Current.ProcessId -ne $p.Id)){
                throw "P3-01 focus lost after sidebar toggle $i"
            }
            if($i -eq 2 -or $Scene){break}
            Invoke-Control TogglePaneButton
            Start-Sleep -Milliseconds 430
        }
        if(!$Scene){
            $stateChanged=($paneStates.Count -ge 2 -and $paneStates[0] -cne $paneStates[1] -and $paneStates[0] -ceq $paneStates[2])
            $widthChanged=($paneWidths.Count -ge 2 -and $paneWidths[0] -ne $paneWidths[1] -and [Math]::Abs($paneWidths[0] - $paneWidths[2]) -le 2)
            if(!$stateChanged -and !$widthChanged){
                throw "P3-01 sidebar expand/collapse state did not toggle (states=$($paneStates -join ','), widths=$($paneWidths -join ','))"
            }
            "sidebar $Language $expectedLabel verified (states=$($paneStates -join ','), widths=$($paneWidths -join ','))"
            "P3-01 invoke focus trace: $($focusTrace -join ' | ')"
            # Real keyboard verification on TogglePaneButton (Space toggles sidebar twice and keeps focus in-process).
            $toggleKb=Find-Control TogglePaneButton
            $toggleKb.SetFocus()
            Start-Sleep -Milliseconds 150
            $kbBeforeFocus=Describe-Focus
            $wBefore=if($nh=Find-Control NavHome){[Math]::Round($nh.Current.BoundingRectangle.Width,1)}else{-1}
            $sBefore=if($toggleKb.TryGetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern,[ref]$ec)){$ec.Current.ExpandCollapseState.ToString()}else{'no-ec'}
            [System.Windows.Forms.SendKeys]::SendWait(' ')
            Start-Sleep -Milliseconds 450
            $kbMidFocus=Describe-Focus
            $wMid=if($nh=Find-Control NavHome){[Math]::Round($nh.Current.BoundingRectangle.Width,1)}else{-1}
            $sMid=if($toggleKb.TryGetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern,[ref]$ec)){$ec.Current.ExpandCollapseState.ToString()}else{'no-ec'}
            $midFocused=[Windows.Automation.AutomationElement]::FocusedElement
            if(!$midFocused -or $midFocused.Current.ProcessId -ne $p.Id){throw "P3-01 focus lost after Space toggle 1: $kbMidFocus"}
            [System.Windows.Forms.SendKeys]::SendWait(' ')
            Start-Sleep -Milliseconds 450
            $kbAfterFocus=Describe-Focus
            $wAfter=if($nh=Find-Control NavHome){[Math]::Round($nh.Current.BoundingRectangle.Width,1)}else{-1}
            $sAfter=if($toggleKb.TryGetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern,[ref]$ec)){$ec.Current.ExpandCollapseState.ToString()}else{'no-ec'}
            $afterFocused=[Windows.Automation.AutomationElement]::FocusedElement
            if(!$afterFocused -or $afterFocused.Current.ProcessId -ne $p.Id){throw "P3-01 focus lost after Space toggle 2: $kbAfterFocus"}
            if(($sBefore -ceq $sMid) -and ($wBefore -eq $wMid)){
                throw "P3-01 Space key did not toggle sidebar (states=$sBefore,$sMid,$sAfter widths=$wBefore,$wMid,$wAfter)"
            }
            "P3-01 keyboard Space verified (states=$sBefore,$sMid,$sAfter widths=$wBefore,$wMid,$wAfter) | before=$kbBeforeFocus | mid=$kbMidFocus | after=$kbAfterFocus"
        }else{
            "sidebar $Language $expectedLabel verified (scene) | $($focusTrace -join ' | ')"
        }
    }
    $stopExpected=@{
        busy=@{'zh-CN'='取消';'zh-TW'='取消';en='Cancel';ja='キャンセル';ko='취소'}[$Language]
        active=@{'zh-CN'='停止管理';'zh-TW'='停止管理';en='Stop';ja='管理を停止';ko='관리 중지'}[$Language]
        error=@{'zh-CN'='结束管理';'zh-TW'='結束管理';en='End session';ja='管理を終了';ko='관리 종료'}[$Language]
    }
    if($Scene -eq 'ready'){
        if(Find-Control Stop){throw 'Stop should be hidden'}
        "$Scene Stop hidden verified"
    }elseif($Scene){
        $stop=Find-Control Stop
        if(!$stop -or !$stop.Current.IsEnabled){throw 'Stop missing or disabled'}
        if($stopExpected.ContainsKey($Scene) -and $stop.Current.Name -cne $stopExpected[$Scene]){
            throw "unexpected Stop label for $Scene/$Language : $($stop.Current.Name) != $($stopExpected[$Scene])"
        }
        "$Scene Stop label verified: $($stop.Current.Name)"
        if(($Scene -eq 'active' -or $Scene -eq 'busy' -or $Scene -eq 'error') -and $Interact){
            Invoke-Control Stop
            Start-Sleep -Milliseconds 400
            if(Find-Control Stop){throw "Stop should hide after clicking Stop in $Scene demo session"}
            "$Scene Stop click verified"
        }
    }
    if($Edition -eq 'Main' -and !$Scene){
        Invoke-Control NavRate;Start-Sleep -Milliseconds 320;if($Inspect){Show-Tree}
        if($Interact){
            # P3-01 keyboard arrow navigation inside PresetPanel (Right/Left) + Tab stays in process.
            $p60=Find-Control Preset60
            $p60.SetFocus()
            Start-Sleep -Milliseconds 150
            $f0=[Windows.Automation.AutomationElement]::FocusedElement.Current.AutomationId
            [System.Windows.Forms.SendKeys]::SendWait('{RIGHT}')
            Start-Sleep -Milliseconds 150
            $f1=[Windows.Automation.AutomationElement]::FocusedElement.Current.AutomationId
            [System.Windows.Forms.SendKeys]::SendWait('{LEFT}')
            Start-Sleep -Milliseconds 150
            $f2=[Windows.Automation.AutomationElement]::FocusedElement.Current.AutomationId
            [System.Windows.Forms.SendKeys]::SendWait('{TAB}')
            Start-Sleep -Milliseconds 150
            $fTab=[Windows.Automation.AutomationElement]::FocusedElement
            if($f0 -cne 'Preset60' -or $f1 -cne 'Preset90' -or $f2 -cne 'Preset60'){
                throw "P3-01 preset arrow navigation failed: $f0 -> $f1 -> $f2"
            }
            if(!$fTab -or $fTab.Current.ProcessId -ne $p.Id){throw 'P3-01 Tab moved focus outside process'}
            "P3-01 keyboard arrows/Tab verified: $f0 -> $f1 -> $f2 -> Tab(id='$($fTab.Current.AutomationId)' type='$($fTab.Current.ControlType.ProgrammaticName)')"
        }
    }
    if($Interact -and !$Scene){
        $winRect=$window.Current.BoundingRectangle
        $prevRect=$null
        foreach($fps in 60,90,120,240,360,480){
            $b=Find-Control "Preset$fps"
            if(!$b){throw "missing Preset$fps"}
            $r=$b.Current.BoundingRectangle
            if($r.Width -le 0 -or $r.Height -le 0){throw "empty rect for Preset$fps"}
            if($r.Left -lt $winRect.Left - 4 -or $r.Right -gt $winRect.Right + 4 -or $r.Top -lt $winRect.Top - 4 -or $r.Bottom -gt $winRect.Bottom + 4){
                throw "Preset$fps out of window bounds: $r vs $winRect"
            }
            if($prevRect){
                if([Math]::Abs($r.Top - $prevRect.Top) -gt 4){throw "Preset$fps wrapped to another row: $r vs $prevRect"}
                if($r.Left -lt $prevRect.Right - 2){throw "Preset$fps overlaps previous preset: $r vs $prevRect"}
            }
            $prevRect=$r
            "$fps $r"
            Invoke-Control "Preset$fps"
            Start-Sleep -Milliseconds 680
            if((Read-Target) -ne "TargetFps=$fps"){throw "save $fps $(Read-Target)"}
        }
        foreach($n in '239','0','1001','-1','1.5','','1000','1'){
            if($Edition -eq 'Lite'){
                $c=Find-Control ExactFps
                if($c.Current.ProcessId -ne $p.Id){throw 'wrong edit'}
                [void][TestControl]::SendMessage($c.Current.NativeWindowHandle,12,0,$n)
            }else{
                $field=Get-Field ExactFps
                $field.SetValue($n)
            }
            Start-Sleep -Milliseconds 90
            Invoke-Control $(if($n -eq '1'){'FpsDown'}else{'FpsUp'})
            Start-Sleep -Milliseconds 710
            "$n step $(Read-Target)"
            $expected=if($n -eq '1000' -or $n -eq '1'){$n}else{240}
            if((Read-Target) -ne "TargetFps=$expected"){throw "incorrect step $n"}
        }
        if($Edition -eq 'Main'){
            Invoke-Control NavPerf
            Invoke-Control AutoClose
            Start-Sleep -Milliseconds 350
            $ac=(Get-Content $cfg | Where-Object {$_ -match '^AutoClose='})
            if($ac -ne 'AutoClose=True'){throw "expected AutoClose=True got $ac"}
            "AutoClose=True verified"
        }
    }
    if($SwitchLanguages){
        $langChecks=@{
            en=@('Settings','Launch & unlock','Sidebar')
            'zh-TW'=@('設定','啟動並解鎖','側邊欄')
            ko=@('설정','실행 및 해제','사이드바')
            ja=@('設定','起動して解除','サイドバー')
            'zh-CN'=@('设置','启动并解锁','侧栏')
        }
        Invoke-Control NavPrefs
        Start-Sleep -Milliseconds 420
        foreach($tag in 'en','zh-TW','ko','ja','zh-CN'){
            $box=Find-Control Language
            $box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
            Start-Sleep -Milliseconds 310
            $items=$box.FindAll('Descendants',[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem))
            if($items.Count -ne 6){Show-Tree;throw "language list $($items.Count)"}
            $item=$items[@{'en'=2;'zh-TW'=3;'ko'=5;'ja'=4;'zh-CN'=1}[$tag]]
            $item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
            Start-Sleep -Milliseconds 300
            $box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
            if((Get-Content $cfg) -notcontains "MainLanguage=$tag" -or (Read-Target) -ne 'TargetFps=165'){throw "switch $tag"}
            $titleText=(Find-Control PageTitle).Current.Name
            $launchText=(Find-Control Launch).Current.Name
            $sideText=(Find-Control TogglePaneButton).Current.Name
            $exp=$langChecks[$tag]
            if($titleText -cne $exp[0] -or $launchText -cne $exp[1] -or $sideText -cne $exp[2]){
                throw "locale mismatch $tag : title='$titleText' launch='$launchText' side='$sideText'"
            }
            "language $tag verified -> $titleText | $launchText | $sideText"
        }
    }
    if($CheckLogsLocale -and $Edition -eq 'Main'){
        function Get-RowText($item){
            $t=$item.Current.Name
            if([string]::IsNullOrEmpty($t) -or $t -like '*DisplayLogItem*'){
                $tb=$item.FindFirst('Descendants',[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Text))
                if($tb){$t=$tb.Current.Name}
            }
            return $t
        }
        function Get-LogRows {
            $lists=$window.FindAll('Descendants',[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::List))
            foreach($lst in $lists){
                $n=$lst.Current.Name
                if($n -eq '脱敏日志' -or $n -eq 'Redacted logs' -or $n -eq 'Sanitized logs' -or $n -match 'log'){
                    return @($lst.FindAll('Children',[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem)))
                }
            }
            if($lists.Count -eq 1){
                return @($lists[0].FindAll('Children',[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem)))
            }
            return @()
        }
        Invoke-Control NavLogs
        Start-Sleep -Milliseconds 600
        $q=Find-Control LogQuery
        if(!$q){throw 'missing LogQuery'}
        $q.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('stage=Runtime')
        Start-Sleep -Milliseconds 350
        $listItems=Get-LogRows
        if($listItems.Count -ne 2){
            $allItems=$window.FindAll('Descendants',[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem))
            $listItems=@($allItems | Where-Object { (Get-RowText $_) -match 'stage=Runtime' })
        }
        if($listItems.Count -ne 2){throw "expected 2 duplicate redacted log rows, got $($listItems.Count)"}
        $zhRow0=Get-RowText $listItems[0]
        $zhRow1=Get-RowText $listItems[1]
        if($zhRow0 -cne $zhRow1 -or $zhRow0 -notmatch '\[已隐藏\]' -or $zhRow0 -match 'PRIVATE123|PRIVATE456'){throw "unexpected zh-CN duplicate log rows: '$zhRow0' | '$zhRow1'"}
        # Select ONLY row 0 (not row 1).
        $listItems[0].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 200
        $sel0Before=$listItems[0].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected
        $sel1Before=$listItems[1].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected
        if(!$sel0Before -or $sel1Before){throw "expected only row 0 selected before switch (sel0=$sel0Before sel1=$sel1Before)"}
        # Switch to Settings -> English (index 2) while Logs is inactive
        Invoke-Control NavPrefs
        Start-Sleep -Milliseconds 400
        $box=Find-Control Language
        $box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        Start-Sleep -Milliseconds 250
        $langItems=$box.FindAll('Descendants',[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem))
        $langItems[2].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 350
        $box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
        # Return to Logs: duplicate redacted rows MUST reformat to English, keep query, and keep ONLY row 0 selected!
        Invoke-Control NavLogs
        Start-Sleep -Milliseconds 600
        $qAfter=(Find-Control LogQuery).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
        if($qAfter -cne 'stage=Runtime'){throw "log search query lost: '$qAfter'"}
        $listItems2=Get-LogRows
        if($listItems2.Count -ne 2){
            $allItems2=$window.FindAll('Descendants',[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem))
            $listItems2=@($allItems2 | Where-Object { (Get-RowText $_) -match 'stage=Runtime' })
        }
        if($listItems2.Count -ne 2){throw "expected 2 filtered English log rows, got $($listItems2.Count)"}
        $enRow0=Get-RowText $listItems2[0]
        $sel0After=$listItems2[0].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected
        $sel1After=$listItems2[1].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected
        if($enRow0 -notmatch 'Current' -or $enRow0 -notmatch '\[Hidden\]' -or $enRow0 -match '当前' -or $enRow0 -match '\[已隐藏\]' -or $enRow0 -match 'PRIVATE123|PRIVATE456'){
            throw "stale/leaked log row after inactive locale switch: $enRow0"
        }
        if(!$sel0After -or $sel1After){throw "duplicate redacted row selection corrupted across locale switch (sel0=$sel0After sel1=$sel1After)"}
        $clipPath=Join-Path (Split-Path $dir -Parent) 'clipboard.test'
        Invoke-Control CopySelection
        Start-Sleep -Milliseconds 250
        $clipSel=Get-Content -LiteralPath $clipPath -Raw
        $clipSelLines=@($clipSel -split "`r?`n" | Where-Object { $_.Trim().Length -gt 0 })
        if($clipSelLines.Count -ne 1 -or $clipSel -notmatch '\[Hidden\]' -or $clipSel -match 'PRIVATE123|PRIVATE456'){
            throw "CopySelection did not copy exactly 1 selected duplicate row: count=$($clipSelLines.Count) text='$clipSel'"
        }
        Invoke-Control CopyResults
        Start-Sleep -Milliseconds 250
        $clipAll=Get-Content -LiteralPath $clipPath -Raw
        $clipAllLines=@($clipAll -split "`r?`n" | Where-Object { $_.Trim().Length -gt 0 })
        if($clipAllLines.Count -ne 2 -or $clipAll -notmatch 'Current' -or $clipAll -notmatch '\[Hidden\]' -or $clipAll -match '\[已隐藏\]' -or $clipAll -match 'PRIVATE123|PRIVATE456'){
            throw "CopyResults stale or leaked: count=$($clipAllLines.Count) text='$clipAll'"
        }
        Invoke-Control ExportRedacted
        Start-Sleep -Milliseconds 250
        $exportPath=Join-Path (Split-Path $dir -Parent) 'export.test'
        if(!(Test-Path -LiteralPath $exportPath -PathType Leaf)){throw 'export.test was not created by ExportRedacted'}
        $exportText=Get-Content -LiteralPath $exportPath -Raw
        if($exportText -cne $clipAll -or $exportText -match '\[已隐藏\]' -or $exportText -match 'PRIVATE123|PRIVATE456'){
            throw "exported log file mismatch or leaked: '$exportText'"
        }
        "LogView duplicate-row selection, inactive locale switch, query, CopySelection(1), CopyResults(2) & ExportRedacted(2) verified -> $enRow0"
    }
    if(!$p.CloseMainWindow() -or !$p.WaitForExit(6000)){throw 'close failed'}
    "exit=$($p.ExitCode)"
    Get-Content "$env:TEMP/PP-UI-103/ui.trace" -ErrorAction SilentlyContinue
    if($p.ExitCode -ne 0){throw "exit $($p.ExitCode)"}
    if($Duplicate -and $second -and !$second.HasExited){
        # P2-07: With the second-instance popup STILL OPEN and first instance exited,
        # a third instance must acquire the mutex and launch its main window cleanly!
        $third=Start-Process $Exe -ArgumentList '--offline-ui-test' -WindowStyle Normal -PassThru
        try{
            for($i=0;$i -lt 100;$i++){Start-Sleep -Milliseconds 100;$third.Refresh();if($third.MainWindowHandle -ne [IntPtr]::Zero -or $third.HasExited){break}}
            if($third.MainWindowHandle -eq [IntPtr]::Zero -or $third.MainWindowTitle -notlike "*$displayVersion*"){
                throw "P2-07 FAILED: third instance could not start while second popup remained open (title='$($third.MainWindowTitle)')"
            }
            "P2-07 verified: third instance started cleanly while second popup stayed open"
            if(!$third.CloseMainWindow() -or !$third.WaitForExit(6000)){throw 'third close failed'}
        }finally{
            if(!$third.HasExited){$third.Kill();$third.WaitForExit()}
            $third.Dispose()
        }
        [void]$second.CloseMainWindow()
        if(!$second.WaitForExit(8000)){throw 'second popup failed to close'}
        'duplicate exited cleanly'
    }
    if($Interact -and !$Scene){
        $changes=@(Get-Content "$env:TEMP/PP-UI-103/ui.trace" | Where-Object {$_ -match ' target model='} | ForEach-Object {($_ -split 'model=')[1].Split(' ')[0]})
        if(($changes -join ',') -cne '60,90,120,240,360,480,240,1000,1'){throw "commit sequence $changes"}
    }
}finally{
    if($second){
        if(!$second.HasExited){$second.Kill();$second.WaitForExit()}
        $second.Dispose()
    }
    if(!$p.HasExited){$p.Kill();$p.WaitForExit()}
    $p.Dispose()
    $env:TEMP,$env:TMP=$oldTemp,$oldTmp
    $env:PP_UI_SCENE,$env:PP_UI_THEME=$oldScene,$oldTheme
    "Offline trace retained in $($folder.Name)"
}
