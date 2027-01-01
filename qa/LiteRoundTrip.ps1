# Windows PowerShell 5.1 (Accessibility.dll), STA. Requires a real existing path. No game is launched.
param([Parameter(Mandatory)][string]$Lite,[Parameter(Mandatory)][string]$GameFile,[Parameter(Mandatory)][string]$Scratch)
$ErrorActionPreference='Stop'
if(Get-Process -Name 'PetitPlanetFpsUnlocker*' -ErrorAction Ignore){throw 'Another instance is running'}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type -AssemblyName Accessibility
Add-Type -ReferencedAssemblies ([Accessibility.IAccessible].Assembly.Location) -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using Accessibility;
public static class ControlAccess {
    [DllImport("oleacc.dll")]
    static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint obj, ref Guid riid, [MarshalAs(UnmanagedType.Interface)]out IAccessible control);
    public static IAccessible Client(int hwnd) {
        var iid=typeof(IAccessible).GUID;
        IAccessible control;
        Marshal.ThrowExceptionForHR(AccessibleObjectFromWindow(new IntPtr(hwnd),0xfffffffc,ref iid,out control));
        return control;
    }
    public static void Edit(int hwnd, string value){
        var c=Client(hwnd);
        c.accSelect(1,0);
        c.set_accValue(0,value);
    }
    public static void Click(int hwnd) {
        var c=Client(hwnd);
        c.accSelect(1,0);
        c.accDoDefaultAction(0);
    }
}
"@
function Find-Control([string]$id) {
    $condition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,$id)
    $el=$win.FindFirst('Descendants',$condition)
    if(!$el){throw "Missing control $id"}
    return $el
}
$orig=$env:LOCALAPPDATA
if(Test-Path -LiteralPath $Scratch){throw 'Expected new scratch folder'}
$app=New-Item -Type Directory "$Scratch/app"
$cfg=New-Item -Type Directory "$Scratch/data/PetitPlanetFpsUnlocker"
Copy-Item -LiteralPath $Lite -Destination $app
$exe=(Get-ChildItem $app -File).FullName
$keep=@("GamePath=$((Get-Item $GameFile).FullName)",'UnlockMultiInstance=True','InstanceFps1=240','InstanceFps2=120','InstanceFps3=20','InstanceFps10=144','FutureKey=Persist','MultiInstanceCount=10')
[IO.File]::WriteAllLines("$cfg/config.ini",($keep+@('TargetFps=240','AutoAttach=False','AutoClose=False','MinimizeToTrayOnClose=False')))
try{
    $env:LOCALAPPDATA=$cfg.Parent.FullName
    foreach($fps in 360,480){
        $pi=[Diagnostics.ProcessStartInfo]::new($exe)
        $pi.UseShellExecute=$false
        $pi.WorkingDirectory=$app.FullName
        $p=[Diagnostics.Process]::Start($pi)
        try{
            Start-Sleep -Milliseconds 1500
            $p.Refresh()
            $win=[Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
            $ed=Find-Control 3010
            if($ed.Current.Name -ne $GameFile){throw 'Path did not persist'}
            if($fps -eq 360){
                $wrong="$($app.FullName)\absent\PetitPlanet.exe"
                [ControlAccess]::Edit($ed.Current.NativeWindowHandle,$wrong)
                Start-Sleep -Milliseconds 300
                if((Find-Control 3010).Current.Name -ne $wrong){throw 'Path edit failed'}
            }
            [ControlAccess]::Click((Find-Control (4000+$fps)).Current.NativeWindowHandle)
            Start-Sleep -Milliseconds 800
            if(!$p.CloseMainWindow() -or !$p.WaitForExit(6000) -or $p.ExitCode -ne 0){throw 'Exit failed'}
            $lines=[IO.File]::ReadAllLines("$cfg/config.ini")
            foreach($line in ($keep+@("TargetFps=$fps"))){
                if($line -cnotin $lines){throw "Mismatch $($line.Split('=')[0])"}
            }
            "PASS standalone Lite global=$fps retained path, 4 independent targets, count, mode and unknown key, exit=0"
        }finally{
            if(!$p.HasExited){[void]$p.CloseMainWindow()}
            $p.Dispose()
        }
    }
    if(@(Get-ChildItem $app -Force).Count -ne 1){throw 'Unexpected sidecar'}
    'PASS no sidecar'
}finally{$env:LOCALAPPDATA=$orig}
