# Run against the final binaries, with no game or unlocker already running.
param([Parameter(Mandatory)][string]$Standard,[Parameter(Mandatory)][string]$Lite,
      [Parameter(Mandatory)][string]$Scratch)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class FixtureButton {
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
}
"@
if(Get-Process -Name 'PetitPlanet','PetitPlanetFpsUnlocker*' -ErrorAction Ignore){throw 'Close test targets first'}
$parent=(New-Item -ItemType Directory -Path $Scratch).FullName
$prior=$env:LOCALAPPDATA
function Find-DialogButton($window,$id){
    $cond=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, [string]$id)
    $window.FindFirst('Children',$cond)
}
foreach($binary in @($Standard,$Lite)){
    $exe=Get-Item -LiteralPath $binary
    foreach($mode in 'cancel','backup','default','extension','combined','single'){
        $env:LOCALAPPDATA=Join-Path $parent ($exe.BaseName+'-'+$mode)
        $dir=(New-Item -ItemType Directory "$env:LOCALAPPDATA/PetitPlanetFpsUnlocker").FullName
        $path=Join-Path $dir 'config.ini'
        [IO.File]::WriteAllBytes($path,[byte[]](255,254,127))
        $valid=$mode -in 'extension','combined','single'
        if($valid){
            $fields=@('InstanceFps2=144')
            if($mode -ne 'single'){$fields=@('UnlockMultiInstance=True','MultiInstanceCount=2')+$fields}
            if($mode -eq 'combined'){$fields+='TargetFps=120'}
            [IO.File]::WriteAllLines($path,$fields)
        }
        $hash=(Get-FileHash $path).Hash
        if($mode -ne 'cancel'){
            [IO.File]::WriteAllLines("$path.good.bak",@('TargetFps=371','AutoAttach=False','MinimizeToTrayOnClose=False','Future=中文'))
        }
        $plan=switch($mode){cancel {@(7)} backup {@(6)} default {@(7,6)}}
        if($valid){$plan=@()}
        $steps=0
        $started=$false
        $p=$null
        try {
            $info=[Diagnostics.ProcessStartInfo]::new($exe.FullName)
            $info.UseShellExecute=$false
            $p=[Diagnostics.Process]::Start($info)
            $timer=[Diagnostics.Stopwatch]::StartNew()
            while(!$p.HasExited -and $timer.Elapsed.TotalSeconds -lt 20){
                Start-Sleep -Milliseconds 180
                $p.Refresh()
                if($p.MainWindowHandle -eq 0){continue}
                $win=[Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
                if($win.Current.ProcessId -ne $p.Id){throw 'Window identity mismatch'}
                if($win.Current.ClassName -ne '#32770'){
                    if($steps -eq @($plan).Count -and $mode -ne 'cancel'){
                        Start-Sleep -Milliseconds 900
                        $started=!$p.HasExited
                        break
                    }
                    continue
                }
                $msg=($win.FindAll('Children',[Windows.Automation.Condition]::TrueCondition) | ForEach-Object {$_.Current.Name}) -join ' '
                "$mode prompt $msg"
                if($steps -lt @($plan).Count){
                    if($msg -notmatch '原件|备份|backup|original'){throw 'Unexpected question'}
                    $btn=Find-DialogButton $win @($plan)[$steps]
                    $steps++
                }else{
                    if($msg -notmatch '\.damaged'){throw 'Unexpected confirmation'}
                    $btn=Find-DialogButton $win 1
                }
                if(!$btn -or $btn.Current.ProcessId -ne $p.Id -or $btn.Current.ClassName -ne 'Button' -or
                    ![FixtureButton]::PostMessageW($btn.Current.NativeWindowHandle,0xf5,0,0)){throw 'Fixture button unavailable'}
                Start-Sleep -Milliseconds 300
            }
            if($steps -ne @($plan).Count){throw 'Missing prompts'}
            $copies=@(Get-ChildItem "$dir/*.damaged")
            if($valid){
                if(!$started -or $copies.Count -or !([IO.File]::ReadAllLines($path) -contains 'InstanceFps2=144')){throw 'Extension settings rejected'}
            }elseif($mode -eq 'cancel'){
                if(!$p.HasExited -or $p.ExitCode -ne 0 -or (Get-FileHash $path).Hash -ne $hash -or $copies.Count){throw 'Unsafe cancel'}
            }else{
                if(!$started -or $copies.Count -ne 1 -or (Get-FileHash $copies[0].FullName).Hash -ne $hash){throw 'Recovery or preservation failed'}
                $lines=[IO.File]::ReadAllLines($path)
                if(!$lines.Where({$_ -match '^TargetFps=\d+$'}) -or (($mode -eq 'backup') -ne ($lines -ccontains 'TargetFps=371'))){throw 'Bad active settings'}
                if($mode -eq 'backup' -and !($lines -ccontains 'Future=中文')){throw 'Unknown key lost'}
            }
            "PASS $($exe.BaseName) $mode prompts=$steps"
        }finally{
            $env:LOCALAPPDATA=$prior
            if($p){
                if(!$p.HasExited){
                    [void]$p.CloseMainWindow()
                    if(!$p.WaitForExit(2200)){
                        'Fixture still active (e.g. tray), ending test process after assertions'
                        $p.Kill()
                        [void]$p.WaitForExit(5000)
                    }
                }
                $p.Dispose()
            }
        }
    }
}
