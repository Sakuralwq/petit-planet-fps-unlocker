using System;
using System.Threading;
using System.Windows.Forms;

namespace PetitPlanetFpsUnlocker
{
    internal static class Program
    {
        private const string SingleInstanceMutexName = "PetitPlanetFpsUnlocker_SingleInstance_Mutex";

        [STAThread]
        private static void Main()
        {
            bool createdNew;
            using (var mutex = new Mutex(true, SingleInstanceMutexName, out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show(
                        "《星布谷地》帧率解锁工具已在运行中，请检查右下角系统托盘图标。",
                        "提示",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
            }
        }
    }
}
