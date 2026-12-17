using PetitPlanetFpsUnlocker;
static void Test(bool ok,string name)
{
    if(!ok)throw new Exception(name);
    Console.WriteLine("PASS "+name);
}
string folder=Directory.CreateTempSubdirectory().FullName;
string file=Path.Combine(folder,"diagnostics.log");
List<LogRow> Read()=>LogReader.Load(file,0,CancellationToken.None);
Test(Read().Count==0,"missing");
File.WriteAllText(file,"");
Test(Read().Count==0,"empty");
const string line="[2026-12-16T22:12:10.000Z] [v1.0.3-dev] [WARN] [Test] ";
File.WriteAllText(file+".1",line+"old\n");
File.WriteAllLines(file,new[]{line+"new",line+@"D:\Users\PRIVATE123",line+"username=PRIVATE123",line+"token PRIVATE123",
  line+"--launch PRIVATE123",line+"LaunchArgs: PRIVATE123",line+"密码 PRIVATE123",
  @"invalid \\net\PRIVATE123",new string('x',5000)+"PRIVATE123","unknown row"});
var rows=Read();
Test(rows[0].Text.EndsWith("old")&&rows[1].Text.EndsWith("new"),"rotation order");
Test(rows.Count(r=>r.Matches("WARN","2026-12","1.0.3","NEW"))==1,"combined filters");
Test(rows.Last().Text.EndsWith("unknown row"),"unknown");
var safe=string.Join("\n",rows);
Test(!safe.Contains("PRIVATE123"),"redaction");
LogReader.Export(file+".txt",file,safe);
Test(File.ReadAllText(file+".txt")==safe,"export");
foreach(var path in new[]{file,file+".1",file+".txt"}){
    try{LogReader.Export(path,file,safe);throw new Exception("overwritten");}catch(IOException){Test(true,"no overwrite");}
}
using(var locked=File.Open(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None))Test(Read().Last().Text.Contains("占用"),"lock");
File.WriteAllBytes(file,new byte[]{255,129,129});
Test(Read().Last().Text.Contains("编码"),"invalid UTF8");
File.WriteAllText(file,new string('y',600000));
Test(Read().Last().Text.Contains("变化"),"read bound");
using var cancel=new CancellationTokenSource();
cancel.Cancel();
try{LogReader.Load(file,0,cancel.Token);throw new Exception("cancel");}catch(OperationCanceledException){Test(true,"cancel");}
DiagLogger.SetLogFilePathForTesting(file);
var continuous=Task.Run(()=>{
    for(int i=0;i<1024;i++)DiagLogger.LogWarning("Test","item"+i+" "+new string('z',700)+" token=PRIVATE123");
});
int snapshots=0;
do{
    snapshots++;
    if(string.Join("\n",Read()).Contains("PRIVATE123"))throw new Exception("leak");
}while(!continuous.IsCompleted);
await continuous;
Test(File.ReadAllText(file).Contains("item1023 ")&&File.ReadAllText(file+".1").Contains("item")&&snapshots>0,"DiagLogger continuous rotation "+snapshots);
var writer=Task.Run(()=>{
    for(int i=0;i<300;i++){
        using(var s=new FileStream(file,FileMode.Append,FileAccess.Write,FileShare.Read)){
            using var t=new StreamWriter(s);
            t.WriteLine(line+"token=PRIVATE123");
        }
        if(i%15==0)File.Move(file,file+".1",true);
    }
});
int reads=0;
do{reads++;if(string.Join("\n",Read()).Contains("PRIVATE123"))throw new Exception("leak");}while(!writer.IsCompleted);
await writer;
Test(reads>0,"concurrent append / rotation "+reads);

namespace PetitPlanetFpsUnlocker
{
    internal static class AppLifetime
    {
        public static bool Isolated=>true;
        public static string TestRoot=>throw new InvalidOperationException();
    }
}
