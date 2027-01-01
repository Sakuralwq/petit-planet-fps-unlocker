param([Parameter(Mandatory)][string]$BaseDir,[Parameter(Mandatory)][string]$NewDir,[Parameter(Mandatory)][string]$BaseLite,[Parameter(Mandatory)][string]$NewLite,[Parameter(Mandatory)][string]$Out,[int]$Rounds=3,[int]$SampleMs=3000)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class PPBench {
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
[DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h,uint m,IntPtr w,IntPtr l);
}
"@
$oldLocal=$env:LOCALAPPDATA
function Get-UIItem([string]$Name) {
  $cond=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,$Name)
  $el=$win.FindFirst('Descendants',$cond)
  if(!$el){throw "Not found: $Name"}
  return $el
}
function Select-NavItem([string]$id){
    $el=Get-UIItem $id
    $el.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 150
}
function Measure-Interval([string]$key) {
  $proc.Refresh()
  $cpu=$proc.TotalProcessorTime.TotalMilliseconds
  $watch=[Diagnostics.Stopwatch]::StartNew()
  Start-Sleep -Milliseconds $SampleMs
  $proc.Refresh()
  $row[$key+'Ms']=$watch.ElapsedMilliseconds
  $row[$key+'CpuMs']=[Math]::Round($proc.TotalProcessorTime.TotalMilliseconds-$cpu,3)
  $row[$key+'WS']=$proc.WorkingSet64
  $row[$key+'Private']=$proc.PrivateMemorySize64
  $row[$key+'Threads']=$proc.Threads.Count
  $row[$key+'Handles']=$proc.HandleCount
}
function Invoke-IdleBench($label,$round,$exe,[bool]$lite) {
    if(Get-Process -Name 'PetitPlanetFpsUnlocker*' -ErrorAction Ignore){throw 'Another instance is running'}
    $row=[ordered]@{edition=if($lite){'Lite'}else{'Standard'};build=$label;round=$round}
    $root=Join-Path ([IO.Path]::GetTempPath()) ('PPBench-'+[Guid]::NewGuid().ToString('N'))
    $cfg=New-Item -ItemType Directory -Path "$root/PetitPlanetFpsUnlocker"
    [IO.File]::WriteAllLines("$cfg/config.ini",@('TargetFps=120','AutoAttach=False','AutoClose=False','MainLanguage=zh-CN','MinimizeToTrayOnClose=True','UnlockMultiInstance=False'))
    $env:LOCALAPPDATA=$root
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $pi=[Diagnostics.ProcessStartInfo]::new((Get-Item $exe).FullName)
    $pi.UseShellExecute=$false
    $proc=[Diagnostics.Process]::Start($pi)
    try {
        do{
           $proc.Refresh()
           if($proc.HasExited -or $timer.ElapsedMilliseconds -gt 14000){throw "startup failed $label"}
           $h=$proc.MainWindowHandle
           if($h -eq 0){[Threading.Thread]::Sleep(5)}
        }while($h -eq 0)
        $row.StartMs=$timer.ElapsedMilliseconds
        Start-Sleep -Milliseconds 950
        Measure-Interval 'Front'
        if(!$lite){
          $win=[Windows.Automation.AutomationElement]::FromHandle($h)
          foreach($n in 'NavGame','NavRate','NavHome','NavGame','NavRate','NavHome'){Select-NavItem $n}
          Measure-Interval 'AfterNav'
        }
        else { foreach($suffix in 'Ms','CpuMs','WS','Private','Threads','Handles'){$row['AfterNav'+$suffix]=$null} }
        [void][PPBench]::PostMessageW($h,0x112,0xf060,0)
        Start-Sleep -Milliseconds 600
        if($proc.HasExited -or [PPBench]::IsWindowVisible($h)){throw 'Not in tray'}
        Measure-Interval 'Tray'
        $event=[Threading.EventWaitHandle]::OpenExisting('PetitPlanetFpsUnlocker_SingleInstance_Mutex_Activate')
        $timer.Restart()
        [void]$event.Set()
        while(![PPBench]::IsWindowVisible($h) -and $timer.ElapsedMilliseconds -lt 5000){[Threading.Thread]::Sleep(1)}
        $row.RestoreMs=$timer.ElapsedMilliseconds
        $event.Dispose()
        if(![PPBench]::IsWindowVisible($h)){throw 'Restore failed'}
        Start-Sleep -Milliseconds 600
        if(!$lite){
           Select-NavItem 'NavPrefs'
           $tray=Get-UIItem 'ToTray'
           $toggle=$tray.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
           if($toggle.Current.ToggleState.ToString() -eq 'On'){$toggle.Toggle()}
           Start-Sleep -Milliseconds 600
        }
        $timer.Restart()
        if(!$proc.CloseMainWindow() -or !$proc.WaitForExit(8500)){throw 'Close failed'}
        $row.CloseMs=$timer.ElapsedMilliseconds
        $row.ExitCode=$proc.ExitCode
        $row.Residual=@(Get-Process -Name 'PetitPlanetFpsUnlocker*' -ErrorAction Ignore).Count
        [PSCustomObject]$row | Export-Csv -LiteralPath $Out -NoTypeInformation -Encoding utf8 -Append
        "$round $label Lite=$lite result=$($proc.ExitCode)"
    } finally {
       if(!$proc.HasExited){$proc.Kill();[void]$proc.WaitForExit(3000)}
       $proc.Dispose()
       $env:LOCALAPPDATA=$oldLocal
       $tmpRoot=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
       if((Split-Path $root -Parent) -eq $tmpRoot -and (Split-Path $root -Leaf) -match '^PPBench-[0-9a-f]{32}$'){Remove-Item -LiteralPath $root -Recurse -Force}
    }
}
foreach($r in 1..$Rounds){
    foreach($liteRun in @($false,$true)){
        $order=if($r%2){@('1.1.0','1.1.1')}else{@('1.1.1','1.1.0')}
        foreach($buildLabel in $order){
            $path=if($buildLabel -eq '1.1.0'){if($liteRun){$BaseLite}else{"$BaseDir/PetitPlanetFpsUnlocker.exe"}}else{if($liteRun){$NewLite}else{"$NewDir/PetitPlanetFpsUnlocker.exe"}}
            Invoke-IdleBench $buildLabel $r $path $liteRun
        }
    }
}
