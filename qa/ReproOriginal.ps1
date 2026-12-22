param(
    [switch]$DisposableVm,
    [Parameter(Mandatory)][string]$RepoRoot,
    [Parameter(Mandatory)][string]$Iscc,
    [Parameter(Mandatory)][string]$OutLog
)
if (!$DisposableVm) { throw 'Run only inside a disposable VM snapshot with -DisposableVm.' }
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
. "$PSScriptRoot/ExportInstaller.ps1"
Add-Type -AssemblyName System.IO.Compression.FileSystem
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$work = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ('pp-p1-repro-' + [Guid]::NewGuid().ToString('N'))) -Force
$altDriveRoot = 'D:\pp-p1-repro-' + [Guid]::NewGuid().ToString('N').Substring(0,8)
$tempId = [Guid]::NewGuid().ToString('D').ToUpperInvariant()
$regPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{$tempId}_is1"
$lines = New-Object 'System.Collections.Generic.List[string]'
function Say([string]$s) { Write-Host $s; [void]$lines.Add($s) }

function New-IsoSetup([string]$label, [string]$candDir, [string]$issPath, [string]$rtPath, [string]$round) {
    $stage = Join-Path $work "stage-$label"
    $zipName = (Get-ChildItem -LiteralPath $candDir -Filter "*-v$round-x64.zip" | Select-Object -First 1).FullName
    [IO.Compression.ZipFile]::ExtractToDirectory($zipName, $stage)
    $helper = Join-Path $work "RuntimeCheck-$label.exe"
    & $csc /nologo /platform:x64 /target:winexe /optimize+ "/out:$helper" $rtPath
    if ($LASTEXITCODE -ne 0) { throw "csc failed for $label" }
    $rows = Import-Csv (Join-Path $candDir 'Payload.csv') -Encoding UTF8
    $man = Join-Path $work "man-$label.txt"
    [IO.File]::WriteAllText($man, (($rows | ForEach-Object { "$($_.SHA256.ToLowerInvariant())  $($_.Path.Replace('/','\'))" }) -join "`r`n") + "`r`n", [Text.UTF8Encoding]::new($true))
    $iss = [IO.File]::ReadAllText($issPath, [Text.Encoding]::UTF8)
    $iss = $iss.Replace('#define Identity "5AE36283-B01D-4DEF-8C19-6139730E0D85"', "#define Identity `"$tempId`"")
    $iss = $iss.Replace('PetitPlanetFpsUnlocker_104_Setup', "PP_REPRO_Setup_$tempId")
    $iss = $iss.Replace('PetitPlanetFpsUnlocker_SingleInstance_Mutex', "PP_REPRO_App_$tempId")
    $iss = $iss.Replace('SetupIconFile=..\src\WinUI\Assets\Farm.ico', "SetupIconFile=$RepoRoot\src\WinUI\Assets\Farm.ico")
    $iss = $iss.Replace('MessagesFile: "Languages\', "MessagesFile: `"$RepoRoot\installer\Languages\")
    if (!$iss.Contains("#define Identity `"$tempId`"") -or $iss.Contains('5AE36283-B01D-4DEF-8C19-6139730E0D85')) { throw 'AppId isolation failed' }
    $iss = $iss.Replace('{userprograms}\{#Product}', "{userprograms}\PP-IsoTest-$tempId")
    $iss = $iss.Replace('{userdesktop}\{#Product}', "{userdesktop}\PP-IsoTest-$tempId")
    $iss = $iss.Replace('Filename: "{app}\{#Product}.exe"; Description: "{cm:LaunchProgram,{#Product}}"; Flags: postinstall nowait skipifsilent runasoriginaluser', '; postinstall launch suppressed in isolated test wrapper')
    $isoIss = Join-Path $work "iso-$label.iss"
    [IO.File]::WriteAllText($isoIss, $iss, [Text.UTF8Encoding]::new($true))
    $out = New-Item -ItemType Directory -Path (Join-Path $work "out-$label") -Force
    & $iscc /Q "/DHelper=$helper" "/DManifest=$man" "/DStage=$stage" "/DVersion=1.0.4" "/DRound=$round" "/O$($out.FullName)" $isoIss
    if ($LASTEXITCODE -ne 0) { throw "ISCC failed for $label" }
    return (Get-ChildItem -LiteralPath $out.FullName -Filter '*.exe' | Select-Object -First 1).FullName
}

function Dump-State([string]$tag, [string]$dir) {
    $regExists = Test-Path -LiteralPath $regPath
    $dirExists = Test-Path -LiteralPath $dir
    Say "[$tag] regExists=$regExists dirExists=$dirExists"
    if ($regExists) {
        $p = Get-ItemProperty -LiteralPath $regPath
        Say "  DisplayName='$($p.DisplayName)' DisplayVersion='$($p.DisplayVersion)' InstallLocation='$($p.InstallLocation)' AppId='$($p.'Inno Setup: App Id')'"
        Say "  UninstallString='$($p.UninstallString)'"
    }
    if ($dirExists) {
        $cnt = @(Get-ChildItem -LiteralPath $dir -Force).Count
        $exeOk = Test-Path -LiteralPath (Join-Path $dir 'PetitPlanetFpsUnlocker.exe')
        $datCnt = @(Get-ChildItem -LiteralPath $dir -Filter 'unins*.dat' -Force).Count
        Say "  dirItems=$cnt exeExists=$exeOk uninsDatCount=$datCnt"
    }
}

function Clean-IsoRegAndDir([string]$dir) {
    if (Test-Path -LiteralPath $dir) {
        $un = Join-Path $dir 'unins000.exe'
        if (Test-Path -LiteralPath $un) {
            try { Start-Process $un -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART' -Wait | Out-Null; Start-Sleep -Milliseconds 500 } catch {}
        }
        Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath $regPath) {
        Remove-Item -LiteralPath $regPath -Force -ErrorAction SilentlyContinue
    }
}

try {
    $v1Iss, $v1Rt = Export-InstallerInput $RepoRoot $work 'c0448b3'

    $setupV1 = New-IsoSetup 'v1' (Join-Path $RepoRoot 'dist\PetitPlanet-v1.0.4-v1-R2-c0448b3') $v1Iss $v1Rt '1'
    $oldIss, $oldRt = Export-InstallerInput $RepoRoot $work 'c01aa5f'
    $setupV3 = New-IsoSetup 'v3-c01aa5f' (Join-Path $RepoRoot 'dist\PetitPlanet-v1.0.4-v3-c01aa5f') $oldIss $oldRt '3'
    New-Item -ItemType Directory -Path $altDriveRoot -Force | Out-Null

    # Group A: Normal uninstall
    Say "=== GROUP A: v1 install -> normal uninstall -> original v3 ==="
    $dirA = Join-Path $work 'App-A'
    $p = Start-Process $setupV1 -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/DIR=`"$dirA`"" -Wait -PassThru
    Say "v1 install exit=$($p.ExitCode)"
    Dump-State 'A-after-v1' $dirA
    $u = Start-Process (Join-Path $dirA 'unins000.exe') -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART' -Wait -PassThru
    Start-Sleep -Seconds 1
    Say "v1 uninstall exit=$($u.ExitCode)"
    Dump-State 'A-after-uninstall' $dirA
    $logA = Join-Path $work 'A-v3.log'
    $p3 = Start-Process $setupV3 -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/DIR=`"$dirA`"", "/LOG=`"$logA`"" -Wait -PassThru
    Say "orig v3 after normal uninstall exit=$($p3.ExitCode)"
    Dump-State 'A-after-v3' $dirA
    Clean-IsoRegAndDir $dirA

    # Group B: Move entire app dir away keeping registry
    Say "=== GROUP B: v1 install -> move dir away (keep reg) -> original v3 tries orig/same-drive/cross-drive ==="
    $dirB = Join-Path $work 'App-B'
    $dirBMoved = Join-Path $work 'App-B-Moved'
    $p = Start-Process $setupV1 -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/DIR=`"$dirB`"" -Wait -PassThru
    Say "v1 install exit=$($p.ExitCode)"
    Move-Item -LiteralPath $dirB -Destination $dirBMoved
    Dump-State 'B-orphan' $dirB
    foreach ($try in @(
        @{ Name='orig'; Target=$dirB },
        @{ Name='same-drive'; Target=(Join-Path $work 'App-B-New') },
        @{ Name='cross-drive'; Target=(Join-Path $altDriveRoot '中文 空格 B') }
    )) {
        $lf = Join-Path $work "B-v3-$($try.Name).log"
        $p3 = Start-Process $setupV3 -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/DIR=`"$($try.Target)`"", "/LOG=`"$lf`"" -Wait -PassThru
        $msg = (Select-String -Path $lf -Pattern 'PrepareToInstall|PathError|Message box|Failed|Install' -ErrorAction SilentlyContinue | Select-Object -Last 3 | ForEach-Object { $_.Line.Trim() }) -join ' | '
        Say "  orig v3 -> $($try.Name) exit=$($p3.ExitCode) targetExists=$(Test-Path -LiteralPath $try.Target) log=[$msg]"
    }
    Remove-Item -LiteralPath $dirBMoved -Recurse -Force -ErrorAction SilentlyContinue
    Clean-IsoRegAndDir $dirB

    # Group C: Move dir away + recreate empty dir
    Say "=== GROUP C: v1 install -> move dir away + recreate empty dir -> original v3 tries orig/same-drive/cross-drive ==="
    $dirC = Join-Path $work 'App-C'
    $dirCMoved = Join-Path $work 'App-C-Moved'
    $p = Start-Process $setupV1 -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/DIR=`"$dirC`"" -Wait -PassThru
    Say "v1 install exit=$($p.ExitCode)"
    Move-Item -LiteralPath $dirC -Destination $dirCMoved
    New-Item -ItemType Directory -Path $dirC -Force | Out-Null
    Dump-State 'C-empty' $dirC
    foreach ($try in @(
        @{ Name='orig'; Target=$dirC },
        @{ Name='same-drive'; Target=(Join-Path $work 'App-C-New') },
        @{ Name='cross-drive'; Target=(Join-Path $altDriveRoot '中文 空格 C') }
    )) {
        $lf = Join-Path $work "C-v3-$($try.Name).log"
        $p3 = Start-Process $setupV3 -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/DIR=`"$($try.Target)`"", "/LOG=`"$lf`"" -Wait -PassThru
        $msg = (Select-String -Path $lf -Pattern 'PrepareToInstall|PathError|Message box|Failed|Install' -ErrorAction SilentlyContinue | Select-Object -Last 3 | ForEach-Object { $_.Line.Trim() }) -join ' | '
        Say "  orig v3 -> $($try.Name) exit=$($p3.ExitCode) targetExists=$(Test-Path -LiteralPath $try.Target) log=[$msg]"
    }
    Remove-Item -LiteralPath $dirCMoved -Recurse -Force -ErrorAction SilentlyContinue
    Clean-IsoRegAndDir $dirC
} finally {
    if (Test-Path -LiteralPath $regPath) { Remove-Item -LiteralPath $regPath -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $altDriveRoot) { Remove-Item -LiteralPath $altDriveRoot -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
    $outDir = Split-Path -Parent $OutLog
    if ($outDir -and -not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }
    [IO.File]::WriteAllText($OutLog, ($lines -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
}
