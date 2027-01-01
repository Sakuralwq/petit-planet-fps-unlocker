param([Parameter(Mandatory)][string]$BaseLite,[Parameter(Mandatory)][string]$NewLite,[Parameter(Mandatory)][string]$Scratch,[Parameter(Mandatory)][string]$Out,[int]$Rounds=10,[int]$PollMs=5)
$ErrorActionPreference='Stop'
if(Test-Path $Out){throw 'Use a new CSV'}
$dest=(New-Item -ItemType Directory $Scratch).FullName
$root0=$env:LOCALAPPDATA
foreach($round in 1..$Rounds){
  $ordered=if($round%2){@('1.1.1','1.1.0')}else{@('1.1.0','1.1.1')}
  foreach($build in $ordered){
    if(Get-Process PetitPlanet* -ErrorAction Ignore){throw 'Active'}
    $exe=if($build -eq '1.1.0'){$BaseLite}else{$NewLite}
    $env:LOCALAPPDATA="$dest/$round-$build"
    $cfg=New-Item -ItemType Directory "$env:LOCALAPPDATA/PetitPlanetFpsUnlocker"
    [IO.File]::WriteAllLines("$cfg/config.ini",@('TargetFps=120','AutoAttach=False','AutoClose=False','MainLanguage=zh-CN','MinimizeToTrayOnClose=False','UnlockMultiInstance=False'))
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $pi=[Diagnostics.ProcessStartInfo]::new($exe)
    $pi.UseShellExecute=$false
    $proc=[Diagnostics.Process]::Start($pi)
    try{
      do{
        $proc.Refresh()
        if($proc.HasExited -or $timer.ElapsedMilliseconds -gt 14000){throw 'startup failed'}
        $h=$proc.MainWindowHandle
        if($h -eq 0){[Threading.Thread]::Sleep($PollMs)}
      }while($h -eq 0)
      $ms=$timer.ElapsedMilliseconds
      Start-Sleep -Milliseconds 700
      if(!$proc.CloseMainWindow() -or !$proc.WaitForExit(8500)){throw 'close failed'}
      [pscustomobject]@{round=$round;build=$build;startMs=$ms;exitCode=$proc.ExitCode}|Export-Csv $Out -NoTypeInformation -Append
    }finally{
      if(!$proc.HasExited){$proc.Kill();[void]$proc.WaitForExit(3000)}
      $proc.Dispose()
      $env:LOCALAPPDATA=$root0
    }
  }
}
