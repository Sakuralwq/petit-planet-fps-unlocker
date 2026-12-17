using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;

namespace PetitPlanetFpsUnlocker
{
    internal static class UiContract
    {
        internal static void OpenRepository(Action<string> error)
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://github.com/Sakuralwq/petit-planet-fps-unlocker")
                    { UseShellExecute = true });
            }
            catch (Exception) { error("无法打开 GitHub，请检查默认浏览器。"); }
        }

        private static int sequence;
        internal static void Trace(string phase, int model, string ui)
        {
            if (!AppLifetime.Offline) return;
            int value;
            try
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(AppLifetime.TestRoot, "ui.trace"),
                    string.Format("{0} seq={1} {2} model={3} UI={4}\n", Stopwatch.GetTimestamp(), ++sequence,
                        phase, model, Integer(ui, 1, 1000, out value) ? value : -1));
            }
            catch (System.IO.IOException) { Debug.WriteLine("trace unavailable"); }
        }

        internal enum Tick { None, TrackExit, Visibility, Discover }
        internal static Tick NextTick(EngineState state, bool auto, bool paused, bool blocked)
        {
            if (state == EngineState.MonitoringError) return Tick.TrackExit;
            if (state == EngineState.Monitoring) return Tick.Visibility;
            return auto && !paused && !blocked ? Tick.Discover : Tick.None;
        }

        internal static bool Integer(string text, int min, int max, out int value)
        {
            value = 0;
            return !string.IsNullOrEmpty(text) && text.Length <= 10 &&
                int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) &&
                value >= min && value <= max;
        }

        internal static async Task<bool> DrainAsync(Func<bool> pending, int timeout)
        {
            var watch = Stopwatch.StartNew();
            while (pending())
            {
                if (watch.ElapsedMilliseconds >= timeout) return false;
                await Task.Delay(40);
            }
            return true;
        }
    }

    internal sealed class SessionView
    {
        internal string Title, Limit, Pid, Visibility, Background;
        internal bool Working, Running, Failed, CanLaunch, CanAttach, CanEnd, CanEdit;
        internal static SessionView Map(EngineState state, bool configured, bool ready, bool busy,
            bool running, bool retry, int confirmed, uint pid, WindowVisibility visibility, int background, int target)
        {
            bool active = state == EngineState.Monitoring && running;
            bool failed = state == EngineState.MonitoringError;
            bool pending = state == EngineState.Launching || state == EngineState.Initializing;
            bool working = pending || busy || state == EngineState.Disposing;
            bool free = !working && !running && !failed && state != EngineState.Disposed && !active;
            string title;
            switch (state)
            {
                case EngineState.Launching: title = "正在启动"; break;
                case EngineState.Initializing: title = "正在核验"; break;
                case EngineState.Monitoring: title = active ? "监控中" : "正在结束"; break;
                case EngineState.MonitoringError: title = "监控异常"; break;
                case EngineState.UserStopped: title = "已停止"; break;
                case EngineState.GameExited: title = "游戏已退出"; break;
                case EngineState.Disposing: title = "正在退出"; break;
                case EngineState.Disposed: title = "已退出"; break;
                default: title = !configured ? "未配置" : ready ? "就绪" : "待核验"; break;
            }
            return new SessionView
            {
                Title = title, Working = working, Running = active, Failed = failed,
                Limit = active && AppConfig.IsValidFps(confirmed) ? confirmed + " FPS" : "未核验",
                Pid = (active || pending) && pid > 0 ? pid.ToString() : "—",
                Visibility = !active || background == 0 ? "—" : visibility == WindowVisibility.Visible ?
                    "可见" : visibility == WindowVisibility.NotVisible ? "不可见" : "未知",
                Background = active && background > 0 ? Math.Min(target, background) + " FPS" : "—",
                CanLaunch = free && configured || failed && retry && !working,
                CanAttach = free, CanEnd = (failed || running || pending) && state != EngineState.Disposing,
                CanEdit = free
            };
        }
    }
}
