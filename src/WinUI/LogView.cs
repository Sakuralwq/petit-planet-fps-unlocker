using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Controls;
using Forms=System.Windows.Forms;

namespace PetitPlanetFpsUnlocker;

public sealed partial class LogView : UserControl
{
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(5)};
    private CancellationTokenSource pending;
    private List<LogRow> rows=new();
    private bool active;
    private ScrollViewer scroll;
    private double lastOffset;
    private static string Log=>DiagLogger.GetLogFilePath();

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
            if(!data.SequenceEqual(rows)){rows=data;Filter();}
            else Feedback.Text=Rows.Items.Count+" 条";
        }
        catch(OperationCanceledException){}
        catch(Exception){if(!request.IsCancellationRequested)Feedback.Text="读取失败，请重试。";}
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
    private void Filter()
    {
        if(!active)return;
        var level=Level.SelectedIndex>0?Level.SelectedItem.ToString():"";
        Rows.ItemsSource=rows.Where(r=>r.Matches(level,Day.Text.Trim(),Build.Text.Trim(),Query.Text.Trim())).ToList();
        Feedback.Text=Rows.Items.Count+" 条";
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
        Rows.Items.Cast<LogRow>().Where(r=>!selected||Rows.SelectedItems.Contains(r)).Select(r=>r.Text));
    private void CopySelection(object sender,RoutedEventArgs e)=>Copy(Result(true));
    private void CopyAll(object sender,RoutedEventArgs e)=>Copy(Result());
    private void Copy(string text)
    {
        if(text.Length==0){Feedback.Text="没有可复制的记录。";return;}
        try
        {
            if(AppLifetime.Offline)File.WriteAllText(Path.Combine(AppLifetime.TestRoot,"clipboard.test"),text);
            else Forms.Clipboard.SetText(text);
            Feedback.Text="已复制脱敏内容。";
        }
        catch(Exception){Feedback.Text="复制失败，请检查剪贴板。";}
    }
    private void Export(object sender,RoutedEventArgs e)
    {
        try
        {
            using var dialog=new Forms.SaveFileDialog {FileName="diagnostics-safe.txt",Filter="文本|*.txt",RestoreDirectory=true};
            string text=Result();
            if(dialog.ShowDialog()!=Forms.DialogResult.OK)return;
            LogReader.Export(dialog.FileName,Log,text);
            Feedback.Text="已导出。";
        }
        catch(Exception){Feedback.Text="无法保存，请选用可写目录和未使用的文件名。";}
    }
    private void OpenRaw(object sender,RoutedEventArgs e)=>Open(false);
    private void OpenDirectory(object sender,RoutedEventArgs e)=>Open(true);
    private void Open(bool directory)
    {
        if(Forms.MessageBox.Show("原始日志可能包含路径、身份或启动参数，确认打开？","隐私提醒",
            Forms.MessageBoxButtons.YesNo,Forms.MessageBoxIcon.Warning,Forms.MessageBoxDefaultButton.Button2)!=Forms.DialogResult.Yes)return;
        try
        {
            string target=directory?Path.GetDirectoryName(Log):Log+(SourceFile.SelectedIndex==2?".1":"");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target){UseShellExecute=true});
        }
        catch(Exception){Feedback.Text="打开失败，请检查文件和默认应用。";}
    }
}
