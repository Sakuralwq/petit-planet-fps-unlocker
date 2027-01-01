param([Parameter(Mandatory)][string]$Folder,[Parameter(Mandatory)][string]$Baseline)
$ErrorActionPreference='Stop'
$root=New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ('PPCheck-'+[guid]::NewGuid().ToString('N')))
try{
    $cs=@"
using System;
using System.Runtime.InteropServices;
class Verify {
    [DllImport("petit_planet_core.dll",CallingConvention=CallingConvention.Cdecl)]
    static extern int pp_component_verify(uint kind);
    public static int Main(string[] args){
        int st=pp_component_verify(uint.Parse(args[0]));
        Console.WriteLine("status="+st);
        return st==int.Parse(args[1])?0:1;
    }
}
"@
    $cs | Set-Content -LiteralPath "$($root.FullName)\verify.cs" -Encoding ascii
    & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /platform:x64 "/out:$($root.FullName)\verify.exe" "$($root.FullName)\verify.cs"
    if($LASTEXITCODE){throw 'Compile failed'}
    Copy-Item -LiteralPath "$Folder/petit_planet_core.dll" -Destination $root
    $kind=0
    foreach($name in 'PetitPlanetMultiAgent.dll','PetitPlanetHudAgent.dll'){
        $kind++
        foreach($case in 'missing','mixed','damaged','other','original'){
            switch($case){
                'missing' {}
                'mixed' {Copy-Item -LiteralPath "$Baseline/$name" -Destination "$root/$name" -Force}
                'damaged' {$data=[IO.File]::ReadAllBytes((Get-Item "$Folder/$name").FullName); $data[4096]=$data[4096] -bxor 1;[IO.File]::WriteAllBytes("$root/$name",$data)}
                'other' {Copy-Item -LiteralPath "$Folder/petit_planet_core.dll" -Destination "$root/$name" -Force}
                'original' {Copy-Item -LiteralPath "$Folder/$name" -Destination "$root/$name" -Force}
            }
            $expect=if($case -eq 'original'){0}else{-12}
            $log=& "$($root.FullName)\verify.exe" $kind $expect
            if($LASTEXITCODE){throw "$name $case $log"}
            "PASS $name $case $log"
        }
    }
}finally{
    if($root.Parent.FullName -eq ([IO.Path]::GetTempPath()).TrimEnd([char]92) -and $root.Name -match '^PPCheck-[0-9a-f]{32}$'){Remove-Item -LiteralPath $root.FullName -Recurse -Force}
}
