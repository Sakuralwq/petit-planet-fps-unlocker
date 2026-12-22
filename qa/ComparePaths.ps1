# PowerShell 7.4+ x64. Run from recovered repository. No installer or registry calls.
$ErrorActionPreference='Stop'
$work=(New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid().ToString('N')))).FullName
$old="$work\before.exe"
$new="$work\after.exe"
$junction="$work\link"
$locked="$work\restricted"
$alt=$null
function Assert-Fixture($helper,$op,$where,$expected,$label) {
    & $helper $op $where
    if($LASTEXITCODE -ne $expected){throw "$label expected=$expected actual=$LASTEXITCODE"}
    "PASS $label $op $LASTEXITCODE"
}
try {
    git show c01aa5f:installer/RuntimeCheck.cs > "$work\old.cs"
    if ($LASTEXITCODE){throw 'missing base'}
    foreach($pair in @(@($old,"$work\old.cs"),@($new,'installer\RuntimeCheck.cs'))){
        & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /platform:x64 "/out:$($pair[0])" $pair[1]
        if($LASTEXITCODE){throw 'compile'}
    }
    $app=Join-Path $work old
    foreach($state in 'missing','empty'){
        if($state -eq 'empty'){ [void](New-Item $app -ItemType Directory) }
        Assert-Fixture $old upgrade $app 12 "c01-$state"
        Assert-Fixture $new inspect-prev $app $(if($state -eq 'empty'){32}else{31}) "R2-$state"
        Assert-Fixture $new fresh $app 0 "R2-original-$state"
        Assert-Fixture $new fresh "$work\new location" 0 "R2-same-$state"
    }
    $other=[IO.DriveInfo]::GetDrives() | Where-Object { $_.DriveType -eq 'Fixed' -and $_.IsReady -and $_.Name -ne [IO.Path]::GetPathRoot($work) } | Select-Object -First 1
    if ($other) {
        $alt=(New-Item -ItemType Directory -Path (Join-Path $other.Name ('pp-test-'+[guid]::NewGuid().ToString('N')))).FullName
        Assert-Fixture $new fresh (Join-Path $alt '中文 空格') 0 cross
    }
    $free=90..70 | ForEach-Object {[char]$_} | Where-Object { ![IO.DriveInfo]::GetDrives().Name.Contains("$($_):\") } | Select-Object -First 1
    if ($free) {
        Assert-Fixture $new inspect-prev "$($free):\missing" 34 offline
        Assert-Fixture $new fresh "$($free):\missing" 42 offline
    }
    $path=Join-Path $work 'old'
    [void](New-Item $junction -ItemType Junction -Target $path)
    Assert-Fixture $new inspect-prev $junction 37 reparse
    Assert-Fixture $new fresh (Join-Path $junction 'child') 44 reparse
    [void](New-Item $locked -ItemType Directory)
    $prior=Get-Acl -LiteralPath $locked
    $acl=Get-Acl -LiteralPath $locked
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.WindowsIdentity]::GetCurrent().User,'ListDirectory, CreateFiles','Deny'))
    try {
        Set-Acl -LiteralPath $locked -AclObject $acl
        Assert-Fixture $new inspect-prev (Join-Path $locked 'child') 35 denied
        Assert-Fixture $new fresh (Join-Path $locked 'child') 43 denied
    } finally { Set-Acl -LiteralPath $locked -AclObject $prior }
    Set-Content (Join-Path $path 'keep.txt') sentinel
    Assert-Fixture $new inspect-prev $path 33 reappeared
    Assert-Fixture $new fresh $path 46 occupied
    if ((Get-Content (Join-Path $path 'keep.txt')) -ne 'sentinel') {throw 'sentinel changed'}
} finally {
    if (Test-Path -LiteralPath $junction) { [IO.Directory]::Delete($junction) }
    if ($alt -and (Split-Path $alt -Leaf) -match '^pp-test-[a-f0-9]{32}$'){ [IO.Directory]::Delete($alt) }
    if ((Split-Path $work -Parent) -eq (Get-Item $env:TEMP).FullName -and (Split-Path $work -Leaf) -match '^[a-f0-9]{32}$') { Remove-Item -LiteralPath $work -Recurse -Force }
}
