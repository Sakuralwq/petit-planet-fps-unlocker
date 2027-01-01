param(
    [Parameter(Mandatory)][string]$LiteExe,
    [string]$Cargo = 'cargo'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (!(Test-Path -LiteralPath $LiteExe)) { throw "Lite binary not found: $LiteExe" }
$bytes = [IO.File]::ReadAllBytes($LiteExe)

# Standard-edition-only business markers. Generic Win32 APIs used by the shared default-on FPS
# agent host (CreateRemoteThread/VirtualAllocEx) and external fallback (Write/ReadProcessMemory)
# are intentionally allowed; HUD and multi-instance components remain forbidden in Lite.
$forbidden = @(
    'PetitPlanetHudAgent','PetitPlanetMultiAgent','pp-multi-agent','pp-multi-host',
    'guard-event isolated','notify-register','HoYoG-','MultiInstanceCount','UnlockMultiInstance',
    'Multi-instance','MultiInstance','PP_MULTI_AGENT_PATH','PP_MULTI_AGENT_LOG','PP_MULTI_AGENT_LOG_DIR',
    'NtRaiseHardError'
)
$utf8 = [Text.UTF8Encoding]::new($false, $false)
$unicode = [Text.UnicodeEncoding]::new($false, $false, $true)
$hexHaystack = [BitConverter]::ToString($bytes)
$hits = [Collections.Generic.List[string]]::new()
foreach ($marker in $forbidden) {
    $a = $utf8.GetBytes($marker); $b = $unicode.GetBytes($marker)
    if ($hexHaystack.Contains([BitConverter]::ToString($a)) -or $hexHaystack.Contains([BitConverter]::ToString($b))) { $hits.Add($marker) }
}
if ($hits.Count) { throw "Standard-only markers found in Lite: $($hits -join ', ')" }

Push-Location $root
try {
    $tree = & $Cargo tree --offline --locked -p pp-lite --prefix none --no-dedupe 2>&1
    if ($LASTEXITCODE) { throw "cargo tree failed ($LASTEXITCODE): $tree" }
} finally { Pop-Location }
$features = & $Cargo tree --manifest-path "$root/Cargo.toml" --offline --locked -p pp-lite --format '{p} features={f}'
if ($LASTEXITCODE) { throw 'Cannot verify Lite feature graph' }
if ($features -match 'pp-win32 v.*features=.*(launch-extensions|hud)') { throw 'Unexpected Standard features in Lite' }
$treeText = $tree -join "`n"
foreach ($pkg in 'pp-ffi','pp-hud-agent','pp-multi-agent','pp-multi-host') {
    if ($treeText -match "(?m)^$([regex]::Escape($pkg)) v") { throw "Forbidden standard-only crate in Lite dependency graph: $pkg" }
}
foreach ($needed in 'pp-lite v','pp-win32 v','pp-core v') {
    if ($treeText -notmatch [regex]::Escape($needed)) { throw "Expected Lite dependency missing from tree: $needed" }
}
if ($treeText -match 'pp-win32 feature "hud"' -or $treeText -match 'feature "multi') { throw 'Standard-only Cargo feature enabled on Lite graph' }
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $LiteExe).Hash.ToLowerInvariant()
Write-Host "Lite isolation OK: $([IO.Path]::GetFileName($LiteExe)) ($($bytes.Length) B) SHA256=$hash"
