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
foreach(string diagnostic in new[]{"class=Transient retries=1 result=Retry","error=未知 process=Running class=Found result=Revalidate","stage=Startup/DLL api=GetMappedFileNameW error=5 process=Unverified class=AccessDenied result=Stop"}){
    File.WriteAllLines(file,new[]{line+"ms=85293 "+diagnostic,line+"ms=85293 "+diagnostic+"PRIVATE123"});
    var tested=Read();
    Test(tested.Count==2 && tested.Any(r=>r.Text.Contains(diagnostic)) && tested.All(r=>!r.Text.Contains("PRIVATE123")),"V3 module log "+diagnostic);
}
File.WriteAllText(file+".1",line+"Event=Stopped; PID=101\n");
File.WriteAllLines(file,new[]{line+"Event=Exited; PID=102",line+@"D:\Users\PRIVATE123",line+"username=PRIVATE123",line+"token PRIVATE123",
  line+"note=PRIVATE123",line+"stage=Runtime note=PRIVATE123 TargetFps=144",
  line+"--launch PRIVATE123",line+"LaunchArgs: PRIVATE123",line+"密码 PRIVATE123",
  @"invalid \\net\PRIVATE123",new string('x',5000)+"PRIVATE123","unknown row"});
var rows=Read();
{
    string sample=Path.Combine(folder,"refresh.log");
    string record=line+"Event=Exited; PID=102";
    File.WriteAllLines(sample,Enumerable.Repeat(record,1200).Append("invalid"));
    var first=LogReader.Load(sample,1,CancellationToken.None,null,LogReader.InitialCapacity,out int hint);
    var second=LogReader.Load(sample,1,CancellationToken.None,first,hint,out int next);
    Test(first.Count==1201 && hint>65536 && hint==next && second.Count==first.Count &&
        first.Zip(second,(a,b)=>object.ReferenceEquals(a,b)).All(same=>same),"reuse sanitized rows and notices");
    var stamp=File.GetLastWriteTimeUtc(sample);
    File.WriteAllLines(sample,Enumerable.Repeat(record,1199).Append(record.Replace("102","103")).Append("invalid"));
    File.SetLastWriteTimeUtc(sample,stamp);
    var third=LogReader.Load(sample,1,CancellationToken.None,second,next,out _);
    Test(third.Count==1201 && object.ReferenceEquals(second[0],third[0]) &&
        third[1199].Text.EndsWith("PID=103") && second[1199].Text.EndsWith("PID=102"),"same-length rewrite");
    File.AppendAllText(sample,record+"\n");
    var appended=LogReader.Load(sample,1,CancellationToken.None,third,next,out _);
    Test(appended.Count==1202 && ReferenceEquals(third[1200],appended[1200]) &&
        appended.Last().Text.EndsWith("PID=102"),"append after notice");
    File.Move(sample,sample+".1");
    var rotated=LogReader.Load(sample,2,CancellationToken.None,appended,next,out _);
    Test(rotated.Count==1202 && rotated.All(r=>r.Source=="轮转") &&
        !ReferenceEquals(rotated[0],appended[0]),"rotation and source switch invalidate reused source");
    File.Delete(sample+".1");
    string longBody=string.Join(" ",Enumerable.Repeat("PID=102",90));
    File.WriteAllText(sample,line+longBody);
    var longer=LogReader.Load(sample,1,CancellationToken.None,rotated,next,out _);
    Test(longer.Single().SafeBody==longBody,"long wire row crosses stack scratch boundary");
    File.WriteAllText(sample,"");
    Test(LogReader.Load(sample,1,CancellationToken.None,third,next,out int reset).Count==0 &&
        reset==LogReader.InitialCapacity,"truncation clears rows and resets size hint");
    File.Delete(sample);

    int attempts=0;
    int Retry(byte[] bytes,uint capacity,out uint length)
    {
        attempts++;
        if(attempts==1){length=capacity+1;return NativeCore.PP_ERR_BUFFER_TOO_SMALL;}
        bytes[0]=65;length=1;return NativeCore.PP_OK;
    }
    Test(NativeCore.CallUtf8(Retry,out var retried,16)==NativeCore.PP_OK && attempts==2 && retried=="A",
        "pooled decoder returns retried content");
    int growthCalls=0;
    int Growing(byte[] bytes,uint capacity,out uint length)
    {
        growthCalls++;
        length=capacity+1;
        return NativeCore.PP_ERR_BUFFER_TOO_SMALL;
    }
    Test(NativeCore.CallUtf8Buffer<uint>(Growing,(_,n)=>n,out var decoded,16)==NativeCore.PP_ERR_BUFFER_TOO_SMALL &&
        growthCalls==2 && decoded==0,"continued growth returns failure after one retry without decoding stale bytes");
    attempts=0;
    try
    {
        NativeCore.CallUtf8Buffer<int>(Retry,(_,_)=>throw new OperationCanceledException(),out _,16);
        throw new Exception("decoder cancellation swallowed");
    }
    catch(OperationCanceledException){Test(attempts==2,"decoder cancellation after buffer growth");}
}
string cached=rows[0].FormatLocalized(s=>"translated:"+s);
Test(ReferenceEquals(cached,rows[0].MatchText("","","","translated:",_=>throw new Exception("translated twice"),cached)) &&
    rows[0].MatchText("WARN","","","does-not-match",null,cached)==null,"v112 localized display cache respects filters");
Test(rows[0].Text.EndsWith("Event=Stopped; PID=101")&&rows[1].Text.EndsWith("Event=Exited; PID=102"),"rotation order");
Test(rows.Count(r=>r.MatchText("WARN","2026-12","1.0.3","EXITED")!=null)==1,"combined filters");
Test(rows[5].Text.Contains("  WARN  ")&&rows[5].Text.EndsWith("[已隐藏]")&&!rows[5].Text.Contains("PRIVATE123"),"unknown key-value hidden with header preserved");
Test(rows[6].Text.EndsWith("stage=Runtime [已隐藏]")&&!rows[6].Text.Contains("TargetFps=144"),"mixed line keeps safe prefix and hides unknown tail");
Test(rows.Last().Text.EndsWith("格式异常，已隐藏")&&!rows.Last().Text.Contains("unknown row"),"malformed line hidden");
var safe=string.Join("\n",rows);
Test(!safe.Contains("PRIVATE123")&&!safe.Contains("unknown row"),"redaction");
const string fields="stage=Runtime api=EnumProcessModulesEx/resize error=-1 class=AccessDenied TargetFps=144 UserStopped (Win32=5/0x00000005)";
Test(LogReader.Clean(fields+" A", "A")==fields+" [已隐藏]","short username and known literals");
Test(LogReader.Clean("api=EnumProcessModulesEx", "Enum")=="api=EnumProcessModulesEx","4-char username does not mask known api literal");
Test(LogReader.Clean("Enum", "Enum")=="[已隐藏]","standalone username hidden");
Test(LogReader.Clean("note=PRIVATE123", "")=="[已隐藏]","unknown field strictly hidden");
Test(LogReader.Clean("unknown free text", "")=="[已隐藏]","free text strictly hidden");
Test(LogReader.Clean("-42", "")=="-42","standalone negative integer allowed");
Test(LogReader.Clean("123456789", "")=="[已隐藏]","long bare unsigned number hidden");
Test(LogReader.Clean("Event=Exited; PID=1234; Confirmed process exit", "")=="Event=Exited; PID=1234; Confirmed process exit","real lifecycle phrase allowed");
Test(LogReader.Clean("Event=Stopped; PID=1234; Monitoring stopped", "")=="Event=Stopped; PID=1234; Monitoring stopped","real stopped phrase allowed");
Test(LogReader.Clean("Event=Exited; PID=1234; Confirmed process exit note=PRIVATE123", "")=="Event=Exited; PID=1234; [已隐藏]","lifecycle phrase with trailing secret rejected");
Test(LogReader.Clean("stage=Runtime; class=AccessDenied", "")=="stage=Runtime; class=AccessDenied","safe literals accept trailing semicolon");
Test(LogReader.Clean(fields)==fields,"retain fixed fields and Win32");
Test(LogReader.Clean("(Win32=-1/0xFFFFFFFF)")=="(Win32=-1/0xFFFFFFFF)","negative Win32");
foreach (var diagnostic in new[] { "error=-1234567890", "TargetFps=1", "TargetFps=999", "TargetFps=1000",
    "api=EnumProcessModulesEx", "(Win32=0/0x1234aBcD)", "(Win32=-2147483648/0x80000000)",
    "UnityVersion=6000.0.1f1; Verified=true; PeValid=true; Rva=0x1234ABCD",
    "UnityVersion=2022.3.45f1c1", "UnityVersion=2020.3.0a1", "UnityVersion=2023.1.0b5", "UnityVersion=2019.4.1p2",
    "UnityVersion=6000.0.1.1234567", "UnityVersion=6000.0.1", "UnityVersion=unknown",
    "ModuleBase=0x7FF600000000; ModuleSize=0x158A3000; Status=Loaded",
    "Event=Launched; PID=1234; (Win32=0/0x00000000)" })
    Test(LogReader.Clean(diagnostic, "")==diagnostic, "exact diagnostic grammar");
foreach (var malformed in new[] { "error=-", "error=12345678901", "error=+1", "TargetFps=-9", "TargetFps=000",
    "TargetFps=099", "TargetFps=1001", "TargetFps=１", "targetfps=1", "api=EnumProcessModulesEx/",
    "(Win32=0/0x1234567)", "(Win32=0/0x12345XYZ)", "(Win32=/0xFFFFFFFF)", "STAGE=Runtime", "-p",
    "UnityVersion=1PRIVATE123", "UnityVersion=6000.0.1PRIVATE123", "UnityVersion=1234567890", "UnityVersion=1.2.3x1", "UnityVersion=99999.0.0f1",
    "note=PRIVATE123", "foo=bar" })
    Test(LogReader.Clean(malformed+" PRIVATE123", "")=="[已隐藏]", "reject malformed field and tail");
// Unknown header category must be redacted while preserving timestamp/version/level.
File.WriteAllText(file+".1",line.Replace("[Test]","[UserCatPRIVATE123]")+"TargetFps=120\n");
var catRows=LogReader.Load(file,2,CancellationToken.None);
Test(catRows.Count==1 && catRows[0].Text.Contains("[已隐藏]") && catRows[0].Text.Contains("TargetFps=120") && !catRows[0].Text.Contains("UserCatPRIVATE123"),"unknown category hidden on rotated log");
File.WriteAllText(file+".1",line+"Event=Stopped; PID=101\n");
foreach(string secret in new[]{
    @"C:\My Documents\PRIVATE123", @"\\server\a b\PRIVATE123", "PRIVATE123@example.invalid",
    "username=PRIVATE123", "bearer PRIVATE123", "key PRIVATE123", "token --x PRIVATE123",
    "启动参数 PRIVATE123", "--target PRIVATE123", "api=EnumProcessModulesEx/resizePRIVATE123",
    "class=PRIVATE123", "stage=RuntimePRIVATE123", "TargetFps=144PRIVATE123", "(Win32=5/0xPRIVATE123)"
})
    Test(!LogReader.Clean(fields+" "+secret).Contains("PRIVATE123"),"hidden after readable fields");
Test(!LogReader.Clean("token abc TargetFps=144 PRIVATE123").Contains("PRIVATE123"),"no resume inside secret");
var localizedRow=new LogRow("轮转","","","","轮转 · 条目过多，已截断") { IsNotice=true, NoticeKey="条目过多，已截断" };
Test(localizedRow.FormatLocalized()=="轮转 · 条目过多，已截断","log row source and notice structured format");
Test(localizedRow.FormatLocalized(k=>k=="轮转"?"Rotated":k=="条目过多，已截断"?"Too many entries; truncated":k)=="Rotated · Too many entries; truncated","log row formats source and notice via active translator");
var hiddenRow=new LogRow("当前","2026-12-16T22:12:10.000Z","v1.0.4 v1","WARN","当前  2026-12-16T22:12:10.000Z  v1.0.4 v1  WARN  [已隐藏]  stage=Runtime [已隐藏]") { SafeCategory="[已隐藏]", SafeBody="stage=Runtime [已隐藏]" };
int translations = 0;
string TranslateOnce(string key) { translations++; return key == "轮转" ? "Rotated" : key; }
Test(localizedRow.MatchText("", "", "", "rotated", TranslateOnce)=="Rotated · 条目过多，已截断" && translations==2,
    "localized search reuses display text without translating twice");
Test(localizedRow.MatchText("", "", "", "轮转", TranslateOnce)!=null &&
    localizedRow.MatchText("", "", "", "not found", TranslateOnce)==null, "match original and localized fields");
Test(object.ReferenceEquals(hiddenRow.Text, hiddenRow.FormatLocalized(k => k)), "unchanged display text shares its sanitized string");
Test(object.ReferenceEquals(localizedRow.Text, localizedRow.FormatLocalized()), "unchanged notice shares its sanitized string");
Test(hiddenRow.FormatLocalized(k=>k=="当前"?"Current":k=="[已隐藏]"?"[Hidden]":k)=="Current  2026-12-16T22:12:10.000Z  v1.0.4 v1  WARN  [Hidden]  stage=Runtime [Hidden]","log row translates hidden markers in active locale");
Test(rows[0].SafeCategory=="Test" && rows[0].SafeBody=="Event=Stopped; PID=101","log row preserves structured category and body");
LogReader.Export(file+".txt",file,safe);
Test(File.ReadAllText(file+".txt")==safe,"export");
foreach(var path in new[]{file,file+".1",file+".txt"}){
    var original=File.ReadAllBytes(path);
    try{LogReader.Export(path,file,"attempt");throw new Exception("overwritten");}
    catch(IOException){Test(File.ReadAllBytes(path).SequenceEqual(original),"no overwrite");}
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
File.WriteAllText(file,"");
DiagLogger.LogWarning("Test","TargetFps=144");
Test(Read().Any(r=>r.Version=="v"+DiagLogger.ToolVersion && r.MatchText("WARN","",DiagLogger.ToolVersion,"TargetFps=144")!=null),"candidate version round-trip");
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
static void ValidateRotationStats(
    int moveAttempts,int moveSuccesses,int moveDenied,int moveOtherFailures,
    int recreateAttempts,int recreateSuccesses,int recreateDenied,int recreateOtherFailures,
    int markerAttempts,int markerSuccesses,int markerDenied,int markerOtherFailures,
    int overlap,bool markerSeenConcurrent,bool markerSeenAny,int reads)
{
    if(moveAttempts<=0)throw new Exception("synthetic rotation had zero move attempts");
    if(moveSuccesses+moveDenied+moveOtherFailures!=moveAttempts)
        throw new Exception($"move outcome sum mismatch: ok={moveSuccesses}+denied={moveDenied}+other={moveOtherFailures} != attempts={moveAttempts}");
    if(moveOtherFailures>0)throw new Exception("synthetic rotation encountered unexpected move failure count="+moveOtherFailures);
    if(moveSuccesses<=0)throw new Exception("synthetic rotation had ZERO move successes (attempts="+moveAttempts+", denied_0x80070005="+moveDenied+")");
    if(recreateAttempts!=moveSuccesses)
        throw new Exception($"recreateAttempts ({recreateAttempts}) != moveSuccesses ({moveSuccesses})");
    if(recreateSuccesses+recreateDenied+recreateOtherFailures!=recreateAttempts)
        throw new Exception("recreate outcome sum mismatch");
    if(recreateDenied>0||recreateOtherFailures>0)
        throw new Exception($"recreate failures unexpected: denied={recreateDenied} other={recreateOtherFailures}");
    if(markerAttempts!=recreateSuccesses)
        throw new Exception($"markerAttempts ({markerAttempts}) != recreateSuccesses ({recreateSuccesses})");
    if(markerSuccesses+markerDenied+markerOtherFailures!=markerAttempts)
        throw new Exception("marker write outcome sum mismatch");
    if(markerDenied>0||markerOtherFailures>0)
        throw new Exception($"marker write failures unexpected: denied={markerDenied} other={markerOtherFailures}");
    if(markerSuccesses<=0)throw new Exception("synthetic rotation had ZERO marker write successes");
    if(reads<=0)throw new Exception("synthetic rotation reader made zero reads");
    if(overlap<=0)throw new Exception("UNCOVERED: synthetic rotation had ZERO read/write overlap");
    if(!markerSeenAny)throw new Exception("synthetic rotation did not observe identifiable post-rotation content");
    if(!markerSeenConcurrent)throw new Exception("UNCOVERED: post-rotation marker was only seen after writer exited, never concurrently");
}
static void RunSyntheticRotation(
    string targetFile,bool forceAllDenied,
    out int moveAttempts,out int moveSuccesses,out int moveDenied,out int moveOther,out int firstMoveFail,out string firstMoveOther,
    out int recreateAttempts,out int recreateSuccesses,out int recreateDenied,out int recreateOther,
    out int markerAttempts,out int markerSuccesses,out int markerDenied,out int markerOther,
    out int overlap,out bool markerSeenConcurrent,out bool markerSeenAny,out int reads)
{
    int lMoveAtt=0,lMoveOk=0,lMoveDen=0,lMoveOth=0,lFirstMoveFail=-1;
    int lRecAtt=0,lRecOk=0,lRecDen=0,lRecOth=0;
    int lMkAtt=0,lMkOk=0,lMkDen=0,lMkOth=0;
    int lOverlap=0,lWriterActive=0,lWriterExited=0,lReaderInsideActive=0;
    string lFirstMoveOther="";
    string lastMarker="";
    int lastRotatedId=-1;
    using var writerEntered=new ManualResetEventSlim(false);
    using var readerEntered=new ManualResetEventSlim(false);
    using var markerPublished=new ManualResetEventSlim(false);
    using var readerObservedMarker=new ManualResetEventSlim(false);
    var writer=Task.Run(()=>{
        bool syncedStart=false;
        bool heldForMarker=false;
        try{
        for(int i=0;i<300;i++){
            Interlocked.Exchange(ref lWriterActive,1);
            try{
                if(!syncedStart){
                    syncedStart=true;
                    writerEntered.Set();
                    readerEntered.Wait(2000);
                }
                string marker=(lastRotatedId>=0)?($"ms={900000+lastRotatedId} "):"";
                using(var s=new FileStream(targetFile,FileMode.Append,FileAccess.Write,FileShare.Read)){
                    using var t=new StreamWriter(s);
                    t.WriteLine(line+marker+"token=PRIVATE123");
                }
                // Intentionally unlocked synthetic stress writer (no DiagLogger._logLock).
                // Move, recreate, and marker-write are counted in separate stages so every move has exactly one outcome.
                if(i%15==0){
                    int idx=Interlocked.Increment(ref lMoveAtt);
                    bool moved=false;
                    try{
                        if(forceAllDenied)throw new UnauthorizedAccessException("forced denial"){HResult=unchecked((int)0x80070005)};
                        File.Move(targetFile,targetFile+".1",true);
                        Interlocked.Increment(ref lMoveOk);
                        moved=true;
                    }
                    catch(UnauthorizedAccessException ex) when(ex.HResult==unchecked((int)0x80070005)){
                        Interlocked.Increment(ref lMoveDen);
                        Interlocked.CompareExchange(ref lFirstMoveFail,idx,-1);
                    }
                    catch(Exception ex){
                        Interlocked.Increment(ref lMoveOth);
                        Interlocked.CompareExchange(ref lFirstMoveFail,idx,-1);
                        if(lFirstMoveOther.Length==0)lFirstMoveOther=ex.GetType().Name+":0x"+ex.HResult.ToString("X8");
                    }
                    if(moved){
                        bool recreated=false;
                        FileStream createdStream=null;
                        Interlocked.Increment(ref lRecAtt);
                        try{
                            createdStream=new FileStream(targetFile,FileMode.Create,FileAccess.Write,FileShare.Read);
                            Interlocked.Increment(ref lRecOk);
                            recreated=true;
                        }
                        catch(UnauthorizedAccessException ex) when(ex.HResult==unchecked((int)0x80070005)){
                            Interlocked.Increment(ref lRecDen);
                        }
                        catch(Exception ex){
                            Interlocked.Increment(ref lRecOth);
                            if(lFirstMoveOther.Length==0)lFirstMoveOther="recreate:"+ex.GetType().Name+":0x"+ex.HResult.ToString("X8");
                        }
                        if(recreated){
                            using(createdStream){
                                Interlocked.Increment(ref lMkAtt);
                                try{
                                    using var t2=new StreamWriter(createdStream);
                                    t2.WriteLine(line+$"ms={900000+idx} token=PRIVATE123");
                                    t2.Flush();
                                    Interlocked.Increment(ref lMkOk);
                                    lastRotatedId=idx;
                                    Volatile.Write(ref lastMarker,$"ms={900000+idx}");
                                    markerPublished.Set();
                                }
                                catch(UnauthorizedAccessException ex) when(ex.HResult==unchecked((int)0x80070005)){
                                    Interlocked.Increment(ref lMkDen);
                                }
                                catch(Exception ex){
                                    Interlocked.Increment(ref lMkOth);
                                    if(lFirstMoveOther.Length==0)lFirstMoveOther="marker:"+ex.GetType().Name+":0x"+ex.HResult.ToString("X8");
                                }
                            }
                            if(!heldForMarker && markerPublished.IsSet){
                                heldForMarker=true;
                                readerObservedMarker.Wait(2000);
                            }
                        }
                    }
                }
                if(i==299 && !forceAllDenied && Volatile.Read(ref lReaderInsideActive)==0){
                    readerEntered.Wait(2000);
                }
            }finally{Interlocked.Exchange(ref lWriterActive,0);}
        }
        writerEntered.Set();
        }finally{Interlocked.Exchange(ref lWriterExited,1);}
    });
    int lReads=0;
    bool lMarkerConcurrent=false;
    bool lMarkerAny=false;
    writerEntered.Wait(2000);
    readerEntered.Set();
    do{
        bool writerActiveAtStart=Volatile.Read(ref lWriterActive)==1;
        if(writerActiveAtStart){
            Interlocked.Increment(ref lOverlap);
            Interlocked.Exchange(ref lReaderInsideActive,1);
        }
        lReads++;
        var snapRows=LogReader.Load(targetFile,0,CancellationToken.None);
        var joined=string.Join("\n",snapRows);
        if(joined.Contains("PRIVATE123"))throw new Exception("leak");
        string mk=Volatile.Read(ref lastMarker);
        if(mk.Length>0 && joined.Contains(mk)){
            lMarkerAny=true;
            // Check lWriterExited AFTER Load completes so a stall past writer's 2s wait cannot falsely pass.
            if(Volatile.Read(ref lWriterExited)==0){
                lMarkerConcurrent=true;
                readerObservedMarker.Set();
            }
        }
    }while(!writer.IsCompleted);
    writer.GetAwaiter().GetResult();
    if(!lMarkerAny && lastMarker.Length>0){
        var finalRows=LogReader.Load(targetFile,0,CancellationToken.None);
        var finalJoined=string.Join("\n",finalRows);
        if(finalJoined.Contains("PRIVATE123"))throw new Exception("leak");
        // Clean() stops before token=PRIVATE123, preserving allowed prefix ms=9000xx
        lMarkerAny=finalJoined.Contains(lastMarker);
    }
    moveAttempts=lMoveAtt;moveSuccesses=lMoveOk;moveDenied=lMoveDen;moveOther=lMoveOth;
    firstMoveFail=lFirstMoveFail;firstMoveOther=lFirstMoveOther;
    recreateAttempts=lRecAtt;recreateSuccesses=lRecOk;recreateDenied=lRecDen;recreateOther=lRecOth;
    markerAttempts=lMkAtt;markerSuccesses=lMkOk;markerDenied=lMkDen;markerOther=lMkOth;
    overlap=lOverlap;markerSeenConcurrent=lMarkerConcurrent;markerSeenAny=lMarkerAny;reads=lReads;
}
// Negative test 1: all moves denied (0 successes) MUST fail validation.
RunSyntheticRotation(file,true,
    out int nMA,out int nMO,out int nMD,out int nMF,out int nFirst,out string nErr,
    out int nRA,out int nRO,out int nRD,out int nRF,
    out int nWA,out int nWO,out int nWD,out int nWF,
    out int nOv,out bool nMkConc,out bool nMkAny,out int nReads);
bool negativeRejected=false;
try{ValidateRotationStats(nMA,nMO,nMD,nMF,nRA,nRO,nRD,nRF,nWA,nWO,nWD,nWF,nOv,nMkConc,nMkAny,nReads);}catch(Exception){negativeRejected=true;}
Test(negativeRejected && nMA==20 && nMO==0 && nMD==20 && nRA==0 && nWA==0 && nFirst==1,
    "synthetic rotation negative test rejects zero move successes (moveAtt="+nMA+" moveOk="+nMO+" moveDenied="+nMD+" recreateAtt="+nRA+" markerAtt="+nWA+" firstFail="+nFirst+")");
// Negative test 2: zero overlap MUST fail validation as UNCOVERED.
bool zeroOverlapRejected=false;
try{ValidateRotationStats(20,20,0,0,20,20,0,0,20,20,0,0,0,false,true,10);}catch(Exception ex){zeroOverlapRejected=ex.Message.Contains("UNCOVERED");}
Test(zeroOverlapRejected,"synthetic rotation negative test rejects zero overlap as UNCOVERED");
// Negative test 3: double-counted move outcome sum MUST fail validation.
bool badSumRejected=false;
try{ValidateRotationStats(20,20,1,0,20,20,0,0,20,20,0,0,5,true,true,10);}catch(Exception ex){badSumRejected=ex.Message.Contains("sum mismatch");}
Test(badSumRejected,"synthetic rotation negative test rejects double-counted move outcomes");
// Negative test 4: marker only seen post-writer (not concurrently) MUST fail validation as UNCOVERED.
bool postOnlyRejected=false;
try{ValidateRotationStats(20,20,0,0,20,20,0,0,20,20,0,0,5,false,true,10);}catch(Exception ex){postOnlyRejected=ex.Message.Contains("UNCOVERED");}
Test(postOnlyRejected,"synthetic rotation negative test rejects post-writer-only marker observation");
// Normal concurrent append/rotation across 3 repeated rounds with split stage counts and strict sync-point overlap check.
for(int round=1;round<=3;round++){
    File.WriteAllText(file,"");
    if(File.Exists(file+".1"))File.Delete(file+".1");
    RunSyntheticRotation(file,false,
        out int mAtt,out int mOk,out int mDen,out int mOth,out int first,out string err,
        out int rAtt,out int rOk,out int rDen,out int rOth,
        out int wAtt,out int wOk,out int wDen,out int wOth,
        out int ov,out bool mkConc,out bool mkAny,out int rds);
    ValidateRotationStats(mAtt,mOk,mDen,mOth,rAtt,rOk,rDen,rOth,wAtt,wOk,wDen,wOth,ov,mkConc,mkAny,rds);
    Test(true,$"concurrent append / rotation r{round} reads={rds} overlap={ov} move={mOk}/{mAtt}(den={mDen},oth={mOth},first={first}) recreate={rOk}/{rAtt}(den={rDen},oth={rOth}) markerWrite={wOk}/{wAtt}(den={wDen},oth={wOth}) markerConcurrent={mkConc} markerAny={mkAny}"+(err.Length>0?(" firstOther="+err):""));
}
