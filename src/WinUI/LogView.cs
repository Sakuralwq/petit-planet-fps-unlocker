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

public sealed partial class LogView : UserControl
{
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(5)};
    private CancellationTokenSource pending;
    private List<LogRow> rows=new();
    private bool active;
    private bool languageDirty;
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
        if(active) Filter();
        else
        {
            languageDirty=true;
            if(feedbackProvider!=null)Feedback.Text=feedbackProvider();
        }
    }

    public LogView()
    {
        InitializeComponent();
        timer.Tick+=(_,_)=>{if(pending==null)Refresh();};
    }
    internal void SetActive(bool value)
    {
        if(active==value)return;
        active=value;
        Schedule(null,null);
        if(active)Refresh();
        else pending?.Cancel();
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
        pending?.Cancel();
        using var request=pending=new CancellationTokenSource();
        try
        {
            int source=SourceFile.SelectedIndex;
            var data=await Task.Run(()=>LogReader.Load(Log,source,request.Token));
            if(request.IsCancellationRequested||!active)return;
            if(languageDirty || !data.SequenceEqual(rows)){languageDirty=false;rows=data;Filter();}
            else { int count=Rows.Items.Count; SetFeedback(()=>count+Localization.T(" 条")); }
        }
        catch(OperationCanceledException){}
        catch(Exception){if(!request.IsCancellationRequested)SetFeedback(()=>Localization.T("读取失败，请重试。"));}
        finally{if(request==pending)pending=null;}
    }
    private void SelectLevel(object sender,SelectionChangedEventArgs e)=>Filter();
    private void QueryChanged(object sender,TextChangedEventArgs e)=>Filter();
    private void Clear(object sender,RoutedEventArgs e)
    {
        Query.Text=Day.Text=Build.Text="";
        Level.SelectedIndex=SourceFile.SelectedIndex=0;
        Filter();
    }
    private sealed record DisplayLogItem(LogRow Row,int Ordinal,string Text)
    {
        public override string ToString()=>Text;
    }
    private void Filter()
    {
        if(!active)return;
        languageDirty=false;
        var selectedKeys=new HashSet<(LogRow Row,int Ordinal)>();
        foreach(var selected in Rows.SelectedItems)
            if(selected is DisplayLogItem d) selectedKeys.Add((d.Row,d.Ordinal));
        var level=Level.SelectedIndex>0?Level.SelectedItem.ToString():"";
        var dayText=Day.Text.Trim();
        var buildText=Build.Text.Trim();
        var queryText=Query.Text.Trim();
        var seenCounts=new Dictionary<LogRow,int>();
        var items=new List<DisplayLogItem>();
        foreach(var r in rows)
        {
            seenCounts.TryGetValue(r,out int occ);
            seenCounts[r]=occ+1;
            if(!r.Matches(level,dayText,buildText,queryText,Localization.T))continue;
            items.Add(new DisplayLogItem(r,occ,r.FormatLocalized(Localization.T)));
        }
        Rows.ItemsSource=items;
        if(selectedKeys.Count>0)
        {
            foreach(var item in items)
                if(selectedKeys.Contains((item.Row,item.Ordinal))) Rows.SelectedItems.Add(item);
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
    private string Result(bool selected=false)=>string.Join(Environment.NewLine,
        Rows.Items.Cast<DisplayLogItem>().Where(r=>!selected||Rows.SelectedItems.Contains(r)).Select(r=>r.Text));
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
