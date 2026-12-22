param(
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$ProbeExe,
    [Parameter(Mandatory)][string]$CsvOut,
    [ValidateRange(1,10000)][int]$Waves = 600,
    [ValidateRange(0,60)][int]$SettleSec=60
)
& "$PSScriptRoot/HandleWaves.ps1" -Exe $Exe -ProbeExe $ProbeExe -CsvOut $CsvOut -LogsOnly -Waves $Waves -SettleSec $SettleSec
