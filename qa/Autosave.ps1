# Run with Windows PowerShell x64 in an interactive, isolated Windows session.
param([Parameter(Mandatory)][string]$Exe)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Windows.Forms
Add-Type -TypeDefinition 'using System;using System.Text;using System.Runtime.InteropServices;public static class WinMsg { [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr wp, IntPtr lp); [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr wp, IntPtr lp); [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr GetDlgItem(IntPtr h, int id); [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int max); [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetWindowTextLength(IntPtr h); public static string ReadItem(IntPtr h,int id){ var c=GetDlgItem(h,id); if(c==IntPtr.Zero)return ""; var sb=new StringBuilder(GetWindowTextLength(c)+2); GetWindowText(c,sb,sb.Capacity); return sb.ToString(); } }'
function Assert-Behavior($Condition,[string]$Case) {
    if(!$Condition){throw "FAIL $Case"}
    "PASS $Case"
}
function Find-Widget([string]$Id) {
    $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,$Id)
    $window.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
}
function Invoke-Widget([string]$Id) {
    $node=Find-Widget $Id
    if(!$node){throw "Missing $Id"}
    $pattern=$null
    if($node.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$pattern)){$pattern.Invoke()}
    elseif($node.TryGetCurrentPattern([Windows.Automation.TogglePattern]::Pattern,[ref]$pattern)){$pattern.Toggle()}
    elseif($node.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern,[ref]$pattern)){$pattern.Select()}
    else{throw "No automation pattern $Id"}
    Start-Sleep -Milliseconds 400
}
function Get-SaveCount {
    @(Get-Content -LiteralPath $trace | Where-Object {$_ -match ' options-saved '}).Count
}
function Test-FileBytesEqual([string]$Path, [byte[]]$ExpectedBytes) {
    $actual = [IO.File]::ReadAllBytes($Path)
    if ($actual.Length -ne $ExpectedBytes.Length) { return $false }
    for ($i = 0; $i -lt $actual.Length; $i++) {
        if ($actual[$i] -ne $ExpectedBytes[$i]) { return $false }
    }
    return $true
}
function Get-FileSha256([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}
function Write-BytesNoBom([string]$Path, [string]$Text) {
    $b = [Text.UTF8Encoding]::new($false).GetBytes($Text)
    [IO.File]::WriteAllBytes($Path, $b)
    return $b
}
function Set-BgAndEnter([string]$Text) {
    $field = Find-Widget BackgroundFps
    $field.SetFocus()
    $field.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($Text)
    Start-Sleep -Milliseconds 200
    [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
    Start-Sleep -Milliseconds 450
}
function Set-Background([string]$Text) {
    $field=Find-Widget BackgroundFps
    $field.SetFocus()
    $field.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($Text)
    Start-Sleep -Milliseconds 250
}
function Leave-Background {
    (Find-Widget ExactFps).SetFocus()
    Start-Sleep -Milliseconds 350
}
function Get-Check([string]$Id) {
    (Find-Widget $Id).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState.ToString()
}
function Wait-MsgBox([int]$OwnerPid,[int]$TimeoutMs=5000) {
    $deadline=(Get-Date).AddMilliseconds($TimeoutMs)
    $root=[Windows.Automation.AutomationElement]::RootElement
    $cond=[Windows.Automation.AndCondition]::new(
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty,$OwnerPid),
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ClassNameProperty,'#32770')
    )
    while((Get-Date) -lt $deadline){
        $dlg=$null
        if($window){try{$dlg=$window.FindFirst([Windows.Automation.TreeScope]::Children,$cond)}catch{}}
        if(!$dlg){$dlg=$root.FindFirst([Windows.Automation.TreeScope]::Children,$cond)}
        if(!$dlg){
            try{
                foreach($w in $root.FindAll([Windows.Automation.TreeScope]::Children,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty,$OwnerPid))){
                    $dlg=$w.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ClassNameProperty,'#32770'))
                    if($dlg){break}
                }
            }catch{}
        }
        if($dlg){return $dlg}
        Start-Sleep -Milliseconds 60
    }
    return $null
}
function Click-MsgBoxButton([int]$OwnerPid,[string]$AutomationId,[int]$TimeoutMs=5000) {
    $dlg=Wait-MsgBox $OwnerPid $TimeoutMs
    if(!$dlg){return $false}
    $btn=$dlg.FindFirst([Windows.Automation.TreeScope]::Descendants,
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,$AutomationId))
    if(!$btn){return $false}
    $pat=$null
    if($btn.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$pat)){$pat.Invoke()}
    elseif($btn.Current.NativeWindowHandle -ne 0){[void][WinMsg]::SendMessage([IntPtr]$btn.Current.NativeWindowHandle,0x00F5,[IntPtr]::Zero,[IntPtr]::Zero)}
    else{throw "MsgBox button $AutomationId has no InvokePattern or HWND"}
    Start-Sleep -Milliseconds 350
    return $true
}
function New-SubApp([string]$IniText) {
    $sub=New-Item -ItemType Directory -Path (Join-Path $oldTemp ([IO.Path]::GetRandomFileName()))
    $env:TEMP=$env:TMP=$sub.FullName
    $realDir=New-Item -ItemType Directory -Path "$($sub.FullName)\PP-UI-103\shared"
    $cfgPath="$($realDir.FullName)\config.ini"
    $trPath="$($sub.FullName)\PP-UI-103\ui.trace"
    [IO.File]::WriteAllText($cfgPath,$IniText)
    $proc=Start-Process -FilePath $Exe -ArgumentList '--offline-ui-test' -PassThru -WindowStyle Normal
    for($i=0;$i -lt 150;$i++){$proc.Refresh();if($proc.HasExited){throw 'Early exit'};if($proc.MainWindowHandle -ne [IntPtr]::Zero -and (Test-Path -LiteralPath $trPath)){break};Start-Sleep -Milliseconds 100}
    Start-Sleep -Milliseconds 900
    return @{ Sub=$sub; Dir=$realDir; Cfg=$cfgPath; Trace=$trPath; Proc=$proc; Win=[Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle) }
}
function Stop-SubApp($Ctx) {
    if($Ctx -and $Ctx.Proc){
        try {
            if(!$Ctx.Proc.HasExited){$Ctx.Proc.Kill();$Ctx.Proc.WaitForExit()}
        } catch {}
        try { $Ctx.Proc.Dispose() } catch {}
        $Ctx.Proc=$null
    }
    $script:app=$null
    $env:TEMP=$env:TMP=$work.FullName
    if($Ctx -and $Ctx.Sub -and (Test-Path -LiteralPath $Ctx.Sub.FullName)){
        Remove-Item -LiteralPath $Ctx.Sub.FullName -Recurse -Force -ErrorAction SilentlyContinue
    }
}
$oldTemp,$oldTmp=$env:TEMP,$env:TMP
$work=New-Item -ItemType Directory -Path (Join-Path $oldTemp ([IO.Path]::GetRandomFileName()))
$app=$null
try {
    # P3-1 negative test: BOM-only change must fail byte-level comparison even though ReadAllText -ceq matches.
    $bomProbe = Join-Path $work.FullName 'bom-probe.ini'
    $noBomBytes = [Text.UTF8Encoding]::new($false).GetBytes("TargetFps=165`r`n")
    $withBomBytes = [byte[]]@(0xEF, 0xBB, 0xBF) + $noBomBytes
    [IO.File]::WriteAllBytes($bomProbe, $withBomBytes)
    $textMatchBlind = ([IO.File]::ReadAllText($bomProbe) -ceq "TargetFps=165`r`n")
    $byteEqualDetected = -not (Test-FileBytesEqual $bomProbe $noBomBytes)
    $hashDiffDetected = ((Get-FileSha256 $bomProbe) -cne ([BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($noBomBytes)).Replace('-','').ToLowerInvariant()))
    Assert-Behavior ($textMatchBlind -and $byteEqualDetected -and $hashDiffDetected) 'P3-1 BOM-only negative test: raw byte and SHA-256 assertions detect BOM change missed by ReadAllText -ceq'
    Remove-Item -LiteralPath $bomProbe -Force

    $env:TEMP=$env:TMP=$work.FullName
    $dir=New-Item -ItemType Directory -Path "$work\PP-UI-103\shared"
    $cfg="$dir\config.ini"
    $trace="$work\PP-UI-103\ui.trace"
    $initial="TargetFps=165`r`nAutoAttach=False`r`nAutoClose=False`r`nBackgroundFps=30`r`nReduceBackground=False`r`nMinimizeToTrayOnClose=False`r`nMainLanguage=en`r`n"
    $initialBytes=Write-BytesNoBom $cfg $initial
    $app=Start-Process -FilePath $Exe -ArgumentList '--offline-ui-test' -PassThru -WindowStyle Normal
    for($i=0;$i -lt 150;$i++){
        $app.Refresh()
        if($app.HasExited){throw 'Early exit'}
        if($app.MainWindowHandle -ne [IntPtr]::Zero -and (Test-Path -LiteralPath $trace)){break}
        Start-Sleep -Milliseconds 100
    }
    Start-Sleep -Milliseconds 900
    $window=[Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
    Invoke-Widget NavDisplay
    Invoke-Widget NavPerf
    Assert-Behavior ((!(Find-Widget Lower)) -and (!(Find-Widget BackgroundFps)) -and (!(Find-Widget BackgroundError))) 'background FPS controls removed from Automation'
    Assert-Behavior ((Find-Widget Priority) -and (Find-Widget AutoClose)) 'priority and exit options remain on Automation'
    Invoke-Widget NavRate
    Assert-Behavior ((Find-Widget Lower) -and (Find-Widget BackgroundFps)) 'background FPS controls located on Frame rate'
    Assert-Behavior ((!(Find-Widget Priority)) -and (!(Find-Widget AutoClose))) 'automation controls absent from Frame rate'
    Assert-Behavior (Test-FileBytesEqual $cfg $initialBytes) 'navigation and initialization do not save (byte-exact)'
    Assert-Behavior ((Find-Widget Attach) -and (Find-Widget Launch)) 'session actions remain'
    foreach($id in 'ApplyOptions','CancelOptions','ExportDraft'){
        Assert-Behavior (!(Find-Widget $id)) "$id removed"
    }
    Invoke-Widget Lower
    Assert-Behavior ((Get-Content $cfg) -contains 'ReduceBackground=True') 'checkbox saves immediately'
    $count=Get-SaveCount
    Set-Background '1001'
    Leave-Background
    Assert-Behavior (((Get-SaveCount) -eq $count) -and (Find-Widget BackgroundError)) 'invalid input rejected in place'
    Set-Background '51'
    Assert-Behavior ((Get-Content $cfg) -contains 'BackgroundFps=30') 'typing leaves configuration untouched'
    Leave-Background
    Assert-Behavior (((Get-SaveCount) -eq $count+1) -and ((Get-Content $cfg) -contains 'BackgroundFps=51')) 'one save on blur'
    Set-Background '42'
    [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
    Start-Sleep -Milliseconds 300
    Leave-Background
    Assert-Behavior (((Get-SaveCount) -eq $count+2) -and ((Get-Content $cfg) -contains 'BackgroundFps=42')) 'one save on Enter without duplicate blur save'
    $beforeBgBytes=[IO.File]::ReadAllBytes($cfg)
    $bgFile=Get-Item -LiteralPath $cfg
    $bgFile.IsReadOnly=$true
    try{
        Invoke-Widget Lower
        Assert-Behavior (((Get-Check Lower) -eq 'On') -and (Test-FileBytesEqual $cfg $beforeBgBytes) -and (Find-Widget Details)) 'background read-only rollback and warning (byte-exact)'
    }finally{$bgFile.IsReadOnly=$false}
    Invoke-Widget NavPerf
    foreach($expected in 'True','False','True'){
        Invoke-Widget AutoClose
        Assert-Behavior ((Get-Content $cfg) -contains "AutoClose=$expected") "successive change $expected"
    }
    # P2-05 regression: invalid background FPS (1001) does NOT block independent Automation options.
    Invoke-Widget NavRate
    $saveBeforeP205=Get-SaveCount
    Set-Background '1001'
    Leave-Background
    Assert-Behavior (((Get-SaveCount) -eq $saveBeforeP205) -and (Find-Widget BackgroundError) -and ((Get-Content $cfg) -contains 'BackgroundFps=42')) 'P2-05 invalid 1001 rejected and not persisted'
    Invoke-Widget NavPerf
    Invoke-Widget AutoClose
    Assert-Behavior (((Get-SaveCount) -eq $saveBeforeP205+1) -and ((Get-Content $cfg) -contains 'AutoClose=False') -and ((Get-Content $cfg) -contains 'BackgroundFps=42')) 'P2-05 independent AutoClose saves once while background FPS is invalid'
    Invoke-Widget NavRate
    $bgNode=Find-Widget BackgroundFps
    $bgText=$bgNode.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
    Assert-Behavior (($bgText -eq '1001') -and (Find-Widget BackgroundError)) 'P2-05 returning to Frame rate keeps 1001 draft for correction'
    Set-Background '42'
    Leave-Background
    Invoke-Widget NavPerf
    Invoke-Widget AutoClose
    Assert-Behavior ((Get-Content $cfg) -contains 'AutoClose=True') 'restore AutoClose=True before read-only retry test'
    # P2-03 regression: after read-only rollback, clicking RetrySave MUST persist the rejected value (False), NOT old True.
    $beforeBytes=[IO.File]::ReadAllBytes($cfg)
    $file=Get-Item -LiteralPath $cfg
    $file.IsReadOnly=$true
    try{
        Invoke-Widget AutoClose
        Assert-Behavior (((Get-Check AutoClose) -eq 'On') -and (Test-FileBytesEqual $cfg $beforeBytes) -and (Find-Widget Details)) 'read-only rollback and warning (byte-exact)'
    }finally{$file.IsReadOnly=$false}
    Invoke-Widget Details
    Start-Sleep -Milliseconds 700
    Invoke-Widget RetrySave
    Start-Sleep -Milliseconds 400
    Assert-Behavior ((Get-Content $cfg) -contains 'AutoClose=False') 'P2-03 RetrySave persists rejected AutoClose=False instead of old True'
    Invoke-Widget NavPerf
    Assert-Behavior ((Get-Check AutoClose) -eq 'Off') 'P2-03 UI toggle matches retried AutoClose=False'
    $external=[IO.File]::ReadAllText($cfg).Replace('TargetFps=165','TargetFps=179')
    $externalBytes=Write-BytesNoBom $cfg $external
    Invoke-Widget AutoClose
    Assert-Behavior (((Get-Check AutoClose) -eq 'Off') -and (Test-FileBytesEqual $cfg $externalBytes) -and (Find-Widget Details)) 'external change preserved with rollback (byte-exact)'
    Invoke-Widget Details
    Start-Sleep -Milliseconds 700
    Invoke-Widget RetrySave
    Start-Sleep -Milliseconds 400
    Assert-Behavior (Test-FileBytesEqual $cfg $externalBytes) 'P2-03 RetrySave refuses to overwrite external conflict (byte-exact)'
    # Earlier read-only Lower=False (line 89) is STILL pending after the external conflict at line 132;
    # closing must prompt (Save copy / Return / Discard) instead of silently dropping it.
    Assert-Behavior ([bool](Find-Widget Draft)) 'Draft button remains visible for earlier pending Lower=False after external conflict'
    [void]$app.CloseMainWindow()
    Assert-Behavior (Click-MsgBoxButton $app.Id '7') 'clean exit prompts for unresolved Lower=False; No discards cleanly'
    Assert-Behavior ($app.WaitForExit(8000) -and $app.ExitCode -eq 0 -and (Test-FileBytesEqual $cfg $externalBytes)) 'clean exit preserves external file (byte-exact)'

    # P2-03c Scenario 1: AutoClose fails on read-only -> unlock -> switch language (updates revision & MainLanguage) -> RetrySave -> reopen matches both.
    $s1Dir=New-Item -ItemType Directory -Path "$work\PP-UI-103-s1\shared"
    $s1Cfg="$s1Dir\config.ini"
    $s1Old=$env:TEMP
    try{
        $s1Sub=New-Item -ItemType Directory -Path (Join-Path $oldTemp ([IO.Path]::GetRandomFileName()))
        $env:TEMP=$env:TMP=$s1Sub.FullName
        $s1RealDir=New-Item -ItemType Directory -Path "$s1Sub\PP-UI-103\shared"
        $s1Cfg="$s1RealDir\config.ini"
        [IO.File]::WriteAllText($s1Cfg,"TargetFps=165`r`nAutoAttach=False`r`nAutoClose=True`r`nBackgroundFps=30`r`nReduceBackground=False`r`nMinimizeToTrayOnClose=False`r`nMainLanguage=en`r`n")
        $app=Start-Process -FilePath $Exe -ArgumentList '--offline-ui-test' -PassThru -WindowStyle Normal
        for($i=0;$i -lt 150;$i++){$app.Refresh();if($app.MainWindowHandle -ne [IntPtr]::Zero -and (Test-Path "$s1Sub\PP-UI-103\ui.trace")){break};Start-Sleep -Milliseconds 100}
        Start-Sleep -Milliseconds 900
        $window=[Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
        Invoke-Widget NavPerf
        $f1=Get-Item -LiteralPath $s1Cfg
        $f1.IsReadOnly=$true
        try{
            Invoke-Widget AutoClose
            Assert-Behavior ((Get-Check AutoClose) -eq 'On') 'P2-03c S1 read-only rollback'
        }finally{$f1.IsReadOnly=$false}
        # Switch Language en -> ja before retrying AutoClose
        Invoke-Widget NavPrefs
        $box=Find-Widget Language
        $box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        Start-Sleep -Milliseconds 250
        $items=$box.FindAll('Descendants',[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem))
        $items[4].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 350
        $box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
        Assert-Behavior ((Get-Content $s1Cfg) -contains 'MainLanguage=ja') 'P2-03c S1 language switched to ja'
        # Unrelated AutoAttach save before RetrySave must NOT clear pending AutoClose
        Invoke-Widget NavPerf
        Invoke-Widget AutoAttach
        Start-Sleep -Milliseconds 350
        Assert-Behavior ((Get-Content $s1Cfg) -contains 'AutoAttach=True') 'P2-03c S1 AutoAttach saved'
        Invoke-Widget Details
        Start-Sleep -Milliseconds 500
        Invoke-Widget RetrySave
        Start-Sleep -Milliseconds 400
        $s1Lines=Get-Content $s1Cfg
        Assert-Behavior (($s1Lines -contains 'MainLanguage=ja') -and ($s1Lines -contains 'AutoAttach=True') -and ($s1Lines -contains 'AutoClose=False')) 'P2-03c S1 RetrySave persists ja + AutoAttach=True + AutoClose=False'
        Assert-Behavior ($app.CloseMainWindow() -and $app.WaitForExit(8000) -and $app.ExitCode -eq 0) 'P2-03c S1 clean exit'
        # Reopen and verify loaded values match
        $app=Start-Process -FilePath $Exe -ArgumentList '--offline-ui-test' -PassThru -WindowStyle Normal
        for($i=0;$i -lt 150;$i++){$app.Refresh();if($app.MainWindowHandle -ne [IntPtr]::Zero){break};Start-Sleep -Milliseconds 100}
        Start-Sleep -Milliseconds 900
        $window=[Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
        Invoke-Widget NavPerf
        Assert-Behavior (((Get-Check AutoClose) -eq 'Off') -and ((Get-Check AutoAttach) -eq 'On')) 'P2-03c S1 reopen matches AutoClose=Off and AutoAttach=On'
        Assert-Behavior ($app.CloseMainWindow() -and $app.WaitForExit(8000) -and $app.ExitCode -eq 0) 'P2-03c S1 reopen exit'
        Remove-Item -LiteralPath $s1Sub.FullName -Recurse -Force -ErrorAction SilentlyContinue
    }finally{$env:TEMP=$env:TMP=$work.FullName}

    # P2-03c Scenario 2: AutoClose fails on read-only -> unlock -> select Preset240 with controlled 3s save delay -> RetrySave BEFORE save timer fires -> trace proves options-saved before saved, disk & reopen both have TargetFps=240 + AutoClose=False.
    $oldDelay=$env:PP_TEST_SAVE_DELAY_MS
    $s2Sub=New-Item -ItemType Directory -Path (Join-Path $oldTemp ([IO.Path]::GetRandomFileName()))
    try{
        $env:TEMP=$env:TMP=$s2Sub.FullName
        $env:PP_TEST_SAVE_DELAY_MS='3000'
        $s2RealDir=New-Item -ItemType Directory -Path "$s2Sub\PP-UI-103\shared"
        $s2Cfg="$s2RealDir\config.ini"
        $s2Trace="$s2Sub\PP-UI-103\ui.trace"
        [IO.File]::WriteAllText($s2Cfg,"TargetFps=165`r`nAutoAttach=False`r`nAutoClose=True`r`nBackgroundFps=30`r`nReduceBackground=False`r`nMinimizeToTrayOnClose=False`r`nMainLanguage=en`r`n")
        $app=Start-Process -FilePath $Exe -ArgumentList '--offline-ui-test' -PassThru -WindowStyle Normal
        for($i=0;$i -lt 150;$i++){$app.Refresh();if($app.MainWindowHandle -ne [IntPtr]::Zero -and (Test-Path $s2Trace)){break};Start-Sleep -Milliseconds 100}
        Start-Sleep -Milliseconds 900
        $window=[Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
        Invoke-Widget NavPerf
        $f2=Get-Item -LiteralPath $s2Cfg
        $f2.IsReadOnly=$true
        try{
            Invoke-Widget AutoClose
            Assert-Behavior ((Get-Check AutoClose) -eq 'On') 'P2-03c S2 read-only rollback'
        }finally{$f2.IsReadOnly=$false}
        # Pre-open Details expander? No, click Preset240 on Rate page then Details -> RetrySave within 3000ms!
        Invoke-Widget NavRate
        Invoke-Widget Preset240
        Invoke-Widget Details
        Start-Sleep -Milliseconds 250
        Invoke-Widget RetrySave
        Start-Sleep -Milliseconds 300
        $s2Mid=Get-Content $s2Cfg
        Assert-Behavior (($s2Mid -contains 'TargetFps=240') -and ($s2Mid -contains 'AutoClose=False')) 'P2-03c S2 immediate post-retry has TargetFps=240 and AutoClose=False'
        Start-Sleep -Milliseconds 3200
        $s2Lines=Get-Content $s2Cfg
        Assert-Behavior (($s2Lines -contains 'TargetFps=240') -and ($s2Lines -contains 'AutoClose=False')) 'P2-03c S2 post-timer has TargetFps=240 and AutoClose=False'
        $tr=Get-Content $s2Trace
        $optIdx=-1;$savIdx=-1
        for($k=0;$k -lt $tr.Count;$k++){
            if($optIdx -lt 0 -and $tr[$k] -match ' options-saved '){$optIdx=$k}
            if($savIdx -lt 0 -and $tr[$k] -match ' saved '){$savIdx=$k}
        }
        Assert-Behavior (($optIdx -ge 0) -and ($savIdx -gt $optIdx)) "P2-03c S2 trace confirms options-saved ($optIdx) ran before FIRST delayed saved ($savIdx)"
        Assert-Behavior ($app.CloseMainWindow() -and $app.WaitForExit(8000) -and $app.ExitCode -eq 0) 'P2-03c S2 clean exit'
        $env:PP_TEST_SAVE_DELAY_MS=$null
        $app=Start-Process -FilePath $Exe -ArgumentList '--offline-ui-test' -PassThru -WindowStyle Normal
        for($i=0;$i -lt 150;$i++){$app.Refresh();if($app.MainWindowHandle -ne [IntPtr]::Zero){break};Start-Sleep -Milliseconds 100}
        Start-Sleep -Milliseconds 900
        $window=[Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
        Invoke-Widget NavRate
        $fpsVal=(Find-Widget ExactFps).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
        Invoke-Widget NavPerf
        Assert-Behavior (($fpsVal -eq '240') -and ((Get-Check AutoClose) -eq 'Off')) 'P2-03c S2 reopen matches 240 FPS and AutoClose=Off'
        Assert-Behavior ($app.CloseMainWindow() -and $app.WaitForExit(8000) -and $app.ExitCode -eq 0) 'P2-03c S2 reopen exit'
    }finally{
        $env:PP_TEST_SAVE_DELAY_MS=$oldDelay
        $env:TEMP=$env:TMP=$work.FullName
        Remove-Item -LiteralPath $s2Sub.FullName -Recurse -Force -ErrorAction SilentlyContinue
    }

    # S3a: Normal 450ms timer (NO PP_TEST_SAVE_DELAY_MS) + real tray preset 240 FPS + immediate RetrySave before timer fires.
    $env:PP_TEST_SAVE_DELAY_MS=$null
    $s3a=$null
    try{
        $s3a=New-SubApp "TargetFps=165`r`nAutoAttach=False`r`nAutoClose=True`r`nBackgroundFps=30`r`nReduceBackground=False`r`nMinimizeToTrayOnClose=False`r`nMainLanguage=en`r`n"
        $app=$s3a.Proc;$window=$s3a.Win
        Invoke-Widget NavPerf
        (Get-Item -LiteralPath $s3a.Cfg).IsReadOnly=$true
        try{Invoke-Widget AutoClose;Assert-Behavior ((Get-Check AutoClose) -eq 'On') 'S3a read-only rollback'}
        finally{(Get-Item -LiteralPath $s3a.Cfg).IsReadOnly=$false}
        Invoke-Widget Details
        Start-Sleep -Milliseconds 250
        $retryBtn=Find-Widget RetrySave
        $retryPat=$retryBtn.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)
        [void][WinMsg]::PostMessage($app.MainWindowHandle,0x8068,[IntPtr]240,[IntPtr]::Zero)
        Start-Sleep -Milliseconds 40
        $retryPat.Invoke()
        Start-Sleep -Milliseconds 900
        $s3aLines=Get-Content $s3a.Cfg
        Assert-Behavior (($s3aLines -contains 'TargetFps=240') -and ($s3aLines -contains 'AutoClose=False')) 'S3a normal 450ms tray 240 + RetrySave persists both'
        $tr3a=Get-Content $s3a.Trace
        $trayLine=($tr3a | Where-Object {$_ -match ' tray-preset-240 '} | Select-Object -First 1)
        $targetLine=($tr3a | Where-Object {$_ -match ' target model=240 '} | Select-Object -First 1)
        $optLine=($tr3a | Where-Object {$_ -match ' options-saved '} | Select-Object -First 1)
        $savLine=($tr3a | Where-Object {$_ -match ' saved '} | Select-Object -First 1)
        Assert-Behavior ([bool]$trayLine -and [bool]$targetLine -and [bool]$optLine -and [bool]$savLine) 'S3a trace contains tray-preset-240, target, options-saved, and saved'
        $trayIdx3a=[array]::IndexOf($tr3a,$trayLine)
        $targetIdx3a=[array]::IndexOf($tr3a,$targetLine)
        $optIdx3a=[array]::IndexOf($tr3a,$optLine)
        $savIdx3a=[array]::IndexOf($tr3a,$savLine)
        if($trayLine -notmatch ' seq=(\d+) '){throw "S3a tray line missing seq: $trayLine"} $seqTray=[int]$Matches[1]
        if($targetLine -notmatch ' seq=(\d+) '){throw "S3a target line missing seq: $targetLine"} $seqTarget=[int]$Matches[1]
        if($optLine -notmatch ' seq=(\d+) '){throw "S3a options-saved line missing seq: $optLine"} $seqOpt=[int]$Matches[1]
        if($savLine -notmatch ' seq=(\d+) '){throw "S3a saved line missing seq: $savLine"} $seqSav=[int]$Matches[1]
        if($optLine -notmatch ' model=(\d+) '){throw "S3a options-saved line missing model: $optLine"} $modelOpt=[int]$Matches[1]
        if($savLine -notmatch ' model=(\d+) '){throw "S3a saved line missing model: $savLine"} $modelSav=[int]$Matches[1]
        $freq=[double][Diagnostics.Stopwatch]::Frequency
        $tTray=[double]($trayLine.Split(' ')[0])
        $tTarget=[double]($targetLine.Split(' ')[0])
        $tOpt=[double]($optLine.Split(' ')[0])
        $tSav=[double]($savLine.Split(' ')[0])
        $dOptMs=[Math]::Round((($tOpt-$tTray)/$freq)*1000,1)
        $dSavMs=[Math]::Round((($tSav-$tTray)/$freq)*1000,1)
        $dTimerMs=[Math]::Round((($tSav-$tTarget)/$freq)*1000,1)
        $devMs=[Math]::Round($dTimerMs-450.0,1)
        "S3a trace timing: tray($trayIdx3a,seq=$seqTray)='$trayLine' | target($targetIdx3a,seq=$seqTarget) | options-saved($optIdx3a,seq=$seqOpt,+${dOptMs}ms,model=$modelOpt)='$optLine' | first-saved($savIdx3a,seq=$seqSav,+${dSavMs}ms,timer=${dTimerMs}ms,dev=${devMs}ms,model=$modelSav)='$savLine'"
        Assert-Behavior ($trayIdx3a -ge 0 -and $targetIdx3a -gt $trayIdx3a -and $optIdx3a -gt $targetIdx3a -and $savIdx3a -gt $optIdx3a) 'S3a trace index order: tray-preset-240 -> target -> options-saved -> first saved'
        Assert-Behavior ($seqTray -lt $seqTarget -and $seqTarget -lt $seqOpt -and $seqOpt -lt $seqSav) 'S3a trace seq order strictly increases'
        Assert-Behavior ($tTray -le $tTarget -and $tTarget -le $tOpt -and $tOpt -le $tSav -and $dTimerMs -gt 0) 'S3a monotonic QPC timestamps confirm tray -> target -> options-saved -> saved'
        Assert-Behavior ($modelOpt -eq 240 -and $modelSav -eq 240) "S3a options-saved and first saved both record model=240 (got opt=$modelOpt, sav=$modelSav)"
        Assert-Behavior ($app.CloseMainWindow() -and $app.WaitForExit(8000) -and $app.ExitCode -eq 0) 'S3a clean exit'
        $s3aRe=New-SubApp ([IO.File]::ReadAllText($s3a.Cfg))
        $app=$s3aRe.Proc;$window=$s3aRe.Win
        Invoke-Widget NavRate
        $s3aFps=(Find-Widget ExactFps).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
        Invoke-Widget NavPerf
        Assert-Behavior (($s3aFps -eq '240') -and ((Get-Check AutoClose) -eq 'Off')) 'S3a reopen matches 240 FPS and AutoClose=Off'
        Assert-Behavior ($app.CloseMainWindow() -and $app.WaitForExit(8000) -and $app.ExitCode -eq 0) 'S3a reopen exit'
        Stop-SubApp $s3aRe
    }finally{Stop-SubApp $s3a}

    # S3b: Normal 450ms timer fires BEFORE RetrySave (real tray 240 FPS saves first, then RetrySave merges AutoClose=False).
    $s3b=$null
    try{
        $s3b=New-SubApp "TargetFps=165`r`nAutoAttach=False`r`nAutoClose=True`r`nBackgroundFps=30`r`nReduceBackground=False`r`nMinimizeToTrayOnClose=False`r`nMainLanguage=en`r`n"
        $app=$s3b.Proc;$window=$s3b.Win
        Invoke-Widget NavPerf
        (Get-Item -LiteralPath $s3b.Cfg).IsReadOnly=$true
        try{Invoke-Widget AutoClose;Assert-Behavior ((Get-Check AutoClose) -eq 'On') 'S3b read-only rollback'}
        finally{(Get-Item -LiteralPath $s3b.Cfg).IsReadOnly=$false}
        [void][WinMsg]::PostMessage($app.MainWindowHandle,0x8068,[IntPtr]240,[IntPtr]::Zero)
        Start-Sleep -Milliseconds 850
        $s3bMid=Get-Content $s3b.Cfg
        Assert-Behavior (($s3bMid -contains 'TargetFps=240') -and ($s3bMid -contains 'AutoClose=True')) 'S3b first 450ms tray save persists 240 without overwriting AutoClose'
        Invoke-Widget Details
        Start-Sleep -Milliseconds 300
        Assert-Behavior ([bool](Find-Widget Draft)) 'S3b Draft button remains visible after unrelated FPS save while retry pending'
        Invoke-Widget RetrySave
        Start-Sleep -Milliseconds 400
        $s3bEnd=Get-Content $s3b.Cfg
        Assert-Behavior (($s3bEnd -contains 'TargetFps=240') -and ($s3bEnd -contains 'AutoClose=False')) 'S3b RetrySave after first 450ms save persists both 240 and AutoClose=False'
        $tr3b=Get-Content $s3b.Trace
        $trayLine3b=($tr3b | Where-Object {$_ -match ' tray-preset-240 '} | Select-Object -First 1)
        $targetLine3b=($tr3b | Where-Object {$_ -match ' target model=240 '} | Select-Object -First 1)
        $savLine3b=($tr3b | Where-Object {$_ -match ' saved '} | Select-Object -First 1)
        $optLine3b=($tr3b | Where-Object {$_ -match ' options-saved '} | Select-Object -First 1)
        Assert-Behavior ([bool]$trayLine3b -and [bool]$targetLine3b -and [bool]$savLine3b -and [bool]$optLine3b) 'S3b trace contains tray-preset-240, target, saved, and options-saved'
        $trayIdx3b=[array]::IndexOf($tr3b,$trayLine3b)
        $targetIdx3b=[array]::IndexOf($tr3b,$targetLine3b)
        $savIdx3b=[array]::IndexOf($tr3b,$savLine3b)
        $optIdx3b=[array]::IndexOf($tr3b,$optLine3b)
        if($trayLine3b -notmatch ' seq=(\d+) '){throw "S3b tray missing seq: $trayLine3b"} $seqTray3b=[int]$Matches[1]
        if($targetLine3b -notmatch ' seq=(\d+) '){throw "S3b target missing seq: $targetLine3b"} $seqTarget3b=[int]$Matches[1]
        if($savLine3b -notmatch ' seq=(\d+) '){throw "S3b saved missing seq: $savLine3b"} $seqSav3b=[int]$Matches[1]
        if($optLine3b -notmatch ' seq=(\d+) '){throw "S3b options-saved missing seq: $optLine3b"} $seqOpt3b=[int]$Matches[1]
        if($savLine3b -notmatch ' model=(\d+) '){throw "S3b saved missing model: $savLine3b"} $modelSav3b=[int]$Matches[1]
        if($optLine3b -notmatch ' model=(\d+) '){throw "S3b options-saved missing model: $optLine3b"} $modelOpt3b=[int]$Matches[1]
        $freq3b=[double][Diagnostics.Stopwatch]::Frequency
        $tTray3b=[double]($trayLine3b.Split(' ')[0])
        $tTarget3b=[double]($targetLine3b.Split(' ')[0])
        $tSav3b=[double]($savLine3b.Split(' ')[0])
        $tOpt3b=[double]($optLine3b.Split(' ')[0])
        $dTimer3b=[Math]::Round((($tSav3b-$tTarget3b)/$freq3b)*1000,1)
        $dev3b=[Math]::Round($dTimer3b-450.0,1)
        "S3b trace order: tray($trayIdx3b,seq=$seqTray3b) | target($targetIdx3b,seq=$seqTarget3b) | first-saved($savIdx3b,seq=$seqSav3b,timer=${dTimer3b}ms,dev=${dev3b}ms,model=$modelSav3b)='$savLine3b' | options-saved($optIdx3b,seq=$seqOpt3b,model=$modelOpt3b)='$optLine3b'"
        Assert-Behavior ($trayIdx3b -ge 0 -and $targetIdx3b -gt $trayIdx3b -and $savIdx3b -gt $targetIdx3b -and $optIdx3b -gt $savIdx3b -and $seqTray3b -lt $seqTarget3b -and $seqTarget3b -lt $seqSav3b -and $seqSav3b -lt $seqOpt3b -and $tTray3b -le $tTarget3b -and $tTarget3b -le $tSav3b -and $tSav3b -le $tOpt3b -and $dTimer3b -gt 0 -and $modelSav3b -eq 240 -and $modelOpt3b -eq 240) 'S3b trace confirms tray -> target -> first saved (model=240) -> RetrySave options-saved (model=240) with monotonic QPC'
        Assert-Behavior ($app.CloseMainWindow() -and $app.WaitForExit(8000) -and $app.ExitCode -eq 0) 'S3b clean exit'
    }finally{Stop-SubApp $s3b}

    # S4a-c: Section 2 #1 — Read-only AutoClose=False -> Draft visible & merges patch -> tray exit No returns -> tray exit Yes retries & persists!
    $s4=$null
    try{
        $s4=New-SubApp "TargetFps=165`r`nAutoAttach=False`r`nAutoClose=True`r`nBackgroundFps=30`r`nReduceBackground=False`r`nMinimizeToTrayOnClose=True`r`nMainLanguage=en`r`n"
        $app=$s4.Proc;$window=$s4.Win
        Invoke-Widget NavPerf
        (Get-Item -LiteralPath $s4.Cfg).IsReadOnly=$true
        try{Invoke-Widget AutoClose;Assert-Behavior ((Get-Check AutoClose) -eq 'On') 'S4a read-only rollback'}
        finally{(Get-Item -LiteralPath $s4.Cfg).IsReadOnly=$false}
        Invoke-Widget Details
        Start-Sleep -Milliseconds 250
        Assert-Behavior ([bool](Find-Widget Draft)) 'S4a Draft button visible with dirty=false and pending AutoClose patch'
        Invoke-Widget Draft
        Start-Sleep -Milliseconds 300
        $drafts4=@(Get-ChildItem -LiteralPath $s4.Dir.FullName -Filter '*.draft')
        Assert-Behavior ($drafts4.Count -eq 1 -and (Get-Content $drafts4[0].FullName) -contains 'AutoClose=False' -and (Get-Content $s4.Cfg) -contains 'AutoClose=True') 'S4a Draft copy merges AutoClose=False without touching active config'
        # Tray exit -> verify localized English body, then click Cancel (Return, AutomationId=2)
        [void][WinMsg]::PostMessage($app.MainWindowHandle,0x8069,[IntPtr]::Zero,[IntPtr]::Zero)
        $dlg4b=Wait-MsgBox $app.Id
        Assert-Behavior ([bool]$dlg4b) 'S4b tray exit dialog appeared'
        $body4b=[WinMsg]::ReadItem([IntPtr]$dlg4b.Current.NativeWindowHandle,65535)
        Assert-Behavior (($body4b -match 'Yes: Retry save and exit') -and ($body4b -match 'No: Discard changes and exit') -and ($body4b -match 'Cancel: Return to editing') -and ($body4b -notmatch '[\u4e00-\u9fff]')) "S4b quit dialog body localized to English without raw Chinese: $body4b"
        $btnCancel=$dlg4b.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,'2'))
        $patCancel=$null
        if($btnCancel.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$patCancel)){$patCancel.Invoke()}
        else{[void][WinMsg]::SendMessage([IntPtr]$btnCancel.Current.NativeWindowHandle,0x00F5,[IntPtr]::Zero,[IntPtr]::Zero)}
        Start-Sleep -Milliseconds 400
        Assert-Behavior (!$app.HasExited -and ((Get-Content $s4.Cfg) -contains 'AutoClose=True')) 'S4b Cancel (Return) keeps app open and active config unchanged'
        # Tray exit -> Escape MUST safely return to editing (NOT discard & exit!)
        [void][WinMsg]::PostMessage($app.MainWindowHandle,0x8069,[IntPtr]::Zero,[IntPtr]::Zero)
        $dlg4bEsc=Wait-MsgBox $app.Id
        Assert-Behavior ([bool]$dlg4bEsc) 'S4b-esc tray exit dialog appeared'
        [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
        Start-Sleep -Milliseconds 600
        Assert-Behavior (!$app.HasExited -and ((Get-Content $s4.Cfg) -contains 'AutoClose=True')) 'S4b-esc Escape safely returns to editing without discarding AutoClose=False'
        # Tray exit -> X close button (WM_CLOSE) MUST safely return to editing (NOT discard & exit!)
        [void][WinMsg]::PostMessage($app.MainWindowHandle,0x8069,[IntPtr]::Zero,[IntPtr]::Zero)
        $dlg4bX=Wait-MsgBox $app.Id
        Assert-Behavior ([bool]$dlg4bX) 'S4b-x tray exit dialog appeared'
        [void][WinMsg]::PostMessage([IntPtr]$dlg4bX.Current.NativeWindowHandle,0x0010,[IntPtr]::Zero,[IntPtr]::Zero)
        Start-Sleep -Milliseconds 600
        Assert-Behavior (!$app.HasExited -and ((Get-Content $s4.Cfg) -contains 'AutoClose=True')) 'S4b-x closing dialog (WM_CLOSE) safely returns to editing without discarding AutoClose=False'
        # Tray exit -> click Yes (Retry & Exit, AutomationId=6)
        [void][WinMsg]::PostMessage($app.MainWindowHandle,0x8069,[IntPtr]::Zero,[IntPtr]::Zero)
        Assert-Behavior (Click-MsgBoxButton $app.Id '6') 'S4c tray exit dialog Yes (Retry) clicked'
        Assert-Behavior ($app.WaitForExit(8000) -and $app.ExitCode -eq 0 -and ((Get-Content $s4.Cfg) -contains 'AutoClose=False')) 'S4c tray exit Yes retries and persists AutoClose=False'
    }finally{Stop-SubApp $s4}

    # S4d: Tray exit -> click No (Discard & Exit, AutomationId=7) leaves AutoClose=True.
    $s4d=$null
    try{
        $s4d=New-SubApp "TargetFps=165`r`nAutoAttach=False`r`nAutoClose=True`r`nBackgroundFps=30`r`nReduceBackground=False`r`nMinimizeToTrayOnClose=True`r`nMainLanguage=en`r`n"
        $app=$s4d.Proc;$window=$s4d.Win
        Invoke-Widget NavPerf
        (Get-Item -LiteralPath $s4d.Cfg).IsReadOnly=$true
        try{Invoke-Widget AutoClose}finally{(Get-Item -LiteralPath $s4d.Cfg).IsReadOnly=$false}
        [void][WinMsg]::PostMessage($app.MainWindowHandle,0x8069,[IntPtr]::Zero,[IntPtr]::Zero)
        Assert-Behavior (Click-MsgBoxButton $app.Id '7') 'S4d tray exit dialog No (Discard) clicked'
        Assert-Behavior ($app.WaitForExit(8000) -and $app.ExitCode -eq 0 -and ((Get-Content $s4d.Cfg) -contains 'AutoClose=True')) 'S4d No (Discard) exits cleanly leaving AutoClose=True'
    }finally{Stop-SubApp $s4d}

    # S4e: Read-only AutoClose=False -> unlock -> save Language=ja & FPS=240 -> tray exit Yes preserves all three!
    $s4e=$null
    try{
        $s4e=New-SubApp "TargetFps=165`r`nAutoAttach=False`r`nAutoClose=True`r`nBackgroundFps=30`r`nReduceBackground=False`r`nMinimizeToTrayOnClose=True`r`nMainLanguage=en`r`n"
        $app=$s4e.Proc;$window=$s4e.Win
        Invoke-Widget NavPerf
        (Get-Item -LiteralPath $s4e.Cfg).IsReadOnly=$true
        try{Invoke-Widget AutoClose}finally{(Get-Item -LiteralPath $s4e.Cfg).IsReadOnly=$false}
        Invoke-Widget NavPrefs
        $box=Find-Widget Language
        $box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        Start-Sleep -Milliseconds 200
        $items=$box.FindAll('Descendants',[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem))
        $items[4].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 300
        $box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
        Invoke-Widget NavRate
        Invoke-Widget Preset240
        Start-Sleep -Milliseconds 750
        Assert-Behavior (((Get-Content $s4e.Cfg) -contains 'TargetFps=240') -and ((Get-Content $s4e.Cfg) -contains 'MainLanguage=ja')) 'S4e language and FPS saved before tray exit'
        Assert-Behavior ([bool](Find-Widget Details)) 'S4e warning bar remains open after language and FPS saves'
        Invoke-Widget Details
        Start-Sleep -Milliseconds 250
        Assert-Behavior ([bool](Find-Widget Draft)) 'S4e Draft button remains visible after language and FPS saves'
        $s4eDiagText=(Find-Widget Diagnostics).FindAll('Descendants',[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Text)) | ForEach-Object {$_.Current.Name}
        Assert-Behavior (($s4eDiagText -join ' ').Trim().Length -gt 0 -and ($s4eDiagText -join ' ') -match 'save|保存|denied|拒绝|access|アクセス|액세스|읽기|読み取り|只读|唯讀|read') 'S4e original save failure reason preserved in Diagnostics after unrelated saves'
        [void][WinMsg]::PostMessage($app.MainWindowHandle,0x8069,[IntPtr]::Zero,[IntPtr]::Zero)
        Assert-Behavior (Click-MsgBoxButton $app.Id '6') 'S4e tray exit dialog Yes clicked'
        Assert-Behavior ($app.WaitForExit(8000) -and $app.ExitCode -eq 0) 'S4e exited cleanly'
        $s4eLines=Get-Content $s4e.Cfg
        Assert-Behavior (($s4eLines -contains 'MainLanguage=ja') -and ($s4eLines -contains 'TargetFps=240') -and ($s4eLines -contains 'AutoClose=False')) 'S4e tray exit retry kept ja + 240 + AutoClose=False'
    }finally{Stop-SubApp $s4e}

    # S4f: Two groups fail simultaneously (Lower=True + AutoClose=False) -> Draft merges both -> tray exit Yes persists both!
    $s4f=$null
    try{
        $s4f=New-SubApp "TargetFps=165`r`nAutoAttach=False`r`nAutoClose=True`r`nBackgroundFps=30`r`nReduceBackground=False`r`nMinimizeToTrayOnClose=True`r`nMainLanguage=en`r`n"
        $app=$s4f.Proc;$window=$s4f.Win
        (Get-Item -LiteralPath $s4f.Cfg).IsReadOnly=$true
        try{
            Invoke-Widget NavRate
            Invoke-Widget Lower
            Invoke-Widget NavPerf
            Invoke-Widget AutoClose
        }finally{(Get-Item -LiteralPath $s4f.Cfg).IsReadOnly=$false}
        Invoke-Widget Details
        Start-Sleep -Milliseconds 250
        Invoke-Widget Draft
        Start-Sleep -Milliseconds 300
        $drafts4f=@(Get-ChildItem -LiteralPath $s4f.Dir.FullName -Filter '*.draft')
        $d4fLines=Get-Content $drafts4f[0].FullName
        Assert-Behavior ($drafts4f.Count -eq 1 -and ($d4fLines -contains 'ReduceBackground=True') -and ($d4fLines -contains 'AutoClose=False')) 'S4f Draft merges BOTH failed groups (ReduceBackground=True and AutoClose=False)'
        [void][WinMsg]::PostMessage($app.MainWindowHandle,0x8069,[IntPtr]::Zero,[IntPtr]::Zero)
        Assert-Behavior (Click-MsgBoxButton $app.Id '6') 'S4f tray exit Yes clicked'
        Assert-Behavior ($app.WaitForExit(8000) -and $app.ExitCode -eq 0) 'S4f exited cleanly'
        $s4fLines=Get-Content $s4f.Cfg
        Assert-Behavior (($s4fLines -contains 'ReduceBackground=True') -and ($s4fLines -contains 'AutoClose=False')) 'S4f tray exit Yes persisted BOTH groups'
    }finally{Stop-SubApp $s4f}

    # S4g: WM_QUERYENDSESSION + cancel WM_ENDSESSION + real WM_ENDSESSION merges pending AutoClose=False into draft!
    $s4g=$null
    try{
        $s4g=New-SubApp "TargetFps=165`r`nAutoAttach=False`r`nAutoClose=True`r`nBackgroundFps=30`r`nReduceBackground=False`r`nMinimizeToTrayOnClose=True`r`nMainLanguage=en`r`n"
        $app=$s4g.Proc;$window=$s4g.Win
        Invoke-Widget NavPerf
        (Get-Item -LiteralPath $s4g.Cfg).IsReadOnly=$true
        try{Invoke-Widget AutoClose}finally{(Get-Item -LiteralPath $s4g.Cfg).IsReadOnly=$false}
        $qRes=[WinMsg]::SendMessage($app.MainWindowHandle,0x11,[IntPtr]::Zero,[IntPtr]::Zero)
        Assert-Behavior ($qRes -ne [IntPtr]::Zero) 'S4g WM_QUERYENDSESSION returns 1'
        [void][WinMsg]::SendMessage($app.MainWindowHandle,0x16,[IntPtr]::Zero,[IntPtr]::Zero)
        Start-Sleep -Milliseconds 250
        Assert-Behavior (!$app.HasExited -and @(Get-ChildItem -LiteralPath $s4g.Dir.FullName -Filter '*.draft').Count -eq 0) 'S4g cancelled WM_ENDSESSION writes no draft and keeps running'
        [void][WinMsg]::SendMessage($app.MainWindowHandle,0x16,[IntPtr]1,[IntPtr]::Zero)
        Assert-Behavior ($app.WaitForExit(8000)) 'S4g real WM_ENDSESSION exits cleanly'
        $drafts4g=@(Get-ChildItem -LiteralPath $s4g.Dir.FullName -Filter '*.draft')
        Assert-Behavior ($drafts4g.Count -eq 1 -and ((Get-Content $drafts4g[0].FullName) -contains 'AutoClose=False') -and ((Get-Content $s4g.Cfg) -contains 'AutoClose=True')) 'S4g WM_ENDSESSION draft contains AutoClose=False while active config stays True'
    }finally{Stop-SubApp $s4g}

    # S4h: Pending read-only patch followed by external conflict keeps Draft recoverable while blocking active overwrite.
    $s4h=$null
    try{
        $s4h=New-SubApp "TargetFps=165`r`nAutoAttach=False`r`nAutoClose=True`r`nBackgroundFps=30`r`nReduceBackground=False`r`nMinimizeToTrayOnClose=False`r`nMainLanguage=en`r`n"
        $app=$s4h.Proc;$window=$s4h.Win
        Invoke-Widget NavPerf
        (Get-Item -LiteralPath $s4h.Cfg).IsReadOnly=$true
        try{Invoke-Widget AutoClose}finally{(Get-Item -LiteralPath $s4h.Cfg).IsReadOnly=$false}
        $ext4h=[IO.File]::ReadAllText($s4h.Cfg).Replace('TargetFps=165','TargetFps=300')
        $ext4hBytes=Write-BytesNoBom $s4h.Cfg $ext4h
        Invoke-Widget AutoClose
        Assert-Behavior (Test-FileBytesEqual $s4h.Cfg $ext4hBytes) 'S4h external file untouched after conflict (byte-exact)'
        Invoke-Widget Details
        Start-Sleep -Milliseconds 300
        Invoke-Widget RetrySave
        Start-Sleep -Milliseconds 300
        Assert-Behavior (Test-FileBytesEqual $s4h.Cfg $ext4hBytes) 'S4h RetrySave refuses to overwrite external conflict (byte-exact)'
        Assert-Behavior ([bool](Find-Widget Draft)) 'S4h Draft button remains visible after external conflict with prior recoverable patch'
        Invoke-Widget Draft
        Start-Sleep -Milliseconds 300
        $drafts4h=@(Get-ChildItem -LiteralPath $s4h.Dir.FullName -Filter '*.draft')
        Assert-Behavior ($drafts4h.Count -eq 1 -and ((Get-Content $drafts4h[0].FullName) -contains 'AutoClose=False') -and (Test-FileBytesEqual $s4h.Cfg $ext4hBytes)) 'S4h Draft saves recoverable AutoClose=False while active config stays 300 (byte-exact)'
        [void]$app.CloseMainWindow()
        $dlg4h=Wait-MsgBox $app.Id
        Assert-Behavior ([bool]$dlg4h) 'S4h conflict exit dialog appeared'
        $body4h=[WinMsg]::ReadItem([IntPtr]$dlg4h.Current.NativeWindowHandle,65535)
        Assert-Behavior (($body4h -match 'Yes: Save a copy and exit') -and ($body4h -match 'No: Discard changes and exit') -and ($body4h -match 'Cancel: Return to editing') -and ($body4h -notmatch '[\u4e00-\u9fff]')) "S4h conflict quit dialog body localized to English: $body4h"
        $btnNo4h=$dlg4h.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,'7'))
        $patNo4h=$null
        if($btnNo4h.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$patNo4h)){$patNo4h.Invoke()}
        else{[void][WinMsg]::SendMessage([IntPtr]$btnNo4h.Current.NativeWindowHandle,0x00F5,[IntPtr]::Zero,[IntPtr]::Zero)}
        Start-Sleep -Milliseconds 350
        Assert-Behavior ($app.WaitForExit(8000) -and $app.ExitCode -eq 0 -and (Test-FileBytesEqual $s4h.Cfg $ext4hBytes)) 'S4h No (Discard) exits cleanly leaving external config intact (byte-exact)'
    }finally{Stop-SubApp $s4h}

    # S4i: KeepDraft reports invalid TargetFps when excluded from the saved draft copy.
    $s4i=$null
    try{
        $s4i=New-SubApp "TargetFps=165`r`nAutoAttach=False`r`nAutoClose=True`r`nBackgroundFps=30`r`nReduceBackground=False`r`nMinimizeToTrayOnClose=False`r`nMainLanguage=en`r`n"
        $app=$s4i.Proc;$window=$s4i.Win
        Invoke-Widget NavPerf
        (Get-Item -LiteralPath $s4i.Cfg).IsReadOnly=$true
        try{Invoke-Widget AutoClose}finally{(Get-Item -LiteralPath $s4i.Cfg).IsReadOnly=$false}
        Invoke-Widget NavRate
        $exact4i=Find-Widget ExactFps
        $exact4i.SetFocus()
        $exact4i.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('9999')
        Start-Sleep -Milliseconds 250
        Invoke-Widget Details
        Start-Sleep -Milliseconds 300
        Invoke-Widget Draft
        Start-Sleep -Milliseconds 350
        $drafts4i=@(Get-ChildItem -LiteralPath $s4i.Dir.FullName -Filter '*.draft')
        $d4iLines=Get-Content $drafts4i[0].FullName
        $s4iDiag=((Find-Widget Diagnostics).FindAll('Descendants',[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Text)) | ForEach-Object {$_.Current.Name}) -join ' '
        Assert-Behavior ($drafts4i.Count -eq 1 -and ($d4iLines -contains 'AutoClose=False') -and ($d4iLines -contains 'TargetFps=165') -and ($s4iDiag -match 'target FPS|1 to 1000|1–1000')) "S4i KeepDraft excludes invalid FPS 9999, keeps AutoClose=False, and reports validation failure: $s4iDiag"
    }finally{Stop-SubApp $s4i}

    # P2-1 Case A: First save hits external conflict (NO prior pending patch) -> Draft visible, Retry blocked, tray exit Cancel/Esc/X return safely, Yes saves copy with AutoClose=False while active stays byte-identical to external 300.
    $p21a=$null
    try{
        $p21a=New-SubApp "TargetFps=165`r`nAutoAttach=False`r`nAutoClose=True`r`nBackgroundFps=30`r`nReduceBackground=False`r`nMinimizeToTrayOnClose=True`r`nMainLanguage=en`r`n"
        $app=$p21a.Proc;$window=$p21a.Win
        Invoke-Widget NavPerf
        $ext21a=[IO.File]::ReadAllText($p21a.Cfg).Replace('TargetFps=165','TargetFps=300')
        $ext21aBytes=Write-BytesNoBom $p21a.Cfg $ext21a
        Invoke-Widget AutoClose
        Assert-Behavior ((Get-Check AutoClose) -eq 'On' -and (Test-FileBytesEqual $p21a.Cfg $ext21aBytes)) 'P2-1A first external conflict rolls back UI and preserves exact external file bytes'
        Invoke-Widget Details
        Start-Sleep -Milliseconds 300
        Assert-Behavior ([bool](Find-Widget Draft)) 'P2-1A Draft button is visible even with zero prior pending patches'
        Invoke-Widget RetrySave
        Start-Sleep -Milliseconds 300
        Assert-Behavior (Test-FileBytesEqual $p21a.Cfg $ext21aBytes) 'P2-1A RetrySave refuses to overwrite external file (byte-exact)'
        # Repeated Draft clicks must reuse the identical backup copy rather than creating duplicates.
        Invoke-Widget Draft
        Start-Sleep -Milliseconds 350
        $d21aFirst=@(Get-ChildItem -LiteralPath $p21a.Dir.FullName -Filter '*.draft')
        Assert-Behavior ($d21aFirst.Count -eq 1) 'P2-1A first Draft click creates 1 backup copy'
        Invoke-Widget Draft
        Start-Sleep -Milliseconds 350
        $d21aSecond=@(Get-ChildItem -LiteralPath $p21a.Dir.FullName -Filter '*.draft')
        $p21aDiag=((Find-Widget Diagnostics).FindAll('Descendants',[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Text)) | ForEach-Object {$_.Current.Name}) -join ' '
        Assert-Behavior ($d21aSecond.Count -eq 1 -and ($p21aDiag -match 'identical backup copy already exists')) "P2-1A second Draft click deduplicates identical copy and informs user: $p21aDiag"
        # Tray exit -> Cancel returns to editing
        [void][WinMsg]::PostMessage($app.MainWindowHandle,0x8069,[IntPtr]::Zero,[IntPtr]::Zero)
        $dlg21a=Wait-MsgBox $app.Id
        Assert-Behavior ([bool]$dlg21a) 'P2-1A tray exit prompts save-copy dialog'
        $body21a=[WinMsg]::ReadItem([IntPtr]$dlg21a.Current.NativeWindowHandle,65535)
        Assert-Behavior (($body21a -match 'Yes: Save a copy and exit') -and ($body21a -match 'Cancel: Return to editing')) "P2-1A tray exit offers Save-a-copy / Return: $body21a"
        Assert-Behavior (Click-MsgBoxButton $app.Id '2') 'P2-1A Cancel clicked'
        Assert-Behavior (!$app.HasExited -and (Test-FileBytesEqual $p21a.Cfg $ext21aBytes)) 'P2-1A Cancel returns to editing without modifying active file (byte-exact)'
        # Tray exit -> Yes reuses identical copy (no duplicate .draft) and exits cleanly
        [void][WinMsg]::PostMessage($app.MainWindowHandle,0x8069,[IntPtr]::Zero,[IntPtr]::Zero)
        Assert-Behavior (Click-MsgBoxButton $app.Id '6') 'P2-1A Yes (Save copy and exit) clicked'
        $dlg21aCopy=Wait-MsgBox $app.Id 2500
        if($dlg21aCopy){
            $copyBody21a=[WinMsg]::ReadItem([IntPtr]$dlg21aCopy.Current.NativeWindowHandle,65535)
            Assert-Behavior ($copyBody21a -match 'identical backup copy already exists') "P2-1A tray exit Yes reports existing identical copy: $copyBody21a"
            Assert-Behavior (Click-MsgBoxButton $app.Id '2') 'P2-1A copy-notice OK clicked'
        }
        Assert-Behavior ($app.WaitForExit(8000) -and $app.ExitCode -eq 0) 'P2-1A exited cleanly after saving copy'
        $drafts21a=@(Get-ChildItem -LiteralPath $p21a.Dir.FullName -Filter '*.draft')
        $d21aLines=if($drafts21a.Count -gt 0){Get-Content $drafts21a[0].FullName}else{@()}
        Assert-Behavior ($drafts21a.Count -eq 1 -and ($d21aLines -contains 'AutoClose=False') -and (Test-FileBytesEqual $p21a.Cfg $ext21aBytes)) 'P2-1A saved draft contains AutoClose=False (single deduplicated copy) while active file stays byte-identical to external 300'
    }finally{Stop-SubApp $p21a}

    # P2-1 Case B: Prior ReduceBackground=True read-only patch + external conflict on AutoClose=False -> Draft merges BOTH fields.
    $p21b=$null
    try{
        $p21b=New-SubApp "TargetFps=165`r`nAutoAttach=False`r`nAutoClose=True`r`nBackgroundFps=30`r`nReduceBackground=False`r`nMinimizeToTrayOnClose=True`r`nMainLanguage=en`r`n"
        $app=$p21b.Proc;$window=$p21b.Win
        Invoke-Widget NavRate
        (Get-Item -LiteralPath $p21b.Cfg).IsReadOnly=$true
        try{Invoke-Widget Lower}finally{(Get-Item -LiteralPath $p21b.Cfg).IsReadOnly=$false}
        $ext21b=[IO.File]::ReadAllText($p21b.Cfg).Replace('TargetFps=165','TargetFps=300')
        $ext21bBytes=Write-BytesNoBom $p21b.Cfg $ext21b
        Invoke-Widget NavPerf
        Invoke-Widget AutoClose
        Invoke-Widget Details
        Start-Sleep -Milliseconds 300
        Invoke-Widget Draft
        Start-Sleep -Milliseconds 350
        $drafts21b=@(Get-ChildItem -LiteralPath $p21b.Dir.FullName -Filter '*.draft')
        $d21bLines=if($drafts21b.Count -gt 0){Get-Content $drafts21b[0].FullName}else{@()}
        Assert-Behavior ($drafts21b.Count -eq 1 -and ($d21bLines -contains 'ReduceBackground=True') -and ($d21bLines -contains 'AutoClose=False') -and (Test-FileBytesEqual $p21b.Cfg $ext21bBytes)) 'P2-1B Draft merges BOTH prior ReduceBackground=True AND conflicting AutoClose=False while active stays external 300 (byte-exact)'
    }finally{Stop-SubApp $p21b}

    # P2-1 Case C: Preferences (MinimizeOnLaunch) and AutoAttach first external conflict also enter Draft.
    $p21c=$null
    try{
        $p21c=New-SubApp "TargetFps=165`r`nAutoAttach=False`r`nAutoClose=True`r`nBackgroundFps=30`r`nReduceBackground=False`r`nMinimizeOnLaunch=False`r`nMinimizeToTrayOnClose=True`r`nMainLanguage=en`r`n"
        $app=$p21c.Proc;$window=$p21c.Win
        $ext21c=[IO.File]::ReadAllText($p21c.Cfg).Replace('TargetFps=165','TargetFps=300')
        $ext21cBytes=Write-BytesNoBom $p21c.Cfg $ext21c
        Invoke-Widget NavPrefs
        $minCond=[Windows.Automation.AndCondition]::new(
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,'Minimize'),
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::CheckBox)
        )
        $minBox=$window.FindFirst([Windows.Automation.TreeScope]::Descendants,$minCond)
        if(!$minBox){throw 'Missing Minimize CheckBox'}
        $minBox.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
        Start-Sleep -Milliseconds 400
        Assert-Behavior ($minBox.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState.ToString() -eq 'Off') 'P2-1C MinimizeOnLaunch rolls back to Off on external conflict'
        Invoke-Widget NavPerf
        Invoke-Widget AutoAttach
        Invoke-Widget Details
        Start-Sleep -Milliseconds 300
        Assert-Behavior ([bool](Find-Widget Draft)) 'P2-1C Draft button visible after Preferences/AutoAttach external conflicts'
        Invoke-Widget Draft
        Start-Sleep -Milliseconds 350
        $drafts21c=@(Get-ChildItem -LiteralPath $p21c.Dir.FullName -Filter '*.draft')
        $d21cLines=if($drafts21c.Count -gt 0){Get-Content $drafts21c[0].FullName}else{@()}
        Assert-Behavior ($drafts21c.Count -eq 1 -and ($d21cLines -contains 'MinimizeOnLaunch=True') -and ($d21cLines -contains 'AutoAttach=True') -and (Test-FileBytesEqual $p21c.Cfg $ext21cBytes)) 'P2-1C Draft captures MinimizeOnLaunch=True and AutoAttach=True without overwriting external 300 (byte-exact)'
    }finally{Stop-SubApp $p21c}

    # P2-2 Case A: ReduceBackground=True, BackgroundFps=30 -> read-only toggle Lower (queues False) -> unlock -> unfocused BackgroundFps=45 -> cancelled WM_ENDSESSION writes nothing -> real WM_ENDSESSION writes ReduceBackground=False AND BackgroundFps=45.
    $p22a=$null
    try{
        $p22a=New-SubApp "TargetFps=165`r`nAutoAttach=False`r`nAutoClose=True`r`nBackgroundFps=30`r`nReduceBackground=True`r`nMinimizeToTrayOnClose=True`r`nMainLanguage=en`r`n"
        $app=$p22a.Proc;$window=$p22a.Win
        Invoke-Widget NavRate
        (Get-Item -LiteralPath $p22a.Cfg).IsReadOnly=$true
        try{Invoke-Widget Lower;Assert-Behavior ((Get-Check Lower) -eq 'On') 'P2-2A read-only rollback keeps Lower=On'}
        finally{(Get-Item -LiteralPath $p22a.Cfg).IsReadOnly=$false}
        Set-Background '45'
        Assert-Behavior ((Get-Content $p22a.Cfg) -contains 'BackgroundFps=30') 'P2-2A unfocused BackgroundFps=45 not written to active file'
        $q22a=[WinMsg]::SendMessage($app.MainWindowHandle,0x11,[IntPtr]::Zero,[IntPtr]::Zero)
        [void][WinMsg]::SendMessage($app.MainWindowHandle,0x16,[IntPtr]::Zero,[IntPtr]::Zero)
        Start-Sleep -Milliseconds 250
        Assert-Behavior ($q22a -ne [IntPtr]::Zero -and !$app.HasExited -and @(Get-ChildItem -LiteralPath $p22a.Dir.FullName -Filter '*.draft').Count -eq 0) 'P2-2A cancelled WM_ENDSESSION writes no draft and keeps running'
        [void][WinMsg]::SendMessage($app.MainWindowHandle,0x16,[IntPtr]1,[IntPtr]::Zero)
        Assert-Behavior ($app.WaitForExit(8000)) 'P2-2A real WM_ENDSESSION exits cleanly'
        $drafts22a=@(Get-ChildItem -LiteralPath $p22a.Dir.FullName -Filter '*.draft')
        $d22aLines=if($drafts22a.Count -gt 0){Get-Content $drafts22a[0].FullName}else{@()}
        $a22aLines=Get-Content $p22a.Cfg
        Assert-Behavior ($drafts22a.Count -eq 1 -and ($d22aLines -contains 'ReduceBackground=False') -and ($d22aLines -contains 'BackgroundFps=45') -and ($a22aLines -contains 'ReduceBackground=True') -and ($a22aLines -contains 'BackgroundFps=30')) "P2-2A WM_ENDSESSION draft keeps ReduceBackground=False AND BackgroundFps=45: [$($d22aLines -join ';')]"
    }finally{Stop-SubApp $p22a}

    # P2-2 Case B: Queued BackgroundFps=45 + ReduceBackground=False -> unfocused invalid BackgroundFps=1001 -> WM_ENDSESSION preserves queued ReduceBackground=False and BackgroundFps=45.
    $p22b=$null
    try{
        $p22b=New-SubApp "TargetFps=165`r`nAutoAttach=False`r`nAutoClose=True`r`nBackgroundFps=30`r`nReduceBackground=True`r`nMinimizeToTrayOnClose=True`r`nMainLanguage=en`r`n"
        $app=$p22b.Proc;$window=$p22b.Win
        Invoke-Widget NavRate
        (Get-Item -LiteralPath $p22b.Cfg).IsReadOnly=$true
        try{
            Set-Background '45'
            Leave-Background
            Invoke-Widget Lower
        }finally{(Get-Item -LiteralPath $p22b.Cfg).IsReadOnly=$false}
        Set-Background '1001'
        [void][WinMsg]::SendMessage($app.MainWindowHandle,0x16,[IntPtr]1,[IntPtr]::Zero)
        Assert-Behavior ($app.WaitForExit(8000)) 'P2-2B real WM_ENDSESSION with invalid unfocused 1001 exits cleanly'
        $drafts22b=@(Get-ChildItem -LiteralPath $p22b.Dir.FullName -Filter '*.draft')
        $d22bLines=if($drafts22b.Count -gt 0){Get-Content $drafts22b[0].FullName}else{@()}
        Assert-Behavior ($drafts22b.Count -eq 1 -and ($d22bLines -contains 'ReduceBackground=False') -and ($d22bLines -contains 'BackgroundFps=45')) 'P2-2B invalid unfocused 1001 preserves queued ReduceBackground=False and BackgroundFps=45'
        $log22b=Join-Path (Split-Path -Parent $p22b.Dir.FullName) 'diagnostics.log'
        Assert-Behavior ((Test-Path -LiteralPath $log22b) -and ([IO.File]::ReadAllText($log22b) -match '\[WARN\] \[UI\] Action=Save')) 'P2-2B invalid unfocused 1001 records sanitized warning in diagnostics.log'
    }finally{Stop-SubApp $p22b}

    # P2-2 Case C: Queued BackgroundFps=45 + ReduceBackground=False -> unfocused valid BackgroundFps=60 -> WM_ENDSESSION writes ReduceBackground=False AND BackgroundFps=60.
    $p22c=$null
    try{
        $p22c=New-SubApp "TargetFps=165`r`nAutoAttach=False`r`nAutoClose=True`r`nBackgroundFps=30`r`nReduceBackground=True`r`nMinimizeToTrayOnClose=True`r`nMainLanguage=en`r`n"
        $app=$p22c.Proc;$window=$p22c.Win
        Invoke-Widget NavRate
        (Get-Item -LiteralPath $p22c.Cfg).IsReadOnly=$true
        try{
            Set-Background '45'
            Leave-Background
            Invoke-Widget Lower
        }finally{(Get-Item -LiteralPath $p22c.Cfg).IsReadOnly=$false}
        Set-Background '60'
        [void][WinMsg]::SendMessage($app.MainWindowHandle,0x16,[IntPtr]1,[IntPtr]::Zero)
        Assert-Behavior ($app.WaitForExit(8000)) 'P2-2C real WM_ENDSESSION with re-edited BackgroundFps=60 exits cleanly'
        $drafts22c=@(Get-ChildItem -LiteralPath $p22c.Dir.FullName -Filter '*.draft')
        $d22cLines=if($drafts22c.Count -gt 0){Get-Content $drafts22c[0].FullName}else{@()}
        Assert-Behavior ($drafts22c.Count -eq 1 -and ($d22cLines -contains 'ReduceBackground=False') -and ($d22cLines -contains 'BackgroundFps=60')) 'P2-2C explicit re-edit overrides queued BackgroundFps 45 -> 60 while keeping ReduceBackground=False'
    }finally{Stop-SubApp $p22c}

    # v3 P2-3A (Enter): read-only Enter 45 -> rollback 30 (queues 45) -> unlock -> clear & re-enter 30 + Enter -> clears patch, closes Notice/Draft, zero write, tray exit clean (no prompt), reopen still 30.
    $p23a=$null
    $p23aRe=$null
    try{
        $p23aIni="TargetFps=165`r`nAutoAttach=False`r`nAutoClose=False`r`nBackgroundFps=30`r`nReduceBackground=True`r`nMinimizeToTrayOnClose=True`r`nMainLanguage=en`r`n"
        $p23a=New-SubApp $p23aIni
        $app=$p23a.Proc;$window=$p23a.Win;$trace=$p23a.Trace
        $p23aBytes=[IO.File]::ReadAllBytes($p23a.Cfg)
        Invoke-Widget NavRate
        (Get-Item -LiteralPath $p23a.Cfg).IsReadOnly=$true
        try{
            Set-BgAndEnter '45'
            $rb=(Find-Widget BackgroundFps).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
            Assert-Behavior ($rb -eq '30' -and (Test-FileBytesEqual $p23a.Cfg $p23aBytes)) 'P2-3A read-only Enter 45 rolls back UI to 30 without writing (byte-exact)'
        }finally{(Get-Item -LiteralPath $p23a.Cfg).IsReadOnly=$false}
        $savesBefore=Get-SaveCount
        Set-BgAndEnter ''
        Set-BgAndEnter '30'
        Assert-Behavior (((Get-SaveCount) -eq $savesBefore) -and (Test-FileBytesEqual $p23a.Cfg $p23aBytes)) 'P2-3A explicit re-entry of 30 + Enter performs zero disk writes (byte-exact)'
        $noticeAfter=[bool](Find-Widget Details)
        Invoke-Widget NavLogs
        $diagExp = Find-Widget Diagnostics
        if ($diagExp) {
            $expPat = $null
            if ($diagExp.TryGetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$expPat)) { $expPat.Expand() }
            else { Invoke-Widget Diagnostics }
        }
        Start-Sleep -Milliseconds 300
        $draftAfter=[bool](Find-Widget Draft)
        Assert-Behavior ((!$noticeAfter) -and (!$draftAfter)) "P2-3A revoking last queued patch closes Notice/Details (vis=$noticeAfter) and hides Draft (vis=$draftAfter)"
        Invoke-Widget RetrySave
        Start-Sleep -Milliseconds 350
        Assert-Behavior (Test-FileBytesEqual $p23a.Cfg $p23aBytes) 'P2-3A RetrySave after revoking 45 does NOT apply stale 45 (byte-exact)'
        [void][WinMsg]::PostMessage($app.MainWindowHandle,0x8069,[IntPtr]::Zero,[IntPtr]::Zero)
        Assert-Behavior ($app.WaitForExit(8000) -and $app.ExitCode -eq 0 -and (Test-FileBytesEqual $p23a.Cfg $p23aBytes)) 'P2-3A tray exit succeeds cleanly without applying stale 45 (byte-exact)'
        $p23aRe=New-SubApp ([IO.File]::ReadAllText($p23a.Cfg))
        $app=$p23aRe.Proc;$window=$p23aRe.Win
        Invoke-Widget NavRate
        $reopenedVal=(Find-Widget BackgroundFps).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
        Assert-Behavior ($reopenedVal -eq '30') "P2-3A reopen still displays BackgroundFps=30 (got '$reopenedVal')"
    }finally{Stop-SubApp $p23aRe;Stop-SubApp $p23a}

    # v3 P2-3B (Blur): same flow committed by LostFocus instead of Enter.
    $p23b=$null
    try{
        $p23bIni="TargetFps=165`r`nAutoAttach=False`r`nAutoClose=False`r`nBackgroundFps=30`r`nReduceBackground=True`r`nMinimizeToTrayOnClose=True`r`nMainLanguage=en`r`n"
        $p23b=New-SubApp $p23bIni
        $app=$p23b.Proc;$window=$p23b.Win;$trace=$p23b.Trace
        $p23bBytes=[IO.File]::ReadAllBytes($p23b.Cfg)
        Invoke-Widget NavRate
        (Get-Item -LiteralPath $p23b.Cfg).IsReadOnly=$true
        try{Set-BgAndEnter '45'}finally{(Get-Item -LiteralPath $p23b.Cfg).IsReadOnly=$false}
        $savesBefore=Get-SaveCount
        (Find-Widget BackgroundFps).SetFocus()
        Start-Sleep -Milliseconds 150
        Leave-Background
        Assert-Behavior ([bool](Find-Widget Details)) 'P2-3B plain blur without editing keeps queued 45 warning active'
        Set-Background ''
        Set-Background '30'
        Leave-Background
        Assert-Behavior (((Get-SaveCount) -eq $savesBefore) -and (!(Find-Widget Details)) -and (Test-FileBytesEqual $p23b.Cfg $p23bBytes)) 'P2-3B explicit re-entry of 30 + blur revokes queued 45 with zero write and closes Notice/Details'
        [void][WinMsg]::PostMessage($app.MainWindowHandle,0x8069,[IntPtr]::Zero,[IntPtr]::Zero)
        Assert-Behavior ($app.WaitForExit(8000) -and $app.ExitCode -eq 0 -and (Test-FileBytesEqual $p23b.Cfg $p23bBytes)) 'P2-3B tray exit exits cleanly leaving active file byte-exact at 30'
    }finally{Stop-SubApp $p23b}

    # v3 P2-3C (Sibling + KeepDraft + Invalid + Exit-Retry): queued BackgroundFps=45 AND ReduceBackground=False -> invalid 1001 keeps both -> explicit 30 + Enter revokes ONLY 45 while preserving ReduceBackground=False -> KeepDraft & exit-retry persist ReduceBackground=False + BackgroundFps=30.
    $p23c=$null
    try{
        $p23cIni="TargetFps=165`r`nAutoAttach=False`r`nAutoClose=False`r`nBackgroundFps=30`r`nReduceBackground=True`r`nMinimizeToTrayOnClose=True`r`nMainLanguage=en`r`n"
        $p23c=New-SubApp $p23cIni
        $app=$p23c.Proc;$window=$p23c.Win;$trace=$p23c.Trace
        Invoke-Widget NavRate
        (Get-Item -LiteralPath $p23c.Cfg).IsReadOnly=$true
        try{
            Set-BgAndEnter '45'
            Invoke-Widget Lower
        }finally{(Get-Item -LiteralPath $p23c.Cfg).IsReadOnly=$false}
        Set-BgAndEnter '1001'
        Assert-Behavior ([bool](Find-Widget BackgroundError) -and [bool](Find-Widget Details)) 'P2-3C invalid 1001 shows error and retains queued patch warning'
        Set-BgAndEnter '30'
        Assert-Behavior ([bool](Find-Widget Details)) 'P2-3C revoking 45 keeps Notice/Details open for sibling queued ReduceBackground=False'
        Invoke-Widget NavLogs
        Invoke-Widget Details
        Start-Sleep -Milliseconds 300
        Invoke-Widget Draft
        Start-Sleep -Milliseconds 350
        $d23c=@(Get-ChildItem -LiteralPath $p23c.Dir.FullName -Filter '*.draft')
        $d23cLines=if($d23c.Count -gt 0){Get-Content $d23c[0].FullName}else{@()}
        Assert-Behavior ($d23c.Count -eq 1 -and ($d23cLines -contains 'ReduceBackground=False') -and ($d23cLines -contains 'BackgroundFps=30')) "P2-3C KeepDraft writes ReduceBackground=False and BackgroundFps=30 (not stale 45): [$($d23cLines -join ';')]"
        [void][WinMsg]::PostMessage($app.MainWindowHandle,0x8069,[IntPtr]::Zero,[IntPtr]::Zero)
        Assert-Behavior (Click-MsgBoxButton $app.Id '6') 'P2-3C tray exit Yes (Retry) clicked'
        Assert-Behavior ($app.WaitForExit(8000) -and $app.ExitCode -eq 0) 'P2-3C tray exit Yes completed cleanly'
        $cfg23cLines=Get-Content $p23c.Cfg
        Assert-Behavior (($cfg23cLines -contains 'ReduceBackground=False') -and ($cfg23cLines -contains 'BackgroundFps=30')) "P2-3C exit-retry persisted ReduceBackground=False and BackgroundFps=30 (not stale 45): [$($cfg23cLines -join ';')]"
    }finally{Stop-SubApp $p23c}

    # v3 P2-3D (External conflict independence): external conflict remains blocked/protected even after revoking queued BackgroundFps=45.
    $p23d=$null
    try{
        $p23dIni="TargetFps=165`r`nAutoAttach=False`r`nAutoClose=True`r`nBackgroundFps=30`r`nReduceBackground=True`r`nMinimizeToTrayOnClose=True`r`nMainLanguage=en`r`n"
        $p23d=New-SubApp $p23dIni
        $app=$p23d.Proc;$window=$p23d.Win;$trace=$p23d.Trace
        Invoke-Widget NavRate
        (Get-Item -LiteralPath $p23d.Cfg).IsReadOnly=$true
        try{Set-BgAndEnter '45'}finally{(Get-Item -LiteralPath $p23d.Cfg).IsReadOnly=$false}
        $ext23d=[IO.File]::ReadAllText($p23d.Cfg).Replace('TargetFps=165','TargetFps=300')
        $ext23dBytes=Write-BytesNoBom $p23d.Cfg $ext23d
        Invoke-Widget NavPerf
        Invoke-Widget AutoClose
        Invoke-Widget NavRate
        Set-BgAndEnter ''
        Set-BgAndEnter '30'
        Assert-Behavior ([bool](Find-Widget Details) -and (Test-FileBytesEqual $p23d.Cfg $ext23dBytes)) 'P2-3D revoking 45 keeps external conflict Notice/Details active and leaves external 300 byte-exact'
        Invoke-Widget NavLogs
        Invoke-Widget Details
        Start-Sleep -Milliseconds 300
        Assert-Behavior ([bool](Find-Widget Draft)) 'P2-3D Draft remains visible under external conflict after revoking 45'
        Invoke-Widget Draft
        Start-Sleep -Milliseconds 350
        $d23d=@(Get-ChildItem -LiteralPath $p23d.Dir.FullName -Filter '*.draft')
        $d23dLines=if($d23d.Count -gt 0){Get-Content $d23d[0].FullName}else{@()}
        Assert-Behavior ($d23d.Count -eq 1 -and ($d23dLines -contains 'AutoClose=False') -and ($d23dLines -contains 'BackgroundFps=30') -and (Test-FileBytesEqual $p23d.Cfg $ext23dBytes)) "P2-3D Draft keeps AutoClose=False and uses 30 (not stale 45) while active stays external 300 byte-exact: [$($d23dLines -join ';')]"
    }finally{Stop-SubApp $p23d}

    # v3 P2-3E (Dirty TargetFps independence): revoking the last pendingRetry option while TargetFps=9999 is invalid/dirty must NOT dismiss Notice/Draft.
    $p23e=$null
    try{
        $p23eIni="TargetFps=165`r`nAutoAttach=False`r`nAutoClose=False`r`nBackgroundFps=30`r`nReduceBackground=True`r`nMinimizeToTrayOnClose=True`r`nMainLanguage=en`r`n"
        $p23e=New-SubApp $p23eIni
        $app=$p23e.Proc;$window=$p23e.Win;$trace=$p23e.Trace
        $p23eBytes=[IO.File]::ReadAllBytes($p23e.Cfg)
        Invoke-Widget NavRate
        (Get-Item -LiteralPath $p23e.Cfg).IsReadOnly=$true
        try{Set-BgAndEnter '45'}finally{(Get-Item -LiteralPath $p23e.Cfg).IsReadOnly=$false}
        # Start the 450 ms TargetFps debounce (dirty=true), then enter invalid 9999 before it fires
        # so SaveNow() returns early with dirty=true and NO pendingRetry.Draft entry.
        Invoke-Widget Preset240
        $fps23e=Find-Widget ExactFps
        $fps23e.SetFocus()
        $fps23e.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('9999')
        Start-Sleep -Milliseconds 700
        Set-BgAndEnter ''
        Set-BgAndEnter '30'
        Assert-Behavior ([bool](Find-Widget Details) -and (Test-FileBytesEqual $p23e.Cfg $p23eBytes)) 'P2-3E revoking 45 while TargetFps=9999 is dirty keeps Notice/Details open and performs zero disk writes (byte-exact)'
        Invoke-Widget NavLogs
        Invoke-Widget Details
        Start-Sleep -Milliseconds 300
        Assert-Behavior ([bool](Find-Widget Draft)) 'P2-3E Draft remains visible while TargetFps=9999 is dirty'
        Invoke-Widget NavRate
        Invoke-Widget Preset120
        Start-Sleep -Milliseconds 700
        $cfg23eLines=Get-Content $p23e.Cfg
        Assert-Behavior ((!(Find-Widget Details)) -and ($cfg23eLines -contains 'TargetFps=120') -and ($cfg23eLines -contains 'BackgroundFps=30')) "P2-3E committing valid Preset120 clears dirty/Notice without writing stale 45: [$($cfg23eLines -join ';')]"
    }finally{Stop-SubApp $p23e}
}finally{
    $env:TEMP,$env:TMP=$oldTemp,$oldTmp
    if($app){
        try { if(!$app.HasExited){$app.Kill();$app.WaitForExit()} } catch {}
        try { $app.Dispose() } catch {}
    }
    if($work.Parent.FullName -ne (Get-Item -LiteralPath $oldTemp).FullName){throw 'Unexpected test root'}
    Remove-Item -LiteralPath $work.FullName -Recurse -Force
}
