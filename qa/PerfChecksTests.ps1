param([Parameter(Mandatory)][string]$ZipExe,[Parameter(Mandatory)][string]$LiteExe,
      [Parameter(Mandatory)][string]$FixtureDir)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/PerfChecks.ps1"
function Expect-Rejection($label,$pattern,[scriptblock]$run) {
    try { & $run } catch {
        if ($_.Exception.Message -notmatch $pattern) { throw }
        Write-Host "PASS rejected $label"
        return
    }
    throw "Accepted invalid input $label"
}

$csv = Join-Path (New-Item -ItemType Directory -Path $FixtureDir).FullName 'synthetic.csv'
$source = Get-OfflineSource $ZipExe $LiteExe
Write-Host "PASS source $($source.Commit) ZIP=$($source['v3-ZIP']) Lite=$($source['v3-Lite'])"
@('Variant,Run','v3-ZIP,1','v3-Lite,1') | Set-Content $csv
Set-OfflineSource $csv $source
foreach ($row in Import-Csv $csv) {
    if (!$row.ArtifactSHA256 -or $row.ArtifactSHA256 -ne $source[$row.Variant] -or
        $row.SourceCommit -ne $source.Commit -or $row.CollectionMode -ne 'offline' -or
        $row.Collector -ne 'PerfProbeR2') { throw 'Bad source binding' }
}
Write-Host 'PASS offline row binding'
Expect-Rejection 'wrong payload' 'Unknown ZIP executable' { Get-OfflineSource $LiteExe $LiteExe }
$fake = [pscustomobject]@{ ExitCode=0; Finished=$true }
$fake | Add-Member ScriptMethod WaitForExit { param($ms) $this.Finished }
$header='Sec,GcHeapMB,Gen0Cum,Gen1Cum,Gen2Cum,AllocBytesCum'
@($header,'2,1,0,0,0,10','4,1,0,0,0,20') | Set-Content $csv
Confirm-GcCapture $fake $csv 4 2
$fake.Finished=$false
Expect-Rejection 'GC timeout' 'GC timeout' { Confirm-GcCapture $fake $csv 4 2 }
$fake.Finished=$true
$fake.ExitCode=7
Expect-Rejection 'GC crash' 'exit code 7' { Confirm-GcCapture $fake $csv 4 2 }
$fake.ExitCode=0
Expect-Rejection 'GC short' 'short coverage' { Confirm-GcCapture $fake $csv 5 2 }
Add-Content $csv '8,1,0,0,0,40'
Expect-Rejection 'GC gap' 'GC gap' { Confirm-GcCapture $fake $csv 8 2 }
@($header,'2,NaN,0,0,0,10') | Set-Content $csv
Expect-Rejection 'GC malformed' 'Invalid GC' { Confirm-GcCapture $fake $csv 2 2 }
$window = [pscustomobject]@{}
$window | Add-Member ScriptMethod FindFirst { param($scope,$condition) $this.Control }
Expect-Rejection missing 'Missing or disabled' { Invoke-El $window NavHome sel }
$control = [pscustomobject]@{Current=@{IsEnabled=$true}}
$control | Add-Member ScriptMethod TryGetCurrentPattern { param($id,$pat) $false }
$window | Add-Member NoteProperty Control $control
foreach ($mode in 'sel','ec') {
    Expect-Rejection $mode 'Unsupported' { Invoke-El $window NavHome $mode }
}
Expect-Rejection unchanged 'unchanged' { Confirm-Step unchanged { $false } 50 }
Expect-Rejection delayed 'Timeout' { Confirm-Step delayed { $true } 50 { Start-Sleep -Milliseconds 100 } }
if ($script:actionCounts.Count) { throw 'False UIA success' }
Write-Host 'PASS zero false action counts'
