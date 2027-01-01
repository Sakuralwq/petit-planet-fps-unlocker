# Real window screenshots and preset round trip. Use a test fixture only.
param(
    [Parameter(Mandatory)][string]$Exe, [string]$Capture, [string]$Evidence, [switch]$Short, [string]$LiteFixture, [switch]$DraftProbe
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

$exeFull = [IO.Path]::GetFullPath($Exe)
if (-not (Test-Path -LiteralPath $exeFull -PathType Leaf)) { throw "Missing executable: $exeFull" }

$isoRoot = New-Item -ItemType Directory -Path (Join-Path $Evidence ('pp-multi-ui-' + [Guid]::NewGuid().ToString('N')))
$cfgDir = New-Item -ItemType Directory -Path (Join-Path $isoRoot.FullName 'PetitPlanetFpsUnlocker')
$cfgPath = Join-Path $cfgDir.FullName 'config.ini'
[IO.File]::WriteAllText($cfgPath, "TargetFps=240`r`nAutoAttach=False`r`nAutoClose=False`r`nMinimizeToTrayOnClose=False`r`nMainLanguage=zh-CN`r`nUnlockMultiInstance=False`r`nMultiInstanceCount=2`r`n", [Text.UTF8Encoding]::new($false))

if($DraftProbe){
    if($LiteFixture -or $Short){throw 'Choose one fixture'}
    $absent=Join-Path $isoRoot.FullName 'absent\PetitPlanet.exe'
    [IO.File]::WriteAllLines($cfgPath,@('TargetFps=240','AutoAttach=False','AutoClose=False','MinimizeToTrayOnClose=False','MainLanguage=zh-CN','UnlockMultiInstance=True','MultiInstanceCount=2','InstanceFps2=120',"GamePath=$absent"))
}
if($LiteFixture){
    Copy-Item -LiteralPath $LiteFixture -Destination $cfgPath -Force
    [IO.File]::WriteAllText("$cfgDir/winui.bounds","1,180,140,650,500")
}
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


    function Shot($key) {
        Start-Sleep -Milliseconds 650
        $id=$proc.MainWindowHandle.ToInt64()
        $winId=(& $Capture record --list --json | ConvertFrom-Json).sources | Where-Object { $_.id -eq "$id" -and $_.kind -eq 'window' }
        if(!$winId){throw 'Main window missing'}
        & $Capture screenshot --window $winId.id -o "$Evidence/$key.png" --json
    }
    function Edit-Row($n,$v) {
        $box=Wait-Id "MultiTarget$n"
        $box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue("$v")
        Start-Sleep -Milliseconds 180
        Invoke-Id "MultiApply$n"
        Assert-Cond ([IO.File]::ReadAllLines($cfgPath) -ccontains "InstanceFps$n=$v") "Saved target $n=$v"
    }
    if($DraftProbe){
        # Always exercise path rejection, never start a game. Use the same row and footer as the user.
        Invoke-Id NavGame
        $pathPattern=(Wait-Id GamePath).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        $pathPattern.SetValue($absent)
        Assert-Cond ($pathPattern.Current.Value -eq $absent -and !(Test-Path $absent)) 'Missing fixture path'
        (Wait-Id GoToRate).SetFocus()
        Invoke-Id GoToRate
        function Set-Draft($v){
            $field=Wait-Id MultiTarget2
            $field.SetFocus()
            $field.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue("$v")
            Start-Sleep -Milliseconds 220
        }
        function Test-Preset($v){
            $entries=@([IO.File]::ReadAllLines($cfgPath) | Where-Object {$_ -match '^InstanceFps2='})
            Assert-Cond ($entries.Count -eq 1 -and $entries[0] -ceq "InstanceFps2=$v") "Row 2 file value equals $v"
        }
        $first=Wait-Id MultiTarget1
        for($i=0;$i -lt 20 -and !$first.Current.HasKeyboardFocus;$i++){Start-Sleep -Milliseconds 75}
        $focused=[Windows.Automation.AutomationElement]::FocusedElement
        if($focused.Current.ProcessId -eq $proc.Id){"Focus=$($focused.Current.AutomationId)"}
        Assert-Cond ($first.Current.HasKeyboardFocus -and $focused.Current.ProcessId -eq $proc.Id) 'Jump focuses first input'
        # Post only to the focused input HWND of this fixture. Never send global input.
        Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class FixtureEnter {
    [StructLayout(LayoutKind.Sequential)]
    struct Gui { public int size,flags; public IntPtr active,focus,capture,menu,move,caret; public int l,t,r,b; }
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref Gui info);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h,uint msg,IntPtr w,IntPtr l);
    public static bool Send(IntPtr main, int id) {
        var info=new Gui { size=Marshal.SizeOf<Gui>() };
        uint thread=GetWindowThreadProcessId(main,out int owner);
        if(thread==0 || owner!=id || !GetGUIThreadInfo(thread,ref info) || info.focus==IntPtr.Zero ||
           GetWindowThreadProcessId(info.focus,out owner)!=thread || owner!=id) return false;
        return PostMessageW(info.focus,256,13,0x1c0001) &&
               PostMessageW(info.focus,257,13,unchecked((int)0xc01c0001));
    }
}
"@
        for($n=0;$n -lt 2;$n++){
            Assert-Cond ($first.Current.HasKeyboardFocus -and [FixtureEnter]::Send($proc.MainWindowHandle,$proc.Id)) 'Enter posted to fixture input only'
            Start-Sleep -Milliseconds 280
            Test-Preset 120
        }
        Set-Draft 144
        Test-Preset 120
        Invoke-Id Launch
        Test-Preset 144
        Set-Draft 0
        Invoke-Id MultiApply2
        Test-Preset 144
        Assert-Cond ((Wait-Id MultiTarget2).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -eq '144') 'Rejected zero restores 144'
        Assert-Cond ((Wait-Id MultiInputHint2).Current.Name -match '1000' -and (Wait-Id MultiRowStatus2).Current.Name -notmatch '1000') 'Hint and session status separate'
        Set-Draft 120
        Invoke-Id MultiApply2
        Test-Preset 120
        Set-Draft 144
        Invoke-Id NavHome
        Invoke-Id Launch
        Test-Preset 144
        Invoke-Id NavRate
        Invoke-Id MultiFollow2
        Assert-Cond (![IO.File]::ReadAllLines($cfgPath).Where({$_ -match '^InstanceFps2='})) 'Follow removes override'
        Invoke-Id MultiFollow2
        Test-Preset 240
    }elseif($LiteFixture){
        function Check-Row($n,$v){
            $val=(Wait-Id "MultiTarget$n").GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
            Assert-Cond ($val -eq "$v") "Instance $n expected $v, got $val"
        }
        Invoke-Id NavGame
        Invoke-Id GoToRate
        Check-Row 1 240
        Check-Row 2 120
        Check-Row 3 20
        Check-Row 4 480
        Check-Row 10 144
        Invoke-Id MultiFollow1
        Invoke-Id Preset360
        Start-Sleep -Milliseconds 800
        Check-Row 1 360
        Check-Row 2 120
        Check-Row 3 20
        Check-Row 4 360
        Check-Row 10 144
        (Wait-Id MultiTarget10).SetFocus()
        Shot small
        Invoke-Id NavGame
        Select-ComboIndex MultiCount 0
        Invoke-Id GoToRate
        Check-Row 1 360
        Shot single
    } elseif(!$Short) {
        Invoke-Id NavGame
        Shot game-off
        Invoke-Id MultiUnlock
        Shot game-on
        Invoke-Id GoToRate
        Shot jump
        Edit-Row 1 240
        Edit-Row 2 120
        Invoke-Id NavGame
        Select-ComboIndex MultiCount 9
        Invoke-Id GoToRate
        Edit-Row 3 20
        Shot preset
        $el=Wait-Id MultiTarget10
        $el.SetFocus()
        Start-Sleep -Milliseconds 500
        Edit-Row 10 144
        Shot ten
        Invoke-Id NavGame
        Select-ComboIndex MultiCount 1
        Select-ComboIndex MultiCount 9
        Invoke-Id GoToRate
        Assert-Cond ((Wait-Id MultiTarget10).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -eq '144') 'Retained tenth preset'
        Invoke-Id ResetInstances
        Assert-Cond (![IO.File]::ReadAllText($cfgPath).Contains('InstanceFps')) 'All ten overrides cleared'
    }
    Start-Sleep -Milliseconds 350
    $proc.Refresh()
    "close hwnd=$($proc.MainWindowHandle) closed=$($proc.CloseMainWindow())"
    if(!$proc.WaitForExit(4500)){
        Get-Content $cfgPath | Select-String 'Tray|Instance'
        (& $Capture record --list --json | ConvertFrom-Json).sources | Where-Object { $_.name -match 'PetitPlanet|星布|设置|配置' } | Format-Table id,name
        throw 'Exit timed out'
    }
    Assert-Cond ($proc.ExitCode -eq 0) 'Normal exit'
}finally{
    if($proc -and !$proc.HasExited){$proc.Kill(); [void]$proc.WaitForExit(5000)}
    $env:LOCALAPPDATA=$oldLocal

}
