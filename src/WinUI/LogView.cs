using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Controls;

namespace PetitPlanetFpsUnlocker;

public sealed class DisplayLogItem
{
    internal LogRow Row { get; }
    public string Text { get; }

    internal DisplayLogItem(LogRow row, string text)
    {
        Row = row;
        Text = text;
    }

    public override string ToString() => Text;
}

public sealed partial class LogView : UserControl
{
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(5)};
    private readonly DispatcherTimer search=new(){Interval=TimeSpan.FromMilliseconds(160)};
    private CancellationTokenSource pending;
    private bool reload;
    private DisplayLogItem[] display=Array.Empty<DisplayLogItem>();
    private List<LogRow> rows=new();
    private int capacityHint=LogReader.InitialCapacity;
    private bool active;
    private bool clearing;
    private ScrollViewer scroll;
    private double lastOffset;
    private Func<string> feedbackProvider;
    internal Action<bool> ModalChanged;
    private static string Log=>DiagLogger.GetLogFilePath();

    private void SetFeedback(Func<string> provider)
    {
        feedbackProvider=provider;
        Feedback.Text=provider?.Invoke()??"";
    }
    internal void RefreshLanguage()
    {
        display=Array.Empty<DisplayLogItem>();
        if(active) Filter();
        else
        {
            if(feedbackProvider!=null)Feedback.Text=feedbackProvider();
        }
    }

    public LogView()
    {
        InitializeComponent();
        search.Tick+=(_,_)=>Filter();
        timer.Tick+=(_,_)=>{if(pending==null)Refresh();};
    }
    internal void SetActive(bool value)
    {
        if(active==value)return;
        active=value;
        Schedule(null,null);
        if(active)Refresh();
        else
        {
            search.Stop();
            reload=false;
            pending?.Cancel();
            Rows.ItemsSource=null;
            rows=new();
            display=Array.Empty<DisplayLogItem>();
            capacityHint=LogReader.InitialCapacity;
            SetFeedback(null);
        }
    }
    private void Schedule(object sender,RoutedEventArgs e)
    {
        if(active&&AutoRead.IsChecked==true)timer.Start();
        else timer.Stop();
    }
    private void SelectFile(object sender,SelectionChangedEventArgs e)=>Refresh();
    private void Reload(object sender,RoutedEventArgs e)=>Refresh();
    private async void Refresh()
    {
        if(!active)return;
        // The dispatcher owns this slot. Even a cancelled native read must finish
        // before another starts. Re-sample the latest source once per burst.
        if(pending!=null){reload=true;return;}
        do
        {
            reload=false;
            using var request=pending=new CancellationTokenSource();
            try
            {
                int source=SourceFile.SelectedIndex;
                var previous=rows;
                int hint=capacityHint;
                var (data,nextHint)=await Task.Run(()=>
                {
                    var loaded=LogReader.Load(Log,source,request.Token,previous,hint,out int next);
                    return (loaded,next);
                });
                if(request.IsCancellationRequested||!active||reload)continue;
                capacityHint=nextHint;
                if(!data.SequenceEqual(rows))
                {
                    rows=data;
                    display=Array.Empty<DisplayLogItem>();
                    Filter();
                }
                else { int count=Rows.Items.Count; SetFeedback(()=>count+Localization.T(" 条")); }
            }
            catch(OperationCanceledException){}
            catch(Exception){if(!request.IsCancellationRequested&&!reload)SetFeedback(()=>Localization.T("读取失败，请重试。"));}
            finally{pending=null;}
        } while(active&&reload);
    }
    private void SelectLevel(object sender,SelectionChangedEventArgs e)=>Filter();
    private void QueryChanged(object sender,TextChangedEventArgs e)
    {
        if(!active||clearing)return;
        search.Stop();
        search.Start();
    }
    private void Clear(object sender,RoutedEventArgs e)
    {
        clearing=true;
        try
        {
            Query.Text=Day.Text=Build.Text="";
            Level.SelectedIndex=SourceFile.SelectedIndex=0;
        }
        finally { clearing=false; }
        Filter();
    }
    // Identical redacted rows match the same filter. Only compute occurrence
    // numbers while restoring an actual selection, never for unselected lists.
    private static IEnumerable<(DisplayLogItem Item,int Ordinal)> Numbered(IEnumerable<DisplayLogItem> items)
    {
        var counts=new Dictionary<LogRow,int>();
        foreach(var item in items)
        {
            counts.TryGetValue(item.Row,out int index);
            counts[item.Row]=index+1;
            yield return (item,index);
        }
    }

    private void Filter()
    {
        if(!active||clearing)return;
        search.Stop();
        HashSet<(LogRow Row,int Ordinal)> selectedKeys=null;
        if(Rows.SelectedItems.Count>0)
        {
            var selected=Rows.SelectedItems.Cast<DisplayLogItem>().ToHashSet();
            selectedKeys=Numbered(Rows.Items.Cast<DisplayLogItem>())
                .Where(x=>selected.Contains(x.Item)).Select(x=>(x.Item.Row,x.Ordinal)).ToHashSet();
        }
        var level=Level.SelectedIndex>0?Level.SelectedItem.ToString():"";
        var dayText=Day.Text.Trim();
        var buildText=Build.Text.Trim();
        var queryText=Query.Text.Trim();
        var items=new List<DisplayLogItem>();
        if(display.Length!=rows.Count)display=new DisplayLogItem[rows.Count];
        for(int i=0;i<rows.Count;i++)
        {
            var r=rows[i];
            if(r.MatchText(level,dayText,buildText,queryText,Localization.T,display[i]?.Text) is string text)
                items.Add(display[i]??=new DisplayLogItem(r,text));
        }
        Rows.ItemsSource=items;
        if(selectedKeys is { Count: >0 })
        {
            foreach(var (item,ordinal) in Numbered(items))
                if(selectedKeys.Contains((item.Row,ordinal))) Rows.SelectedItems.Add(item);
        }
        int count=Rows.Items.Count;
        SetFeedback(()=>count+Localization.T(" 条"));
        Resume(null,null);
    }
    private void Resume(object sender,RoutedEventArgs e)
    {
        if(Follow.IsChecked==true&&Rows.Items.Count>0)Rows.ScrollIntoView(Rows.Items[Rows.Items.Count-1]);
    }
    private static ScrollViewer FindScroll(DependencyObject node)
    {
        if(node is ScrollViewer viewer)return viewer;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            if(FindScroll(VisualTreeHelper.GetChild(node,i)) is {} found)return found;
        return null;
    }
    private void HookScroll(object sender,RoutedEventArgs e)
    {
        scroll=FindScroll(Rows);
        if(scroll!=null)scroll.ViewChanged+=Moved;
    }
    private void UnhookScroll(object sender,RoutedEventArgs e)
    {
        if(scroll!=null)scroll.ViewChanged-=Moved;
        scroll=null;
    }
    private void Moved(object sender,ScrollViewerViewChangedEventArgs e)
    {
        if(scroll.VerticalOffset<lastOffset-1)Follow.IsChecked=false;
        lastOffset=scroll.VerticalOffset;
    }
    private string Result(bool selected=false)
    {
        if(search.IsEnabled)Filter();
        var selection=selected?Rows.SelectedItems.Cast<DisplayLogItem>().ToHashSet():null;
        return string.Join(Environment.NewLine,Rows.Items.Cast<DisplayLogItem>()
            .Where(r=>selection==null||selection.Contains(r)).Select(r=>r.Text));
    }
    private void CopySelection(object sender,RoutedEventArgs e)=>Copy(Result(true));
    private void CopyAll(object sender,RoutedEventArgs e)=>Copy(Result());
    private void Copy(string text)
    {
        if(text.Length==0){SetFeedback(()=>Localization.T("没有可复制的记录。"));return;}
        try
        {
            if(AppLifetime.Offline)File.WriteAllText(Path.Combine(AppLifetime.TestRoot,"clipboard.test"),text);
            else Win32Desktop.SetClipboardText(text);
            SetFeedback(()=>Localization.T("已复制脱敏内容。"));
        }
        catch(Exception){SetFeedback(()=>Localization.T("复制失败，请检查剪贴板。"));}
    }
    private void Export(object sender,RoutedEventArgs e)
    {
        if(AppLifetime.Offline)
        {
            try
            {
                string target=Path.Combine(AppLifetime.TestRoot,"export.test");
                LogReader.Export(target,Log,Result());
                SetFeedback(()=>Localization.T("已导出。"));
            }
            catch(Exception){SetFeedback(()=>Localization.T("无法保存，请选用可写目录和未使用的文件名。"));}
            return;
        }
        ModalChanged?.Invoke(true);
        try
        {
            string filter=Localization.T("文本")+" (*.txt)\0*.txt\0\0";
            string text=Result();
            while(Win32Desktop.PickSaveFile(StandardWindow.CurrentHandle,
                Localization.T("导出脱敏日志，请使用新文件名"),"diagnostics-safe.txt",filter,out string chosen,"txt"))
            {
                try
                {
                    LogReader.Export(chosen,Log,text);
                    SetFeedback(()=>Localization.T("已导出。"));
                    return;
                }
                catch(IOException) when(File.Exists(chosen))
                {
                    Win32Desktop.ShowMessage(StandardWindow.CurrentHandle,Localization.T("文件已存在，请改用新文件名。"),Localization.T("导出脱敏日志"));
                }
            }
        }
        catch(Exception){SetFeedback(()=>Localization.T("无法保存，请选用可写目录和未使用的文件名。"));}
        finally{ModalChanged?.Invoke(false);}
    }
    private void OpenRaw(object sender,RoutedEventArgs e)=>Open(false);
    private void OpenDirectory(object sender,RoutedEventArgs e)=>Open(true);
    private void Open(bool directory)
    {
        ModalChanged?.Invoke(true);
        try
        {
            if(Win32Desktop.ShowMessage(StandardWindow.CurrentHandle,Localization.T("原始日志可能包含路径、身份或启动参数，确认打开？"),Localization.T("隐私提醒"),
                Win32MessageButtons.YesNo,Win32MessageIcon.Warning,Win32MessageDefault.Button2)!=Win32DialogResult.Yes)return;
            string target=directory?Path.GetDirectoryName(Log):Log+(SourceFile.SelectedIndex==2?".1":"");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target){UseShellExecute=true});
        }
        catch(Exception){SetFeedback(()=>Localization.T("打开失败，请检查文件和默认应用。"));}
        finally{ModalChanged?.Invoke(false);}
    }
}
