# Isolated installer matrix covering I01-I07 (including P1 orphan-registration safe reinstall).
# Uses ONLY a disposable AppId/SetupMutex/AppMutex wrapper. NEVER accesses the real host AppId.
# Pure ASCII script (using Unicode escapes for localized strings) for reliable Windows PowerShell 5.1 execution.
param(
    [switch]$DisposableVm,
    [Parameter(Mandatory)][string]$RepoRoot,
    [Parameter(Mandatory)][string]$Iscc,
    [Parameter(Mandatory)][string]$CandidateDir,
    [string]$V1CandDir,
    [string]$V2CandDir,
    [string]$C01CandDir,
    [string]$AltDrive = 'D:\',
    [switch]$Strict,
    [string]$LogOut
)
if (!$DisposableVm) { throw 'Run only inside a disposable VM snapshot with -DisposableVm.' }
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
. "$PSScriptRoot/ExportInstaller.ps1"
. (Join-Path $RepoRoot 'scripts/version.ps1')
Add-Type -AssemblyName System.IO.Compression.FileSystem, UIAutomationClient, UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class InstUi {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageW(IntPtr h, uint m, IntPtr wp, string lp);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool SetWindowTextW(IntPtr h, string lp);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool GetVolumeNameForVolumeMountPointW(string lpszVolumeMountPoint, StringBuilder lpszVolumeName, uint cchBufferLength);
    public static string GetVolumeId(string root) {
        if (string.IsNullOrWhiteSpace(root)) return string.Empty;
        if (!root.EndsWith("\\")) root += "\\";
        var sb = new StringBuilder(64);
        return GetVolumeNameForVolumeMountPointW(root, sb, (uint)sb.Capacity) ? sb.ToString() : string.Empty;
    }
}
'@

function Unesc([string]$s) { return [regex]::Unescape($s) }
function Assert-Case([bool]$cond, [string]$name, [string]$detail = '') {
    if (-not $cond) { throw "FAIL $name$(if($detail){' :: ' + $detail})" }
    $msg = "PASS $name$(if($detail){' :: ' + $detail})"
    Write-Host $msg
    [void]$script:logLines.Add($msg)
}
function Info([string]$msg) {
    Write-Host $msg
    [void]$script:logLines.Add($msg)
}
function Record-Blocked([string]$caseName, [string]$reason) {
    $msg = "BLOCKED $caseName :: $reason"
    Write-Warning $msg
    [void]$script:logLines.Add($msg)
    [void]$script:blockedCases.Add($msg)
}

$script:logLines = New-Object 'System.Collections.Generic.List[string]'
$script:blockedCases = New-Object 'System.Collections.Generic.List[string]'
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$tempId = [Guid]::NewGuid().ToString('D').ToUpperInvariant()
$regPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{$tempId}_is1"
$uninstParent = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall'
$work = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ('pp-instmat-' + [Guid]::NewGuid().ToString('N'))) -Force
$workVolId = [InstUi]::GetVolumeId([IO.Path]::GetPathRoot($work.FullName))
$altVolId = if ($AltDrive -and (Test-Path -LiteralPath $AltDrive)) { [InstUi]::GetVolumeId($AltDrive) } else { '' }
$altReady = ($AltDrive -and (Test-Path -LiteralPath $AltDrive) -and
    ((New-Object IO.DriveInfo($AltDrive)).DriveType -eq [IO.DriveType]::Fixed) -and
    -not [string]::IsNullOrEmpty($workVolId) -and -not [string]::IsNullOrEmpty($altVolId) -and
    ($workVolId -ine $altVolId))
if (-not $altReady) {
    Record-Blocked 'CrossVolumeSetup' "AltDrive '$AltDrive' is not a distinct fixed NTFS volume (workVol='$workVolId', altVol='$altVolId')"
}
$altRoot = if ($altReady) { Join-Path $AltDrive ('pp-instmat-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)) } else { $null }
if ($altRoot) { New-Item -ItemType Directory -Path $altRoot -Force | Out-Null }
$lockedDirs = New-Object 'System.Collections.Generic.List[string]'
$isoStartLnk = $null

function Get-IsoUninstallCount {
    $cnt = 0
    if (Test-Path -LiteralPath $uninstParent) {
        Get-ChildItem -LiteralPath $uninstParent -ErrorAction SilentlyContinue | ForEach-Object {
            if ($_.PSChildName -eq "{$tempId}_is1") { $cnt++ }
        }
    }
    return $cnt
}

function Unlock-AllDirs {
    foreach ($d in $script:lockedDirs) {
        try {
            if (Test-Path -LiteralPath $d) {
                $acl = Get-Acl -LiteralPath $d
                $me = [Security.Principal.WindowsIdentity]::GetCurrent().Name
                $rules = @($acl.Access | Where-Object { $_.IdentityReference.Value -eq $me -and $_.AccessControlType -eq 'Deny' })
                foreach ($rule in $rules) { [void]$acl.RemoveAccessRule($rule) }
                Set-Acl -LiteralPath $d -AclObject $acl
            }
        } catch {}
    }
    $script:lockedDirs.Clear()
}

function Clean-Iso {
    Unlock-AllDirs
    if (Test-Path -LiteralPath $regPath) {
        # Never execute a path obtained from registration. All samples belong to our temporary roots.
        Remove-Item -LiteralPath $regPath -Force -ErrorAction SilentlyContinue
    }
}

function New-IsoSetup([string]$label, [string]$candDir, [string]$issPath, [string]$rtPath, [string]$setupVer, [string]$round = '') {
    $stage = Join-Path $work "stage-$label"
    $zipFilter = if ($round) { "*-v$round-x64.zip" } else { "*-x64.zip" }
    $zipName = (Get-ChildItem -LiteralPath $candDir -Filter $zipFilter | Select-Object -First 1).FullName
    if (-not $zipName) { throw "Missing $zipFilter ZIP in $candDir" }
    [IO.Compression.ZipFile]::ExtractToDirectory($zipName, $stage)
    $helper = Join-Path $work "RuntimeCheck-$label.exe"
    & $csc /nologo /platform:x64 /target:winexe /optimize+ "/out:$helper" $rtPath
    if ($LASTEXITCODE -ne 0) { throw "csc failed for $label" }
    $payloadCsv = Join-Path $candDir 'Payload.csv'
    $rows = if (Test-Path -LiteralPath $payloadCsv) {
        Import-Csv $payloadCsv -Encoding UTF8
    } else {
        Get-ChildItem -LiteralPath $stage -Recurse -File | ForEach-Object {
            [pscustomobject]@{
                Path = $_.FullName.Substring($stage.Length + 1).Replace('\', '/')
                Bytes = $_.Length
                SHA256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
            }
        } | Sort-Object Path
    }
    $man = Join-Path $work "man-$label.txt"
    [IO.File]::WriteAllText($man, (($rows | ForEach-Object { "$($_.SHA256.ToLowerInvariant())  $($_.Path.Replace('/','\'))" }) -join "`r`n") + "`r`n", [Text.UTF8Encoding]::new($true))
    $iss = [IO.File]::ReadAllText($issPath, [Text.Encoding]::UTF8)
    $iss = $iss.Replace('#define Identity "5AE36283-B01D-4DEF-8C19-6139730E0D85"', "#define Identity `"$tempId`"")
    if (!$iss.Contains("#define Identity `"$tempId`"") -or $iss.Contains('5AE36283-B01D-4DEF-8C19-6139730E0D85')) { throw 'AppId isolation failed' }
    $iss = $iss.Replace('PetitPlanetFpsUnlocker_104_Setup', "PP_IMAT_Setup_$tempId")
    $iss = $iss.Replace('PetitPlanetFpsUnlocker_SingleInstance_Mutex', "PP_IMAT_App_$tempId")
    $iss = $iss.Replace('SetupIconFile=..\src\WinUI\Assets\Farm.ico', "SetupIconFile=$RepoRoot\src\WinUI\Assets\Farm.ico")
    $iss = $iss.Replace('MessagesFile: "Languages\', "MessagesFile: `"$RepoRoot\installer\Languages\")
    # Use a disposable Start Menu shortcut name and suppress Finish auto-launch (so tests control launching under --offline-ui-test).
    $iss = $iss.Replace('{userprograms}\{#Product}', "{userprograms}\PP-IsoTest-$tempId")
    $iss = $iss.Replace('{userdesktop}\{#Product}', "{userdesktop}\PP-IsoTest-$tempId")
    $iss = $iss.Replace('Filename: "{app}\{#Product}.exe"; Description: "{cm:LaunchProgram,{#Product}}"; Flags: postinstall nowait skipifsilent runasoriginaluser', '; postinstall launch suppressed in isolated test wrapper')
    $isoIss = Join-Path $work "iso-$label.iss"
    [IO.File]::WriteAllText($isoIss, $iss, [Text.UTF8Encoding]::new($true))
    $out = New-Item -ItemType Directory -Path (Join-Path $work "out-$label") -Force
    $isccArgs = @('/Q', "/DHelper=$helper", "/DManifest=$man", "/DStage=$stage", "/DVersion=$setupVer")
    if ($round) { $isccArgs += "/DRound=$round" }
    $isccArgs += @("/O$($out.FullName)", $isoIss)
    & $iscc @isccArgs
    if ($LASTEXITCODE -ne 0) { throw "ISCC failed for $label" }
    return @{
        Exe = (Get-ChildItem -LiteralPath $out.FullName -Filter '*.exe' | Select-Object -First 1).FullName
        Helper = $helper
        Stage = $stage
        Rows = $rows
    }
}

function Invoke-Rt([string]$helper, [string[]]$rtArgs) {
    $psi = New-Object Diagnostics.ProcessStartInfo
    $psi.FileName = $helper
    $psi.Arguments = (($rtArgs | ForEach-Object {
        $a = $_
        $bs = 0
        for ($i = $a.Length - 1; $i -ge 0 -and $a[$i] -eq '\'; $i--) { $bs++ }
        '"' + $a + ('\' * $bs) + '"'
    }) -join ' ')
    $psi.WorkingDirectory = Split-Path -Parent $helper
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $p = [Diagnostics.Process]::Start($psi)
    [void]$p.WaitForExit(10000)
    $code = $p.ExitCode
    $p.Dispose()
    return $code
}

function Get-ProcTreeIds([int]$rootPid) {
    $ids = New-Object 'System.Collections.Generic.HashSet[int]'
    [void]$ids.Add($rootPid)
    try {
        $all = Get-CimInstance Win32_Process -Property ProcessId, ParentProcessId -ErrorAction SilentlyContinue
        $added = $true
        while ($added) {
            $added = $false
            foreach ($pr in $all) {
                if ($ids.Contains([int]$pr.ParentProcessId) -and $ids.Add([int]$pr.ProcessId)) {
                    $added = $true
                }
            }
        }
    } catch {}
    return $ids
}

function Wait-TopWindow([int]$targetPid, [string]$classFilter, [int]$timeoutMs = 10000) {
    $deadline = (Get-Date).AddMilliseconds($timeoutMs)
    $root = [Windows.Automation.AutomationElement]::RootElement
    while ((Get-Date) -lt $deadline) {
        $pids = Get-ProcTreeIds $targetPid
        $allWins = $root.FindAll([Windows.Automation.TreeScope]::Children, [Windows.Automation.Condition]::TrueCondition)
        foreach ($w in $allWins) {
            try {
                if (-not $pids.Contains([int]$w.Current.ProcessId)) { continue }
                if (-not $classFilter -or $w.Current.ClassName -match $classFilter) { return $w }
            } catch {}
        }
        Start-Sleep -Milliseconds 120
    }
    return $null
}

function Find-BtnByName([Windows.Automation.AutomationElement]$win, [string]$nameRegex) {
    $els = $win.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition)
    foreach ($b in $els) {
        try {
            $cls = $b.Current.ClassName
            if (($b.Current.ControlType -eq [Windows.Automation.ControlType]::Button -or $cls -eq 'TNewButton' -or $cls -eq 'Button') -and $b.Current.Name -match $nameRegex) {
                return $b
            }
        } catch {}
    }
    return $null
}

function Click-Btn([Windows.Automation.AutomationElement]$btn) {
    $pat = $null
    if ($btn.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern, [ref]$pat)) { $pat.Invoke() }
    elseif ($btn.Current.NativeWindowHandle -ne 0) { [void][InstUi]::PostMessageW([IntPtr]$btn.Current.NativeWindowHandle, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero) }
    else { throw "Button '$($btn.Current.Name)' has no InvokePattern or HWND" }
}

function Assert-PayloadExact([string]$targetDir, [object[]]$payloadRows, [string]$ctx) {
    foreach ($pr in $payloadRows) {
        $fp = Join-Path $targetDir ($pr.Path.Replace('/', '\'))
        if (-not (Test-Path -LiteralPath $fp -PathType Leaf)) { throw "FAIL $ctx missing file $($pr.Path)" }
        $fi = Get-Item -LiteralPath $fp
        $h = (Get-FileHash -LiteralPath $fp -Algorithm SHA256).Hash.ToUpperInvariant()
        if ($fi.Length -ne [int64]$pr.Bytes -or $h -cne $pr.SHA256.ToUpperInvariant()) {
            throw "FAIL $ctx hash/size mismatch on $($pr.Path)"
        }
    }
    Assert-Case $true "$ctx payload exact ($($payloadRows.Count)/$($payloadRows.Count))"
}

function Drive-InteractiveRecoveryInstall([string]$setupExe, [string]$targetDir, [string]$lang, [string]$confirmAction, [scriptblock]$midWizardHook = $null, [bool]$testBack = $false) {
    $logFile = Join-Path $work ('inter-' + [Guid]::NewGuid().ToString('N').Substring(0,8) + '.log')
    $argList = @("/LANG=$lang", "/DIR=`"$targetDir`"", "/LOG=`"$logFile`"")
    $p = Start-Process -FilePath $setupExe -ArgumentList $argList -PassThru
    try {
        # Step 1: TaskDialogMsgBox for missing/empty orphan confirmation (TTaskDialogForm or #32770)
        $dlg = Wait-TopWindow $p.Id '^(TTaskDialogForm|#32770)$' 10000
        if (-not $dlg) {
            if ($p.HasExited) { return @{ ExitCode=$p.ExitCode; Log=$logFile; SawDialog=$false } }
            throw "Timed out waiting for recovery TaskDialogMsgBox (pid=$($p.Id))"
        }
        if ($confirmAction -eq 'Cancel') {
            $cancelBtn = Find-BtnByName $dlg ('^(' + (Unesc '\u53d6\u6d88') + '|Cancel|' + (Unesc '\u30ad\u30e3\u30f3\u30bb\u30eb') + '|' + (Unesc '\ucde8\uc18c') + ')$')
            if (-not $cancelBtn) {
                $btns = ($dlg.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition) | ForEach-Object { "$($_.Current.ClassName):$($_.Current.Name)" }) -join ','
                throw "Missing Cancel button on recovery dialog (els=[$btns])"
            }
            Click-Btn $cancelBtn
            [void]$p.WaitForExit(10000)
            return @{ ExitCode=$p.ExitCode; Log=$logFile; SawDialog=$true }
        }
        $reinstBtn = Find-BtnByName $dlg ('^(' + (Unesc '\u91cd\u65b0\u5b89\u88c5') + '|' + (Unesc '\u91cd\u65b0\u5b89\u88dd') + '|Reinstall|' + (Unesc '\u518d\u30a4\u30f3\u30b9\u30c8\u30fc\u30eb') + '|' + (Unesc '\ub2e4\uc2dc \uc124\uce58') + ')$')
        if (-not $reinstBtn) {
            $btns = ($dlg.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition) | ForEach-Object { "$($_.Current.ClassName):$($_.Current.Name)" }) -join ','
            throw "Missing Reinstall button on recovery dialog (els=[$btns])"
        }
        Click-Btn $reinstBtn

        # Step 2: Wizard form (Welcome -> SelectDir -> Ready -> Install -> Finish)
        $wiz = Wait-TopWindow $p.Id '^TWizardForm$' 10000
        if (-not $wiz) { throw "Timed out waiting for TWizardForm" }
        Start-Sleep -Milliseconds 300
        $nextRx = (Unesc '\u4e0b\u4e00\u6b65') + '|Next'
        $backRx = (Unesc '\u4e0a\u4e00\u6b65') + '|Back'
        $instRx = (Unesc '\u5b89\u88c5') + '|Install'
        $finRx  = (Unesc '\u5b8c\u6210') + '|Finish'

        $btnNext = Find-BtnByName $wiz $nextRx
        if (-not $btnNext) { throw "Missing Next button on Welcome" }
        Click-Btn $btnNext
        Start-Sleep -Milliseconds 350

        if ($testBack) {
            $btnBack = Find-BtnByName $wiz $backRx
            if ($btnBack) {
                Click-Btn $btnBack
                Start-Sleep -Milliseconds 300
                $btnNext = Find-BtnByName $wiz $nextRx
                Click-Btn $btnNext
                Start-Sleep -Milliseconds 350
            }
        }

        if ($midWizardHook) { & $midWizardHook $wiz $p }

        # Click Next on SelectDir (or detect error dialog if StateChanged / DestRejected — may be top-level or owned child)
        $btnNext = Find-BtnByName $wiz $nextRx
        if ($btnNext) { Click-Btn $btnNext; Start-Sleep -Milliseconds 450 }
        $errDlg = Wait-TopWindow $p.Id '^(TTaskDialogForm|#32770)$' 2500
        if (-not $errDlg) {
            $inlineOk = Find-BtnByName $wiz ('^(OK|' + (Unesc '\u786e\u5b9a') + ')$')
            if ($inlineOk) { $errDlg = $wiz }
        }
        if ($errDlg) {
            $txt = ($errDlg.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.ClassName -match 'Static|Text' } | ForEach-Object { $_.Current.Name }) -join ' '
            $okBtn = Find-BtnByName $errDlg ('^(OK|' + (Unesc '\u786e\u5b9a') + ')$')
            if ($okBtn) { Click-Btn $okBtn; Start-Sleep -Milliseconds 300 }
            $cancelBtn2 = Find-BtnByName $wiz ('^(' + (Unesc '\u53d6\u6d88') + '|Cancel)$')
            if ($cancelBtn2) { Click-Btn $cancelBtn2; Start-Sleep -Milliseconds 300 }
            $exitDlg = Wait-TopWindow $p.Id '^(TTaskDialogForm|#32770)$' 2000
            if (-not $exitDlg) {
                $inlineYes = Find-BtnByName $wiz ('^(' + (Unesc '\u662f') + '|Yes)')
                if ($inlineYes) { $exitDlg = $wiz }
            }
            if ($exitDlg) {
                $yesBtn = Find-BtnByName $exitDlg ('^(' + (Unesc '\u662f') + '|Yes)')
                if ($yesBtn) { Click-Btn $yesBtn; Start-Sleep -Milliseconds 300 }
            }
            [void]$p.WaitForExit(10000)
            return @{ ExitCode=$p.ExitCode; Log=$logFile; SawDialog=$true; ErrorText=$txt }
        }

        # SelectTasks (optional) -> Ready -> Install
        $btnInst = Find-BtnByName $wiz $instRx
        if (-not $btnInst) {
            $btnTasksNext = Find-BtnByName $wiz $nextRx
            if ($btnTasksNext) { Click-Btn $btnTasksNext; Start-Sleep -Milliseconds 350 }
            $btnInst = Find-BtnByName $wiz $instRx
        }
        if (-not $btnInst) {
            $allB = ($wiz.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.ClassName -match 'Button' } | ForEach-Object { "$($_.Current.ClassName):$($_.Current.Name)" }) -join ','
            throw "Missing Install button on Ready page (buttons=[$allB])"
        }
        Click-Btn $btnInst

        # Wait for Finish button (up to 60s)
        $deadline = (Get-Date).AddSeconds(60)
        $btnFin = $null
        while ((Get-Date) -lt $deadline) {
            if ($p.HasExited) { break }
            $btnFin = Find-BtnByName $wiz $finRx
            if ($btnFin -and $btnFin.Current.IsEnabled) {
                # Uncheck "Launch program" checkbox (BM_SETCHECK=0x00F1, BST_UNCHECKED=0) via WM/Invoke
                $chks = $wiz.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition)
                foreach ($ch in $chks) {
                    try {
                        if ($ch.Current.ClassName -eq 'TNewCheckBox' -or $ch.Current.ClassName -eq 'TNewCheckListBox' -or $ch.Current.ControlType -eq [Windows.Automation.ControlType]::CheckBox) {
                            if ($ch.Current.Name -match (Unesc '\u8fd0\u884c|Launch|Run')) {
                                $tp = $null
                                if ($ch.TryGetCurrentPattern([Windows.Automation.TogglePattern]::Pattern, [ref]$tp)) {
                                    if ($tp.Current.ToggleState -eq 'On') { $tp.Toggle() }
                                } elseif ($ch.Current.NativeWindowHandle -ne 0) {
                                    [void][InstUi]::PostMessageW([IntPtr]$ch.Current.NativeWindowHandle, 0x00F1, [IntPtr]::Zero, [IntPtr]::Zero)
                                }
                            }
                        }
                    } catch {}
                }
                Start-Sleep -Milliseconds 150
                Click-Btn $btnFin
                break
            }
            Start-Sleep -Milliseconds 250
        }
        if (-not $p.WaitForExit(15000)) { $p.Kill(); throw "Wizard did not exit after Finish" }
        return @{ ExitCode=$p.ExitCode; Log=$logFile; SawDialog=$true; ErrorText='' }
    } finally {
        if ($p -and -not $p.HasExited) { try { $p.Kill(); [void]$p.WaitForExit(3000) } catch {} }
        if ($p) { $p.Dispose() }
    }
}

try {
    $isoStartLnk = Join-Path ([Environment]::GetFolderPath('Programs')) "PP-IsoTest-$tempId.lnk"
    $r2Iss = Join-Path $RepoRoot 'installer\PetitPlanetFpsUnlocker.iss'
    $r2Rt  = Join-Path $RepoRoot 'installer\RuntimeCheck.cs'
    $r2 = New-IsoSetup 'current' $CandidateDir $r2Iss $r2Rt $version ''
    Info "Built isolated current setup ($displayVersion): $($r2.Exe)"

    $v1 = $null; $v2 = $null; $c01 = $null
    if ($V1CandDir -and (Test-Path -LiteralPath $V1CandDir)) {
        $v1Iss, $v1Rt = Export-InstallerInput $RepoRoot $work 'c0448b3'
        $v1 = New-IsoSetup 'v1' $V1CandDir $v1Iss $v1Rt '1.0.4' '1'
    }
    if ($V2CandDir -and (Test-Path -LiteralPath $V2CandDir)) {
        $v2Iss, $v2Rt = Export-InstallerInput $RepoRoot $work 'ba07761'
        $v2 = New-IsoSetup 'v2' $V2CandDir $v2Iss $v2Rt '1.0.4' '2'
    }
    if ($C01CandDir -and (Test-Path -LiteralPath $C01CandDir)) {
        $c01Iss, $c01Rt = Export-InstallerInput $RepoRoot $work 'c01aa5f'
        $c01 = New-IsoSetup 'c01' $C01CandDir $c01Iss $c01Rt '1.0.4' '3'
    }

    # --- Direct RuntimeCheck.exe classification matrix (supports I04, I05) ---
    $rtProbeDir = Join-Path $work 'rt-probe'
    New-Item -ItemType Directory -Path $rtProbeDir -Force | Out-Null
    Copy-Item $r2.Helper (Join-Path $rtProbeDir 'RuntimeCheck.exe')
    Copy-Item (Join-Path $r2.Stage 'Microsoft.WindowsAppRuntime.Bootstrap.dll') $rtProbeDir
    Copy-Item (Join-Path $r2.Stage 'PetitPlanetFpsUnlocker.runtimeconfig.json') $rtProbeDir
    $rtExe = Join-Path $rtProbeDir 'RuntimeCheck.exe'
    Assert-Case ((Invoke-Rt $rtExe @('desktop')) -eq 0 -and (Invoke-Rt $rtExe @('app')) -eq 0) 'RT-Prereqs host .NET Core + WASDK return 0'

    # I04 classifications
    $dEmpty = New-Item -ItemType Directory (Join-Path $work 'case-empty') -Force
    $dNoExe = New-Item -ItemType Directory (Join-Path $work 'case-noexe') -Force
    [IO.File]::WriteAllText((Join-Path $dNoExe.FullName 'unins000.dat'), 'sentinel-dat')
    $dNoDat = New-Item -ItemType Directory (Join-Path $work 'case-nodat') -Force
    [IO.File]::WriteAllText((Join-Path $dNoDat.FullName 'PetitPlanetFpsUnlocker.exe'), 'sentinel-exe')
    $dUserOnly = New-Item -ItemType Directory (Join-Path $work 'case-useronly') -Force
    [IO.File]::WriteAllText((Join-Path $dUserOnly.FullName 'config.ini'), 'TargetFps=165')
    $dHiddenOnly = New-Item -ItemType Directory (Join-Path $work 'case-hiddenonly') -Force
    $hf = Join-Path $dHiddenOnly.FullName 'secret.txt'
    [IO.File]::WriteAllText($hf, 'hidden')
    (Get-Item -LiteralPath $hf).Attributes = 'Hidden'
    $dFileAtLoc = Join-Path $work 'case-fileatloc'
    [IO.File]::WriteAllText($dFileAtLoc, 'not-a-dir')
    $dMissing = Join-Path $work 'case-missing'
    $dValid = New-Item -ItemType Directory (Join-Path $work 'case-valid') -Force
    [IO.File]::WriteAllText((Join-Path $dValid.FullName 'PetitPlanetFpsUnlocker.exe'), 'exe')
    [IO.File]::WriteAllText((Join-Path $dValid.FullName 'unins000.dat'), 'dat')
    [IO.File]::WriteAllText((Join-Path $dValid.FullName 'unins000.exe'), 'uninstaller')
    $dDatIsDir = New-Item -ItemType Directory (Join-Path $work 'case-datisdir') -Force
    [IO.File]::WriteAllText((Join-Path $dDatIsDir.FullName 'PetitPlanetFpsUnlocker.exe'), 'exe')
    New-Item -ItemType Directory (Join-Path $dDatIsDir.FullName 'unins000.dat') -Force | Out-Null

    Assert-Case ((Invoke-Rt $rtExe @('inspect-prev', $dValid.FullName)) -eq 30) 'I04 inspect-prev valid -> 30'
    Assert-Case ((Invoke-Rt $rtExe @('inspect-prev', $dValid.FullName, 'unins000')) -eq 30) 'I04 M02 inspect-prev matching unins000 stem -> 30'
    Assert-Case ((Invoke-Rt $rtExe @('inspect-prev', $dValid.FullName, 'unins001')) -eq 33) 'I04 M02 inspect-prev mismatched unins001 stem -> 33'
    Assert-Case ((Invoke-Rt $rtExe @('upgrade', $dValid.FullName, 'unins001')) -eq 47) 'I04 M02 upgrade mismatched unins001 stem -> 47'
    Assert-Case ((Invoke-Rt $rtExe @('inspect-prev', $dValid.FullName, 'uninsABC')) -eq 38) 'I04 M02 inspect-prev malformed stem -> 38'
    Assert-Case ((Invoke-Rt $rtExe @('inspect-prev', $dMissing)) -eq 31) 'I04 inspect-prev missing -> 31'
    Assert-Case ((Invoke-Rt $rtExe @('inspect-prev', $dEmpty.FullName)) -eq 32) 'I04 inspect-prev empty -> 32'
    Assert-Case ((Invoke-Rt $rtExe @('inspect-prev', $dNoExe.FullName)) -eq 33) 'I04 inspect-prev missing EXE -> 33'
    Assert-Case ((Invoke-Rt $rtExe @('inspect-prev', $dNoDat.FullName)) -eq 33) 'I04 inspect-prev missing unins*.dat -> 33'
    Assert-Case ((Invoke-Rt $rtExe @('inspect-prev', $dUserOnly.FullName)) -eq 33) 'I04 inspect-prev user-file-only -> 33'
    Assert-Case ((Invoke-Rt $rtExe @('inspect-prev', $dHiddenOnly.FullName)) -eq 33) 'I04 inspect-prev hidden-file-only -> 33'
    Assert-Case ((Invoke-Rt $rtExe @('inspect-prev', $dFileAtLoc)) -eq 33) 'I04 inspect-prev regular file at InstallLocation -> 33'
    Assert-Case ((Invoke-Rt $rtExe @('inspect-prev', $dDatIsDir.FullName)) -eq 33) 'I04 inspect-prev unins000.dat directory spoof -> 33'

    # I05 classifications: offline drive, access denied, reparse (valid + dangling), game dir, non-empty fresh, bad syntax
    $offlineDrive = ('Z:\', 'Y:\', 'X:\', 'Q:\', 'W:\') | Where-Object { -not (Test-Path -LiteralPath $_) } | Select-Object -First 1
    if ($offlineDrive) {
        Assert-Case ((Invoke-Rt $rtExe @('inspect-prev', ($offlineDrive + 'NoSuch\App'))) -eq 34) "I05 inspect-prev offline drive $offlineDrive -> 34"
        Assert-Case ((Invoke-Rt $rtExe @('fresh', ($offlineDrive + 'NoSuch\App'))) -eq 42) "I05 fresh offline drive $offlineDrive -> 42"
    }
    $dRepTarget = New-Item -ItemType Directory (Join-Path $work 'case-reptarget') -Force
    $dJunc = Join-Path $work 'case-junc'
    cmd /c "mklink /J `"$dJunc`" `"$($dRepTarget.FullName)`"" | Out-Null
    $dDangleTarget = Join-Path $work 'case-dangletarget'
    New-Item -ItemType Directory -Path $dDangleTarget -Force | Out-Null
    $dDangle = Join-Path $work 'case-dangle'
    cmd /c "mklink /J `"$dDangle`" `"$dDangleTarget`"" | Out-Null
    Remove-Item -LiteralPath $dDangleTarget -Force
    Assert-Case ((Invoke-Rt $rtExe @('inspect-prev', $dJunc)) -eq 37) 'I05 inspect-prev junction -> 37'
    Assert-Case ((Invoke-Rt $rtExe @('inspect-prev', $dDangle)) -eq 37) 'I05 inspect-prev dangling junction -> 37'
    Assert-Case ((Invoke-Rt $rtExe @('fresh', $dJunc)) -eq 44) 'I05 fresh junction -> 44'
    Assert-Case ((Invoke-Rt $rtExe @('fresh', (Join-Path $dJunc 'sub'))) -eq 44) 'I05 fresh under junction ancestor -> 44'

    $dGame = New-Item -ItemType Directory (Join-Path $work 'case-game') -Force
    [IO.File]::WriteAllText((Join-Path $dGame.FullName 'PetitPlanet.exe'), 'dummy')
    Assert-Case ((Invoke-Rt $rtExe @('inspect-prev', $dGame.FullName)) -eq 36) 'I05 inspect-prev game dir -> 36'
    Assert-Case ((Invoke-Rt $rtExe @('fresh', $dGame.FullName)) -eq 45) 'I05 fresh game dir -> 45'
    Assert-Case ((Invoke-Rt $rtExe @('fresh', (Join-Path $dGame.FullName 'sub'))) -eq 45) 'I05 fresh game subfolder -> 45'
    Assert-Case ((Invoke-Rt $rtExe @('fresh', $dUserOnly.FullName)) -eq 46) 'I05 fresh non-empty -> 46'
    Assert-Case ((Invoke-Rt $rtExe @('fresh', 'C:\')) -eq 41) 'I05 fresh drive root -> 41'
    Assert-Case ((Invoke-Rt $rtExe @('fresh', '\\server\share\App')) -eq 41) 'I05 fresh UNC -> 41'
    Assert-Case ((Invoke-Rt $rtExe @('fresh', (Join-Path $work 'bad. '))) -eq 41) 'I05 fresh trailing space -> 41'
    Assert-Case ((Invoke-Rt $rtExe @('bogus-cmd')) -eq 12) 'I05 unknown helper command -> 12'

    # Access denied parent (Deny ListDirectory + CreateFiles)
    $dLocked = New-Item -ItemType Directory (Join-Path $work 'case-locked') -Force
    $me = [Security.Principal.WindowsIdentity]::GetCurrent().Name
    $acl = Get-Acl -LiteralPath $dLocked.FullName
    $denyRule = New-Object Security.AccessControl.FileSystemAccessRule($me, 'ListDirectory, CreateFiles', 'ContainerInherit, ObjectInherit', 'None', 'Deny')
    $acl.AddAccessRule($denyRule)
    Set-Acl -LiteralPath $dLocked.FullName -AclObject $acl
    [void]$script:lockedDirs.Add($dLocked.FullName)
    $lockedChild = Join-Path $dLocked.FullName 'MissingChild'
    $rcLockPrev = Invoke-Rt $rtExe @('inspect-prev', $lockedChild)
    $rcLockFresh = Invoke-Rt $rtExe @('fresh', $lockedChild)
    Assert-Case ($rcLockPrev -eq 35) "I05 inspect-prev under denied parent -> 35 (got $rcLockPrev)"
    Assert-Case ($rcLockFresh -eq 43) "I05 fresh under denied parent -> 43 (got $rcLockFresh)"
    Unlock-AllDirs

    # --- I01: Fresh install -> normal uninstall -> reinstall (no recovery prompt) ---
    Info '=== I01: Fresh -> Uninstall -> Reinstall ==='
    $dirI01 = Join-Path $work 'I01-App'
    $p = Start-Process $r2.Exe -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/DIR=`"$dirI01`"" -Wait -PassThru
    Assert-Case ($p.ExitCode -eq 0 -and (Get-IsoUninstallCount) -eq 1) "I01 fresh install exit=$($p.ExitCode) regCount=$(Get-IsoUninstallCount)"
    $reg01 = Get-ItemProperty $regPath
    Assert-Case ($reg01.DisplayName -ceq "PetitPlanetFpsUnlocker · $displayVersion" -and $reg01.DisplayVersion -ceq $displayVersion) "I01 reg DisplayName='$($reg01.DisplayName)' DisplayVersion='$($reg01.DisplayVersion)'"
    $u = Start-Process (Join-Path $dirI01 'unins000.exe') -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART' -Wait -PassThru
    Start-Sleep -Milliseconds 800
    Assert-Case ($u.ExitCode -eq 0 -and -not (Test-Path $regPath)) "I01 normal uninstall removes registration (exit=$($u.ExitCode))"
    $logI01Re = Join-Path $work 'i01-re.log'
    $p = Start-Process $r2.Exe -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/DIR=`"$dirI01`"", "/LOG=`"$logI01Re`"" -Wait -PassThru
    $logTxt = [IO.File]::ReadAllText($logI01Re)
    Assert-Case ($p.ExitCode -eq 0 -and $logTxt -match 'prevState=PrevMissing|prevState=\(0\)|regExists=0' -and $logTxt -notmatch 'RecoveryConfirmed|SilentOrphan') "I01 reinstall cleanly without recovery prompt (exit=$($p.ExitCode))"
    Assert-PayloadExact $dirI01 $r2.Rows 'I01-reinstall'
    Clean-Iso

    # --- I02: Complete v1->R2, v2->R2, c01->R2 upgrades + reverse downgrade block + obsolete manifest regressions ---
    Info '=== I02: Complete upgrades & downgrade blocks & manifest regressions ==='
    foreach ($prev in @(
        @{ Name='v1'; Obj=$v1; Ver='1.0.4 v1'; DowngradeCheck=$true },
        @{ Name='v2'; Obj=$v2; Ver='1.0.4 v2'; DowngradeCheck=$true },
        @{ Name='c01'; Obj=$c01; Ver='1.0.4 v3'; DowngradeCheck=$false }
    )) {
        if (-not $prev.Obj) { Record-Blocked "I02-$($prev.Name)" 'Historical candidate dir not provided'; continue }
        $dUp = Join-Path $work "I02-$($prev.Name)"
        $p = Start-Process $prev.Obj.Exe -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/DIR=`"$dUp`"" -Wait -PassThru
        Assert-Case ($p.ExitCode -eq 0) "I02 $($prev.Name) base install exit=$($p.ExitCode)"
        $sentinelPath = Join-Path $dUp 'config.ini'
        $sentinelBytes = [Text.UTF8Encoding]::new($false).GetBytes("TargetFps=144`r`nSentinel=$($prev.Name)`r`n")
        [IO.File]::WriteAllBytes($sentinelPath, $sentinelBytes)
        # Seed obsolete manifest regression files for v2->R2: no-hash, modified, read-only valid obsolete
        $obsModified = Join-Path $dUp 'obs-mod.txt'
        $obsNoHash = Join-Path $dUp 'obs-nohash.txt'
        $obsRO = Join-Path $dUp 'obs-ro.txt'
        if ($prev.Name -eq 'v2') {
            [IO.File]::WriteAllText($obsModified, 'user-modified-content')
            $origHashMod = (Get-FileHash -LiteralPath (Join-Path $dUp 'PetitPlanetFpsUnlocker.dll') -Algorithm SHA256).Hash.ToLowerInvariant()
            [IO.File]::WriteAllText($obsNoHash, 'no-hash-content')
            $roBytes = [Text.UTF8Encoding]::new($false).GetBytes('readonly-obsolete-exact')
            [IO.File]::WriteAllBytes($obsRO, $roBytes)
            $roHash = (Get-FileHash -LiteralPath $obsRO -Algorithm SHA256).Hash.ToLowerInvariant()
            (Get-Item -LiteralPath $obsRO).IsReadOnly = $true
            $manPath = Join-Path $dUp '.install-manifest.txt'
            $extraMan = "`r`n$origHashMod  obs-mod.txt`r`nobs-nohash.txt`r`n$roHash  obs-ro.txt`r`n"
            [IO.File]::AppendAllText($manPath, $extraMan, [Text.UTF8Encoding]::new($false))
        }
        $logUp = Join-Path $work "i02-up-$($prev.Name).log"
        $pUp = Start-Process $r2.Exe -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/LOG=`"$logUp`"" -Wait -PassThru
        Assert-Case ($pUp.ExitCode -eq 0 -and (Get-ItemProperty $regPath).DisplayVersion -ceq $displayVersion) "I02 $($prev.Name)->$displayVersion upgrade exit=$($pUp.ExitCode)"
        Assert-PayloadExact $dUp $r2.Rows "I02-$($prev.Name)-to-R2"
        $gotSent = [IO.File]::ReadAllBytes($sentinelPath)
        Assert-Case ([Convert]::ToBase64String($gotSent) -ceq [Convert]::ToBase64String($sentinelBytes)) "I02 $($prev.Name)->R2 sentinel preserved byte-exact"
        if ($prev.Name -eq 'v2') {
            Assert-Case (Test-Path -LiteralPath $obsModified) 'I02 obsolete modified file retained'
            Assert-Case (Test-Path -LiteralPath $obsNoHash) 'I02 obsolete no-hash file retained'
            Assert-Case (-not (Test-Path -LiteralPath $obsRO)) 'I02 obsolete read-only matching file retired cleanly'
            $wvLeft = @(Get-ChildItem -LiteralPath $dUp -Filter '*WebView2*').Count
            Assert-Case ($wvLeft -eq 0) "I02 v2->R2 retired obsolete WebView2 files (left=$wvLeft)"
        }
        if ($prev.DowngradeCheck) {
            $logDn = Join-Path $work "i02-dn-$($prev.Name).log"
            $pDn = Start-Process $prev.Obj.Exe -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/LOG=`"$logDn`"" -Wait -PassThru
            Assert-Case ($pDn.ExitCode -ne 0 -and (Get-ItemProperty $regPath).DisplayVersion -ceq $displayVersion) "I02 $displayVersion->$($prev.Name) downgrade rejected (exit=$($pDn.ExitCode))"
        }
        Clean-Iso
    }

    # --- I03: Orphan v1 -> original path, same-drive new path, cross-drive Chinese+spaces (with interactive confirm!) ---
    if (-not $v1) { Record-Blocked 'I03-I07' 'Historical v1 candidate dir not provided' }
    if ($v1) {
        Info '=== I03: Orphan v1 -> interactive safe reinstall (orig / same-drive / cross-drive) ==='
        $targets = @(
            @{ Name='orig'; UseOrig=$true; Path='' },
            @{ Name='same-drive'; UseOrig=$false; Path=(Join-Path $work 'I03-SameDrive New') }
        )
        if ($altRoot) {
            $targets += @{ Name='cross-drive'; UseOrig=$false; Path=(Join-Path $altRoot (Unesc '\u4e2d\u6587 \u7a7a\u683c R2')) }
        }
        foreach ($t in $targets) {
            $dOrig = Join-Path $work "I03-Orig-$($t.Name)"
            $dMoved = Join-Path $work "I03-Moved-$($t.Name)"
            $p = Start-Process $v1.Exe -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/DIR=`"$dOrig`"" -Wait -PassThru
            Assert-Case ($p.ExitCode -eq 0) "I03-$($t.Name) v1 install exit=0"
            Move-Item -LiteralPath $dOrig -Destination $dMoved
            # Silent must REFUSE with non-zero exit code without deleting reg!
            $logSil = Join-Path $work "i03-sil-$($t.Name).log"
            $pSil = Start-Process $r2.Exe -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/LOG=`"$logSil`"" -Wait -PassThru
            $silLogTxt = if (Test-Path -LiteralPath $logSil) { [IO.File]::ReadAllText($logSil) } else { '' }
            Assert-Case ($pSil.ExitCode -ne 0 -and $silLogTxt -match 'reason=SilentOrphan' -and (Test-Path -LiteralPath $regPath)) "I03-$($t.Name) silent orphan refused (exit=$($pSil.ExitCode), reason=SilentOrphan, reg intact)"

            $dest = if ($t.UseOrig) { $dOrig } else { $t.Path }
            $res = Drive-InteractiveRecoveryInstall $r2.Exe $dest 'zhCN' 'Reinstall' $null ($t.Name -eq 'cross-drive')
            Assert-Case ($res.SawDialog -and $res.ExitCode -eq 0) "I03-$($t.Name) interactive recovery reinstall exit=$($res.ExitCode)"
            Assert-Case ((Get-IsoUninstallCount) -eq 1) "I03-$($t.Name) exactly 1 uninstall registry entry"
            $rp = Get-ItemProperty $regPath
            $normLoc = $rp.InstallLocation.TrimEnd('\')
            $normDest = $dest.TrimEnd('\')
            Assert-Case ($normLoc -eq $normDest -and $rp.DisplayVersion -ceq $displayVersion -and $rp.UninstallString -like "*$normDest*unins000.exe*" -and $rp.DisplayIcon -like "*$normDest*PetitPlanetFpsUnlocker.exe*") "I03-$($t.Name) reg points to new target ($normLoc)"
            Assert-PayloadExact $dest $r2.Rows "I03-$($t.Name)"
            # Verify Start Menu shortcut target points to new location!
            $sh = New-Object -ComObject WScript.Shell
            $lnkTarget = $sh.CreateShortcut($isoStartLnk).TargetPath
            Assert-Case ($lnkTarget -eq (Join-Path $dest 'PetitPlanetFpsUnlocker.exe')) "I03-$($t.Name) shortcut target='$lnkTarget'"
            Remove-Item -LiteralPath $dMoved -Recurse -Force -ErrorAction SilentlyContinue
            Clean-Iso
        }
    }

    # --- I04: Empty dir, incomplete dir, renamed folder protect sentinel bytes ---
    if ($v1) {
        Info '=== I04: Empty old dir & incomplete old dir & renamed folder ==='
        $dEmp = Join-Path $work 'I04-EmpOrig'
        $dEmpMoved = Join-Path $work 'I04-EmpMoved'
        $p = Start-Process $v1.Exe -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/DIR=`"$dEmp`"" -Wait -PassThru
        Move-Item -LiteralPath $dEmp -Destination $dEmpMoved
        New-Item -ItemType Directory -Path $dEmp -Force | Out-Null
        $dEmpDest = Join-Path $work 'I04-EmpNew'
        $resEmp = Drive-InteractiveRecoveryInstall $r2.Exe $dEmpDest 'en' 'Reinstall'
        Assert-Case ($resEmp.SawDialog -and $resEmp.ExitCode -eq 0 -and (Test-Path -LiteralPath $dEmpDest)) "I04 empty old dir interactive reinstall (en) exit=$($resEmp.ExitCode)"
        Remove-Item -LiteralPath $dEmpMoved -Recurse -Force -ErrorAction SilentlyContinue
        Clean-Iso

        # Incomplete (missing EXE, sentinel retained byte-exact, Setup refuses with exit 22)
        $dInc = Join-Path $work 'I04-IncOrig'
        $p = Start-Process $v1.Exe -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/DIR=`"$dInc`"" -Wait -PassThru
        Remove-Item -LiteralPath (Join-Path $dInc 'PetitPlanetFpsUnlocker.exe') -Force
        $sentFile = Join-Path $dInc 'keep-me.txt'
        $sentB = [Text.UTF8Encoding]::new($false).GetBytes('do-not-touch-incomplete')
        [IO.File]::WriteAllBytes($sentFile, $sentB)
        $logInc = Join-Path $work 'i04-inc.log'
        $pInc = Start-Process $r2.Exe -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/LOG=`"$logInc`"" -Wait -PassThru
        $incLogTxt = if (Test-Path -LiteralPath $logInc) { [IO.File]::ReadAllText($logInc) } else { '' }
        Assert-Case ($pInc.ExitCode -ne 0 -and $incLogTxt -match 'reason=PrevBlocked:PrevIncomplete' -and (Test-Path -LiteralPath $regPath)) "I04 incomplete old dir refused (exit=$($pInc.ExitCode), reason=PrevBlocked:PrevIncomplete)"
        Assert-Case ([Convert]::ToBase64String([IO.File]::ReadAllBytes($sentFile)) -ceq [Convert]::ToBase64String($sentB)) 'I04 incomplete sentinel untouched byte-exact'
        Clean-Iso
        Remove-Item -LiteralPath $dInc -Recurse -Force -ErrorAction SilentlyContinue

        # Renamed folder: App -> App.old (sentinel untouched byte-exact; recovery refuses App.old and reinstalls to clean dir)
        $dRen = Join-Path $work 'I04-RenOrig'
        $dRenOld = Join-Path $work 'I04-RenOrig.old'
        $p = Start-Process $v1.Exe -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/DIR=`"$dRen`"" -Wait -PassThru
        $renSent = Join-Path $dRen 'ren-sentinel.txt'
        $renBytes = [Text.UTF8Encoding]::new($false).GetBytes('renamed-folder-sentinel')
        [IO.File]::WriteAllBytes($renSent, $renBytes)
        Move-Item -LiteralPath $dRen -Destination $dRenOld
        $resRenRefuse = Drive-InteractiveRecoveryInstall $r2.Exe $dRenOld 'zhCN' 'Reinstall'
        Assert-Case ($resRenRefuse.ExitCode -ne 0 -and [Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $dRenOld 'ren-sentinel.txt'))) -ceq [Convert]::ToBase64String($renBytes)) "I04 renamed folder target refused and sentinel intact (exit=$($resRenRefuse.ExitCode))"
        $dRenNew = Join-Path $work 'I04-RenNew'
        $resRenOk = Drive-InteractiveRecoveryInstall $r2.Exe $dRenNew 'zhCN' 'Reinstall'
        Assert-Case ($resRenOk.ExitCode -eq 0 -and [Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $dRenOld 'ren-sentinel.txt'))) -ceq [Convert]::ToBase64String($renBytes)) "I04 renamed folder reinstall to new dir exit=0 and .old intact"
        Remove-Item -LiteralPath $dRenOld -Recurse -Force -ErrorAction SilentlyContinue
        Clean-Iso
    }

    # --- I05: Helper process failure (stub exiting 99) -> blocks cleanly with PrevUnknown, keeps reg ---
    if ($v1) {
        Info '=== I05: Helper process anomaly ==='
        $dStub = Join-Path $work 'I05-StubOrig'
        $p = Start-Process $v1.Exe -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/DIR=`"$dStub`"" -Wait -PassThru
        $stubCs = Join-Path $work 'stub-helper.cs'
        [IO.File]::WriteAllText($stubCs, 'class P { static int Main() { return 99; } }')
        $stubExe = Join-Path $work 'stub-helper.exe'
        & $csc /nologo /platform:x64 /target:winexe "/out:$stubExe" $stubCs
        $rowsStub = $r2.Rows
        $manStub = Join-Path $work 'man-stub.txt'
        [IO.File]::WriteAllText($manStub, (($rowsStub | ForEach-Object { "$($_.SHA256.ToLowerInvariant())  $($_.Path.Replace('/','\'))" }) -join "`r`n") + "`r`n", [Text.UTF8Encoding]::new($true))
        $isoStubIss = Join-Path $work 'iso-current.iss'
        $outStub = New-Item -ItemType Directory -Path (Join-Path $work 'out-stub') -Force
        & $iscc /Q "/DHelper=$stubExe" "/DManifest=$manStub" "/DStage=$($r2.Stage)" "/DVersion=$version" "/O$($outStub.FullName)" $isoStubIss
        $stubSetup = (Get-ChildItem -LiteralPath $outStub.FullName -Filter '*.exe' | Select-Object -First 1).FullName
        $logStub = Join-Path $work 'i05-stub.log'
        $pStub = Start-Process $stubSetup -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/LOG=`"$logStub`"" -Wait -PassThru
        $stubTxt = if (Test-Path -LiteralPath $logStub) { [IO.File]::ReadAllText($logStub) } else { '' }
        Assert-Case ($pStub.ExitCode -ne 0 -and $stubTxt -match 'reason=PrevBlocked:PrevUnknown' -and (Test-Path -LiteralPath $regPath)) "I05 helper exit 99 blocked with PrevUnknown and reg intact (exit=$($pStub.ExitCode))"
        Clean-Iso
    }

    # --- I06: Cancel recovery, mid-wizard state change, locked-file upgrade rollback ---
    if ($v1) {
        Info '=== I06: Cancel, mid-wizard state change, copy-failure rollback ==='
        $dCan = Join-Path $work 'I06-CanOrig'
        $dCanMoved = Join-Path $work 'I06-CanMoved'
        $p = Start-Process $v1.Exe -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/DIR=`"$dCan`"" -Wait -PassThru
        Move-Item -LiteralPath $dCan -Destination $dCanMoved
        $resCan = Drive-InteractiveRecoveryInstall $r2.Exe (Join-Path $work 'I06-ShouldNotExist') 'zhCN' 'Cancel'
        $canLogTxt = if (Test-Path -LiteralPath $resCan.Log) { [IO.File]::ReadAllText($resCan.Log) } else { '' }
        Assert-Case ($resCan.SawDialog -and $resCan.ExitCode -ne 0 -and $canLogTxt -match 'reason=RecoveryCancelled' -and (Test-Path -LiteralPath $regPath) -and -not (Test-Path -LiteralPath (Join-Path $work 'I06-ShouldNotExist'))) "I06 cancel keeps reg intact and exits non-zero (exit=$($resCan.ExitCode), reason=RecoveryCancelled)"

        # Mid-wizard state change: recreate dir with a sentinel file while Setup sits on SelectDir!
        $resChg = Drive-InteractiveRecoveryInstall $r2.Exe (Join-Path $work 'I06-ChgShouldNotExist') 'zhCN' 'Reinstall' {
            param($wiz, $proc)
            New-Item -ItemType Directory -Path $dCan -Force | Out-Null
            [IO.File]::WriteAllText((Join-Path $dCan 'reappeared.txt'), 'stop-me')
        }
        $chgLogTxt = if (Test-Path -LiteralPath $resChg.Log) { [IO.File]::ReadAllText($resChg.Log) } else { '' }
        Assert-Case ($resChg.ExitCode -ne 0 -and $chgLogTxt -match 'reason=DirStateChanged' -and -not (Test-Path -LiteralPath (Join-Path $work 'I06-ChgShouldNotExist')) -and (Test-Path -LiteralPath (Join-Path $dCan 'reappeared.txt')) -and (Test-Path -LiteralPath $regPath)) "I06 mid-wizard state change stops safely (exit=$($resChg.ExitCode), reason=DirStateChanged)"
        Remove-Item -LiteralPath $dCan -Recurse -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $dCanMoved -Recurse -Force -ErrorAction SilentlyContinue
        Clean-Iso

        # Copy-failure rollback on upgrade (hold exclusive lock on managed DLL while upgrading v1->current)
        # M03: Snapshot ALL managed files + unins pair + registry + shortcut target before upgrade and verify full rollback.
        $dRb = Join-Path $work 'I06-Rollback'
        $p = Start-Process $v1.Exe -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/DIR=`"$dRb`"" -Wait -PassThru
        $rbSent = Join-Path $dRb 'config.ini'
        $rbSentB = [Text.UTF8Encoding]::new($false).GetBytes("TargetFps=90`r`nRollbackSentinel=1`r`n")
        [IO.File]::WriteAllBytes($rbSent, $rbSentB)
        $rbBeforeReg = Get-ItemProperty $regPath
        $rbBeforeFiles = @{}
        Get-ChildItem -LiteralPath $dRb -Recurse -File | ForEach-Object {
            $rel = $_.FullName.Substring($dRb.Length + 1).Replace('\', '/')
            $rbBeforeFiles[$rel] = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
        }
        $rbBeforeLnk = if (Test-Path -LiteralPath $isoStartLnk) { (New-Object -ComObject WScript.Shell).CreateShortcut($isoStartLnk).TargetPath } else { '' }
        $dllLockPath = Join-Path $dRb 'PetitPlanetFpsUnlocker.dll'
        $dllStream = [IO.File]::Open($dllLockPath, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
        try {
            $logRb = Join-Path $work 'i06-rb.log'
            $pRb = Start-Process $r2.Exe -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/LOG=`"$logRb`"" -Wait -PassThru
            $rbAfterReg = Get-ItemProperty $regPath
            Assert-Case ($pRb.ExitCode -ne 0 -and $rbAfterReg.DisplayVersion -ceq $rbBeforeReg.DisplayVersion -and $rbAfterReg.DisplayName -ceq $rbBeforeReg.DisplayName -and $rbAfterReg.InstallLocation -ceq $rbBeforeReg.InstallLocation -and $rbAfterReg.UninstallString -ceq $rbBeforeReg.UninstallString -and $rbAfterReg.DisplayIcon -ceq $rbBeforeReg.DisplayIcon) "I06 locked-file upgrade aborted cleanly, full v1 reg preserved (exit=$($pRb.ExitCode))"
        } finally {
            $dllStream.Dispose()
        }
        Assert-Case ([Convert]::ToBase64String([IO.File]::ReadAllBytes($rbSent)) -ceq [Convert]::ToBase64String($rbSentB)) 'I06 rollback kept user sentinel byte-exact'
        $rbAfterFiles = @{}
        Get-ChildItem -LiteralPath $dRb -Recurse -File | ForEach-Object {
            $rel = $_.FullName.Substring($dRb.Length + 1).Replace('\', '/')
            $rbAfterFiles[$rel] = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
        }
        $rbDiffs = @()
        foreach ($k in $rbBeforeFiles.Keys) {
            if (-not $rbAfterFiles.ContainsKey($k) -or $rbAfterFiles[$k] -cne $rbBeforeFiles[$k]) { $rbDiffs += "changed-or-missing:$k" }
        }
        foreach ($k in $rbAfterFiles.Keys) {
            if (-not $rbBeforeFiles.ContainsKey($k)) { $rbDiffs += "unexpected-leftover:$k" }
        }
        Assert-Case ($rbDiffs.Count -eq 0) "I06 rollback restored all $($rbBeforeFiles.Count) managed+unins files byte-identically" ($rbDiffs -join ', ')
        $rbAfterLnk = if (Test-Path -LiteralPath $isoStartLnk) { (New-Object -ComObject WScript.Shell).CreateShortcut($isoStartLnk).TargetPath } else { '' }
        Assert-Case ($rbAfterLnk -ceq $rbBeforeLnk) "I06 rollback preserved Start Menu shortcut target ('$rbAfterLnk')"
        Clean-Iso
    }

    # --- I07: Full lifecycle: orphan v1 -> recovery reinstall (cross-drive) -> re-upgrade -> launch -> uninstall -> fresh ---
    if ($v1) {
        Info '=== I07: Full recovery lifecycle ==='
        $d07Orig = Join-Path $work 'I07-Orig'
        $d07Moved = Join-Path $work 'I07-Moved'
        $d07New = if ($altRoot) { Join-Path $altRoot (Unesc '\u4e2d\u6587 I07 \u6d4b\u8bd5') } else { Join-Path $work 'I07-New' }
        $p = Start-Process $v1.Exe -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/DIR=`"$d07Orig`"" -Wait -PassThru
        Move-Item -LiteralPath $d07Orig -Destination $d07Moved
        $res07 = Drive-InteractiveRecoveryInstall $r2.Exe $d07New 'zhCN' 'Reinstall'
        Assert-Case ($res07.ExitCode -eq 0) "I07 recovery reinstall exit=$($res07.ExitCode)"
        # Re-upgrade (same-round R2->R2) at new location
        $pRe = Start-Process $r2.Exe -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART' -Wait -PassThru
        Assert-Case ($pRe.ExitCode -eq 0 -and (Get-IsoUninstallCount) -eq 1) "I07 same-round reinstall at new loc exit=$($pRe.ExitCode)"
        # Launch installed app in isolated offline mode (MinimizeToTrayOnClose=False) and confirm window + clean exit!
        $isoTemp = New-Item -ItemType Directory (Join-Path $work 'I07-AppTemp') -Force
        $isoShared = New-Item -ItemType Directory (Join-Path $isoTemp.FullName 'PP-UI-103\shared') -Force
        [IO.File]::WriteAllText((Join-Path $isoShared.FullName 'config.ini'), "TargetFps=165`r`nAutoAttach=False`r`nMinimizeToTrayOnClose=False`r`nMainLanguage=en`r`n", [Text.UTF8Encoding]::new($false))
        $oldT, $oldTm = $env:TEMP, $env:TMP
        $env:TEMP = $env:TMP = $isoTemp.FullName
        $appP = $null
        try {
            $appP = Start-Process -FilePath (Join-Path $d07New 'PetitPlanetFpsUnlocker.exe') -ArgumentList '--offline-ui-test' -PassThru
            for ($i = 0; $i -lt 100; $i++) { $appP.Refresh(); if ($appP.MainWindowHandle -ne [IntPtr]::Zero -or $appP.HasExited) { break }; Start-Sleep -Milliseconds 100 }
            Assert-Case ($appP.MainWindowHandle -ne [IntPtr]::Zero -and -not $appP.HasExited) 'I07 installed app launched cleanly from new cross-drive location'
            $trace = Join-Path $isoTemp.FullName 'PP-UI-103\ui.trace'
            for ($i=0; $i -lt 100 -and !(Test-Path $trace); $i++) { Start-Sleep -Milliseconds 100 }
            Assert-Case (Test-Path $trace) 'I07 first UI trace'
            [void][InstUi]::PostMessageW($appP.MainWindowHandle,0x8069,[IntPtr]::Zero,[IntPtr]::Zero)
            Assert-Case ($appP.WaitForExit(8000) -and $appP.ExitCode -eq 0) "I07 installed app exited cleanly (exit=$($appP.ExitCode))"
        } finally {
            if ($appP) { try { if (-not $appP.HasExited) { $appP.Kill(); [void]$appP.WaitForExit(3000) } } catch {}; $appP.Dispose() }
            $env:TEMP = $oldT; $env:TMP = $oldTm
        }
        # Drop user sentinel in new dir, uninstall, confirm sentinel preserved & reg gone!
        $u07Sent = Join-Path $d07New 'config.ini'
        $u07Bytes = [Text.UTF8Encoding]::new($false).GetBytes("TargetFps=240`r`nI07Keep=1`r`n")
        [IO.File]::WriteAllBytes($u07Sent, $u07Bytes)
        $u07 = Start-Process (Join-Path $d07New 'unins000.exe') -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART' -Wait -PassThru
        Start-Sleep -Milliseconds 800
        Assert-Case ($u07.ExitCode -eq 0 -and -not (Test-Path $regPath)) "I07 uninstall exit=$($u07.ExitCode) regGone=$(-not (Test-Path $regPath))"
        Assert-Case ((Test-Path -LiteralPath $u07Sent) -and [Convert]::ToBase64String([IO.File]::ReadAllBytes($u07Sent)) -ceq [Convert]::ToBase64String($u07Bytes)) 'I07 uninstall preserved user config sentinel byte-exact'
        Remove-Item -LiteralPath $d07Moved -Recurse -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $d07New -Recurse -Force -ErrorAction SilentlyContinue
        # Fresh install again cleanly!
        $d07Fresh = Join-Path $work 'I07-FreshAgain'
        $pF = Start-Process $r2.Exe -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/DIR=`"$d07Fresh`"" -Wait -PassThru
        Assert-Case ($pF.ExitCode -eq 0 -and (Get-IsoUninstallCount) -eq 1) "I07 final fresh install exit=$($pF.ExitCode)"
        Clean-Iso
    }

    Assert-Case ((Get-IsoUninstallCount) -eq 0) 'Cleanup verified: 0 disposable uninstall keys remain'
    if ($script:blockedCases.Count -gt 0) {
        Info "INSTALLER MATRIX COMPLETED WITH $($script:blockedCases.Count) BLOCKED CASE(S)."
        if ($Strict) {
            throw "Strict mode failed due to $($script:blockedCases.Count) BLOCKED case(s): $($script:blockedCases -join '; ')"
        }
    } else {
        Info 'ALL EXECUTED INSTALLER MATRIX CASES PASSED.'
    }
} finally {
    Clean-Iso
    if ($isoStartLnk -and (Test-Path -LiteralPath $isoStartLnk)) { Remove-Item -LiteralPath $isoStartLnk -Force -ErrorAction SilentlyContinue }
    if ($altRoot -and (Test-Path -LiteralPath $altRoot)) { Remove-Item -LiteralPath $altRoot -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
    if ($LogOut) {
        $ld = Split-Path -Parent ([IO.Path]::GetFullPath($LogOut))
        if ($ld -and -not (Test-Path -LiteralPath $ld)) { New-Item -ItemType Directory -Path $ld -Force | Out-Null }
        [IO.File]::WriteAllText([IO.Path]::GetFullPath($LogOut), ($script:logLines -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
    }
}
