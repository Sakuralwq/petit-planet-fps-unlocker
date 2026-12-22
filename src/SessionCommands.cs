using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace PetitPlanetFpsUnlocker
{
    internal static class AppLifetime
    {
        internal static bool Offline { get; private set; }
        internal static string TestRoot { get; private set; }
        internal static bool Isolated { get { return TestRoot != null; } }
        internal static void Initialize()
        {
            string[] args = Environment.GetCommandLineArgs();
            Offline = Array.IndexOf(args, "--offline-ui-test") >= 0;
            if (Offline) Isolate(Path.Combine(Path.GetTempPath(), "PP-UI-103"));
        }
        internal static void Isolate(string root)
        {
            TestRoot = Path.GetFullPath(root);
            Directory.CreateDirectory(TestRoot);
            DiagLogger.SetLogFilePathForTesting(Path.Combine(TestRoot, "diagnostics.log"));
        }
        internal static string ConfigPath { get { return AppConfig.LocalAppDataConfigFilePath; } }
        private static EventWaitHandle activate;
        private static RegisteredWaitHandle subscription;
        internal const string GateFailure = "无法确认或唤醒已有实例，请检查系统托盘及两次启动的权限。";
        internal static Mutex Acquire(out bool owner)
        {
            string name = "PetitPlanetFpsUnlocker_SingleInstance_Mutex";
            if (Isolated)
            {
                using (var hash = System.Security.Cryptography.SHA256.Create())
                    name += "_ui_" + BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(
                        Path.GetFullPath(ConfigPath).ToUpperInvariant())));
            }
            owner = false;
            Mutex mutex = null;
            bool acquired = false;
            try
            {
                bool newEvent;
                activate = new EventWaitHandle(false, EventResetMode.AutoReset, name + "_Activate", out newEvent);
                mutex = new Mutex(true, name, out owner);
                if (!owner && (newEvent || !activate.Set())) return null;
                acquired = true;
                return mutex;
            }
            catch (UnauthorizedAccessException) { return null; }
            catch (WaitHandleCannotBeOpenedException) { return null; }
            catch (IOException) { return null; }
            catch (System.Security.SecurityException) { return null; }
            finally
            {
                if (!acquired && mutex != null) mutex.Dispose();
                if (!owner && activate != null)
                {
                    activate.Dispose();
                    activate = null;
                }
            }
        }
        internal static void Listen(Action restore)
        {
            if (activate != null && subscription == null)
                subscription = ThreadPool.RegisterWaitForSingleObject(activate, (o,t) => restore(), null, -1, false);
        }
        internal static void Unlisten()
        {
            if (subscription != null) subscription.Unregister(null);
            subscription = null;
            if (activate != null) activate.Dispose();
            activate = null;
        }
    }

    // All methods start on the front end dispatcher. Worker continuations check the captured generation.
    internal sealed class SessionCommands
    {
        internal static readonly int[] Presets = { 60, 90, 120, 240, 360, 480 };

        // Validate the raw draft first. Only the single step may stop at a bound.
        internal static bool TryStep(string text, int delta, out int target)
        {
            if (!UiContract.Integer(text, AppConfig.MinFps, AppConfig.MaxFps, out target)) return false;
            if (delta != -1 && delta != 1) return false;
            target = AppConfig.ClampFps(target + delta);
            return true;
        }
        private readonly FpsUnlockerEngine _engine;
        private readonly AppConfig _config;
        private readonly DiscoveryWindow _discovery = new DiscoveryWindow();
        private int _discoveryEpoch;
        private bool _discovering, _scanning, _isLaunching, _manualDiscovery;
        internal Func<bool> Closed, Active;
        internal Func<string> PathText, Arguments;
        internal Action<string,bool,bool> Status;
        internal Action<EngineState> Refresh;
        internal Action Pause, Commit, Save, Hide, Restore;
        internal Func<bool> CanSubmit;
        internal Action Changed;
        internal bool Closing { get; private set; }
        internal bool Stopping { get; private set; }
        internal bool Busy { get { return _isLaunching || _manualDiscovery || _scanning || Stopping || Closing; } }
        internal bool Pending { get { return _isLaunching || _scanning || _discovering; } }
        private void NotifyChanged() { if (!ClosedUi && Changed != null) Changed(); }

        private bool stopAttempted;
        private bool StopForExit()
        {
            if (AppLifetime.Offline && !stopAttempted)
            {
                stopAttempted = true;
                switch (Environment.GetEnvironmentVariable("PP_UI_STOP"))
                {
                    case "timeout": return false;
                    case "throw": throw new InvalidOperationException("模拟清理异常");
                }
            }
            return _engine.StopMonitoring();
        }

        internal async Task<bool> ShutdownAsync(bool disposeAfterStop = true)
        {
            if (Closing) return false;
            Closing = true;
            Cancel();
            NotifyChanged();
            try
            {
                if (!await UiContract.DrainAsync(() => Stopping || Pending, 5000))
                {
                    UpdateStatus("取消操作超时，仍在等待清理。请稍后再次退出。", true, false);
                    Closing = false;
                    NotifyChanged();
                    return false;
                }
                if (!await Task.Run(() => StopForExit()))
                {
                    UpdateStatus("停止超时，后台清理尚未完成。请稍后再次退出。", true, false);
                    Closing = false;
                    NotifyChanged();
                    return false;
                }
                // Lite raises FormClosed while GameExited is still observable, then disposes the stopped engine.
                if (disposeAfterStop) await Task.Run(() => _engine.Dispose());
                return true;
            }
            catch (Exception ex)
            {
                Closing = false;
                UpdateStatus(ex.Message, true, false);
                NotifyChanged();
                return false;
            }
        }
        internal Action<string> Installed;
        internal Action<string,string> Notify;
        internal Func<string,string,bool> Confirm;
        private bool ClosedUi { get { return Closed(); } }
        internal SessionCommands(AppConfig config, FpsUnlockerEngine engine) { _config=config; _engine=engine; }
        internal bool SetTarget(int value)
        {
            int target = AppConfig.ClampFps(value);
            bool changed = target != _engine.TargetFps || target != _config.TargetFps;
            _engine.TargetFps = _config.TargetFps = target;
            return changed;
        }

        internal void Cancel() { Interlocked.Increment(ref _discoveryEpoch); }
        internal void Reset(bool explicitToggle) { _discovery.Reset(explicitToggle); }
        private void UpdateStatus(string message, bool isError, bool isWarning)
        {
            Status(DiagLogger.RedactSensitivePaths(message), isError, isWarning);
        }
        internal static string DescribeEngine(string path, out int severity)
        {
            string full, error, version;
            bool registered;
            uint rva;
            severity = 2;
            try
            {
                if (!FpsUnlockerEngine.ValidateGameExecutablePath(path, out full, out error) ||
                    !FpsUnlockerEngine.ResolveFpsRva(Path.Combine(Path.GetDirectoryName(full), "UnityPlayer.dll"),
                        out rva, out version, out registered, out error))
                    return "引擎信息：" + DiagLogger.RedactSensitivePaths(error);
                severity = registered ? 0 : 1;
                return string.Format("引擎信息：Unity {0}（{1}）| 特征码已就绪 (RVA: 0x{2:X})",
                    version, registered ? "已登记版本" : "未登记版本", rva);
            }
            catch (Exception ex) { return "引擎信息：" + DiagLogger.RedactSensitivePaths(ex.Message); }
        }

        internal static string ApplyOptions(AppConfig config, string id, int mode, bool custom,
            int width, int height, int hz, bool desktop, int priority, bool close, bool lower, int background)
        {
            if (!Enum.IsDefined(typeof(WindowMode), mode) || priority < -1 || priority > 1 ||
                width < 640 || width > 32768 || height < 480 || height > 32768 ||
                hz < 2 || hz > 2000 || !AppConfig.IsValidFps(background)) return "设置超出允许范围。";
            MonitorTarget monitor = id == null ? null : DisplayManager.Find(id);
            if (monitor == null) return "显示器已断开，请重新打开设置并选择。";
            if (custom && !DisplayManager.Modes(monitor).Exists(m =>
                m.Width == width && m.Height == height && m.Hz == hz))
                return "不支持此显示模式，请检查尺寸和刷新率。";
            if (custom && !desktop && (mode == 0 || mode == 3))
                return "请选择窗口或独占模式，或允许临时切换系统显示模式。";
            config.WindowMode = (WindowMode)mode;
            config.MonitorId = monitor.Id;
            config.CustomMode = custom;
            config.ChangeDesktop = custom && desktop;
            config.Width = width;
            config.Height = height;
            config.Refresh = hz;
            config.Priority = priority;
            config.AutoClose = close;
            config.ReduceBackground = lower;
            config.BackgroundFps = background;
            return null;
        }

        internal async void Toggle()
        {
            if (AppLifetime.Offline || Closing || Stopping) return;
            if (Pending)
            {
                if (_discovering && !_manualDiscovery)
                {
                    UpdateStatus("自动检查正在进行，请稍后操作。", false, true);
                    return;
                }
                Cancel();
                UpdateStatus("已请求取消，等待当前操作结束。", false, true);
                return;
            }
            if (_engine.State == EngineState.MonitoringError)
            {
                string key;
                if (!_engine.EndFailedManagement(out key))
                {
                    UpdateStatus("会话尚未完成清理，请稍后重试。", true, false);
                    return;
                }
                _discovery.Stop(key);
                if (key == null) Pause();
                Interlocked.Increment(ref _discoveryEpoch);
                Refresh(_engine.State);
                UpdateStatus("已结束本次管理，未确认游戏退出，未关闭游戏。", false, true);
            }
            else if (_engine.IsRunning)
            {
                _discovery.Stop(_engine.ActiveGameKey);
                Stopping = true;
                NotifyChanged();
                UpdateStatus("正在停止管理…", false, false);
                try
                {
                    string recoveryFailure = null;
                    bool stopped = await Task.Run(() => _engine.StopMonitoring(out recoveryFailure));
                    if (!ClosedUi)
                    {
                        if (!stopped)
                            UpdateStatus("停止超时，请等待现有会话清理。", true, false);
                        else if (!string.IsNullOrEmpty(recoveryFailure))
                            UpdateStatus("已停止管理，游戏将继续运行。\n" + recoveryFailure, false, true);
                        else
                            UpdateStatus("已停止管理，游戏将继续运行。", false, false);
                    }
                }
                catch (Exception ex) { if (!ClosedUi) UpdateStatus(ex.Message, true, false); }
                finally { Stopping = false; NotifyChanged(); }
            }
            else Manual();
        }
        private async void Manual() { await DiscoverAsync(true,false,GameDiscovery.FindSingle,GameDiscovery.InspectModule); }

        internal async Task ScanAsync(bool initial, Func<string> find = null)
        {
            if (AppLifetime.Offline || Closing || Stopping) return;
            if (_scanning || _discovering || _isLaunching || _engine.IsRunning || ClosedUi) return;
            _scanning = true; NotifyChanged();
            int epoch = _discoveryEpoch;
            string input = PathText();
            try
            {
                string path = await Task.Run(delegate
                {
                    string selected, error;
                    if (initial && FpsUnlockerEngine.ValidateGameExecutablePath(input, out selected, out error)) return "";
                    return (find ?? GameDiscovery.FindInstallation)();
                });
                if (ClosedUi || epoch != _discoveryEpoch || input != PathText() || path == "" || _engine.IsRunning) return;
                Installed(path);
            }
            catch (Exception ex) { if (!ClosedUi) UpdateStatus(ex.Message, true, false); }
            finally { _scanning = false; NotifyChanged(); }
        }

        internal delegate GameCandidate FindCandidate(out string error, out ModuleResult failure);

        internal async Task DiscoverAsync(bool manual, bool startup, FindCandidate find, Func<GameCandidate, ModuleResult> inspect)
        {
            if (AppLifetime.Offline || Closing || Stopping) return;
            if (ClosedUi || !Active() || _scanning || _discovering || _isLaunching || _engine.IsRunning || _engine.State == EngineState.MonitoringError ||
                (!manual && !startup && !_config.AutoAttach)) return;
            _discovering = true;
            _manualDiscovery = manual;
            if (manual) NotifyChanged();
            try
            {
                int epoch = _discoveryEpoch;
                var request = _config.Snapshot();
                string path = PathText();
                string error = null;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                ModuleResult failure = new ModuleResult();
                GameCandidate game = await Task.Run(() => find(out error, out failure));
                if (ClosedUi || epoch != _discoveryEpoch || !Active() || _engine.IsRunning) return;
                if (game == null)
                {
                    _discovery.BeginObservation(null);
                    if (failure.State != ModuleState.Unknown)
                    {
                        bool pause = _config.AutoAttach;
                        if (pause) Pause();
                        failure.Log(manual ? "Attach" : "AutoAttach", "Discovery", watch.ElapsedMilliseconds,
                            0, "Unknown", pause ? "Paused" : "Rejected");
                        if (pause) error += " 自动发现已暂停，请手动重新开启。";
                    }
                    if (error != null || manual) UpdateStatus(error ?? "未找到运行中的游戏。", error != null, false);
                    return;
                }
                if (!manual && _discovery.Ignored(game)) return;
                if (request.WindowMode == WindowMode.Exclusive)
                {
                    _discovery.Handled(game);
                    UpdateStatus("接管不支持独占全屏，请先在显示设置中更改模式。", false, true);
                    return;
                }
                if (startup && !_config.AutoAttach)
                {
                    if (!Confirm("接管游戏", "游戏已启动，是否接管？ PID " + game.Pid)) return;
                    manual = true;
                }
                if (!manual)
                {
                    var decision = _discovery.BeginObservation(game);
                    ModuleResult probe = new ModuleResult();
                    if (decision == DiscoveryWindow.Decision.Attach)
                    {
                        probe = await Task.Run(() => inspect(game));
                        if (ClosedUi || epoch != _discoveryEpoch || !Active() || !_config.AutoAttach) return;
                        if (probe.State == ModuleState.Absent) decision = _discovery.WaitForModule(game);
                    }
                    if (decision == DiscoveryWindow.Decision.Attach && probe.State != ModuleState.Found)
                    {
                        _discovery.Handled(game);
                        probe.Log("AutoAttach", "Discovery", watch.ElapsedMilliseconds, 0, "Unknown", "Rejected");
                        UpdateStatus(probe.Message, true, false);
                        return;
                    }
                    switch (decision)
                    {
                        case DiscoveryWindow.Decision.Attach:
                            break;
                        case DiscoveryWindow.Decision.Debounce:
                            UpdateStatus("发现游戏 PID " + game.Pid + "，即将验证并接管。可取消自动接管。", false, false);
                            return;
                        case DiscoveryWindow.Decision.WaitForModule:
                            UpdateStatus("正在等待 PID " + game.Pid + " 加载 UnityPlayer.dll…", false, false);
                            return;
                        case DiscoveryWindow.Decision.Timeout:
                            UpdateStatus("等待游戏模块超时或权限不足，请手动接管。", true, false);
                            return;
                        default:
                            return;
                    }
                }
                _discovery.Handled(game);
                if (!_manualDiscovery) { _manualDiscovery = true; NotifyChanged(); }
                string prompt = null;
                Func<bool> cancelled = () => epoch != Volatile.Read(ref _discoveryEpoch);
                UpdateStatus("正在核验游戏 PID " + game.Pid, false, false);
                bool ok = await Task.Run(() => _engine.Attach(game, path, !manual, null, out prompt, out error, cancelled, request));
                if (ClosedUi || cancelled()) return;
                if (!ok)
                {
                    if (!manual || prompt == null || !Confirm("核实签名", DiagLogger.RedactSensitivePaths(error) + "\n仅在信任这两个文件时确认接管。") ||
                        !await Task.Run(() => _engine.Attach(game, path, false, prompt, out prompt, out error, cancelled, request)))
                    {
                        if (!ClosedUi && !cancelled()) UpdateStatus(error ?? "已取消接管。", true, false);
                        return;
                    }
                }
                if (!ClosedUi && !cancelled()) Refresh(_engine.State);
            }
            catch (Exception ex) { if (!ClosedUi) UpdateStatus(ex.Message, true, false); }
            finally
            {
                bool update = _manualDiscovery || Closing;
                _discovering = _manualDiscovery = false;
                if (update) NotifyChanged();
            }
        }

        private bool IgnoreLaunchResult(bool cancelled, bool handedOff, bool created)
        {
            if (ClosedUi || Closing) return true;
            if (!cancelled) return false;
            // _isLaunching serializes manual requests and blocks discovery until finally.
            if (handedOff) Refresh(_engine.State);
            else if (created && (_engine.State == EngineState.Idle || _engine.State == EngineState.GameExited || _engine.State == EngineState.UserStopped))
                UpdateStatus("游戏进程已创建，工具未接管。若游戏仍在运行，可选择‘接管已运行游戏’。", false, true);
            return true;
        }

        internal async Task Launch()
        {
            if (AppLifetime.Offline || Closing || Stopping) return;
            if (_scanning || _discovering)
            {
                UpdateStatus("正在核验安装路径或进程，请稍后再试。", false, true);
                return;
            }
            EngineState currentState = _engine.State;
            if (CanSubmit != null && !CanSubmit()) return;
            if (_isLaunching || _engine.IsRunning ||
                currentState == EngineState.Launching ||
                currentState == EngineState.Initializing ||
                currentState == EngineState.Monitoring)
            {
                Restore();
                Notify("提示","游戏已经在运行中，可以实时修改目标帧率。");
                return;
            }

            if (currentState == EngineState.MonitoringError)
            {
                string retryError = null;
                _isLaunching = true; NotifyChanged();
                try
                {
                    bool ok = await Task.Run(() => _engine.CheckTrackedProcessExited() || _engine.RetryMonitoring(out retryError));
                    if (ClosedUi) return;
                    if (!ok) UpdateStatus(retryError, true, false);
                    Refresh(_engine.State);
                }
                catch (Exception ex) { if (!ClosedUi) UpdateStatus(ex.Message, true, false); }
                finally { _isLaunching = false; NotifyChanged(); }
                return;
            }

            _isLaunching = true; NotifyChanged();
            try
            {
                Commit();

                string selectedPath, pathError;
                if (!FpsUnlockerEngine.ValidateGameExecutablePath(PathText(), out selectedPath, out pathError))
                {
                    UpdateStatus(pathError, true, false);
                    return;
                }
                _config.GamePath = selectedPath;
                _config.LaunchArgs = Arguments().Trim();
                Save();
                if (CanSubmit != null && !CanSubmit()) return;

                var request = _config.Snapshot();
                int epoch = _discoveryEpoch;
                Func<bool> cancelled = () => epoch != Volatile.Read(ref _discoveryEpoch);
                string arguments;
                try { arguments = request.LaunchArgs + DisplayManager.LaunchArguments(request); }
                catch (IOException ex) { UpdateStatus(ex.Message, true, false); return; }
                var outcome = new FpsUnlockerEngine.LaunchOutcome();
                string promptIdentity = null, err = null;
                bool ok = await Task.Run(() => _engine.StartLaunchAttempt(selectedPath, arguments, null, out promptIdentity, out err, request, cancelled, outcome));
                if (IgnoreLaunchResult(cancelled(), ok, outcome.Created)) return;

                if (!ok && promptIdentity != null)
                {
                    Restore();
                    string prompt = string.Format(
                        "{0}\n\n" +
                        "说明：仅当您确认 PetitPlanet.exe 与 UnityPlayer.dll 均为可信原版文件时选择“是”继续（此确认仅对本次启动有效，不会写入配置文件，且不会跳过 PE、特征码、初始值及内存边界校验）。",
                        DiagLogger.RedactSensitivePaths(err));

                    bool approved = Confirm("数字签名状态确认",prompt);
                    if (ClosedUi || Closing || cancelled()) return;
                    if (!approved)
                    {
                        UpdateStatus("已取消启动未确认数字签名状态的程序。", isError: false, isWarning: true);
                        return;
                    }

                    ok = await Task.Run(() => _engine.StartLaunchAttempt(selectedPath, arguments, promptIdentity, out promptIdentity, out err, request, cancelled, outcome));
                    if (IgnoreLaunchResult(cancelled(), ok, outcome.Created)) return;
                }

                if (!ok)
                {
                    UpdateStatus("错误：" + err, isError: true, isWarning: false);
                    Notify("启动失败", DiagLogger.RedactSensitivePaths(err));
                    return;
                }

                Refresh(_engine.State);

                if (request.MinimizeOnLaunch)
                    Hide();
            }
            catch (Exception ex) { if (!ClosedUi) UpdateStatus(ex.Message, true, false); }
            finally
            {
                _isLaunching = false; NotifyChanged();
            }
        }

    }
}
