using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PetitPlanetFpsUnlocker
{
    /// <summary>
    /// Main desktop window and system tray host for configuring and launching Petit Planet.
    /// </summary>
    public sealed class MainForm : Form
    {
        private static readonly int[] PresetFpsValues = new int[] { 30, 60, 90, 120, 144, 165, 240, 360, 480, 600, 1000 };

        private static readonly Color ColorPrimary = Color.FromArgb(37, 99, 235);
        private static readonly Color ColorPrimarySoft = Color.FromArgb(219, 234, 254);
        private static readonly Color ColorRunning = Color.FromArgb(100, 116, 139);
        private static readonly Color ColorSuccess = Color.FromArgb(22, 128, 61);
        private static readonly Color ColorWarning = Color.FromArgb(180, 83, 9);
        private static readonly Color ColorError = Color.FromArgb(185, 28, 28);
        private static readonly Color ColorTextMuted = Color.FromArgb(100, 110, 125);

        private readonly AppConfig _config;
        private readonly FpsUnlockerEngine _engine;
        private readonly Dictionary<int, Button> _presetButtons = new Dictionary<int, Button>();
        private readonly List<Font> _ownedFonts = new List<Font>();

        private TextBox _txtGamePath;
        private Button _btnBrowse;
        private GroupBox _grpFps;
        private TrackBar _trackFps;
        private NumericUpDown _numFps;
        private TextBox _txtLaunchArgs;
        private CheckBox _chkMinimizeOnLaunch;
        private CheckBox _chkMinimizeOnClose;
        private Button _btnLaunch;
        private const string UsageTip = "使用提示：请在游戏「设置 → 图像」中关闭垂直同步，再启动或接管游戏。";
        private Label _lblDisplay;
        private Label _lblStatus;
        private Label _lblEngineInfo;

        private NotifyIcon _trayIcon;
        private ContextMenuStrip _trayMenu;
        private ToolStripMenuItem _trayStatusItem;
        private ToolStripMenuItem _trayLaunchItem;
        private Icon _customAppIcon;
        private ToolTip _toolTip;
        private System.Windows.Forms.Timer _fpsSaveTimer;
        private System.Windows.Forms.Timer _pollExitTimer;
        private System.Windows.Forms.Timer _discoveryTimer;
        private Button _attachButton, _scanButton;
        private CheckBox _autoAttach;
        private readonly DiscoveryWindow _discovery = new DiscoveryWindow();
        internal FpsUnlockerEngine Engine { get { return _engine; } }
        private bool _discovering, _scanning;
        private int _discoveryEpoch;
        private bool ClosedUi { get { return IsDisposed || Disposing || !IsHandleCreated; } }
        private bool _forceExit;
        private bool _updatingFpsControls;
        private bool _loadingUi;
        private bool _isLaunching;
        private bool _configDirty;
        private int _engineInfoRequestSeq;

        public MainForm() : this(null) { }

        internal MainForm(AppConfig config)
        {
            string configWarning = null;
            _config = config ?? AppConfig.Load(out configWarning);
            _engine = new FpsUnlockerEngine { Options = _config };
            _engine.TargetFps = _config.TargetFps;
            _engine.StatusChanged += OnEngineStatusChanged;
            _engine.StateChanged += OnEngineStateChanged;
            _engine.GameExited += OnEngineGameExited;

            InitializeComponent();
            InitializeTray();
            LoadConfigToUi();

            if (!string.IsNullOrEmpty(configWarning))
            {
                DiagLogger.LogConfigEvent("Load", true, configWarning);
                UpdateStatus(configWarning, isError: false, isWarning: true);
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            RefreshEngineInfo();
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            string recovery = new DisplayManager().Recover();
            if (recovery != null) MessageBox.Show(this, DiagLogger.RedactSensitivePaths(recovery), "显示配置恢复");
            await ScanAsync(true);
            if (ClosedUi) return;
            _discoveryTimer.Enabled = _config.AutoAttach;
            DiscoverGame(false, true);
        }

        private async void ScanInstallation() { await ScanAsync(false); }

        internal async Task ScanAsync(bool initial, Func<string> find = null)
        {
            if (_scanning || _discovering || _isLaunching || _engine.IsRunning || ClosedUi) return;
            _scanning = true;
            string input = _txtGamePath.Text;
            try
            {
                string path = await Task.Run(delegate
                {
                    string selected, error;
                    if (initial && FpsUnlockerEngine.ValidateGameExecutablePath(input, out selected, out error)) return "";
                    return (find ?? GameDiscovery.FindInstallation)();
                });
                if (ClosedUi || input != _txtGamePath.Text || path == "" || _engine.IsRunning) return;
                ShowInstallation(path);
            }
            catch (Exception ex) { if (!ClosedUi) UpdateStatus(ex.Message, true, false); }
            finally { _scanning = false; }
        }

        private void ShowInstallation(string path)
        {
            if (path == null)
            {
                UpdateStatus("未识别到通过验证的安装路径，请手动浏览。", false, true);
                return;
            }
            ApplyGamePath(path);
            UpdateStatus("已识别并验证游戏安装路径。", false, false);
        }

        private async void DiscoverGame(bool manual, bool startup)
        {
            await DiscoverAsync(manual, startup, GameDiscovery.FindSingle, GameDiscovery.InspectModule);
        }

        internal delegate GameCandidate FindCandidate(out string error, out ModuleResult failure);

        internal async Task DiscoverAsync(bool manual, bool startup, FindCandidate find, Func<GameCandidate, ModuleResult> inspect)
        {
            if (ClosedUi || !Enabled || _scanning || _discovering || _isLaunching || _engine.IsRunning || _engine.State == EngineState.MonitoringError ||
                (!manual && !startup && !_config.AutoAttach)) return;
            _discovering = true;
            try
            {
                int epoch = _discoveryEpoch;
                var request = _config.Snapshot();
                string path = _txtGamePath.Text;
                string error = null;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                ModuleResult failure = new ModuleResult();
                GameCandidate game = await Task.Run(() => find(out error, out failure));
                if (ClosedUi || epoch != _discoveryEpoch || !Enabled || _engine.IsRunning) return;
                if (game == null)
                {
                    _discovery.BeginObservation(null);
                    if (failure.State != ModuleState.Unknown)
                    {
                        bool pause = _config.AutoAttach;
                        if (pause) _discoveryTimer.Stop();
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
                    if (MessageBox.Show(this, "游戏已启动，是否接管？ PID " + game.Pid, "接管游戏",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                    manual = true;
                }
                if (!manual)
                {
                    var decision = _discovery.BeginObservation(game);
                    ModuleResult probe = new ModuleResult();
                    if (decision == DiscoveryWindow.Decision.Attach)
                    {
                        probe = await Task.Run(() => inspect(game));
                        if (ClosedUi || epoch != _discoveryEpoch || !Enabled || !_config.AutoAttach) return;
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
                string prompt = null;
                Func<bool> cancelled = () => epoch != Thread.VolatileRead(ref _discoveryEpoch);
                UpdateStatus("正在核验游戏 PID " + game.Pid, false, false);
                bool ok = await Task.Run(() => _engine.Attach(game, path, !manual, null, out prompt, out error, cancelled, request));
                if (ClosedUi || cancelled()) return;
                if (!ok)
                {
                    if (!manual || prompt == null || MessageBox.Show(this, DiagLogger.RedactSensitivePaths(error) +
                        "\n仅在信任这两个文件时确认接管。", "核实签名", MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes ||
                        !await Task.Run(() => _engine.Attach(game, path, false, prompt, out prompt, out error, cancelled, request)))
                    {
                        if (!ClosedUi && !cancelled()) UpdateStatus(error ?? "已取消接管。", true, false);
                        return;
                    }
                }
                if (!ClosedUi && !cancelled()) ApplyEngineState(_engine.State);
            }
            catch (Exception ex) { if (!ClosedUi) UpdateStatus(ex.Message, true, false); }
            finally { _discovering = false; }
        }

        private Font CreateOwnedFont(string familyName, float emSize, FontStyle style)
        {
            Font font = ResolveFont(familyName, emSize, style);
            _ownedFonts.Add(font);
            return font;
        }

        internal static Font ResolveFont(string familyName, float emSize, FontStyle style)
        {
            try
            {
                using (var family = new FontFamily(familyName))
                    return new Font(family, emSize, style);
            }
            catch (ArgumentException)
            {
                using (Font systemFont = SystemFonts.MessageBoxFont)
                    return new Font(systemFont.FontFamily, emSize, style);
            }
        }

        private void InitializeComponent()
        {
            Text = "星布谷地 帧率解锁工具 · " + DiagLogger.ToolVersion;
            Font = CreateOwnedFont("Microsoft YaHei UI", 9.5f, FontStyle.Regular);
            AutoScaleMode = AutoScaleMode.Font;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(520, 495);
            BackColor = Color.FromArgb(248, 249, 252);

            int pad = 18;
            int contentW = ClientSize.Width - pad * 2;
            int y = 16;

            // 1. Game executable path
            var lblPath = new Label
            {
                Text = "游戏主程序路径（PetitPlanet.exe）：",
                Location = new Point(pad, y),
                AutoSize = true,
                ForeColor = Color.FromArgb(45, 50, 60)
            };
            Controls.Add(lblPath);
            y += 24;

            _txtGamePath = new TextBox
            {
                Location = new Point(pad, y),
                Size = new Size(contentW - 88, 26)
            };
            _txtGamePath.TextChanged += delegate { Interlocked.Increment(ref _discoveryEpoch); };
            _txtGamePath.Leave += (s, e) => ApplyGamePath(_txtGamePath.Text);
            Controls.Add(_txtGamePath);

            _btnBrowse = new Button
            {
                Text = "浏览...",
                Location = new Point(pad + contentW - 80, y - 1),
                Size = new Size(80, 28),
                FlatStyle = FlatStyle.System
            };
            _btnBrowse.Click += OnBrowseClick;
            Controls.Add(_btnBrowse);
            y += 38;

            // 2. Target FPS selector + quick presets
            _grpFps = new GroupBox
            {
                Text = "目标帧率设置（游戏运行中也可实时调整）",
                Location = new Point(pad, y),
                Size = new Size(contentW, 150),
                ForeColor = Color.FromArgb(45, 50, 60)
            };
            Controls.Add(_grpFps);

            _trackFps = new TrackBar
            {
                Minimum = AppConfig.MinFps,
                Maximum = AppConfig.MaxFps,
                TickFrequency = 30,
                SmallChange = 1,
                LargeChange = 30,
                Location = new Point(12, 26),
                Size = new Size(contentW - 110, 40)
            };
            _trackFps.ValueChanged += (s, e) =>
            {
                if (!_updatingFpsControls && !_loadingUi)
                    SetTargetFps(_trackFps.Value, save: true);
            };
            _trackFps.MouseUp += (s, e) =>
            {
                CommitPendingFpsInput();
                FlushPendingConfigSave();
            };
            _trackFps.MouseCaptureChanged += (s, e) =>
            {
                CommitPendingFpsInput();
                FlushPendingConfigSave();
            };
            _trackFps.KeyUp += (s, e) =>
            {
                CommitPendingFpsInput();
                FlushPendingConfigSave();
            };
            _trackFps.Leave += (s, e) =>
            {
                CommitPendingFpsInput();
                FlushPendingConfigSave();
            };
            _grpFps.Controls.Add(_trackFps);

            _numFps = new NumericUpDown
            {
                Minimum = AppConfig.MinFps,
                Maximum = AppConfig.MaxFps,
                Increment = 1,
                Location = new Point(contentW - 92, 28),
                Size = new Size(76, 26),
                TextAlign = HorizontalAlignment.Center
            };
            _numFps.ValueChanged += (s, e) =>
            {
                if (!_updatingFpsControls && !_loadingUi)
                    SetTargetFps((int)_numFps.Value, save: true);
            };
            _numFps.Leave += (s, e) =>
            {
                CommitPendingFpsInput();
                FlushPendingConfigSave();
            };
            _grpFps.Controls.Add(_numFps);

            int btnW = 68;
            int btnGap = 10;
            int index = 0;
            foreach (int preset in PresetFpsValues)
            {
                int presetVal = preset;
                var btn = new Button
                {
                    Text = presetVal.ToString(),
                    Location = new Point(14 + (index % 6) * (btnW + btnGap), 72 + (index / 6) * 34),
                    Size = new Size(btnW, 28),
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.White,
                    ForeColor = Color.FromArgb(45, 50, 60),
                    Cursor = Cursors.Hand
                };
                btn.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
                btn.Click += (s, e) =>
                {
                    SetTargetFps(presetVal, save: true);
                    CommitPendingFpsInput();
                    FlushPendingConfigSave();
                };
                _grpFps.Controls.Add(btn);
                _presetButtons[presetVal] = btn;
                index++;
            }
            y += 160;

            _scanButton = new Button { Text = "重新识别路径", Location = new Point(pad, y), Size = new Size(105, 29) };
            _scanButton.Click += delegate { ScanInstallation(); };
            _attachButton = new Button { Text = "接管已运行游戏", Location = new Point(pad + 112, y), Size = new Size(120, 29) };
            _attachButton.Click += delegate
            {
                if (_isLaunching || _discovering) return;
                if (_engine.State == EngineState.MonitoringError)
                {
                    string key;
                    if (!_engine.EndFailedManagement(out key))
                    {
                        UpdateStatus("会话尚未完成清理，请稍后重试。", true, false);
                        return;
                    }
                    _discovery.Stop(key);
                    if (key == null) _discoveryTimer.Stop();
                    Interlocked.Increment(ref _discoveryEpoch);
                    ApplyEngineState(_engine.State);
                    UpdateStatus("已结束本次管理，未确认游戏退出，未关闭游戏。", false, true);
                }
                else if (_engine.IsRunning)
                {
                    _discovery.Stop(_engine.ActiveGameKey);
                    _engine.StopMonitoring();
                    UpdateStatus("已请求停止管理，游戏将继续运行。", false, false);
                }
                else DiscoverGame(true, false);
            };
            _autoAttach = new CheckBox { Text = "自动接管", Checked = _config.AutoAttach,
                Location = new Point(pad + 242, y + 4), AutoSize = true };
            _discoveryTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _discoveryTimer.Tick += delegate { DiscoverGame(false, false); };
            _autoAttach.CheckedChanged += delegate
            {
                Interlocked.Increment(ref _discoveryEpoch);
                _config.AutoAttach = _autoAttach.Checked;
                _discoveryTimer.Enabled = _config.AutoAttach;
                _discovery.Reset(true);
                SaveConfigSafely();
                UpdateStatus(_config.AutoAttach ? "等待启动器启动游戏…" : "已关闭自动接管。", false, false);
            };
            var settings = new Button { Text = "显示与自动化", Location = new Point(pad + 362, y), Size = new Size(122, 29) };
            settings.Click += delegate
            {
                using (var dialog = new OptionsForm(_config, Font))
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        _discovery.Reset(false);
                        UpdateStatus("设置将在下次启动或接管时应用。", false, false);
                        SaveConfigSafely();
                    }
                }
            };
            Controls.AddRange(new Control[] { _scanButton, _attachButton, _autoAttach, settings });
            y += 40;

            // 3. Optional launch arguments and tray preferences
            var lblArgs = new Label
            {
                Text = "可选启动参数：",
                Location = new Point(pad, y + 3),
                AutoSize = true,
                ForeColor = Color.FromArgb(70, 75, 85)
            };
            Controls.Add(lblArgs);

            _txtLaunchArgs = new TextBox
            {
                Location = new Point(pad + 106, y),
                Size = new Size(contentW - 106, 25)
            };
            _txtLaunchArgs.Leave += (s, e) =>
            {
                if (_loadingUi)
                    return;
                _config.LaunchArgs = _txtLaunchArgs.Text.Trim();
                SaveConfigSafely();
            };
            Controls.Add(_txtLaunchArgs);
            y += 34;

            _chkMinimizeOnLaunch = new CheckBox
            {
                Text = "启动游戏后自动最小化到系统托盘",
                Location = new Point(pad, y),
                AutoSize = true
            };
            _chkMinimizeOnLaunch.CheckedChanged += (s, e) =>
            {
                if (_loadingUi)
                    return;
                _config.MinimizeOnLaunch = _chkMinimizeOnLaunch.Checked;
                SaveConfigSafely();
            };
            Controls.Add(_chkMinimizeOnLaunch);

            _chkMinimizeOnClose = new CheckBox
            {
                Text = "点关闭按钮时隐藏到托盘",
                Location = new Point(pad + 265, y),
                AutoSize = true
            };
            _chkMinimizeOnClose.CheckedChanged += (s, e) =>
            {
                if (_loadingUi)
                    return;
                _config.MinimizeToTrayOnClose = _chkMinimizeOnClose.Checked;
                SaveConfigSafely();
            };
            Controls.Add(_chkMinimizeOnClose);
            y += 34;

            // 4. Primary launch button
            _btnLaunch = new Button
            {
                Text = "启动《星布谷地》并解锁帧率",
                Location = new Point(pad, y),
                Size = new Size(contentW, 42),
                BackColor = ColorPrimary,
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = CreateOwnedFont("Microsoft YaHei UI", 10.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _btnLaunch.FlatAppearance.BorderSize = 0;
            _btnLaunch.Click += OnLaunchClick;
            Controls.Add(_btnLaunch);
            y += 50;

            // 5. Inline usage tip, live status, and engine info
            _lblDisplay = new Label
            {
                Text = UsageTip,
                AutoEllipsis = true,
                Location = new Point(pad, y),
                Size = new Size(contentW, 20),
                ForeColor = ColorTextMuted,
                Font = CreateOwnedFont("Microsoft YaHei UI", 8.5f, FontStyle.Regular)
            };
            Controls.Add(_lblDisplay);
            y += 22;

            _lblStatus = new Label
            {
                Text = "状态：就绪",
                Location = new Point(pad, y),
                Size = new Size(contentW, 22),
                ForeColor = ColorPrimary,
                AutoEllipsis = true
            };
            Controls.Add(_lblStatus);
            y += 24;

            _lblEngineInfo = new Label
            {
                Text = "引擎信息：等待选择游戏路径...",
                Location = new Point(pad, y),
                Size = new Size(contentW, 22),
                ForeColor = ColorTextMuted,
                Font = CreateOwnedFont("Microsoft YaHei UI", 8.5f, FontStyle.Regular),
                AutoEllipsis = true
            };
            Controls.Add(_lblEngineInfo);

            _toolTip = new ToolTip
            {
                AutoPopDelay = 12000,
                InitialDelay = 300,
                ReshowDelay = 150,
                ShowAlways = true
            };
            _toolTip.SetToolTip(_lblStatus, _lblStatus.Text);
            _toolTip.SetToolTip(_lblEngineInfo, _lblEngineInfo.Text);

            _fpsSaveTimer = new System.Windows.Forms.Timer { Interval = 400 };
            _fpsSaveTimer.Tick += (s, e) => FlushPendingConfigSave();

            _pollExitTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            _pollExitTimer.Tick += OnPollExitTimerTick;
        }

        private void InitializeTray()
        {
            _trayMenu = new ContextMenuStrip();

            _trayStatusItem = new ToolStripMenuItem("状态：未启动") { Enabled = false };
            _trayMenu.Items.Add(_trayStatusItem);
            _trayMenu.Items.Add(new ToolStripSeparator());

            var showItem = new ToolStripMenuItem("显示主窗口", null, (s, e) => RestoreFromTray());
            showItem.Font = CreateOwnedFont(showItem.Font.FontFamily.Name, showItem.Font.Size, FontStyle.Bold);
            _trayMenu.Items.Add(showItem);

            _trayLaunchItem = new ToolStripMenuItem("启动游戏并解锁", null, OnLaunchClick);
            _trayMenu.Items.Add(_trayLaunchItem);

            var fpsSubMenu = new ToolStripMenuItem("快捷切换帧率");
            foreach (int preset in PresetFpsValues)
            {
                int val = preset;
                fpsSubMenu.DropDownItems.Add(val + " FPS", null, (s, e) =>
                {
                    SetTargetFps(val, save: true);
                    CommitPendingFpsInput();
                    FlushPendingConfigSave();
                });
            }
            _trayMenu.Items.Add(fpsSubMenu);

            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(new ToolStripMenuItem("退出程序", null, (s, e) =>
            {
                _forceExit = true;
                Close();
            }));

            _trayIcon = new NotifyIcon
            {
                Text = "星布谷地 帧率解锁工具",
                Icon = SystemIcons.Application,
                ContextMenuStrip = _trayMenu,
                Visible = true
            };
            _trayIcon.DoubleClick += (s, e) => RestoreFromTray();
        }

        private void LoadConfigToUi()
        {
            _loadingUi = true;
            try
            {
                _txtGamePath.Text = _config.GamePath;
                _txtLaunchArgs.Text = _config.LaunchArgs;
                _chkMinimizeOnLaunch.Checked = _config.MinimizeOnLaunch;
                _chkMinimizeOnClose.Checked = _config.MinimizeToTrayOnClose;
                SetTargetFps(_config.TargetFps, save: false);
                UpdateAppIconFromGame();
            }
            finally
            {
                _loadingUi = false;
            }
        }

        private bool SaveConfigSafely()
        {
            string saveErr;
            if (_config.Save(out saveErr))
            {
                _configDirty = false;
                return true;
            }

            if (string.IsNullOrEmpty(saveErr))
                saveErr = "保存配置失败。";

            DiagLogger.LogConfigEvent("Save", false, saveErr);
            UpdateStatus(saveErr, isError: false, isWarning: true);
            return false;
        }

        private bool FlushPendingConfigSave()
        {
            if (_fpsSaveTimer != null)
                _fpsSaveTimer.Stop();

            if (!_configDirty)
                return true;

            return SaveConfigSafely();
        }

        private void ApplyGamePath(string path)
        {
            _txtGamePath.Text = path;
            if (_config.TryApplyEditedGamePath(path)) SaveConfigSafely();
            RefreshEngineInfo();
            UpdateAppIconFromGame();
        }

        private void UpdateAppIconFromGame()
        {
            Icon newIcon = null;
            try
            {
                string path, error;
                if (FpsUnlockerEngine.ValidateGameExecutablePath(_txtGamePath.Text, out path, out error))
                    newIcon = Icon.ExtractAssociatedIcon(path);
            }
            catch (IOException)
            {
                newIcon = null;
            }
            catch (UnauthorizedAccessException)
            {
                newIcon = null;
            }
            catch (ArgumentException)
            {
                newIcon = null;
            }
            catch (Win32Exception)
            {
                newIcon = null;
            }

            Icon oldIcon = _customAppIcon;
            _customAppIcon = newIcon;
            Icon displayIcon = newIcon != null ? newIcon : SystemIcons.Application;
            Icon = displayIcon;
            if (_trayIcon != null)
                _trayIcon.Icon = displayIcon;

            if (oldIcon != null)
                oldIcon.Dispose();
        }

        private void SetTargetFps(int fps, bool save = true)
        {
            int clamped = AppConfig.ClampFps(fps);
            _updatingFpsControls = true;
            try
            {
                _trackFps.Value = clamped;
                _numFps.Value = clamped;
            }
            finally
            {
                _updatingFpsControls = false;
            }

            _grpFps.Text = string.Format("目标帧率设置（当前：{0} FPS，游戏运行中可实时调整）", clamped);
            HighlightActivePresetButton(clamped);

            bool changed = _engine.TargetFps != clamped;
            _engine.TargetFps = clamped;
            _config.TargetFps = clamped;
            if (save)
            {
                _configDirty = true;
                if (_fpsSaveTimer != null)
                {
                    _fpsSaveTimer.Stop();
                    _fpsSaveTimer.Start();
                }
            }

            // When game is already running and initialized, show pending state until WriteProcessMemory confirms success
            if (changed && _engine.IsRunning && _engine.IsInitialized)
            {
                int limit = _engine.SessionBackground;
                int confirmed = _engine.EffectiveFps;
                UpdateStatus("目标 " + clamped + " FPS" + (limit == 0 ? "" :
                    "，不可见时上限 " + Math.Min(clamped,limit) + " FPS") +
                    (confirmed > 0 ? "，上次核验 " + confirmed + " FPS。" : "，等待核验。"), false, false);
            }
        }

        private void HighlightActivePresetButton(int currentFps)
        {
            foreach (var kv in _presetButtons)
            {
                bool active = kv.Key == currentFps;
                kv.Value.BackColor = active ? ColorPrimarySoft : Color.White;
                kv.Value.ForeColor = active ? ColorPrimary : Color.FromArgb(45, 50, 60);
                kv.Value.FlatAppearance.BorderColor = active ? ColorPrimary : Color.FromArgb(203, 213, 225);
            }
        }

        private void UpdateEngineInfoLabel(string text, Color color)
        {
            text = DiagLogger.RedactSensitivePaths(text);
            _lblEngineInfo.Text = text;
            _lblEngineInfo.ForeColor = color;
            if (_toolTip != null)
                _toolTip.SetToolTip(_lblEngineInfo, text);
        }

        private void RefreshEngineInfo()
        {
            int reqSeq = Interlocked.Increment(ref _engineInfoRequestSeq);
            string gamePath = _txtGamePath.Text;

            if (string.IsNullOrEmpty(gamePath))
            {
                UpdateEngineInfoLabel("引擎信息：首次使用请点击右上角「浏览...」选择 PetitPlanet.exe", ColorWarning);
                return;
            }

            string normalized, pathError;
            if (!FpsUnlockerEngine.TryNormalizeGamePath(gamePath, out normalized, out pathError))
            {
                UpdateEngineInfoLabel("引擎信息：路径包含非法字符，请重新选择 PetitPlanet.exe", ColorError);
                return;
            }

            UpdateEngineInfoLabel("引擎信息：正在检查游戏引擎与特征码...", ColorTextMuted);

            ThreadPool.QueueUserWorkItem(delegate
            {
                string infoText;
                Color infoColor;
                ComputeEngineInfo(gamePath, out infoText, out infoColor);

                InvokeOnUiThread(delegate
                {
                    if (reqSeq != Thread.VolatileRead(ref _engineInfoRequestSeq))
                        return;

                    UpdateEngineInfoLabel(infoText, infoColor);
                });
            });
        }

        private static void ComputeEngineInfo(string gamePath, out string infoText, out Color infoColor)
        {
            string canonicalPath;
            string pathErr;
            if (!FpsUnlockerEngine.ValidateGameExecutablePath(gamePath, out canonicalPath, out pathErr))
            {
                infoText = "引擎信息：" + pathErr;
                infoColor = (pathErr != null && pathErr.IndexOf("不存在", StringComparison.Ordinal) >= 0)
                    ? ColorWarning
                    : ColorError;
                return;
            }

            string gameDir;
            try
            {
                gameDir = Path.GetDirectoryName(canonicalPath);
            }
            catch (Exception ex)
            {
                infoText = "引擎信息：路径无效（" + ex.Message + "）";
                infoColor = ColorError;
                return;
            }

            if (string.IsNullOrEmpty(gameDir))
            {
                infoText = "引擎信息：指定路径不存在，请重新选择 PetitPlanet.exe";
                infoColor = ColorWarning;
                return;
            }

            string unityDll = Path.Combine(gameDir, "UnityPlayer.dll");
            uint rva;
            string ver;
            bool isVerifiedVersion;
            string err;
            if (FpsUnlockerEngine.ResolveFpsRva(unityDll, out rva, out ver, out isVerifiedVersion, out err))
            {
                if (isVerifiedVersion)
                {
                    infoText = string.Format("引擎信息：Unity {0}（已登记版本）| 特征码已就绪 (RVA: 0x{1:X})", ver, rva);
                    infoColor = ColorSuccess;
                }
                else
                {
                    infoText = string.Format("引擎信息：Unity {0}（未登记版本）| 特征码已就绪 (RVA: 0x{1:X})", ver, rva);
                    infoColor = ColorWarning;
                }
            }
            else
            {
                infoText = "引擎信息：" + err;
                infoColor = ColorError;
            }
        }

        private bool PromptSelectGameExe()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "选择《星布谷地》主程序 PetitPlanet.exe";
                dlg.Filter = "游戏主程序 (PetitPlanet.exe)|PetitPlanet.exe|可执行文件 (*.exe)|*.exe";

                string currentPath, pathError;
                if (FpsUnlockerEngine.ValidateGameExecutablePath(_txtGamePath.Text, out currentPath, out pathError))
                    dlg.InitialDirectory = Path.GetDirectoryName(currentPath);

                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    ApplyGamePath(dlg.FileName);
                    return true;
                }
            }
            return false;
        }

        private void OnBrowseClick(object sender, EventArgs e)
        {
            PromptSelectGameExe();
        }

        internal void CommitPendingFpsInput()
        {
            // Force NumericUpDown to commit any manually typed digits before saving or launching
            int typedFps;
            int target;
            if (int.TryParse(_numFps.Text.Trim(), out typedFps))
                target = AppConfig.ClampFps(typedFps);
            else
                target = AppConfig.ClampFps((int)_numFps.Value);

            if (target != _config.TargetFps || (int)_numFps.Value != target || _trackFps.Value != target)
                SetTargetFps(target, save: true);
            if (_numFps.Text != target.ToString()) _numFps.Text = target.ToString();
        }

        private void SetLaunchControlsState(bool canLaunch, string buttonText)
        {
            _btnLaunch.Enabled = canLaunch;
            _btnLaunch.Text = buttonText;
            _btnLaunch.BackColor = canLaunch ? ColorPrimary : ColorRunning;

            if (_trayLaunchItem != null)
            {
                _trayLaunchItem.Enabled = canLaunch;
                _trayLaunchItem.Text = _engine.State == EngineState.MonitoringError ? buttonText : "启动游戏并解锁";
            }
        }

        private void ApplyEngineState(EngineState state)
        {
            RefreshDisplayStatus();
            _attachButton.Text = state == EngineState.MonitoringError ? "结束本次管理" : _engine.IsRunning ? "停止管理" : "接管已运行游戏";
            _attachButton.Enabled = state != EngineState.Launching;
            _scanButton.Enabled = !_engine.IsRunning;
            switch (state)
            {
                case EngineState.Launching:
                case EngineState.Initializing:
                case EngineState.Monitoring:
                    if (_pollExitTimer != null && _pollExitTimer.Enabled)
                        _pollExitTimer.Stop();
                    SetLaunchControlsState(
                        canLaunch: false,
                        buttonText: (_engine.IsAttached ? "已接管" : "已启动") + " · PID " + _engine.ActivePid + " · " + (state == EngineState.Monitoring ? "监控中" : "核验中"));
                    break;

                case EngineState.MonitoringError:
                    bool canRetry = _engine.CanRetryMonitoring;
                    SetLaunchControlsState(canRetry, canRetry ? "重新监控当前游戏" : "监控已停止，可结束本次管理");
                    if (_pollExitTimer != null && !_pollExitTimer.Enabled)
                        _pollExitTimer.Start();
                    break;

                case EngineState.Idle:
                case EngineState.UserStopped:
                case EngineState.GameExited:
                    if (_pollExitTimer != null && _pollExitTimer.Enabled)
                        _pollExitTimer.Stop();
                    SetLaunchControlsState(
                        canLaunch: true,
                        buttonText: "启动《星布谷地》并解锁帧率");
                    break;

                case EngineState.Disposing:
                case EngineState.Disposed:
                    if (_pollExitTimer != null && _pollExitTimer.Enabled)
                        _pollExitTimer.Stop();
                    break;
            }
        }

        private void OnPollExitTimerTick(object sender, EventArgs e)
        {
            if (_engine.CheckTrackedProcessExited())
            {
                if (_pollExitTimer != null)
                    _pollExitTimer.Stop();
            }
        }

        private async void OnLaunchClick(object sender, EventArgs e)
        {
            if (_scanning || _discovering)
            {
                UpdateStatus("正在核验安装路径或进程，请稍后再试。", false, true);
                return;
            }
            EngineState currentState = _engine.State;
            if (_isLaunching || _engine.IsRunning ||
                currentState == EngineState.Launching ||
                currentState == EngineState.Initializing ||
                currentState == EngineState.Monitoring)
            {
                RestoreFromTray();
                MessageBox.Show(this, "游戏已经在运行中，直接拖动滑块或点击预设按钮即可实时修改目标帧率。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (currentState == EngineState.MonitoringError)
            {
                string retryError = null;
                _isLaunching = true;
                try
                {
                    bool ok = await Task.Run(() => _engine.CheckTrackedProcessExited() || _engine.RetryMonitoring(out retryError));
                    if (ClosedUi) return;
                    if (!ok) UpdateStatus(retryError, true, false);
                    ApplyEngineState(_engine.State);
                }
                catch (Exception ex) { if (!ClosedUi) UpdateStatus(ex.Message, true, false); }
                finally { _isLaunching = false; }
                return;
            }

            _isLaunching = true;
            try
            {
                CommitPendingFpsInput();

                string selectedPath, pathError;
                if (!FpsUnlockerEngine.ValidateGameExecutablePath(_txtGamePath.Text, out selectedPath, out pathError))
                {
                    UpdateStatus(pathError, true, false);
                    return;
                }
                _config.GamePath = selectedPath;
                _config.LaunchArgs = _txtLaunchArgs.Text.Trim();
                _configDirty = true;
                FlushPendingConfigSave();

                var request = _config.Snapshot();
                int epoch = _discoveryEpoch;
                Func<bool> cancelled = () => epoch != Thread.VolatileRead(ref _discoveryEpoch);
                string arguments;
                try { arguments = request.LaunchArgs + DisplayManager.LaunchArguments(request); }
                catch (IOException ex) { UpdateStatus(ex.Message, true, false); return; }
                string promptIdentity = null, err = null;
                bool ok = await Task.Run(() => _engine.StartLaunchAttempt(selectedPath, arguments, null, out promptIdentity, out err, request, cancelled));
                if (ClosedUi || cancelled()) return;

                if (!ok && promptIdentity != null)
                {
                    RestoreFromTray();
                    string prompt = string.Format(
                        "{0}\n\n" +
                        "说明：仅当您确认 PetitPlanet.exe 与 UnityPlayer.dll 均为可信原版文件时选择“是”继续（此确认仅对本次启动有效，不会写入配置文件，且不会跳过 PE、特征码、初始值及内存边界校验）。",
                        DiagLogger.RedactSensitivePaths(err));

                    DialogResult confirm = MessageBox.Show(
                        this,
                        prompt,
                        "数字签名状态确认",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2);

                    if (confirm != DialogResult.Yes)
                    {
                        UpdateStatus("已取消启动未确认数字签名状态的程序。", isError: false, isWarning: true);
                        return;
                    }

                    ok = await Task.Run(() => _engine.StartLaunchAttempt(selectedPath, arguments, promptIdentity, out promptIdentity, out err, request, cancelled));
                    if (ClosedUi || cancelled()) return;
                }

                if (!ok)
                {
                    UpdateStatus("错误：" + err, isError: true, isWarning: false);
                    MessageBox.Show(this, DiagLogger.RedactSensitivePaths(err), "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }

                ApplyEngineState(_engine.State);

                if (request.MinimizeOnLaunch)
                    HideToTray(showBalloon: true);
            }
            catch (Exception ex) { if (!ClosedUi) UpdateStatus(ex.Message, true, false); }
            finally
            {
                _isLaunching = false;
            }
        }

        private void InvokeOnUiThread(Action action)
        {
            if (action == null || IsDisposed || Disposing || !IsHandleCreated)
                return;

            try
            {
                BeginInvoke((Action)(delegate
                {
                    if (IsDisposed || Disposing)
                        return;

                    action();
                }));
            }
            catch (ObjectDisposedException)
            {
                // Form closed while background callback was in flight
            }
            catch (InvalidOperationException)
            {
                // Window handle destroyed while background callback was in flight
            }
        }

        private void RefreshDisplayStatus()
        {
            string text = _engine.DisplayStatus;
            _lblDisplay.Text = text == null ? UsageTip : "显示与优先级：" + DiagLogger.RedactSensitivePaths(text);
            _toolTip.SetToolTip(_lblDisplay, _lblDisplay.Text);
        }

        private void OnEngineStatusChanged(string message, bool isError)
        {
            long generation = _engine.SessionGeneration;
            InvokeOnUiThread(delegate
            {
                if (generation != _engine.SessionGeneration) return;
                if ((!isError && _engine.State == EngineState.MonitoringError) ||
                    _engine.State == EngineState.UserStopped) return;
                RefreshDisplayStatus();
                UpdateStatus(message, isError, isWarning: false);
            });
        }

        private void OnEngineStateChanged(EngineState state)
        {
            InvokeOnUiThread(delegate
            {
                // Apply latest engine state to prevent stale queued UI callbacks from overwriting a newer session
                ApplyEngineState(_engine.State);
            });
        }

        private void OnEngineGameExited()
        {
            InvokeOnUiThread(delegate
            {
                if (_engine.State != EngineState.GameExited) return;
                ApplyEngineState(EngineState.GameExited);
                if (_engine.CloseAfterExit)
                {
                    _discoveryTimer.Stop();
                    _forceExit = true;
                    Close();
                }
            });
        }

        private void UpdateStatus(string message, bool isError, bool isWarning)
        {
            message = DiagLogger.RedactSensitivePaths(message);
            string statusText = "状态：" + message;
            _lblStatus.Text = statusText;
            if (isError)
                _lblStatus.ForeColor = ColorError;
            else if (isWarning)
                _lblStatus.ForeColor = ColorWarning;
            else
                _lblStatus.ForeColor = ColorSuccess;

            if (_toolTip != null)
                _toolTip.SetToolTip(_lblStatus, statusText);

            if (_trayStatusItem != null)
                _trayStatusItem.Text = statusText;

            if (_trayIcon != null)
            {
                string tip = "星布谷地 FPS 解锁 - " + message;
                _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            }
        }

        private void HideToTray(bool showBalloon)
        {
            Hide();
            ShowInTaskbar = false;
            if (showBalloon && _trayIcon != null)
            {
                _trayIcon.ShowBalloonTip(
                    2000,
                    "星布谷地帧率解锁工具",
                    "已最小化到系统托盘，双击恢复窗口或右键快捷切换帧率。",
                    ToolTipIcon.Info);
            }
        }

        private void RestoreFromTray()
        {
            Show();
            ShowInTaskbar = true;
            WindowState = FormWindowState.Normal;
            Activate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState == FormWindowState.Minimized)
                HideToTray(showBalloon: false);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_forceExit && e.CloseReason == CloseReason.UserClosing && _config.MinimizeToTrayOnClose)
            {
                e.Cancel = true;
                HideToTray(showBalloon: true);
                return;
            }

            if (!_loadingUi && _txtLaunchArgs != null)
            {
                string currentArgs = _txtLaunchArgs.Text.Trim();
                if (!string.Equals(_config.LaunchArgs, currentArgs, StringComparison.Ordinal))
                {
                    _config.LaunchArgs = currentArgs;
                    _configDirty = true;
                }
            }

            CommitPendingFpsInput();
            FlushPendingConfigSave();

            if (_trayIcon != null)
                _trayIcon.Visible = false;

            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Interlocked.Increment(ref _discoveryEpoch);
                if (_discoveryTimer != null) _discoveryTimer.Dispose();
                if (_engine != null)
                {
                    _engine.StatusChanged -= OnEngineStatusChanged;
                    _engine.StateChanged -= OnEngineStateChanged;
                    _engine.GameExited -= OnEngineGameExited;
                    _engine.Dispose();
                }

                if (_fpsSaveTimer != null)
                {
                    _fpsSaveTimer.Stop();
                    _fpsSaveTimer.Dispose();
                    _fpsSaveTimer = null;
                }

                if (_pollExitTimer != null)
                {
                    _pollExitTimer.Stop();
                    _pollExitTimer.Dispose();
                    _pollExitTimer = null;
                }

                if (_toolTip != null)
                {
                    _toolTip.Dispose();
                    _toolTip = null;
                }

                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                    _trayIcon = null;
                }

                if (_trayMenu != null)
                {
                    _trayMenu.Dispose();
                    _trayMenu = null;
                }

                if (_customAppIcon != null)
                {
                    _customAppIcon.Dispose();
                    _customAppIcon = null;
                }

                for (int i = 0; i < _ownedFonts.Count; i++)
                    _ownedFonts[i].Dispose();
                _ownedFonts.Clear();
            }

            base.Dispose(disposing);
        }
    }
}
