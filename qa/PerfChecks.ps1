Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.IO.Compression.FileSystem
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class SoakWin {
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
}
'@

$script:actionCounts = @{}
function Confirm-Step($Action,[scriptblock]$Test,$TimeoutMs=3000,[scriptblock]$Perform) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    if ($Perform) { & $Perform }
    do {
        $ok = & $Test
        if ($clock.ElapsedMilliseconds -ge $TimeoutMs) { break }
        if ($ok) {
            $script:actionCounts[$Action]++
            Write-Host "OK $Action"
            return
        }
        Start-Sleep -Milliseconds 30
    } while ($true)
    throw "Timeout or unchanged state: $Action"
}

function Invoke-El($win,$id,[ValidateSet('sel','ec')]$mode) {
    $c = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,[string]$id)
    $el = $win.FindFirst('Descendants',$c)
    if (!$el -or !$el.Current.IsEnabled) { throw "Missing or disabled $id" }
    $kind = switch ($mode) {
        sel { [Windows.Automation.SelectionItemPattern]::Pattern }
        ec { [Windows.Automation.ExpandCollapsePattern]::Pattern }
    }
    $pat = $null
    if (!$el.TryGetCurrentPattern($kind,[ref]$pat)) { throw "Unsupported $mode $id" }
    switch ($mode) {
        sel {
            if ($pat.Current.IsSelected) { throw "Already selected $id" }
            Confirm-Step "select $id" { $pat.Current.IsSelected } -Perform { $pat.Select() }
        }
        ec {
            if ($pat.Current.ExpandCollapseState -ne 'Collapsed') { throw "Not collapsed $id" }
            Confirm-Step "expand $id" { $pat.Current.ExpandCollapseState -eq 'Expanded' } -Perform { $pat.Expand() }
            Confirm-Step "collapse $id" { $pat.Current.ExpandCollapseState -eq 'Collapsed' } -Perform { $pat.Collapse() }
        }
    }
    Start-Sleep -Milliseconds 100
}

function Invoke-PageWalk([IntPtr]$Hwnd,[bool]$FlipLang=$true) {
    $win = [Windows.Automation.AutomationElement]::FromHandle($Hwnd)
    foreach ($id in 'NavRate','NavGame','HudExpander','NavDisplay','NavPerf','NavLogs','NavPrefs') {
        if ($id -eq 'HudExpander') { Invoke-El $win $id ec }
        else { Invoke-El $win $id sel }
    }
    if ($FlipLang) { Invoke-El $win Language ec }
    Invoke-El $win NavHome sel
}

function Send-TestMessage($h,$msg,$value=0) {
    if (![SoakWin]::PostMessageW($h,$msg,[IntPtr]$value,[IntPtr]::Zero)) { throw "Post failed $msg" }
}

function Set-TestPreset($h,$fpsV,$trace) {
    $before = @(Get-Content -LiteralPath $trace).Count
    Send-TestMessage $h 0x8068 $fpsV
    Confirm-Step "preset $fpsV" {
        $new = @(Get-Content -LiteralPath $trace | Select-Object -Skip $before)
        ($new -match " tray-preset-$fpsV ") -and ($new -match " model=$fpsV UI=$fpsV$")
    }
}

function Hide-TestWindow($h,[bool]$Lite) {
    if (![SoakWin]::IsWindowVisible($h)) { throw 'Already hidden' }
    if ($Lite) { Send-TestMessage $h 0x0112 0xF060 } else { Send-TestMessage $h 0x0010 }
    Confirm-Step hide { [SoakWin]::IsWindow($h) -and ![SoakWin]::IsWindowVisible($h) }
}

function Restore-TestWindow($h,$root) {
    if ([SoakWin]::IsWindowVisible($h)) { throw 'Already visible' }
    # Signal only the per-temp offline activation event used by a second launch.
    $path = [IO.Path]::GetFullPath("$root\PP-UI-103\shared\config.ini").ToUpperInvariant()
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $key = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($path))) }
    finally { $sha.Dispose() }
    $evt = [Threading.EventWaitHandle]::OpenExisting("PetitPlanetFpsUnlocker_SingleInstance_Mutex_ui_$($key)_Activate")
    try { if (!$evt.Set()) { throw 'Activate failed' } } finally { $evt.Dispose() }
    Confirm-Step restore { [SoakWin]::IsWindowVisible($h) -and ![SoakWin]::IsIconic($h) }
}

function Exit-TestApp($proc,$h,$liteTray=$false,$root,$plainClose=$false) {
    if ($proc.HasExited -or ![SoakWin]::IsWindowVisible($h)) { throw 'Unexpected exit or hidden window' }
    $path = $proc.MainModule.FileName
    $name = $proc.ProcessName
    if ($liteTray) {
        # Framework WinForms exposes the native button ID but no UIA TogglePattern.
        $cfg = "$root\PP-UI-103\shared\config.ini"
        if ((Get-Content $cfg) -notcontains 'MinimizeToTrayOnClose=True') { throw 'Unexpected initial Lite setting' }
        $win = [Windows.Automation.AutomationElement]::FromHandle($h)
        $c = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,'3004')
        $box = $win.FindFirst('Descendants',$c)
        if (!$box -or $box.Current.ProcessId -ne $proc.Id -or !$box.Current.NativeWindowHandle) { throw 'Missing Lite checkbox' }
        Send-TestMessage ([IntPtr]$box.Current.NativeWindowHandle) 245
        Confirm-Step 'Lite tray setting off' { (Get-Content $cfg) -contains 'MinimizeToTrayOnClose=False' }
    }
    if ($liteTray -or $plainClose) {
        Send-TestMessage $h 0x0010
    } else { Send-TestMessage $h 0x8069 }
    if (!$proc.WaitForExit(8000)) { throw 'Exit timeout' }
    if ($proc.ExitCode -ne 0) { throw "Unexpected exit code $($proc.ExitCode)" }
    Start-Sleep -Milliseconds 500
    $left = @(Get-Process -Name $name -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $path })
    if ($left.Count -or [SoakWin]::IsWindow($h) -or (Get-Process -Id $proc.Id -ErrorAction SilentlyContinue)) { throw 'Process or window remains' }
    Write-Host 'OK normal-exit code=0 lingeringProcesses=0'
}

function Confirm-GcCapture($collector,$csv,$duration,$interval,[int]$timeout=40000) {
    if (!$collector.WaitForExit($timeout)) { throw 'GC timeout' }
    if ($collector.ExitCode -ne 0) { throw "GC exit code $($collector.ExitCode)" }
    $last = 0.0
    $samples = 0
    foreach ($row in (Import-Csv -LiteralPath $csv)) {
        foreach ($field in 'Sec','GcHeapMB','Gen0Cum','Gen1Cum','Gen2Cum','AllocBytesCum') {
            if ($row.$field -cnotmatch '^\d+(\.\d+)?$' -or [double]::IsInfinity([double]$row.$field)) { throw "Invalid GC $field" }
        }
        $t = [double]$row.Sec
        if ($t -le $last -or ($t-$last) -gt ($interval+1)) { throw 'GC gap or timestamp order' }
        $samples++
        $last = $t
    }
    if ($samples -lt [math]::Floor($duration/$interval) -or $last -lt $duration) { throw "GC short coverage $last < $duration" }
    Write-Host "OK GC exit=0 coverage=$last"
}

function Get-OfflineSource($ZipExe,$LiteExe) {
    if ((Split-Path $LiteExe -Leaf) -cne "PetitPlanetFpsUnlocker-v1.0.4-v3-Lite-x64.exe") { throw "Unexpected Lite artifact" }
    $candidate = Split-Path -Parent (Resolve-Path -LiteralPath $LiteExe).Path
    $manifest = Get-Content -LiteralPath "$candidate/SHA256SUMS.txt"
    $files = @{}
    foreach ($file in 'HANDOFF-RECORD.md','Payload.csv','PetitPlanetFpsUnlocker-v1.0.4-v3-x64.zip',(Split-Path $LiteExe -Leaf)) {
        $hash = (Get-FileHash -LiteralPath "$candidate/$file").Hash.ToLowerInvariant()
        if ($manifest -cnotcontains "$hash  $file") { throw "Candidate digest mismatch $file" }
        $files[$file] = $hash
    }
    $header = @(Get-Content "$candidate/HANDOFF-RECORD.md" | Where-Object { $_ -cmatch '^Candidate-Commit:' })
    if ($header.Count -ne 1 -or $header[0] -cnotmatch '^Candidate-Commit: ([0-9a-f]{40})$') { throw 'Missing candidate commit' }
    $commit = $Matches[1]
    $folder = Split-Path (Resolve-Path -LiteralPath $ZipExe).Path -Parent
    $payload = @(Import-Csv "$candidate/Payload.csv" -Encoding UTF8)
    if ($payload.Path -notcontains (Split-Path $ZipExe -Leaf) -or (Split-Path $ZipExe -Leaf) -ne 'PetitPlanetFpsUnlocker.exe') { throw 'Unknown ZIP executable' }
    foreach ($row in $payload) {
        if ((Get-FileHash -LiteralPath "$folder/$($row.Path)").Hash -ne $row.SHA256) { throw 'Extracted payload mismatch' }
    }
    return @{
        Commit=$commit
        'v3-ZIP'=$files['PetitPlanetFpsUnlocker-v1.0.4-v3-x64.zip']
        'v3-Lite'=$files[(Split-Path $LiteExe -Leaf)]
    }
}

function Set-OfflineSource($file,$source) {
    $rows = @(Import-Csv -LiteralPath $file)
    foreach ($row in $rows) {
        $channel = if ($row.Group -in 'ZeroUIA','HighUIA') { 'v3-ZIP' } else { $row.Variant }
        if ($channel -notin 'v3-ZIP','v3-Lite') { throw 'Unknown sample channel' }
        $row | Add-Member NoteProperty Collector PerfProbeR2
        $row | Add-Member NoteProperty SourceCommit $source.Commit
        $row | Add-Member NoteProperty ArtifactSHA256 $source[$channel]
        $row | Add-Member NoteProperty CollectionMode offline
    }
    $rows | Export-Csv -LiteralPath $file -NoTypeInformation -Encoding UTF8
}
