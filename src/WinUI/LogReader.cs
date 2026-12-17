using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Threading;

namespace PetitPlanetFpsUnlocker;

internal sealed record LogRow(string Source,string Date,string Version,string Level,string Text)
{
    public override string ToString()=>Text;
    internal bool Matches(string level,string date,string version,string query)=>
        (level==""||Level==level)&&Date.StartsWith(date,StringComparison.Ordinal)&&
        Version.Contains(version,StringComparison.OrdinalIgnoreCase)&&Text.Contains(query,StringComparison.OrdinalIgnoreCase);
}

internal static class LogReader
{
    private const int Limit=512*1024;
    private static readonly Regex Header=new(@"^\[(\d{4}-\d\d-\d\dT[\d:.]+Z)\] \[(v[\d.]+(?:-dev)?)\] \[(INFO|WARN|ERROR)\] \[([^\]]+)\] (.*)$",RegexOptions.NonBacktracking);
    // Discard the rest of a sensitive line, including any unquoted argument values.
    private static readonly Regex Private=new(@"(?i)(?:[a-z]:|[\\/]|%[^%]+%|@|(?:user(?:name)?|login|token|secret|pass(?:word|wd)?|pwd|authorization|bearer|cookie|sessionid|credentials?|key|signature|(?:launch)?args?|arguments?|commandline|cmdline|api[_-]?key|用户|口令|密码|密钥|参数|令牌)|(?:^|\s)-\w|--|[a-z0-9_]{32,}).*",RegexOptions.NonBacktracking);
    internal static string Clean(string input)
    {
        var text=input.Replace('\0',' ').Replace('\t',' ');
        if(Environment.UserName.Length>0)text=text.Replace(Environment.UserName,"[已隐藏]",StringComparison.OrdinalIgnoreCase);
        return Private.Replace(text,"[已隐藏]");
    }
    internal static List<LogRow> Load(string path,int source,CancellationToken token)
    {
        var rows=new List<LogRow>();
        foreach(var file in new[]{path+".1",path})
        {
            bool old=file!=path;
            if(source==(old?1:2))continue;
            string label=old?"轮转":"当前";
            void Notice(string note)=>rows.Add(new(label,"","","",label+" · "+note));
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
                    if(!m.Success){Notice(Clean(raw));continue;}
                    string Field(int i)=>m.Groups[i].Value;
                    rows.Add(new(label,Field(1),Field(2),Field(3),
                        $"{label}  {Field(1)}  {Field(2)}  {Field(3)}  {Clean(Field(4))}  {Clean(Field(5))}"));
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
