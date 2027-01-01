<#
.SYNOPSIS
    Automated UTF-8, privacy, personal-path, credential, forbidden-artifact, and binary string hygiene checker.
.DESCRIPTION
    Scans a directory or ZIP archive (and optional release binaries directory) and fails non-zero if any
    hygiene or privacy violation is detected. Designed to run before review packaging and release delivery.
#>
param(
    [Parameter(Mandatory)][string]$TargetPath,
    [string]$BinariesDir = '',
    [switch]$AllowRepoDocs,
    [switch]$Evidence,
    [string[]]$ExtraForbiddenTokens = @()
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$violations = New-Object 'System.Collections.Generic.List[string]'
function Add-Violation([string]$kind, [string]$file, [string]$detail) {
    $msg = "[$kind] $file :: $detail"
    [void]$violations.Add($msg)
}

$curUser = [Environment]::UserName
$textExts = @('.md','.txt','.cs','.csproj','.rs','.toml','.ps1','.psm1','.iss','.isl','.xaml','.json','.yml','.yaml','.h','.c','.csv','.xml','.props','.targets','.manifest','.rc','.ini','.cfg','.log','.diff','.patch')
$textNames = @('LICENSE','.gitignore','.gitattributes','.editorconfig')
$binExts  = @('.exe','.dll')

# Build personal path / secret regexes dynamically without embedding real local usernames or
# host-specific private directories in committed repository source. Pass host-specific tokens
# via -ExtraForbiddenTokens when running local pre-delivery checks.
$secretPatterns = @(
    @{ Name='GitHubClassicToken'; Rx='ghp_[A-Za-z0-9]{20,}' },
    @{ Name='GitHubFineToken';    Rx='github_pat_[A-Za-z0-9_]{20,}' },
    @{ Name='AwsAccessKey';       Rx='AKIA[0-9A-Z]{16}' },
    @{ Name='PrivateKeyHeader';   Rx='-----BEGIN [A-Z ]*PRIVATE KEY-----' },
    @{ Name='LocalUsersPath';     Rx='(?i)[A-Z]:[/\\]{1,2}Users[/\\]{1,2}[^/\\<>"''\s\r\n*`]+[/\\]{1,2}' },
    @{ Name='LocalDownloadPath';  Rx='(?i)[A-Z]:[/\\]{1,2}\u4e0b\u8f7d[/\\]{1,2}' }
)
if (-not [string]::IsNullOrWhiteSpace($curUser) -and $curUser.Length -ge 3) {
    $secretPatterns += @{ Name='CurrentUserName'; Rx="(?i)\b$([regex]::Escape($curUser))\b" }
}
if ($Evidence) {
    # Evidence contains only reports, extracted logs, CSV, checksums and reviewed screenshots.
    # Source examples and installation paths are checked separately without this switch.
    $textExts += '.sha256'
    $secretPatterns += @{ Name='AbsoluteDrivePath'; Rx='(?i)(?<![a-z0-9])[a-z]:[\\/]' }
    $secretPatterns += @{ Name='NetworkPath'; Rx='\\\\[a-zA-Z0-9_.-]+\\' }
}
foreach ($tok in $ExtraForbiddenTokens) {
    if (-not [string]::IsNullOrWhiteSpace($tok)) {
        $secretPatterns += @{ Name='ExtraForbidden'; Rx="(?i)$([regex]::Escape($tok))" }
    }
}

$forbiddenNames = @('PetitPlanet.exe','UnityPlayer.dll')
$strictUtf8 = [System.Text.UTF8Encoding]::new($false, $true)
$placeholderUserRx = '(?i)[A-Z]:[/\\]{1,2}Users[/\\]{1,2}(<[^>]+>|user|username|you|yourname|alice|alicesecret|bob|bobsecret|someone|private123|\u0130user|test|runneradmin|public|default)[/\\]{1,2}$'

function Test-EntryBytes([string]$relName, [byte[]]$bytes, [bool]$isBinaryScan) {
    $leaf = [IO.Path]::GetFileName($relName)
    $norm = $relName.Replace('\', '/')
    if ($norm.IndexOf([char]0xFFFD) -ge 0 -or $norm -match '[\x00-\x1F]') {
        Add-Violation 'GarbledFilename' $norm 'Filename contains U+FFFD or control characters'
    }
    foreach ($fn in $forbiddenNames) {
        if ($leaf -ieq $fn) { Add-Violation 'ForbiddenFile' $norm "Proprietary/game binary prohibited ($leaf)" }
    }
    if ($norm -match '(?i)(^|/)dist/[^/]+\.log$' -or $leaf -match '(?i)\.(dmp|pdb)$') {
        Add-Violation 'ForbiddenArtifact' $norm 'Unsanitized log, dump, or PDB artifact prohibited'
    }

    $ext = [IO.Path]::GetExtension($leaf).ToLowerInvariant()
    if ($Evidence -and ($ext -notin '.txt','.md','.csv','.log','.sha256','.png' -or
            $norm -match '(^/|^[a-zA-Z]:|(^|/)\.\.(/|$))')) {
        Add-Violation 'UnexpectedEvidenceItem' $norm 'Unexpected entry or path'
        return
    }
    if (($textExts -contains $ext) -or ($textNames -contains $leaf)) {
        try {
            $text = $strictUtf8.GetString($bytes)
        } catch {
            Add-Violation 'InvalidUtf8' $norm $_.Exception.Message
            return
        }
        if ($text.IndexOf([char]0xFFFD) -ge 0) {
            Add-Violation 'ReplacementChar' $norm 'Contains U+FFFD replacement character (mojibake risk)'
        }
        foreach ($pat in $secretPatterns) {
            # Iterate ALL matches so an allowlisted placeholder earlier in a file never masks a real leak later.
            foreach ($m in [regex]::Matches($text, $pat.Rx)) {
                $val = $m.Value
                if ($pat.Name -eq 'LocalUsersPath' -and $val -match $placeholderUserRx) {
                    continue
                }
                if ($AllowRepoDocs -and $norm -match '(?i)^scripts/check-sanitized\.ps1$' -and $pat.Name -eq 'LocalDownloadPath') {
                    continue
                }
                Add-Violation $pat.Name $norm ("Matched pattern near: " + $val.Substring(0, [Math]::Min(48, $val.Length)))
                break
            }
        }
    }
    elseif ($isBinaryScan -and ($binExts -contains $ext)) {
        $ascii = [Text.Encoding]::Latin1.GetString($bytes)
        foreach ($m in [regex]::Matches($ascii, '(?i)[A-Z]:\\Users\\[^\\\x00\r\n"''<>]+\\')) {
            if ($m.Value -notmatch '(?i)\\Users\\(runneradmin|user|public|default)\\') {
                Add-Violation 'BinaryUserPathAscii' $norm "Leaked local path (ASCII) in binary: $($m.Value)"
                break
            }
        }
        $u16Even = [Text.Encoding]::Unicode.GetString($bytes, 0, $bytes.Length - ($bytes.Length % 2))
        $u16Odd = if ($bytes.Length -ge 3) {
            [Text.Encoding]::Unicode.GetString($bytes, 1, ($bytes.Length - 1) - (($bytes.Length - 1) % 2))
        } else { '' }
        $u16Hit = $false
        foreach ($u16Str in @($u16Even, $u16Odd)) {
            if ($u16Hit -or [string]::IsNullOrEmpty($u16Str)) { continue }
            foreach ($m in [regex]::Matches($u16Str, '(?i)[A-Z]:\\Users\\[^\\\x00\r\n"''<>]+\\')) {
                if ($m.Value -notmatch '(?i)\\Users\\(runneradmin|user|public|default)\\') {
                    Add-Violation 'BinaryUserPathUtf16' $norm "Leaked local path (UTF-16LE) in binary: $($m.Value)"
                    $u16Hit = $true
                    break
                }
            }
        }
        if (-not [string]::IsNullOrWhiteSpace($curUser) -and $curUser.Length -ge 3) {
            if ($ascii.IndexOf($curUser, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                Add-Violation 'BinaryUsernameAscii' $norm 'Leaked current username (ASCII) inside binary'
            }
            if ($u16Even.IndexOf($curUser, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or
                $u16Odd.IndexOf($curUser, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                Add-Violation 'BinaryUsernameUtf16' $norm 'Leaked current username (UTF-16LE) inside binary'
            }
        }
        foreach ($tok in $ExtraForbiddenTokens) {
            if (-not [string]::IsNullOrWhiteSpace($tok)) {
                if ($ascii.IndexOf($tok, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or
                    $u16Even.IndexOf($tok, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or
                    $u16Odd.IndexOf($tok, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                    Add-Violation 'BinaryExtraForbidden' $norm "Leaked forbidden token inside binary"
                    break
                }
            }
        }
    }
}

function Scan-ZipArchive([string]$zipFile, [string]$prefix) {
    $z = [IO.Compression.ZipFile]::OpenRead($zipFile)
    try {
        foreach ($entry in $z.Entries) {
            if ($entry.FullName.EndsWith('/')) { continue }
            $fullLabel = if ($prefix) { "$prefix/$($entry.FullName)" } else { $entry.FullName }
            $ms = New-Object IO.MemoryStream
            $s = $entry.Open()
            try { $s.CopyTo($ms) } finally { $s.Dispose() }
            $bytes = $ms.ToArray()
            $ms.Dispose()
            if ($entry.FullName -match '(?i)\.zip$') {
                $tmpInner = Join-Path $env:TEMP ("pp-sanitize-" + [guid]::NewGuid().ToString('N') + ".zip")
                try {
                    [IO.File]::WriteAllBytes($tmpInner, $bytes)
                    Scan-ZipArchive $tmpInner $fullLabel
                } finally {
                    Remove-Item -LiteralPath $tmpInner -Force -ErrorAction SilentlyContinue
                }
            } else {
                Test-EntryBytes $fullLabel $bytes $true
            }
        }
    } finally { $z.Dispose() }
}

$resolved = (Resolve-Path -LiteralPath $TargetPath).Path
if ((Test-Path -LiteralPath $resolved -PathType Leaf) -and $resolved -match '(?i)\.zip$') {
    Scan-ZipArchive $resolved ''
} elseif (Test-Path -LiteralPath $resolved -PathType Container) {
    Get-ChildItem -LiteralPath $resolved -Recurse -File -Force | ForEach-Object {
        $rel = $_.FullName.Substring($resolved.Length + 1).Replace('\', '/')
        if ($rel -match '(^|/)(\.git|target|obj|bin|dist)(/|$)') { return }
        Test-EntryBytes $rel ([IO.File]::ReadAllBytes($_.FullName)) $false
    }
} else {
    throw "TargetPath must be a ZIP archive or directory: $TargetPath"
}

if ($BinariesDir -and (Test-Path -LiteralPath $BinariesDir -PathType Container)) {
    Get-ChildItem -LiteralPath $BinariesDir -Recurse -File -Force | ForEach-Object {
        $rel = $_.FullName.Substring((Resolve-Path $BinariesDir).Path.Length + 1).Replace('\', '/')
        if ($_.Extension -ieq '.zip') {
            Scan-ZipArchive $_.FullName $rel
        } else {
            Test-EntryBytes $rel ([IO.File]::ReadAllBytes($_.FullName)) $true
        }
    }
}

if ($violations.Count -gt 0) {
    Write-Host "SANITIZATION FAILED ($($violations.Count) violations):" -ForegroundColor Red
    foreach ($v in $violations) { Write-Host "  $v" -ForegroundColor Red }
    exit 1
}
Write-Host "SANITIZATION PASSED: 0 violations in $TargetPath$(if($BinariesDir){" + $BinariesDir"})" -ForegroundColor Green
exit 0
