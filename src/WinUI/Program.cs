using System;
using System.Threading;
using Microsoft.UI.Xaml;
using Microsoft.UI.Dispatching;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows10.0.19041.0")]
namespace PetitPlanetFpsUnlocker;

public sealed partial class StandardApp : Application
{
    public StandardApp() { InitializeComponent(); }
    private Window window;
    [STAThread]
    static void Main()
    {
        try
        {
            NativeCore.InitializeProcessSecurity();
        }
        catch (Exception ex)
        {
            // ABI / missing-core / bad-image mismatch: refuse before touching config or game.
            try
            {
                Win32Desktop.ShowMessage(0,
                    "核心组件 petit_planet_core.dll 与主程序版本不匹配或无法加载，已安全退出。\n请使用同一发行包内的全部文件，不要混用旧目录残留组件。\n\n" + ex.Message,
                    ProductInfo.Name);
            }
            catch { }
            return;
        }
        AppLifetime.Initialize();
        var gate = AppLifetime.Acquire(out bool owner);
        if (!owner)
        {
            bool hadGate = gate != null;
            gate?.Dispose();
            Win32Desktop.ShowMessage(0, !hadGate ? Localization.T(AppLifetime.GateFailure) : Localization.T("已有主版或 Lite 在运行，请检查系统托盘。"),ProductInfo.Name);
            return;
        }
        using var ownedGate = gate;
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
            Win32Desktop.ShowMessage(0, Localization.T(DiagLogger.RedactSensitivePaths(ex.Message)),Localization.T("启动失败"));
            Exit();
        }
    }
}
