using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Threading;

namespace PetitPlanetFpsUnlocker;

internal sealed record LogRow(string Source,string Date,string Version,string Level,string Text)
{
    internal bool IsNotice { get; init; }
    internal string NoticeKey { get; init; }
    internal string SafeCategory { get; init; }
    internal string SafeBody { get; init; }
    public override string ToString()=>Text;
    internal string FormatLocalized(Func<string,string> translate=null)
    {
        string T(string key)=>translate==null?key:translate(key);
        string src=T(Source);
        if (IsNotice) return src+" · "+T(NoticeKey??"");
        if (SafeCategory!=null && SafeBody!=null)
        {
            string cat = SafeCategory=="[已隐藏]" ? T("[已隐藏]") : SafeCategory;
            string body = SafeBody.EndsWith("[已隐藏]", StringComparison.Ordinal)
                ? SafeBody[..^"[已隐藏]".Length] + T("[已隐藏]")
                : SafeBody;
            return $"{src}  {Date}  {Version}  {Level}  {cat}  {body}";
        }
        return Text;
    }
    internal bool Matches(string level,string date,string version,string query,Func<string,string> translate=null)=>
        (level==""||Level==level)&&Date.StartsWith(date,StringComparison.Ordinal)&&
        Version.Contains(version,StringComparison.OrdinalIgnoreCase)&&
        (Text.Contains(query,StringComparison.OrdinalIgnoreCase) || FormatLocalized(translate).Contains(query,StringComparison.OrdinalIgnoreCase));
}

internal static class LogReader
{
    private const int Limit=512*1024;
    private static readonly Regex Header=new(@"^\[(\d{4}-\d\d-\d\dT[\d:.]+Z)\] \[(v[\d.]+(?:-dev| v[1-9]\d*)?)\] \[(INFO|WARN|ERROR)\] \[([^\]]+)\] (.*)$",RegexOptions.NonBacktracking);
    // Strict allowlist: only exact fixed phrases, recognized categories, and bounded
    // diagnostic tokens survive. Any unrecognized token truncates the line to [已隐藏].
    private static readonly HashSet<string> SafeCategories=new(StringComparer.Ordinal){
        "App","PE","Module","Process","Monitor","Config","Identity","Worker","Display",
        "Priority","Visibility","Thread","Discovery","UI","Window","Startup","HUD",
        "SessionDraft","Test","General"
    };
    private static readonly HashSet<string> SafePhrases=new(StringComparer.Ordinal){
        "Application started.",
        "Confirmed process exit",
        "Monitoring stopped",
        "Monitoring failed",
        "Confirmed tracked process exit after MonitoringError"
    };
    private static readonly HashSet<string> SafeLiterals=new(StringComparer.Ordinal){
        "stage=Runtime","stage=Startup","stage=BeforeWrite","stage=Visibility","stage=Discovery",
        "api=EnumProcessModulesEx","api=EnumProcessModulesEx/resize","api=GetModuleBaseNameW",
        "api=GetModuleInformation","api=WaitForSingleObject","api=ReadProcessMemory",
        "api=ReadProcessMemory/Readback","api=WriteProcessMemory","api=GetProcessTimes",
        "class=AccessDenied","class=EnumerationFailed","class=Absent","class=Empty",
        "class=Duplicate","class=NameFailed","class=InfoFailed","class=CheckFailed",
        "process=Running","process=Exited","process=CheckFailed",
        "result=Stop","result=Paused","result=Rejected","result=Retry","result=Continue",
        "mode=Launch","mode=Attach","mode=AutoAttach",
        "UserStopped","ConfirmedGameExit","MonitoringError",
        "Loaded","DiskSizeMismatch","ReloadedMismatch","Unverified"
    };
    private static bool UnsignedDigits(ReadOnlySpan<char> s,int maxLen)
    {
        return s.Length>=1 && s.Length<=maxLen && !s.ContainsAnyExceptInRange('0','9');
    }
    private static bool SignedDigits(ReadOnlySpan<char> s)
    {
        if (!s.IsEmpty && s[0]=='-') s=s[1..];
        return s.Length is >=1 and <=10 && !s.ContainsAnyExceptInRange('0','9');
    }
    private static bool HexDigits(ReadOnlySpan<char> s,int minLen,int maxLen)
    {
        if (s.Length<minLen || s.Length>maxLen) return false;
        foreach (char c in s) if (!char.IsAsciiHexDigit(c)) return false;
        return true;
    }
    private static readonly Regex UnityVersionRegex=new(@"^(?:unknown|\d{1,4}\.\d{1,4}\.\d{1,4}(?:\.\d{1,7}|[abfp]\d{1,3}(?:c\d{1,2})?)?)$",RegexOptions.NonBacktracking);
    private static bool UnityVer(ReadOnlySpan<char> s)
    {
        return !s.IsEmpty && s.Length<=24 && UnityVersionRegex.IsMatch(s);
    }
    private static bool KnownField(string token)
    {
        if (string.IsNullOrEmpty(token)) return false;
        var s=token.AsSpan();
        if (s.Length>1 && s[^1]==';') s=s[..^1];
        if (SafeLiterals.Contains(token) || (s.Length!=token.Length && SafeLiterals.Contains(s.ToString()))) return true;
        if (s.StartsWith("error=")) return SignedDigits(s["error=".Length..]);
        if (s.StartsWith("retries=")) return UnsignedDigits(s["retries=".Length..],3);
        if (s.StartsWith("ms=")) return UnsignedDigits(s["ms=".Length..],10);
        if (s.StartsWith("PID=")) return UnsignedDigits(s["PID=".Length..],10);
        if (s.StartsWith("TargetFps="))
        {
            s=s["TargetFps=".Length..];
            return s.SequenceEqual("1000") || (s.Length is >=1 and <=3 && s[0] is >= '1' and <= '9' && !s.ContainsAnyExceptInRange('0','9'));
        }
        if (s.StartsWith("(Win32=") && s.Length>=20 && s[^1]==')' && s[^12..^9].SequenceEqual("/0x"))
            return SignedDigits(s["(Win32=".Length..^12]) && HexDigits(s[^9..^1],8,8);
        if (s.StartsWith("UnityVersion=")) return UnityVer(s["UnityVersion=".Length..]);
        if (s.StartsWith("Verified=")) return s["Verified=".Length..].SequenceEqual("true") || s["Verified=".Length..].SequenceEqual("false");
        if (s.StartsWith("PeValid=")) return s["PeValid=".Length..].SequenceEqual("true") || s["PeValid=".Length..].SequenceEqual("false");
        if (s.StartsWith("Success=")) return s["Success=".Length..].SequenceEqual("true") || s["Success=".Length..].SequenceEqual("false");
        if (s.StartsWith("Rva=0x")) return HexDigits(s["Rva=0x".Length..],1,8);
        if (s.StartsWith("ModuleBase=0x")) return HexDigits(s["ModuleBase=0x".Length..],1,16);
        if (s.StartsWith("ModuleSize=0x")) return HexDigits(s["ModuleSize=0x".Length..],1,8);
        if (s.StartsWith("Status="))
        {
            var v=s["Status=".Length..];
            return v.SequenceEqual("Loaded") || v.SequenceEqual("DiskSizeMismatch") || v.SequenceEqual("ReloadedMismatch") || v.SequenceEqual("unknown");
        }
        if (s.StartsWith("Event="))
        {
            var v=s["Event=".Length..];
            return v.SequenceEqual("Exited") || v.SequenceEqual("Stopped") || v.SequenceEqual("Launched") || v.SequenceEqual("Attached") || v.SequenceEqual("LaunchFailed") || v.SequenceEqual("Unknown");
        }
        if (s.StartsWith("Action="))
        {
            var v=s["Action=".Length..];
            return v.SequenceEqual("Load") || v.SequenceEqual("Save") || v.SequenceEqual("Cleanup") || v.SequenceEqual("Config");
        }
        // Standalone negative integer (up to 10 digits) or small unsigned integer (<=6 digits) only.
        if (s[0]=='-') return SignedDigits(s);
        return UnsignedDigits(s,6);
    }

    internal static string Clean(string input)=>Clean(input,Environment.UserName);
    internal static string Clean(string input,string user)
    {
        if (string.IsNullOrEmpty(input)) return "[已隐藏]";
        var text=input.Replace('\0',' ').Replace('\t',' ');
        if (SafePhrases.Contains(text)) return text;
        if (TryMatchLifecyclePhrase(text, out string safeLifecycle)) return safeLifecycle;
        int start=0;
        bool keptAny=false;
        var tokens=text.Split(' ');
        foreach(string token in tokens)
        {
            int end=start+token.Length;
            if (token.Length==0)
            {
                start=end+1;
                continue;
            }
            // Exact allowlisted diagnostic grammar is immune to incidental short/medium username substrings.
            if (!KnownField(token))
                return keptAny ? text[..start]+"[已隐藏]" : "[已隐藏]";
            keptAny=true;
            start=end+1;
        }
        return keptAny ? text : "[已隐藏]";
    }
    private static bool TryMatchLifecyclePhrase(string text, out string safe)
    {
        safe = null;
        if (!text.StartsWith("Event=", StringComparison.Ordinal)) return false;
        int firstSemi = text.IndexOf("; ", StringComparison.Ordinal);
        if (firstSemi < 0) return false;
        int secondSemi = text.IndexOf("; ", firstSemi + 2, StringComparison.Ordinal);
        if (secondSemi < 0) return false;
        string evTok = text[..firstSemi];
        string pidTok = text[(firstSemi + 2)..secondSemi];
        string tail = text[(secondSemi + 2)..];
        if (!KnownField(evTok) || !pidTok.StartsWith("PID=", StringComparison.Ordinal) || !KnownField(pidTok))
            return false;
        if (!SafePhrases.Contains(tail)) return false;
        safe = text;
        return true;
    }
    internal static List<LogRow> Load(string path,int source,CancellationToken token)
    {
        var rows=new List<LogRow>();
        foreach(var file in new[]{path+".1",path})
        {
            bool old=file!=path;
            if(source==(old?1:2))continue;
            string label=old?"轮转":"当前";
            void Notice(string note)=>rows.Add(new(label,"","","",label+" · "+note) { IsNotice=true, NoticeKey=note });
            try
            {
                token.ThrowIfCancellationRequested();
                var (buffer,count,truncated)=DiagLogger.SnapshotLogs(()=>{
                    using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                    int length=(int)Math.Min(Limit,stream.Length);
                    var bytes=new byte[length];
                    int size=stream.ReadAtLeast(bytes,length,throwOnEndOfStream:false);
                    return (bytes,size,stream.Length>length||size<length);
                });
                using var lines=new StringReader(Encoding.UTF8.GetString(buffer,0,count).TrimStart('\uFEFF'));
                int number=0;
                while(lines.ReadLine() is string raw)
                {
                    token.ThrowIfCancellationRequested();
                    if(++number>4096){Notice("条目过多，已截断");break;}
                    if(raw.Length>4096){Notice("超长行已隐藏");continue;}
                    if(raw.Contains('\uFFFD')){Notice("编码异常，已隐藏");continue;}
                    var m=Header.Match(raw);
                    if(!m.Success){Notice("格式异常，已隐藏");continue;}
                    string Field(int i)=>m.Groups[i].Value;
                    string safeCat=SafeCategories.Contains(Field(4))?Field(4):"[已隐藏]";
                    string safeBody=Clean(Field(5));
                    rows.Add(new(label,Field(1),Field(2),Field(3),
                        $"{label}  {Field(1)}  {Field(2)}  {Field(3)}  {safeCat}  {safeBody}") {
                        SafeCategory=safeCat, SafeBody=safeBody
                    });
                }
                if(truncated)Notice("文件过大或已变化，请刷新");
            }
            catch(FileNotFoundException){}
            catch(DirectoryNotFoundException){}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){Notice("无法读取，请检查占用或访问权限");}
        }
        return rows;
    }
    internal static void Export(string file,string log,string text)
    {
        if((Path.GetFullPath(file).Equals(Path.GetFullPath(log),StringComparison.OrdinalIgnoreCase)||
             Path.GetFullPath(file).Equals(Path.GetFullPath(log+".1"),StringComparison.OrdinalIgnoreCase)))
            throw new IOException("请选择新文件");
        using var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var writer=new StreamWriter(output);
        writer.Write(text);
    }
}
