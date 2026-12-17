using System;
using System.Threading;
using Microsoft.UI.Xaml;
using Microsoft.UI.Dispatching;
using Forms = System.Windows.Forms;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows10.0.19041.0")]
namespace PetitPlanetFpsUnlocker;

public sealed partial class StandardApp : Application
{
    public StandardApp() { InitializeComponent(); }
    private Window window;
    [STAThread]
    static void Main()
    {
        AppLifetime.Initialize();
        using var gate = AppLifetime.Acquire(out bool owner);
        if (!owner)
        {
            Forms.MessageBox.Show("已有标准版或 Lite 在运行，请检查系统托盘。","星布谷地");
            return;
        }
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ => {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new StandardApp();
        });
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            window = new StandardWindow();
            window.Activate();
        }
        catch (OperationCanceledException) { Exit(); }
        catch (Exception ex)
        {
            DiagLogger.LogException("Startup","WinUI",ex);
            Forms.MessageBox.Show(DiagLogger.RedactSensitivePaths(ex.Message),"启动失败");
            Exit();
        }
    }
}
