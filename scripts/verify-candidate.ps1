# Recursive candidate manifest writer and strict verifier. Never invokes publish flows.
# Works in both Windows PowerShell 5.1 and PowerShell 7+.
param(
    [Parameter(Mandatory)][string]$CandidateDir,
    [switch]$WriteManifest,
    [switch]$Verify,
    [ValidateSet('Full', 'Portable')][string]$Mode = 'Full',
    [string]$ExpectedCommit,
    [string]$Version,
    [int]$Round = 3, # Historical candidate only. Final uses release-draft.ps1.
    [string]$ReviewZipName,
    [string]$ManifestName = 'SHA256SUMS.txt',
    [switch]$NoInstalledSetup,
    [switch]$RequireCompleteAcceptance
)
$ErrorActionPreference = 'Stop'
if ($Mode -eq 'Full' -and !$ExpectedCommit) { throw 'Full performance validation requires ExpectedCommit.' }
if ($NoInstalledSetup -and ($RequireCompleteAcceptance -or $Mode -ne 'Full' -or !$ExpectedCommit)) {
    throw 'NoInstalledSetup requires offline Full mode and ExpectedCommit.'
}
if ($WriteManifest -eq $Verify) { throw 'Specify exactly one of -WriteManifest or -Verify.' }
$root = if ([IO.Path]::IsPathRooted($CandidateDir)) { [IO.Path]::GetFullPath($CandidateDir) } else { [IO.Path]::GetFullPath((Join-Path $PWD.ProviderPath $CandidateDir)) }
if (-not (Test-Path -LiteralPath $root -PathType Container)) { throw "Candidate directory missing: $root" }
$manifestPath = Join-Path $root $ManifestName

if (-not $Version -or $Round -le 0) {
    . "$PSScriptRoot/version.ps1"
    if (-not $Version) { $Version = $version }
    if ($Round -le 0) { throw "Specify a positive historical round" }
}
$prefix = "PetitPlanetFpsUnlocker-v$Version-v$Round"
if (-not $ReviewZipName) { $ReviewZipName = "PetitPlanet-v$Version-v$Round-review.zip" }

function Get-RelativePathCompat([string]$baseDir, [string]$fullPath) {
    $rootFull = [IO.Path]::GetFullPath($baseDir).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    $targetFull = [IO.Path]::GetFullPath($fullPath)
    if (-not $targetFull.StartsWith($rootFull, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Path outside candidate root: $fullPath"
    }
    return $targetFull.Substring($rootFull.Length).Replace('\', '/')
}

function Get-RelativeFiles([string]$dir, [string]$excludeName) {
    Get-ChildItem -LiteralPath $dir -Recurse -File -Force | ForEach-Object {
        $rel = Get-RelativePathCompat $dir $_.FullName
        if ($rel -ceq $excludeName) { return }
        if ($_.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw "Reparse point rejected: $rel" }
        [pscustomobject]@{
            Rel = $rel
            Full = $_.FullName
            Bytes = $_.Length
            Hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    } | Sort-Object Rel
}

function Get-RequiredPerfCsvs {
    return @(
        "Performance/sizes-v$Round-vs-v1.csv",
        "Performance/cold-start-v$Round-vs-v1.csv",
        "Performance/runtime-states-v$Round.csv",
        "Performance/idle-60s-v$Round.csv",
        "Performance/uia-vs-nouia-v$Round.csv",
        "Performance/long-soak-v$Round.csv"
    )
}

function Get-RequiredFiles {
    if ($Mode -eq 'Portable') {
        return @(
            "$prefix-x64.zip",
            "$prefix-Lite-x64.exe"
        )
    }
    return @(
        "$prefix-Setup-x64.exe",
        "$prefix-x64.zip",
        "$prefix-Lite-x64.exe",
        'Payload.csv',
        $ReviewZipName,
        'CHANGE-REPORT.md',
        'TEST-REPORT.md',
        'INSTALLER-AND-PAYLOAD-REPORT.md',
        'PERFORMANCE-BASELINE.md',
        'L3-ACCEPTANCE-CHECKLIST.md',
        'HANDOFF-RECORD.md'
    ) + (Get-RequiredPerfCsvs)
}

function Assert-RequiredAndAllowed([object[]]$items) {
    $required = Get-RequiredFiles
    $reqSet = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
    foreach ($req in $required) { [void]$reqSet.Add($req) }
    $map = @{}
    $missingReq = @()
    $unexpected = @()
    foreach ($item in $items) {
        $map[$item.Rel] = $item
        if ($reqSet.Contains($item.Rel)) { continue }
        # In Full mode, only non-empty supplemental raw CSVs under Performance/ are allowed beyond the required list.
        if ($Mode -eq 'Full' -and $item.Rel -cmatch '^Performance/[A-Za-z0-9._-]+\.csv$') {
            if ($item.Bytes -le 0) { $missingReq += $item.Rel }
            continue
        }
        $unexpected += $item.Rel
    }
    foreach ($req in $required) {
        if (-not $map.ContainsKey($req) -or $map[$req].Bytes -le 0) {
            $missingReq += $req
        }
    }
    if ($missingReq.Count -gt 0) {
        throw "Missing or empty required $Mode deliverable(s): $($missingReq -join ', ')"
    }
    if ($unexpected.Count -gt 0) {
        throw "Unexpected extra file(s) in $Mode candidate directory: $($unexpected -join ', ')"
    }
}

function Test-FiniteNumber([string]$raw, [bool]$strictPositive, [ref]$parsed) {
    $parsed.Value = 0.0
    if ($null -eq $raw) { return $false }
    $trimmed = $raw.Trim()
    if ($trimmed.Length -eq 0) { return $false }
    if ($trimmed -match '(?i)^(UNMEASURED|N/A|NA|TBD|NaN|Infinity|-Infinity)$' -or $trimmed -match '\u672a\u6d4b') { return $false }
    $val = 0.0
    if (-not [double]::TryParse($trimmed, [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$val)) { return $false }
    if ([double]::IsNaN($val) -or [double]::IsInfinity($val)) { return $false }
    if ($strictPositive) { if ($val -le 0.0) { return $false } }
    else { if ($val -lt 0.0) { return $false } }
    $parsed.Value = $val
    return $true
}

function Assert-CsvColumns([object[]]$rows, [string[]]$requiredCols, [string]$rel) {
    if ($rows.Count -eq 0) { throw "$rel has no data rows." }
    $names = @($rows[0].PSObject.Properties | ForEach-Object { $_.Name })
    foreach ($col in $requiredCols) {
        if ($names -notcontains $col) { throw "$rel missing required column '$col'." }
    }
}

function Assert-RowNumeric([object]$row, [string[]]$positiveCols, [string[]]$nonNegCols, [string]$ctx) {
    $num = 0.0
    foreach ($col in $positiveCols) {
        $v = [string]$row.$col
        if (-not (Test-FiniteNumber $v $true ([ref]$num))) {
            throw "$ctx invalid positive numeric value for '$col': '$v'"
        }
    }
    foreach ($col in $nonNegCols) {
        $v = [string]$row.$col
        if (-not (Test-FiniteNumber $v $false ([ref]$num))) {
            throw "$ctx invalid non-negative numeric value for '$col': '$v'"
        }
    }
}

function Row-HasUnmeasured([object]$row) {
    foreach ($p in $row.PSObject.Properties) {
        $s = ([string]$p.Value).Trim()
        if ($s -match '(?i)UNMEASURED' -or $s -match '\u672a\u6d4b') { return $true }
    }
    return $false
}

function Assert-PerformanceCsvChannels([string]$baseDir) {
    $unmeasuredSummary = New-Object 'System.Collections.Generic.List[string]'

    # 1. sizes-v$Round-vs-v1.csv
    $rel = "Performance/sizes-v$Round-vs-v1.csv"
    $rows = @(Import-Csv -LiteralPath (Join-Path $baseDir ($rel.Replace('/', '\'))) -Encoding UTF8)
    Assert-CsvColumns $rows @('Version','Channel','Files','LogicalBytes','LogicalMiB','DiskBytes','Cluster4KBytes','Notes') $rel
    $curRows = @($rows | Where-Object { ([string]$_.Version).Trim() -cmatch "^v$Round-([0-9a-f]{7,40})$" })
    $curMap = @{}
    $seenSize = @{}
    $reqChannels = @('Setup-Package','Setup-Installed-Payload','Setup-Installed-Overhead','Setup-Installed-Total','ZIP-Package','ZIP-Extracted','Lite-EXE')
    if ($NoInstalledSetup) {
        $reqChannels = @('Setup-Package','ZIP-Package','ZIP-Extracted','Lite-EXE')
        if ($curRows.Channel -like 'Setup-Installed-*') { throw 'Unexpected installed measurements in no-install mode' }
    }
    foreach ($r in $rows) {
        $ver = ([string]$r.Version).Trim()
        $ch = ([string]$r.Channel).Trim()
        if ($ch -match '(?i)UNMEASURED' -or $ch -match '\u672a\u6d4b') {
            if ($ver -cmatch "^v$Round-") { throw "$rel contains forbidden unmeasured Channel in current-round row: '$ch'" }
            [void]$unmeasuredSummary.Add("$rel[$ver/$ch]")
            continue
        }
        $key = "$ver|$ch"
        if ($seenSize.ContainsKey($key)) { throw "$rel duplicate (Version,Channel): $key" }
        $seenSize[$key] = $true
        Assert-RowNumeric $r @('Files','LogicalBytes','LogicalMiB','DiskBytes','Cluster4KBytes') @() "$rel[$key]"
        $logB = [int64][double]::Parse(([string]$r.LogicalBytes).Trim(), [Globalization.CultureInfo]::InvariantCulture)
        $c4k = [int64][double]::Parse(([string]$r.Cluster4KBytes).Trim(), [Globalization.CultureInfo]::InvariantCulture)
        if ($c4k -lt $logB -or ($c4k % 4096) -ne 0) {
            throw "$rel[$key] invalid Cluster4KBytes=$c4k for LogicalBytes=$logB (must be >= LogicalBytes and multiple of 4096)."
        }
        if ($ver -cmatch "^v$Round-([0-9a-f]{7,40})$") {
            $commitTok = $Matches[1]
            if ($ExpectedCommit -and -not $ExpectedCommit.StartsWith($commitTok, [StringComparison]::Ordinal)) {
                throw "$rel[$key] commit prefix '$commitTok' does not match ExpectedCommit '$ExpectedCommit'."
            }
            $curMap[$ch] = $r
        }
    }
    foreach ($ch in $reqChannels) {
        $match = @($curRows | Where-Object { ([string]$_.Channel).Trim() -ceq $ch })
        if ($match.Count -ne 1) { throw "$rel missing exact current-round (v$Round-<commit>) Channel '$ch' (found $($match.Count))." }
    }
    $setupPkgBytes = (Get-Item -LiteralPath (Join-Path $baseDir "$prefix-Setup-x64.exe")).Length
    $zipPkgBytes = (Get-Item -LiteralPath (Join-Path $baseDir "$prefix-x64.zip")).Length
    $litePkgBytes = (Get-Item -LiteralPath (Join-Path $baseDir "$prefix-Lite-x64.exe")).Length
    $payloadCsvRows = @(Import-Csv -LiteralPath (Join-Path $baseDir 'Payload.csv') -Encoding UTF8)
    $payloadFiles = $payloadCsvRows.Count
    $payloadBytes = [int64]0
    foreach ($pr in $payloadCsvRows) { $payloadBytes += [int64]$pr.Bytes }
    if ([int64]$curMap['Setup-Package'].LogicalBytes -ne $setupPkgBytes) {
        throw "$rel[Setup-Package] LogicalBytes ($($curMap['Setup-Package'].LogicalBytes)) != actual Setup file size ($setupPkgBytes)."
    }
    if ([int64]$curMap['ZIP-Package'].LogicalBytes -ne $zipPkgBytes) {
        throw "$rel[ZIP-Package] LogicalBytes ($($curMap['ZIP-Package'].LogicalBytes)) != actual ZIP file size ($zipPkgBytes)."
    }
    if ([int64]$curMap['Lite-EXE'].LogicalBytes -ne $litePkgBytes) {
        throw "$rel[Lite-EXE] LogicalBytes ($($curMap['Lite-EXE'].LogicalBytes)) != actual Lite file size ($litePkgBytes)."
    }
    if ((!$NoInstalledSetup -and ([int64]$curMap['Setup-Installed-Payload'].Files -ne $payloadFiles -or [int64]$curMap['Setup-Installed-Payload'].LogicalBytes -ne $payloadBytes)) -or
        [int64]$curMap['ZIP-Extracted'].Files -ne $payloadFiles -or [int64]$curMap['ZIP-Extracted'].LogicalBytes -ne $payloadBytes) {
        throw "$rel payload row(s) do not match Payload.csv (expected files=$payloadFiles, bytes=$payloadBytes)."
    }
    if (!$NoInstalledSetup -and [int64]$curMap['Setup-Installed-Total'].LogicalBytes -ne ([int64]$curMap['Setup-Installed-Payload'].LogicalBytes + [int64]$curMap['Setup-Installed-Overhead'].LogicalBytes)) {
        throw "$rel[Setup-Installed-Total] LogicalBytes != Payload + Overhead."
    }

    $artifactHashes = @{
        "v$Round-Setup" = (Get-FileHash -LiteralPath (Join-Path $baseDir "$prefix-Setup-x64.exe") -Algorithm SHA256).Hash.ToLowerInvariant()
        "v$Round-ZIP"   = (Get-FileHash -LiteralPath (Join-Path $baseDir "$prefix-x64.zip") -Algorithm SHA256).Hash.ToLowerInvariant()
        "v$Round-Lite"  = (Get-FileHash -LiteralPath (Join-Path $baseDir "$prefix-Lite-x64.exe") -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    function Assert-BoundSample($row, $variant, $table) {
        $collection = if ($RequireCompleteAcceptance) { 'formal' } else { 'offline' }
        if (!$ExpectedCommit -or $row.Collector -cne 'PerfProbeR2' -or $row.CollectionMode -cne $collection -or $row.SourceCommit -cne $ExpectedCommit -or
            !$artifactHashes.ContainsKey($variant) -or $row.ArtifactSHA256 -ne $artifactHashes[$variant] -or (Row-HasUnmeasured $row)) {
            throw "$table invalid sample provenance for $variant"
        }
    }

    # 2. cold-start-v$Round-vs-v1.csv
    $rel = "Performance/cold-start-v$Round-vs-v1.csv"
    $rows = @(Import-Csv -LiteralPath (Join-Path $baseDir ($rel.Replace('/', '\'))) -Encoding UTF8)
    Assert-CsvColumns $rows @('Variant','Run','HwndMs','FirstTraceMs') $rel
    $reqCold = @("v$Round-Setup","v$Round-ZIP","v$Round-Lite")
    if ($NoInstalledSetup) { $reqCold = @("v$Round-ZIP","v$Round-Lite") }
    $coldSeen = @{}
    $coldRuns = @{}
    foreach ($r in $rows) {
        $var = ([string]$r.Variant).Trim()
        if ($var -match '(?i)UNMEASURED' -or $var -match '\u672a\u6d4b') { throw "$rel invalid Variant '$var'" }
        if ($var -cnotin ($reqCold + @('v1-Setup','v1-ZIP','v1-Lite'))) {
            throw "$rel unexpected Variant '$var'"
        }
        $runNum = 0
        if (-not [int]::TryParse(([string]$r.Run).Trim(), [ref]$runNum) -or $runNum -le 0) {
            throw "$rel[$var] invalid Run '$($r.Run)'"
        }
        if ($reqCold -ccontains $var) { Assert-BoundSample $r $var $rel }
        $rk = "$var|$runNum"
        if ($coldRuns.ContainsKey($rk)) { throw "$rel duplicate Variant+Run '$rk'" }
        $coldRuns[$rk] = $true
        $num = 0.0
        if (-not (Test-FiniteNumber ([string]$r.HwndMs) $true ([ref]$num))) {
            throw "$rel[$rk] invalid HwndMs '$($r.HwndMs)'"
        }
        if ($var -like '*-Lite') {
            $ft = ([string]$r.FirstTraceMs).Trim()
            if ($ft -cne '-1' -and -not (Test-FiniteNumber $ft $true ([ref]$num))) {
                throw "$rel[$rk] invalid Lite FirstTraceMs '$ft' (expected -1 or > 0)"
            }
        } else {
            if (-not (Test-FiniteNumber ([string]$r.FirstTraceMs) $true ([ref]$num))) {
                throw "$rel[$rk] invalid FirstTraceMs '$($r.FirstTraceMs)'"
            }
        }
        $coldSeen[$var] = 1 + [int]$coldSeen[$var]
    }
    foreach ($v in $reqCold) {
        if ([int]$coldSeen[$v] -lt 1 -or ($RequireCompleteAcceptance -and [int]$coldSeen[$v] -lt 5)) { throw "$rel missing measured rows for exact Variant '$v'." }
    }

    # 3. runtime-states-v$Round.csv
    $rel = "Performance/runtime-states-v$Round.csv"
    $rows = @(Import-Csv -LiteralPath (Join-Path $baseDir ($rel.Replace('/', '\'))) -Encoding UTF8)
    Assert-CsvColumns $rows @('Variant','State','WorkingSetMB','PrivateWsMB','PrivateBytesMB','CpuMs','Threads','Handles','Gdi','User','IoReadOps','IoWriteOps','IoReadBytes','IoWriteBytes','Note') $rel
    if ($RequireCompleteAcceptance) {
        Assert-CsvColumns $rows @('SourceCommit','ArtifactSHA256') $rel
    }
    $reqRtVars = $reqCold
    $reqActiveStates = @('idle-initial','idle-10s','minimized-5s','tray-hidden-10s')
    $fullStatesMain = @('idle-initial','idle-10s','minimized-5s','tray-hidden-10s','waiting-for-game','in-game','hud-toggle','post-app-exit')
    $fullStatesLite = @('idle-initial','idle-10s','minimized-5s','tray-hidden-10s','waiting-for-game','in-game','hud-toggle','post-app-exit')
    $rtMap = @{}
    $rtMetricCols = @('WorkingSetMB','PrivateWsMB','PrivateBytesMB','CpuMs','Threads','Handles','Gdi','User','IoReadOps','IoWriteOps','IoReadBytes','IoWriteBytes')
    foreach ($r in $rows) {
        $var = ([string]$r.Variant).Trim()
        $st = ([string]$r.State).Trim()
        $k = "$var|$st"
        if ($rtMap.ContainsKey($k)) { throw "$rel duplicate Variant+State '$k'" }
        $rtMap[$k] = $r
        if ($RequireCompleteAcceptance) {
            if ($reqRtVars -cnotcontains $var) { throw "$rel unexpected/spoofed Variant '$var' under -RequireCompleteAcceptance." }
            $allowedSt = if ($var -ceq "v$Round-Lite") { $fullStatesLite } else { $fullStatesMain }
            if ($allowedSt -cnotcontains $st) { throw "$rel unexpected/spoofed State '$st' for '$var' under -RequireCompleteAcceptance." }
            $sc = ([string]$r.SourceCommit).Trim()
            $ah = ([string]$r.ArtifactSHA256).Trim().ToLowerInvariant()
            if ($sc -cne $ExpectedCommit) { throw "$rel[$k] SourceCommit mismatch (found='$sc', expected='$ExpectedCommit')." }
            if ($ah -cne $artifactHashes[$var]) { throw "$rel[$k] ArtifactSHA256 mismatch (found='$ah', expected='$($artifactHashes[$var])')." }
        }
        if ($var -cin $reqRtVars) { Assert-BoundSample $r $var $rel }
        $isLiteHudNa = ($var -ceq "v$Round-Lite" -and $st -ceq 'hud-toggle')
        if ($isLiteHudNa) {
            $noteVal = ([string]$r.Note).Trim()
            $allNa = $true
            foreach ($mc in $rtMetricCols) {
                $mv = ([string]$r.$mc).Trim()
                if ($mv -cnotin @('N/A','NOT_APPLICABLE')) { $allNa = $false; break }
            }
            if (-not $allNa -or $noteVal -notmatch '(?i)(NOT_APPLICABLE|N/A)') {
                throw "$rel[$k] Lite hud-toggle must be explicitly marked N/A / NOT_APPLICABLE (Lite has no HUD)."
            }
            continue
        }
        if (Row-HasUnmeasured $r) {
            if ($RequireCompleteAcceptance -or (($reqRtVars -contains $var) -and ($reqActiveStates -contains $st -or $st -ceq 'post-app-exit'))) {
                throw "$rel required measured row '$k' is marked UNMEASURED."
            }
            [void]$unmeasuredSummary.Add("$rel[$k]")
            continue
        }
        if ($st -ceq 'post-app-exit' -and @($rtMetricCols | Where-Object { $r.$_ -cne '0' }).Count) { throw 'Nonzero exit metrics' }
        if ($RequireCompleteAcceptance -and $st -cne 'post-app-exit' -and $r.Note -cne 'formal') {
            throw "$rel[$k] expected formal collection"
        }
        if ($st -ceq 'post-app-exit') {
            Assert-RowNumeric $r @() $rtMetricCols "$rel[$k]"
            if (([string]$r.Note) -cnotmatch '^lingeringProcesses=0;exitCode=0;normal$') {
                throw "$rel[$k] post-app-exit Note must confirm normal exit, code 0 and no lingering processes."
            }
        } else {
            Assert-RowNumeric $r @('WorkingSetMB','PrivateWsMB','PrivateBytesMB','Threads','Handles') @('CpuMs','Gdi','User','IoReadOps','IoWriteOps','IoReadBytes','IoWriteBytes') "$rel[$k]"
        }
    }
    foreach ($v in $reqRtVars) {
        $needStates = if ($RequireCompleteAcceptance) {
            if ($v -ceq "v$Round-Lite") { $fullStatesLite } else { $fullStatesMain }
        } else {
            $reqActiveStates + @('post-app-exit')
        }
        foreach ($s in $needStates) {
            if (-not $rtMap.ContainsKey("$v|$s")) { throw "$rel missing required Variant+State '$v|$s'." }
        }
    }

    # ElapsedSec is the schedule. ActualSec is monotonic time since the first probe.
    function Get-ActualTime($sample,$planned,$tolerance) {
        Assert-RowNumeric $sample @() @('ActualSec') $rel
        $t = [double]$sample.ActualSec
        if (($planned -eq 0 -and $t -ne 0) -or [math]::Abs($planned-$t) -gt $tolerance) {
            throw "$rel actual timestamp outside planned window"
        }
        return $t
    }

    # 4. idle-60s-v$Round.csv
    $rel = "Performance/idle-60s-v$Round.csv"
    $rows = @(Import-Csv -LiteralPath (Join-Path $baseDir ($rel.Replace('/', '\'))) -Encoding UTF8)
    Assert-CsvColumns $rows @('Variant','ElapsedSec','TraceLines','WorkingSetMB','PrivateWsMB','PrivateBytesMB','CpuMs','Threads','Handles','Gdi','User','IoWriteOps') $rel
    $idleByVar = @{}
    $idleFamilies = @{}
    $idleKeys = @{}
    foreach ($r in $rows) {
        $var = ([string]$r.Variant).Trim()
        if ($var -cnotmatch "^v$Round-(Setup|ZIP|Lite)(?:-(zhCN|zhTW|en|ja|ko))?$") {
            throw "$rel invalid Variant name '$var'"
        }
        $fam = $Matches[1]
        Assert-BoundSample $r "v$Round-$fam" $rel
        if (Row-HasUnmeasured $r) { throw "$rel row for '$var' is UNMEASURED." }
        Assert-RowNumeric $r @('WorkingSetMB','PrivateWsMB','PrivateBytesMB','Threads','Handles') @('ElapsedSec','TraceLines','CpuMs','Gdi','User','IoWriteOps') "$rel[$var@$($r.ElapsedSec)]"
        $sec = [double]::Parse(([string]$r.ElapsedSec).Trim(), [Globalization.CultureInfo]::InvariantCulture)
        $ik = "$var|$sec"
        if ($idleKeys.ContainsKey($ik)) { throw "$rel duplicate Variant+ElapsedSec '$ik'" }
        $idleKeys[$ik] = $true
        if (-not $idleByVar.ContainsKey($var)) { $idleByVar[$var] = New-Object 'System.Collections.Generic.List[double]' }
        if ($sec -ne 15*$idleByVar[$var].Count) { throw "$rel invalid idle schedule" }
        [void]$idleByVar[$var].Add((Get-ActualTime $r $sec 1))
        $idleFamilies[$fam] = $true
    }
    foreach ($fam in @('Setup','ZIP','Lite')) {
        if ($NoInstalledSetup -and $fam -eq 'Setup') { continue }
        if (-not $idleFamilies.ContainsKey($fam)) { throw "$rel missing channel family '$fam'." }
    }
    foreach ($kv in $idleByVar.GetEnumerator()) {
        $secs = $kv.Value
        if ($secs.Count -ne 5 -or $secs[-1]-$secs[0] -lt 60) { throw "$rel insufficient idle span" }
        for ($i=1; $i -lt $secs.Count; $i++) {
            if ([math]::Abs($secs[$i]-$secs[$i-1]-15) -gt 1) { throw "$rel idle interval" }
        }
    }

    # 5. uia-vs-nouia-v$Round.csv
    $rel = "Performance/uia-vs-nouia-v$Round.csv"
    $rows = @(Import-Csv -LiteralPath (Join-Path $baseDir ($rel.Replace('/', '\'))) -Encoding UTF8)
    Assert-CsvColumns $rows @('Group','Stage','TraceLines','WorkingSetMB','PrivateWsMB','PrivateBytesMB','CpuMs','Threads','Handles','Gdi','User','IoReadOps','IoWriteOps') $rel
    $uiaMap = @{}
    $stages = @('baseline','wave1-0s','wave1-30s','wave2-0s','wave2-60s')
    $progress = @{ZeroUIA=0;HighUIA=0}
    foreach ($r in $rows) {
        $grp = ([string]$r.Group).Trim()
        $stg = ([string]$r.Stage).Trim()
        if ($grp -cnotin @('ZeroUIA','HighUIA')) { throw "$rel invalid Group '$grp'" }
        if (Row-HasUnmeasured $r) { throw "$rel row '$grp|$stg' is UNMEASURED." }
        Assert-BoundSample $r "v$Round-ZIP" $rel
        $index = $progress[$grp]
        if ($index -ge $stages.Count -or $stg -cne $stages[$index]) { throw "$rel invalid stage order" }
        Assert-RowNumeric $r @() @('ActualSec') $rel
        $at = [double]$r.ActualSec
        if ($index -eq 0) {
            if ($at -ne 0) { throw "$rel invalid baseline" }
        } else {
            $gap = $at - $uiaMap["$grp|$($stages[$index-1])"]
            if ($gap -le 0 -or ($index -eq 2 -and ($gap -lt 30 -or $gap -gt 32)) -or
                ($index -eq 4 -and ($gap -lt 60 -or $gap -gt 62))) { throw "$rel invalid UIA interval" }
        }
        $progress[$grp]++
        $k = "$grp|$stg"
        if ($uiaMap.ContainsKey($k)) { throw "$rel duplicate Group+Stage '$k'" }
        $uiaMap[$k] = $at
        Assert-RowNumeric $r @('WorkingSetMB','PrivateWsMB','PrivateBytesMB','Threads','Handles') @('TraceLines','CpuMs','Gdi','User','IoReadOps','IoWriteOps') "$rel[$k]"
    }
    foreach ($grp in @('ZeroUIA','HighUIA')) {
        foreach ($stg in $stages) {
            if (-not $uiaMap.ContainsKey("$grp|$stg")) { throw "$rel missing required Group+Stage '$grp|$stg'." }
        }
    }

    # 6. long-soak-v$Round.csv
    $rel = "Performance/long-soak-v$Round.csv"
    $rows = @(Import-Csv -LiteralPath (Join-Path $baseDir ($rel.Replace('/', '\'))) -Encoding UTF8)
    Assert-CsvColumns $rows @('Variant','Mode','ElapsedSec','TraceLines','WorkingSetMB','PrivateWsMB','PrivateBytesMB','CpuMs','Threads','Handles','Gdi','User','IoWriteOps') $rel
    if ($RequireCompleteAcceptance) {
        Assert-CsvColumns $rows @('SourceCommit','ArtifactSHA256') $rel
    }
    $soakSeries = @{}
    $soakVars = @{}
    $soakVarSecSeen = @{}
    foreach ($r in $rows) {
        $var = ([string]$r.Variant).Trim()
        $mode = ([string]$r.Mode).Trim()
        if ($var -cnotin @("v$Round-Setup","v$Round-ZIP","v$Round-Lite")) {
            throw "$rel invalid Variant '$var'"
        }
        Assert-BoundSample $r $var $rel
        if (!$RequireCompleteAcceptance) {
            $offlineMode = if ($var -like '*-Lite') { 'offline-tray-hidden' } else { 'offline-multi-wave-tray-fg-eventpipe' }
            if ($mode -cne $offlineMode) { throw "$rel invalid offline mode" }
        }
        if ($mode.Length -eq 0) { throw "$rel empty Mode for '$var'" }
        if ($RequireCompleteAcceptance) {
            if ($mode -cne 'formal-in-game') {
                throw "$rel disallowed collection Mode '$mode' under -RequireCompleteAcceptance."
            }
            $sc = ([string]$r.SourceCommit).Trim()
            $ah = ([string]$r.ArtifactSHA256).Trim().ToLowerInvariant()
            if ($sc -cne $ExpectedCommit) { throw "$rel[$var|$mode@$($r.ElapsedSec)] SourceCommit mismatch (found='$sc', expected='$ExpectedCommit')." }
            if ($ah -cne $artifactHashes[$var]) { throw "$rel[$var|$mode@$($r.ElapsedSec)] ArtifactSHA256 mismatch (found='$ah', expected='$($artifactHashes[$var])')." }
        }
        if (Row-HasUnmeasured $r) { throw "$rel row '$var|$mode' is UNMEASURED." }
        Assert-RowNumeric $r @('WorkingSetMB','PrivateWsMB','PrivateBytesMB','Threads','Handles') @('ElapsedSec','TraceLines','CpuMs','Gdi','User','IoWriteOps') "$rel[$var|$mode@$($r.ElapsedSec)]"
        $sec = [double]::Parse(([string]$r.ElapsedSec).Trim(), [Globalization.CultureInfo]::InvariantCulture)
        $vsKey = "$var|$sec"
        if ($soakVarSecSeen.ContainsKey($vsKey)) { throw "$rel duplicate Variant+ElapsedSec '$vsKey'" }
        $soakVarSecSeen[$vsKey] = $true
        $sk = "$var|$mode"
        if (-not $soakSeries.ContainsKey($sk)) { $soakSeries[$sk] = New-Object 'System.Collections.Generic.List[double]' }
        if ($sec -ne 60*$soakSeries[$sk].Count) { throw "$rel invalid soak schedule" }
        [void]$soakSeries[$sk].Add((Get-ActualTime $r $sec 5))
        $soakVars[$var] = $true
    }
    $reqSoakVars = if ($RequireCompleteAcceptance) { @("v$Round-Setup","v$Round-ZIP","v$Round-Lite") } else { @("v$Round-ZIP","v$Round-Lite") }
    foreach ($reqV in $reqSoakVars) {
        if (-not $soakVars.ContainsKey($reqV)) { throw "$rel missing required Variant '$reqV'." }
    }
    if (-not $soakVars.ContainsKey("v$Round-Setup")) {
        Write-Warning "$rel has no direct v$Round-Setup series; ensure PERFORMANCE-BASELINE.md justifies payload-identical reuse from v$Round-ZIP."
    }
    $minSoakSec = if ($RequireCompleteAcceptance) { 1800.0 } else { 120.0 }
    foreach ($kv in $soakSeries.GetEnumerator()) {
        $vals = @($kv.Value)
        if ($vals.Count -lt 3 -or $vals[0] -ne 0.0 -or $vals[-1] -lt $minSoakSec) {
            throw "$rel series '$($kv.Key)' must start at 0s, have >= 3 samples, and reach >= ${minSoakSec}s (got count=$($vals.Count), first=$($vals[0]), last=$($vals[-1]))."
        }
        for ($i = 1; $i -lt $vals.Count; $i++) {
            if ([math]::Abs($vals[$i]-$vals[$i-1]-60) -gt 5) {
                throw "$rel series '$($kv.Key)' invalid actual interval at index $i ($($vals[$i - 1]) -> $($vals[$i]))."
            }
        }
    }

    # Optional supplemental wakeups CSV: strict check if present.
    $skippedOptional = New-Object 'System.Collections.Generic.List[string]'
    $wkRel = "Performance/wakeups-v$Round.csv"
    $wkFull = Join-Path $baseDir ($wkRel.Replace('/', '\'))
    if (Test-Path -LiteralPath $wkFull -PathType Leaf) {
        $wkRows = @(Import-Csv -LiteralPath $wkFull -Encoding UTF8)
        Assert-CsvColumns $wkRows @('Variant','Mode','WindowSec','TraceDelta','CpuDeltaMs','IoReadOpsDelta','IoWriteOpsDelta','ThreadsStart','ThreadsEnd','ExitedThreads','SurvivingCtxSwDelta','NewThreadCtxSw','ObservedCtxSwDelta','Notes') $wkRel
        $wkSeen = @{}
        foreach ($r in $wkRows) {
            $var = ([string]$r.Variant).Trim()
            $mode = ([string]$r.Mode).Trim()
            if ($var -cnotin @("v$Round-Setup","v$Round-ZIP","v$Round-Lite")) { throw "$wkRel invalid Variant '$var'" }
            if ($mode -cnotin @('foreground-idle','tray-hidden')) { throw "$wkRel invalid Mode '$mode'" }
            if (Row-HasUnmeasured $r) { throw "$wkRel row '$var|$mode' is UNMEASURED." }
            Assert-BoundSample $r $var $wkRel
            $k = "$var|$mode"
            if ($wkSeen.ContainsKey($k)) { throw "$wkRel duplicate Variant+Mode '$k'" }
            $wkSeen[$k] = $true
            Assert-RowNumeric $r @('WindowSec','ThreadsStart','ThreadsEnd') @('TraceDelta','CpuDeltaMs','IoReadOpsDelta','IoWriteOpsDelta','ExitedThreads','SurvivingCtxSwDelta','NewThreadCtxSw','ObservedCtxSwDelta') "$wkRel[$k]"
        }
        foreach ($v in $reqRtVars) {
            foreach ($m in @('foreground-idle','tray-hidden')) {
                if (-not $wkSeen.ContainsKey("$v|$m")) { throw "$wkRel missing required Variant+Mode '$v|$m'." }
            }
        }
    } else {
        [void]$skippedOptional.Add($wkRel)
    }

    # Optional supplemental P2-01 CSV: strict check if present.
    $p201Rel = "Performance/p201-refresh-v$Round.csv"
    $p201Full = Join-Path $baseDir ($p201Rel.Replace('/', '\'))
    if (Test-Path -LiteralPath $p201Full -PathType Leaf) {
        $p201Rows = @(Import-Csv -LiteralPath $p201Full -Encoding UTF8)
        Assert-CsvColumns $p201Rows @('Locale','StableVisTicks','StableVisRenders','FlipToHiddenRenders','SeenHidden','StableHidTicks','StableHidRenders','FlipToVisibleRenders','SeenVisible','ExitCode') $p201Rel
        $expectedLabels = @{
            'zh-CN' = @([regex]::Unescape('\u4e0d\u53ef\u89c1'), [regex]::Unescape('\u53ef\u89c1'))
            'en'    = @('Hidden', 'Visible')
            'zh-TW' = @([regex]::Unescape('\u4e0d\u53ef\u898b'), [regex]::Unescape('\u53ef\u898b'))
            'ja'    = @([regex]::Unescape('\u975e\u8868\u793a'), [regex]::Unescape('\u8868\u793a'))
            'ko'    = @([regex]::Unescape('\uc228\uae40'),       [regex]::Unescape('\ud45c\uc2dc\ub428'))
        }
        $locSeen = @{}
        foreach ($r in $p201Rows) {
            $loc = ([string]$r.Locale).Trim()
            if (-not $expectedLabels.ContainsKey($loc)) { throw "$p201Rel unexpected Locale '$loc'" }
            if ($locSeen.ContainsKey($loc)) { throw "$p201Rel duplicate Locale '$loc'" }
            $locSeen[$loc] = $true
            Assert-RowNumeric $r @('StableVisTicks','StableHidTicks') @('StableVisRenders','FlipToHiddenRenders','StableHidRenders','FlipToVisibleRenders','ExitCode') "$p201Rel[$loc]"
            if ([int]$r.StableVisTicks -lt 11 -or [int]$r.StableVisRenders -ne 0 -or [int]$r.FlipToHiddenRenders -ne 1 -or
                [int]$r.StableHidTicks -lt 11 -or [int]$r.StableHidRenders -ne 0 -or [int]$r.FlipToVisibleRenders -ne 1 -or [int]$r.ExitCode -ne 0) {
                throw "$p201Rel[$loc] failed strict P2-01 refresh assertions."
            }
            $expHid, $expVis = $expectedLabels[$loc]
            if (([string]$r.SeenHidden).Trim() -cne $expHid -or ([string]$r.SeenVisible).Trim() -cne $expVis) {
                throw "$p201Rel[$loc] localized text mismatch (SeenHidden='$($r.SeenHidden)', expected '$expHid'; SeenVisible='$($r.SeenVisible)', expected '$expVis')."
            }
        }
        foreach ($loc in $expectedLabels.Keys) {
            if (-not $locSeen.ContainsKey($loc)) { throw "$p201Rel missing locale '$loc'." }
        }
    } else {
        [void]$skippedOptional.Add($p201Rel)
    }

    if ($unmeasuredSummary.Count -gt 0) {
        Write-Output ("UNMEASURED rows (excluded from required metrics, reported separately): " + ($unmeasuredSummary -join ', '))
    }
    if ($skippedOptional.Count -gt 0) {
        Write-Output ("SKIPPED optional supplemental CSV(s) (absent, NOT verified): " + ($skippedOptional -join ', '))
    }
    if ($RequireCompleteAcceptance -and ($unmeasuredSummary.Count -gt 0 -or $skippedOptional.Count -gt 0)) {
        throw "Release acceptance check failed: unmeasured rows ($($unmeasuredSummary.Count)) or missing supplemental CSV(s) ($($skippedOptional.Count))."
    }
}

function Assert-ZipHygieneRaw([string]$zipPath, [string]$label) {
    $bytes = [IO.File]::ReadAllBytes($zipPath)
    $min = [Math]::Max(0, $bytes.Length - 65557)
    $eocd = -1
    for ($i = $bytes.Length - 22; $i -ge $min; $i--) {
        if ($bytes[$i] -eq 0x50 -and $bytes[$i + 1] -eq 0x4B -and $bytes[$i + 2] -eq 0x05 -and $bytes[$i + 3] -eq 0x06) {
            $commentLen = [BitConverter]::ToUInt16($bytes, $i + 20)
            if ($i + 22 + $commentLen -eq $bytes.Length) { $eocd = $i; break }
        }
    }
    if ($eocd -lt 0) { throw "Could not locate valid ZIP EOCD record in $label" }
    $entryCount = [BitConverter]::ToUInt16($bytes, $eocd + 10)
    $cdSize = [BitConverter]::ToUInt32($bytes, $eocd + 12)
    $cdOffset = [BitConverter]::ToUInt32($bytes, $eocd + 16)
    if ($cdOffset + $cdSize -gt $eocd) { throw "Invalid ZIP central directory bounds in $label" }
    $strictUtf8 = New-Object Text.UTF8Encoding($false, $true)
    $seenCI = @{}
    $pos = [int64]$cdOffset
    for ($idx = 0; $idx -lt $entryCount; $idx++) {
        if ($pos + 46 -gt $cdOffset + $cdSize) { throw "Truncated ZIP central directory header in $label" }
        $sig = [BitConverter]::ToUInt32($bytes, [int]$pos)
        if ($sig -ne 0x02014b50) { throw "Bad ZIP central directory signature in $label at $pos" }
        $gpFlags = [BitConverter]::ToUInt16($bytes, [int]$pos + 8)
        $nameLen = [BitConverter]::ToUInt16($bytes, [int]$pos + 28)
        $extraLen = [BitConverter]::ToUInt16($bytes, [int]$pos + 30)
        $commentLen = [BitConverter]::ToUInt16($bytes, [int]$pos + 32)
        if ($pos + 46 + $nameLen + $extraLen + $commentLen -gt $cdOffset + $cdSize) {
            throw "Truncated ZIP central directory entry in $label"
        }
        $nameBytes = New-Object byte[] $nameLen
        [Array]::Copy($bytes, [int]$pos + 46, $nameBytes, 0, $nameLen)
        $hasNonAscii = $false
        foreach ($b in $nameBytes) { if ($b -ge 0x80) { $hasNonAscii = $true; break } }
        if ($hasNonAscii -and (($gpFlags -band 0x0800) -eq 0)) {
            throw "$label contains non-ASCII entry name without ZIP UTF-8 flag (0x0800)."
        }
        try { $name = $strictUtf8.GetString($nameBytes) }
        catch { throw "$label contains entry name with invalid UTF-8 bytes." }
        if ($name.Contains('\') -or $name -match '^[\\/]|(^|/)\.\.(/|$)|:') {
            throw "Unsafe archive entry path in ${label}: $name"
        }
        if ($name -match '(^|/)\.git(/|$)|\.bundle$|\.(?:exe|dll|pdb|zip|7z|msi)$') {
            throw "Forbidden archive entry in ${label}: $name"
        }
        $low = $name.ToLowerInvariant()
        if ($seenCI.ContainsKey($low)) {
            throw "Duplicate archive entry (case-insensitive) in ${label}: $name"
        }
        $seenCI[$low] = $true
        $pos += 46 + $nameLen + $extraLen + $commentLen
    }
}

function Get-ZipComment([string]$zipPath) {
    $bytes = [IO.File]::ReadAllBytes($zipPath)
    $min = [Math]::Max(0, $bytes.Length - 65557)
    for ($i = $bytes.Length - 22; $i -ge $min; $i--) {
        if ($bytes[$i] -eq 0x50 -and $bytes[$i + 1] -eq 0x4B -and $bytes[$i + 2] -eq 0x05 -and $bytes[$i + 3] -eq 0x06) {
            $commentLen = [BitConverter]::ToUInt16($bytes, $i + 20)
            if ($i + 22 + $commentLen -eq $bytes.Length) {
                return [Text.Encoding]::UTF8.GetString($bytes, $i + 22, $commentLen)
            }
        }
    }
    throw "Could not locate valid ZIP EOCD record in $zipPath"
}

function Assert-ExplicitCandidateCommit([string]$text, [string]$label, [string]$expectedFull) {
    # Normalize CRLF -> LF. Only the fixed metadata zone (between line 1 '# Title' and first '## ' heading)
    # may declare 'Candidate-Commit:'. Count ALL Candidate-Commit header-like lines first, then validate exact format.
    $normalized = $text.Replace("`r`n", "`n").Replace("`r", "`n")
    $lines = $normalized -split "`n"
    if ($lines.Count -lt 3 -or $lines[0] -notmatch '^#\s+\S') {
        throw "$label must begin with a '# <Title>' heading line before the fixed metadata block."
    }
    $firstSection = $lines.Count
    for ($i = 1; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '^##\s+') { $firstSection = $i; break }
    }
    $fieldPattern = '(?i)^\s*(?:[>#*-]+\s*)*[`*]*Candidate-Commit[`*]*\s*:'
    $headerMatches = New-Object 'System.Collections.Generic.List[string]'
    for ($i = 1; $i -lt $firstSection; $i++) {
        if ($lines[$i] -match $fieldPattern) {
            [void]$headerMatches.Add($lines[$i])
        }
    }
    $bodyMatches = New-Object 'System.Collections.Generic.List[string]'
    for ($i = $firstSection; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match $fieldPattern) {
            [void]$bodyMatches.Add($lines[$i])
        }
    }
    if ($bodyMatches.Count -gt 0) {
        throw "$label contains forbidden 'Candidate-Commit:' line(s) outside the fixed metadata block (found $($bodyMatches.Count))."
    }
    if ($headerMatches.Count -ne 1) {
        throw "$label fixed metadata block must contain exactly one 'Candidate-Commit: <40-hex>' line (found $($headerMatches.Count))."
    }
    $line = $headerMatches[0]
    if ($line -cnotmatch '^Candidate-Commit: ([0-9a-f]{40})$') {
        throw "$label Candidate-Commit line has invalid format (expected exact 'Candidate-Commit: <40-hex>' on one line): '$line'"
    }
    $found = $Matches[1]
    if ($found -cne $expectedFull) {
        throw "$label Candidate-Commit mismatch (found=$found, expected=$expectedFull)."
    }
}

function Assert-TextClean([string]$text, [string]$label) {
    if ($text -match '[\x00-\x08\x0B\x0C\x0E-\x1F]') {
        throw "$label contains unexpected ASCII control characters"
    }
    if ($text -match '\$(?:fullC|shortC|ExpectedCommit)\b') {
        throw "$label contains unexpanded variable placeholder"
    }
    if ($text -match '[A-Za-z]:[\\/]+Users[\\/]+') {
        throw "$label contains private user path"
    }
    $userToken = $env:USERNAME
    if ($userToken -and $userToken.Length -ge 4 -and $text -match [regex]::Escape($userToken)) {
        throw "$label contains local account name"
    }
}

if ($ExpectedCommit -and $ExpectedCommit -cnotmatch '^[0-9a-f]{40}$') {
    throw "ExpectedCommit must be a full 40-char lowercase hex SHA: '$ExpectedCommit'"
}
if ($RequireCompleteAcceptance) {
    if (-not $Verify -or $Mode -ne 'Full' -or -not $ExpectedCommit) {
        throw '-RequireCompleteAcceptance requires -Verify, -Mode Full, and a full 40-char -ExpectedCommit.'
    }
}
if ($ExpectedCommit -and $Mode -eq 'Portable') {
    throw 'ExpectedCommit cannot be verified in Portable mode (no REVIEW.md or reports). Use -Mode Full or omit -ExpectedCommit.'
}

function Assert-PayloadMatchesZip([string]$baseDir) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    # Cross-check Payload.csv against ZIP contents entry-by-entry (strict forward-slash, no duplicate ZIP entries).
    $csvRows = Import-Csv -LiteralPath (Join-Path $baseDir 'Payload.csv')
    $csvMap = @{}
    foreach ($r in $csvRows) {
        if ($r.Path.Contains('\')) { throw "Payload.csv contains backslash path: $($r.Path)" }
        $p = $r.Path
        if ($csvMap.ContainsKey($p)) { throw "Duplicate Payload.csv entry: $p" }
        $csvMap[$p] = "$($r.Bytes)|$($r.SHA256.ToLowerInvariant())"
    }
    $zipPath = Join-Path $baseDir "$prefix-x64.zip"
    $zipObj = [IO.Compression.ZipFile]::OpenRead($zipPath)
    $zipMap = @{}
    $zipMapCI = @{}
    try {
        $sha = [Security.Cryptography.SHA256]::Create()
        try {
            foreach ($ze in $zipObj.Entries) {
                if ($ze.FullName.EndsWith('/')) { continue }
                if ($ze.FullName.Contains('\')) { throw "ZIP contains backslash entry: $($ze.FullName)" }
                $zp = $ze.FullName
                $zpKey = $zp.ToLowerInvariant()
                if ($zipMapCI.ContainsKey($zpKey)) { throw "Duplicate ZIP entry (case-insensitive): $zp" }
                $zipMapCI[$zpKey] = $true
                $st = $ze.Open()
                try { $zh = [BitConverter]::ToString($sha.ComputeHash($st)).Replace('-', '').ToLowerInvariant() }
                finally { $st.Dispose() }
                $zipMap[$zp] = "$($ze.Length)|$zh"
            }
        } finally { $sha.Dispose() }
    } finally { $zipObj.Dispose() }
    if ($csvMap.Count -ne $zipMap.Count) {
        throw "Payload.csv count ($($csvMap.Count)) != ZIP entry count ($($zipMap.Count))"
    }
    foreach ($k in $csvMap.Keys) {
        if (-not $zipMap.ContainsKey($k) -or $zipMap[$k] -cne $csvMap[$k]) {
            throw "Payload.csv vs ZIP mismatch on '$k'"
        }
    }
}

$items = @(Get-RelativeFiles $root $ManifestName)
if ($items.Count -eq 0) { throw 'Candidate directory is empty' }
Assert-RequiredAndAllowed $items

if ($WriteManifest) {
    if ($Mode -eq 'Full') {
        Assert-PayloadMatchesZip $root
        Assert-PerformanceCsvChannels $root
    }
    $lines = $items | ForEach-Object { "$($_.Hash)  $($_.Rel)" }
    [IO.File]::WriteAllText($manifestPath, ($lines -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
    "Wrote $ManifestName covering $($items.Count) file(s) recursively ($Mode mode) in $root"
    return
}

if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) { throw "Missing manifest: $manifestPath" }
$rawLines = [IO.File]::ReadAllLines($manifestPath, [Text.UTF8Encoding]::new($false)) | Where-Object { $_.Length -gt 0 }
if ($rawLines.Count -eq 0) { throw 'Manifest is empty' }
$expected = @{}
foreach ($line in $rawLines) {
    if ($line -notmatch '^([a-f0-9]{64})  (.+)$') { throw "Malformed manifest line: $line" }
    $hash, $rel = $Matches[1], $Matches[2]
    if ($rel -eq $ManifestName -or $rel -match '^[\\/]|(^|[\\/])\.\.([\\/]|$)|:') { throw "Unsafe manifest path: $rel" }
    if ($expected.ContainsKey($rel)) { throw "Duplicate manifest entry: $rel" }
    $expected[$rel] = $hash
}

$actual = @{}
foreach ($item in $items) { $actual[$item.Rel] = $item.Hash }

$missing = @($expected.Keys | Where-Object { -not $actual.ContainsKey($_) } | Sort-Object)
$extra = @($actual.Keys | Where-Object { -not $expected.ContainsKey($_) } | Sort-Object)
$mismatched = @($expected.Keys | Where-Object { $actual.ContainsKey($_) -and $actual[$_] -cne $expected[$_] } | Sort-Object)

if ($missing.Count -gt 0 -or $extra.Count -gt 0 -or $mismatched.Count -gt 0) {
    if ($missing.Count -gt 0) { Write-Error ("MISSING: " + ($missing -join ', ')) }
    if ($extra.Count -gt 0) { Write-Error ("EXTRA: " + ($extra -join ', ')) }
    if ($mismatched.Count -gt 0) { Write-Error ("HASH_MISMATCH: " + ($mismatched -join ', ')) }
    throw "Candidate verification failed (missing=$($missing.Count), extra=$($extra.Count), mismatch=$($mismatched.Count))"
}

if ($Mode -eq 'Full') {
    Assert-PayloadMatchesZip $root
    Assert-PerformanceCsvChannels $root

    # Always enforce review-zip entry hygiene (including raw UTF-8 flag) and report/CSV cleanliness in Full mode.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $reviewZip = Join-Path $root $ReviewZipName
    if (-not (Test-Path -LiteralPath $reviewZip -PathType Leaf)) { throw "Missing review zip: $reviewZip" }
    Assert-ZipHygieneRaw $reviewZip $ReviewZipName
    $z = [IO.Compression.ZipFile]::OpenRead($reviewZip)
    try {
        foreach ($ze in $z.Entries) {
            if ($ze.FullName -match '(^|[\\/])\.git([\\/]|$)|\.bundle$|\.(?:exe|dll|pdb|zip|7z|msi)$') {
                throw "Forbidden archive entry in review zip: $($ze.FullName)"
            }
        }
        $entry = $z.GetEntry('REVIEW.md')
        if (-not $entry) { throw 'REVIEW.md missing from review zip' }
        $sr = New-Object IO.StreamReader($entry.Open(), [Text.UTF8Encoding]::new($false))
        $reviewText = $sr.ReadToEnd()
        $sr.Dispose()
        Assert-TextClean $reviewText 'REVIEW.md'
        if ($ExpectedCommit) {
            Assert-ExplicitCandidateCommit $reviewText 'REVIEW.md' $ExpectedCommit
        }
    } finally { $z.Dispose() }

    foreach ($csv in (Get-ChildItem -LiteralPath $root -Recurse -Filter '*.csv' -File)) {
        $csvText = [IO.File]::ReadAllText($csv.FullName, [Text.UTF8Encoding]::new($false))
        Assert-TextClean $csvText (Get-RelativePathCompat $root $csv.FullName)
    }

    foreach ($md in (Get-ChildItem -LiteralPath $root -Recurse -Filter '*.md' -File)) {
        $content = [IO.File]::ReadAllText($md.FullName, [Text.UTF8Encoding]::new($false))
        Assert-TextClean $content $md.Name
        if ($ExpectedCommit) {
            Assert-ExplicitCandidateCommit $content $md.Name $ExpectedCommit
        }
    }

    if ($ExpectedCommit) {
        $zipComment = Get-ZipComment $reviewZip
        if ($zipComment -cne $ExpectedCommit) {
            throw "Review zip archive comment mismatch (found='$zipComment', expected='$ExpectedCommit')."
        }
        # Cross-check key artifact digests recorded in HANDOFF-RECORD.md against actual files (same line, exact token boundaries).
        $handoffText = [IO.File]::ReadAllText((Join-Path $root 'HANDOFF-RECORD.md'), [Text.UTF8Encoding]::new($false))
        foreach ($artifact in @("$prefix-Setup-x64.exe", "$prefix-x64.zip", "$prefix-Lite-x64.exe", 'Payload.csv', $ReviewZipName)) {
            $digest = $actual[$artifact]
            $pattern = '(?m)(?<![A-Za-z0-9._-])' + [regex]::Escape($artifact) + '(?![A-Za-z0-9._-])[^\r\n]*?(?<![0-9a-fA-F])' + [regex]::Escape($digest) + '(?![0-9a-fA-F])'
            if ($handoffText -notmatch $pattern) {
                throw "HANDOFF-RECORD.md missing exact same-line digest entry for $artifact ($digest)"
            }
        }
    }
}

$modeScope = if ($NoInstalledSetup) { 'offline-only; installed Setup and L3 NOT verified' } elseif ($RequireCompleteAcceptance) { 'complete-acceptance-csv-only (does NOT replace actual L3 physical execution)' } else { 'offline-only; NOT release acceptance (real-game L3 states and optional absent CSVs are unverified)' }
"Verified $($expected.Count) file(s) recursively ($Mode mode, scope: $modeScope) in $root"
