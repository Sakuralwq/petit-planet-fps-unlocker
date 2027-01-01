param([Parameter(Mandatory)][string]$Root,[Parameter(Mandatory)][string]$Csv,[string]$Zip)
$ErrorActionPreference='Stop'
if(!('DiskInfo' -as [type])){
Add-Type -TypeDefinition @"
using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
public static class DiskInfo {
[StructLayout(LayoutKind.Sequential)]
struct Info { public long allocated, length; public uint links; public byte deleting, directory; }
[DllImport("kernel32",SetLastError=true)]
static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int kind,out Info info,uint size);
public static long Allocation(string path) {
 using(var f = File.Open(path,FileMode.Open,FileAccess.Read, FileShare.ReadWrite|FileShare.Delete)) {
   Info i;
   if(!GetFileInformationByHandleEx(f.SafeFileHandle,1,out i,(uint)Marshal.SizeOf(typeof(Info)))) throw new System.ComponentModel.Win32Exception();
   return i.allocated;
 }
}
}
"@
}
$base=(Get-Item -LiteralPath $Root).FullName
$contents=@{}
if($Zip){
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $z=[IO.Compression.ZipFile]::OpenRead((Get-Item $Zip).FullName)
    try{foreach($entry in $z.Entries){$contents[$entry.FullName]=$entry.CompressedLength}}finally{$z.Dispose()}
}
$items=Get-ChildItem $base -File -Force -Recurse | ForEach-Object {
    $name=$_.FullName.Substring($base.Length+1).Replace('\','/')
    if($_.Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Reparse point: $name"}
    [pscustomobject]@{Path=$name;Length=$_.Length;Allocated=[DiskInfo]::Allocation($_.FullName);Deflate=$contents[$name];Attributes=$_.Attributes.ToString();SHA256=(Get-FileHash -LiteralPath $_.FullName).Hash}
} | Sort-Object Allocated -Descending
if(!$items){throw 'No files found'}
$items | Export-Csv -LiteralPath $Csv -NoTypeInformation -Encoding utf8
[pscustomobject]@{Name=(Split-Path $Csv -Leaf);Count=$items.Count;Length=($items | Measure-Object Length -Sum).Sum;Allocated=($items | Measure-Object Allocated -Sum).Sum;Largest=$items[0].Path;LargestBytes=$items[0].Allocated}
