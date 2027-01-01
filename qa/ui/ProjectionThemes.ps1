param([Parameter(Mandatory)][string]$Trimmed,[Parameter(Mandatory)][string]$Control,[Parameter(Mandatory)][string]$Scratch)
$ErrorActionPreference='Stop'
Add-Type -TypeDefinition 'using System;using System.Runtime.InteropServices;public static class ThemeDpi { [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd); }'
$base=(New-Item -ItemType Directory -Path $Scratch).FullName
foreach($variant in 'trimmed','control'){
    $file=if($variant -eq 'trimmed'){$Trimmed}else{$Control}
    foreach($theme in 'light','dark'){
        $temp=Join-Path $base "$variant-$theme"
        $dir=New-Item -ItemType Directory -Path "$temp/PP-UI-103/shared"
        [IO.File]::WriteAllLines("$dir/config.ini",@('TargetFps=165','AutoAttach=False','MinimizeToTrayOnClose=False','MainLanguage=en'))
        $info=[Diagnostics.ProcessStartInfo]::new((Get-Item $file).FullName,'--offline-ui-test')
        $info.UseShellExecute=$false
        $info.Environment['TEMP']=$info.Environment['TMP']=$info.Environment['LOCALAPPDATA']=$temp
        $info.Environment['PP_UI_THEME']=$theme
        $p=[Diagnostics.Process]::Start($info)
        try{
            for($i=0;$i -lt 100 -and !$p.HasExited;$i++){
                Start-Sleep -Milliseconds 150
                $p.Refresh()
                if($p.MainWindowHandle -and (Test-Path "$temp/PP-UI-103/ui.trace") -and
                      (Select-String -Quiet "theme-$theme" "$temp/PP-UI-103/ui.trace")){break}
            }
            if($p.HasExited -or $i -ge 100){throw "No theme event for $variant $theme"}
            $dpi=[ThemeDpi]::GetDpiForWindow($p.MainWindowHandle)
            Start-Sleep -Milliseconds 600
            if(!$p.CloseMainWindow() -or !$p.WaitForExit(8000) -or $p.ExitCode){throw 'Exit failed'}
            "PASS $variant $theme dpi=$dpi exit=0"
        }finally{
            if(!$p.HasExited){$p.Kill();[void]$p.WaitForExit(3000)}
            $p.Dispose()
        }
    }
}
