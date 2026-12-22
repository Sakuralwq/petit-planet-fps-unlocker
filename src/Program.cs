using System;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
namespace PetitPlanetFpsUnlocker
{
    internal static class Program
    {


        [STAThread]
        private static void Main()
        {
            AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
            AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += OnThreadException;
            AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

            AppLifetime.Initialize();
            bool createdNew;
            var mutex = AppLifetime.Acquire(out createdNew);
            if (!createdNew)
            {
                bool hadGate = mutex != null;
                if (mutex != null) mutex.Dispose();
                MessageBox.Show(
                    !hadGate ? Localization.T(AppLifetime.GateFailure) : Localization.T("PetitPlanetFpsUnlocker 已在运行中，请检查右下角系统托盘图标。"),
                    Localization.T("提示"),
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }
            using (mutex)
            {
                DiagLogger.LogInfo("App", "Application started.");

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                try { Application.Run(new MainForm()); }
                catch (OperationCanceledException) { }
                catch (Exception error) { MessageBox.Show(Localization.T(DiagLogger.RedactSensitivePaths(error.Message)), Localization.T("启动失败")); }
            }
        }

        private static void OnThreadException(object sender, ThreadExceptionEventArgs e)
        {
            DiagLogger.LogException("App", "UI ThreadException", e.Exception);
            string msg = e.Exception != null ? e.Exception.Message : Localization.T("未知错误");
            MessageBox.Show(
                Localization.T("程序发生未预期异常：") + DiagLogger.RedactSensitivePaths(msg),
                Localization.T("错误"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }

        private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            var ex = e.ExceptionObject as Exception;
            DiagLogger.LogException("App", "AppDomain UnhandledException", ex);
            string msg = ex != null ? ex.Message : Localization.T("未知错误");
            MessageBox.Show(
                Localization.T("程序遇到严重错误即将退出：") + DiagLogger.RedactSensitivePaths(msg),
                Localization.T("错误"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }
}
