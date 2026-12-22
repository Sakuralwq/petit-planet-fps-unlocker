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
    public sealed partial class MainForm : Form
    {
        private static readonly int[] PresetFpsValues = SessionCommands.Presets;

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
        private TextBox _numFps;
        private Label _fpsError;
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
        private readonly SessionCommands _commands;
        internal FpsUnlockerEngine Engine { get { return _engine; } }
        private bool ClosedUi { get { return IsDisposed || Disposing || !IsHandleCreated; } }
        private bool _forceExit, _restoreDiscoveryOnCancel, _finished, _closing, _inputError, _saveError;
        private bool _updatingFpsControls;
        private bool _loadingUi;
        private bool _configDirty;
        private int _engineInfoRequestSeq;
        private string _lastStatusRaw;
        private Func<string> _lastStatusProvider;
        private bool _lastStatusError, _lastStatusWarn;

        public MainForm() : this(null) { }

        internal MainForm(AppConfig config)
        {
            string configWarning = null;
            _config = config ?? AppConfig.LoadInteractive(message => MessageBox.Show(Localization.T(message),
                Localization.T("配置冲突"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
                == DialogResult.Yes, out configWarning);
            Localization.Use(_config);
            _engine = new FpsUnlockerEngine { Options = _config };
            _engine.TargetFps = _config.TargetFps;
            _engine.StatusChanged += OnEngineStatusChanged;
            _engine.StatusReported += OnEngineStatusReported;
            _engine.StateChanged += OnEngineStateChanged;
            _engine.GameExited += OnEngineGameExited;

            _commands = new SessionCommands(_config, _engine) {
                Closed = () => ClosedUi, Active = () => Enabled && !_closing && !_inputError && !_saveError, PathText = () => _txtGamePath.Text,
                Arguments = () => _txtLaunchArgs.Text, Status = UpdateStatus, Refresh = ApplyEngineState,
                Pause = () => _discoveryTimer.Stop(), Installed = ShowInstallation,
                CanSubmit = () => !_inputError && !_saveError, Changed = () => ApplyEngineState(_engine.State),
                Commit = CommitPendingFpsInput, Save = () => { _configDirty = true; FlushPendingConfigSave(); },
                Hide = () => HideToTray(true), Restore = RestoreFromTray,
                Confirm = (title, text) => MessageBox.Show(this,Localization.T(text),Localization.T(title),MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2) == DialogResult.Yes,
                Notify = (title,text) => MessageBox.Show(this,Localization.T(text),Localization.T(title),MessageBoxButtons.OK,MessageBoxIcon.Information)
            };
            InitializeComponent();
            LiteAutomation.Identify(_numFps, 3002, "目标帧率，1 至 1000");
            LiteAutomation.Identify(_chkMinimizeOnClose, 3004, "点关闭按钮时隐藏到托盘");
            LiteAutomation.Identify(_btnLaunch, 3005, "启动并解锁");
            LiteAutomation.Identify(_attachButton, 3006, "接管或停止管理");
            InitializeTray();
            LoadConfigToUi();
            InitLanguage();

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
            AppLifetime.Listen(() => InvokeOnUiThread(RestoreFromTray));
            if (AppLifetime.Offline)
            {
                _btnLaunch.Enabled = _trayLaunchItem.Enabled = _attachButton.Enabled =
                    _btnBrowse.Enabled = _scanButton.Enabled = _txtGamePath.Enabled = false;
                UpdateStatus("隔离测试 · 不操作游戏", false, true);
                return;
            }
            string recovery = new DisplayManager().Recover();
            if (recovery != null) MessageBox.Show(this, Localization.T(DiagLogger.RedactSensitivePaths(recovery)), Localization.T("显示配置恢复"));
            await ScanAsync(true);
            if (ClosedUi) return;
            _discoveryTimer.Enabled = !AppLifetime.Offline && _config.AutoAttach;
            DiscoverGame(false, true);
        }

        private async void ScanInstallation() { await ScanAsync(false); }

        internal Task ScanAsync(bool initial, Func<string> find = null)
        {
            return _commands.ScanAsync(initial, find);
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

        internal Task DiscoverAsync(bool manual, bool startup, SessionCommands.FindCandidate find, Func<GameCandidate, ModuleResult> inspect)
        {
            return _commands.DiscoverAsync(manual, startup, find, inspect);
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
            Text = ProductInfo.Title;
            Font = CreateOwnedFont("Microsoft YaHei UI", 9.5f, FontStyle.Regular);
            AutoScaleMode = AutoScaleMode.Font;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(520, 451);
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
            _txtGamePath.TextChanged += delegate { _commands.Cancel(); };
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
                Size = new Size(contentW, 106),
                ForeColor = Color.FromArgb(45, 50, 60)
            };
            Controls.Add(_grpFps);

            _grpFps.Controls.Add(new Label {
                Text = "精确输入", Location = new Point(14, 29), AutoSize = true
            });
            _numFps = new TextBox {
                Name = "ExactFps", Location = new Point(94, 26),
                Size = new Size(74, 26), TextAlign = HorizontalAlignment.Left
            };
            _numFps.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape) SetTargetFps(_config.TargetFps, false);
                else if (e.KeyCode == Keys.Enter) { CommitPendingFpsInput(); FlushPendingConfigSave(); }
                else if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down) StepFps(e.KeyCode == Keys.Up ? 1 : -1);
                else return;
                e.SuppressKeyPress = true;
            };
            _numFps.TextChanged += delegate
            {
                if (_updatingFpsControls || _loadingUi) return;
                int value;
                _inputError = !UiContract.Integer(_numFps.Text, 1, 1000, out value);
                _fpsError.Visible = _inputError;
            };
            // WinForms delays validation when focus enters a command with
            // CausesValidation=false. That command consumes the draft exactly once.
            _numFps.Validating += delegate { CommitPendingFpsInput(); FlushPendingConfigSave(); };
            _grpFps.Controls.Add(_numFps);
            foreach (int delta in new[] { 1, -1 })
            {
                bool up = delta > 0;
                var step = new Button {
                    Name = up ? "FpsUp" : "FpsDown", Text = up ? "↑" : "↓",
                    Location = new Point(up ? 169 : 202, 25), Size = new Size(32, 28),
                    CausesValidation = false, FlatStyle = FlatStyle.System
                };
                LiteAutomation.Identify(step, up ? 3007 : 3008, up ? "增加 1 FPS" : "减少 1 FPS");
                step.Click += delegate { StepFps(delta); };
                _grpFps.Controls.Add(step);
            }
            _fpsError = new Label {
                Name = "FpsError", Text = "请输入 1–1000 的整数，按 Esc 取消。",
                Location = new Point(240, 19), Size = new Size(232, 42),
                TextAlign = ContentAlignment.MiddleLeft, Visible = false,
                Font = CreateOwnedFont("Microsoft YaHei UI", 8.5f, FontStyle.Regular), ForeColor = ColorError
            };
            _grpFps.Controls.Add(_fpsError);

            int btnW = 68;
            int btnGap = 10;
            int index = 0;
            foreach (int preset in PresetFpsValues)
            {
                int presetVal = preset;
                var btn = new Button
                {
                    Text = presetVal.ToString(),
                    Location = new Point(13 + index * (btnW + btnGap), 64),
                    CausesValidation = false,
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
                btn.Name = "Preset" + presetVal;
                LiteAutomation.Identify(btn, 4000 + presetVal, presetVal + " FPS");
                _grpFps.Controls.Add(btn);
                _presetButtons[presetVal] = btn;
                index++;
            }
            y += 116;

            _scanButton = new Button { Text = "重新识别路径", Location = new Point(pad, y), Size = new Size(105, 29) };
            _scanButton.Click += delegate { ScanInstallation(); };
            _attachButton = new Button { Text = "接管已运行游戏", Location = new Point(pad + 112, y), Size = new Size(120, 29) };
            _attachButton.Click += delegate
            {
                _commands.Toggle();
            };
            _autoAttach = new CheckBox { Text = "自动接管", Checked = _config.AutoAttach,
                Location = new Point(pad + 242, y + 4), AutoSize = true };
            _discoveryTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _discoveryTimer.Tick += delegate { DiscoverGame(false, false); };
            _autoAttach.CheckedChanged += delegate
            {
                _commands.Cancel();
                _config.AutoAttach = _autoAttach.Checked;
                _discoveryTimer.Enabled = !AppLifetime.Offline && _config.AutoAttach;
                _commands.Reset(true);
                if (!SaveConfigSafely()) return;
                UpdateStatus(_config.AutoAttach ? "等待启动器启动游戏…" : "已关闭自动接管。", false, false);
            };
            var settings = new Button { Name = "Settings", Text = "显示与自动化", Location = new Point(pad + 362, y), Size = new Size(122, 29) };
            LiteAutomation.Identify(settings, 3001, "显示与自动化");
            settings.Click += delegate
            {
                if (_inputError) { _numFps.Focus(); return; }
                var draft = _config.Snapshot();
                using (var dialog = new OptionsForm(draft, Font, _config))
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        _configDirty = _saveError = false;
                        _commands.Reset(false);
                        if (_config.LastSaveOutcome == AppConfig.SaveOutcome.CommittedCleanupFailed &&
                            !string.IsNullOrEmpty(_config.LastCleanupWarning))
                            UpdateStatus(_config.LastCleanupWarning, isError: false, isWarning: true);
                        else
                            UpdateStatus("设置将在下次启动或接管时应用。", false, false);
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
                if (_config.LaunchArgs == _txtLaunchArgs.Text.Trim()) return;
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
                Size = new Size(contentW - 60, 22),
                ForeColor = ColorTextMuted,
                Font = CreateOwnedFont("Microsoft YaHei UI", 8.5f, FontStyle.Regular),
                AutoEllipsis = true
            };
            Controls.Add(_lblEngineInfo);
            var repository = new LinkLabel { Text = "GitHub", AutoSize = true, Location = new Point(pad + contentW - 56, y) };
            repository.LinkClicked += (sender, e) => UiContract.OpenRepository(m => UpdateStatus(m, true, false));
            Controls.Add(repository);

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
                Text = ProductInfo.Title,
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
                SetAppIcon();
            }
            finally
            {
                _loadingUi = false;
            }
        }

        private bool SaveConfigSafely()
        {
            string saveErr;
            _configDirty = true;
            if (_inputError) return false;
            UiContract.Trace("save-request", _config.TargetFps, _numFps.Text);
            if (_config.Save(out saveErr))
            {
                _configDirty = _saveError = false;
                if (_config.LastSaveOutcome == AppConfig.SaveOutcome.CommittedCleanupFailed &&
                    !string.IsNullOrEmpty(_config.LastCleanupWarning))
                {
                    DiagLogger.LogConfigEvent("Cleanup", false, _config.LastCleanupWarning);
                    UpdateStatus(_config.LastCleanupWarning, isError: false, isWarning: true);
                }
                return true;
            }

            if (string.IsNullOrEmpty(saveErr))
                saveErr = "保存配置失败。";

            _saveError = true;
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
            if (AppLifetime.Offline) return;
            _txtGamePath.Text = path;
            string previous = _config.GamePath;
            if (_config.TryApplyEditedGamePath(path) && previous != _config.GamePath) SaveConfigSafely();
            RefreshEngineInfo();
            SetAppIcon();
        }

        private void SetAppIcon()
        {
            if (_customAppIcon != null) return;
            try
            {
                _customAppIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                Icon = _trayIcon.Icon = _customAppIcon ?? SystemIcons.Application;
            }
            catch (Exception ex) { DiagLogger.LogException("UI", "Icon", ex); }
        }

        private void SetTargetFps(int fps, bool save = true)
        {
            _inputError = false;
            int clamped = AppConfig.ClampFps(fps);
            _updatingFpsControls = true;
            try
            {
                _numFps.Text = clamped.ToString();
                _fpsError.Visible = false;
            }
            finally
            {
                _updatingFpsControls = false;
            }

            _grpFps.Text = string.Format(Localization.T("目标帧率设置（当前：{0} FPS，游戏运行中可实时调整）"), clamped);
            HighlightActivePresetButton(clamped);

            if (_config.TargetFps == clamped && _engine.TargetFps == clamped) return;
            bool changed = _commands.SetTarget(clamped);
            UiContract.Trace("target", _config.TargetFps, _numFps.Text);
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
                int currentTarget = clamped;
                UpdateStatusDynamic(() =>
                    string.Format(Localization.T("目标 {0} FPS"), currentTarget) +
                    (limit == 0 ? "" : string.Format(Localization.T("，不可见时上限 {0} FPS"), Math.Min(currentTarget, limit))) +
                    (confirmed > 0 ? string.Format(Localization.T("，上次核验 {0} FPS。"), confirmed) : Localization.T("，等待核验。")),
                    false, false);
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
            if (AppLifetime.Offline) return;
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
                int severity;
                infoText = SessionCommands.DescribeEngine(gamePath, out severity);
                infoColor = severity == 0 ? ColorSuccess : severity == 1 ? ColorWarning : ColorError;

                InvokeOnUiThread(delegate
                {
                    if (reqSeq != Thread.VolatileRead(ref _engineInfoRequestSeq))
                        return;

                    UpdateEngineInfoLabel(infoText, infoColor);
                });
            });
        }

        private bool PromptSelectGameExe()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = Localization.T("选择《星布谷地》主程序 PetitPlanet.exe");
                dlg.Filter = Localization.T("游戏主程序 (PetitPlanet.exe)|PetitPlanet.exe|可执行文件 (*.exe)|*.exe");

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

        internal void StepFps(int delta)
        {
            int target;
            if (!SessionCommands.TryStep(_numFps.Text, delta, out target))
            {
                _inputError = _fpsError.Visible = true;
                _numFps.Focus();
                return;
            }
            SetTargetFps(target, true);
            FlushPendingConfigSave();
        }

        internal void CommitPendingFpsInput()
        {
            int target;
            if (!UiContract.Integer(_numFps.Text, 1, 1000, out target))
            {
                _inputError = _fpsError.Visible = true;
                return;
            }
            if (_inputError || target != _config.TargetFps || _numFps.Text != target.ToString())
                SetTargetFps(target, true);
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
            if (AppLifetime.Offline)
            {
                _btnLaunch.Enabled = _trayLaunchItem.Enabled = _attachButton.Enabled = _scanButton.Enabled = false;
                return;
            }
            if (_commands.Busy)
            {
                _attachButton.Text = _commands.Pending ? "取消" : "正在清理";
                _attachButton.Enabled = _commands.Pending && !_closing;
                _scanButton.Enabled = false;
                SetLaunchControlsState(false, _commands.Stopping ? "正在停止…" : "操作处理中…");
                return;
            }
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
                        buttonText: Localization.T(_engine.IsAttached ? "已接管" : "已启动") + " · PID " + _engine.ActivePid + " · " + Localization.T(state == EngineState.Monitoring ? "监控中" : "核验中"));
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
            await _commands.Launch();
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
            _lblDisplay.Text = text == null ? Localization.T(UsageTip) : Localization.T("显示与优先级：") + Localization.T(DiagLogger.RedactSensitivePaths(text));
            _toolTip.SetToolTip(_lblDisplay, _lblDisplay.Text);
        }

        private string _activeRecoveryWarning;
        private long _activeRecoveryGeneration;
        private string _activePriorityWarning;
        private long _activePriorityGeneration;

        private void OnEngineStatusReported(string message, FpsUnlockerEngine.StatusSeverity severity)
        {
            long generation = _engine.SessionGeneration;
            InvokeOnUiThread(delegate
            {
                if (generation != _engine.SessionGeneration) return;
                if (severity == FpsUnlockerEngine.StatusSeverity.Warning)
                {
                    if (_engine.LastRecoveryFailure != null && _engine.LastRecoverySessionId == generation && message == _engine.LastRecoveryFailure)
                    {
                        _activeRecoveryWarning = message;
                        _activeRecoveryGeneration = generation;
                        RefreshDisplayStatus();
                        string combined = _engine.State == EngineState.UserStopped
                            ? "已停止管理，游戏将继续运行。\n" + message
                            : message;
                        UpdateStatus(combined, isError: false, isWarning: true);
                        return;
                    }
                    if (_engine.LastPriorityWarning != null && _engine.LastPrioritySessionId == generation && message == _engine.LastPriorityWarning)
                    {
                        _activePriorityWarning = message;
                        _activePriorityGeneration = generation;
                        RefreshDisplayStatus();
                        UpdateStatus(message, isError: false, isWarning: true);
                        return;
                    }
                    RefreshDisplayStatus();
                    UpdateStatus(message, isError: false, isWarning: true);
                }
            });
        }

        private void OnEngineStatusChanged(string message, bool isError)
        {
            long generation = _engine.SessionGeneration;
            InvokeOnUiThread(delegate
            {
                if (generation != _engine.SessionGeneration) return;
                bool isRecovery = isError && message != null && message.StartsWith("恢复未完成，已保留记录。", StringComparison.Ordinal);
                if (isRecovery) return; // Handled via StatusReported Warning
                if (!isError && _engine.LastPriorityWarning != null && _engine.LastPrioritySessionId == generation && message == _engine.LastPriorityWarning)
                    return; // Handled via StatusReported Warning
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
                if (_activeRecoveryGeneration != _engine.SessionGeneration)
                    _activeRecoveryWarning = null;
                if (_activePriorityGeneration != _engine.SessionGeneration)
                    _activePriorityWarning = null;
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
                    _restoreDiscoveryOnCancel = _discoveryTimer.Enabled;
                    _discoveryTimer.Stop();
                    _forceExit = true;
                    Close();
                }
            });
        }

        private void UpdateStatus(string message, bool isError, bool isWarning)
        {
            if (_activeRecoveryGeneration != _engine.SessionGeneration)
                _activeRecoveryWarning = null;
            if (_activePriorityGeneration != _engine.SessionGeneration)
                _activePriorityWarning = null;
            if (message != null && message.Contains("恢复未完成，已保留记录。"))
            {
                int idx = message.IndexOf("恢复未完成，已保留记录。", StringComparison.Ordinal);
                _activeRecoveryWarning = message.Substring(idx);
                _activeRecoveryGeneration = _engine.SessionGeneration;
            }
            bool hasRecovery = !string.IsNullOrEmpty(_activeRecoveryWarning) && _activeRecoveryGeneration == _engine.SessionGeneration;
            bool hasPriority = !string.IsNullOrEmpty(_activePriorityWarning) && _activePriorityGeneration == _engine.SessionGeneration;
            string effectiveMessage = message;
            if (hasRecovery && !isError && (effectiveMessage == null || !effectiveMessage.Contains("恢复未完成，已保留记录。")))
                effectiveMessage = (effectiveMessage ?? "") + "\n" + _activeRecoveryWarning;
            if (hasPriority && !isError && !isWarning && (effectiveMessage == null || !effectiveMessage.Contains(_activePriorityWarning)))
                effectiveMessage = (effectiveMessage ?? "") + "\n" + _activePriorityWarning;
            bool effectiveWarn = isWarning || hasRecovery || hasPriority;
            _lastStatusProvider = null;
            _lastStatusRaw = effectiveMessage;
            _lastStatusError = isError;
            _lastStatusWarn = effectiveWarn;
            effectiveMessage = DiagLogger.RedactSensitivePaths(effectiveMessage);
            ApplyStatus(Localization.T(effectiveMessage), isError, effectiveWarn);
        }

        private void UpdateStatusDynamic(Func<string> provider, bool isError, bool isWarning)
        {
            if (_activeRecoveryGeneration != _engine.SessionGeneration)
                _activeRecoveryWarning = null;
            if (_activePriorityGeneration != _engine.SessionGeneration)
                _activePriorityWarning = null;
            bool hasRecovery = !string.IsNullOrEmpty(_activeRecoveryWarning) && _activeRecoveryGeneration == _engine.SessionGeneration;
            bool hasPriority = !string.IsNullOrEmpty(_activePriorityWarning) && _activePriorityGeneration == _engine.SessionGeneration;
            bool effectiveWarn = isWarning || hasRecovery || hasPriority;
            string savedRecovery = hasRecovery ? _activeRecoveryWarning : null;
            string savedPriority = hasPriority ? _activePriorityWarning : null;
            _lastStatusProvider = (hasRecovery || hasPriority) && !isError
                ? (Func<string>)(() =>
                {
                    string text = provider();
                    if (savedRecovery != null && (text == null || !text.Contains("恢复未完成，已保留记录。")))
                        text = (text ?? "") + "\n" + Localization.T(DiagLogger.RedactSensitivePaths(savedRecovery));
                    if (savedPriority != null && !isWarning && (text == null || !text.Contains(Localization.T(savedPriority))))
                        text = (text ?? "") + "\n" + Localization.T(DiagLogger.RedactSensitivePaths(savedPriority));
                    return text;
                })
                : provider;
            _lastStatusRaw = null;
            _lastStatusError = isError;
            _lastStatusWarn = effectiveWarn;
            ApplyStatus(DiagLogger.RedactSensitivePaths(_lastStatusProvider()), isError, effectiveWarn);
        }

        private void ApplyStatus(string localized, bool isError, bool isWarning)
        {
            string statusText = Localization.T("状态：") + localized;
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
                string tip = ProductInfo.Name + " - " + localized;
                _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            }
        }

        private void HideToTray(bool showBalloon)
        {
            // Hidden windows leave the taskbar. Changing ShowInTaskbar here
            // recreates a minimized HWND that Windows can show again.
            Hide();
            if (showBalloon && _trayIcon != null)
            {
                _trayIcon.ShowBalloonTip(
                    2000,
                    ProductInfo.Name,
                    Localization.T("已最小化到系统托盘，双击恢复窗口或右键快捷切换帧率。"),
                    ToolTipIcon.Info);
            }
        }

        private void RestoreFromTray()
        {
            UiContract.Trace("restore", _config.TargetFps, _numFps.Text);
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState == FormWindowState.Minimized)
                HideToTray(showBalloon: false);
        }

        protected override void WndProc(ref Message m)
        {
            // WinForms routes QUERYENDSESSION through FormClosing. Do not let
            // the ordinary close path validate input or start tearing down yet.
            if (m.Msg == 0x11) { m.Result = (IntPtr)1; return; }
            if (m.Msg != 0x16) { base.WndProc(ref m); return; }
            m.Result = IntPtr.Zero;
            if (m.WParam == IntPtr.Zero || _finished) return;
            _finished = _closing = true;
            _commands.Cancel();
            _discoveryTimer.Stop();
            _pollExitTimer.Stop();
            _fpsSaveTimer.Stop();
            AppLifetime.Unlisten();
            _trayIcon.Visible = false;
            try
            {
                int requested;
                bool valid = UiContract.Integer(_numFps.Text, 1, 1000, out requested);
                if (_configDirty || _saveError || (valid && requested != _config.TargetFps) ||
                    _config.LaunchArgs != _txtLaunchArgs.Text.Trim())
                {
                    var draft = _config.Snapshot();
                    if (valid) draft.TargetFps = requested;
                    draft.LaunchArgs = _txtLaunchArgs.Text.Trim();
                    string feedback;
                    if (!draft.PreserveDraft(out feedback)) DiagLogger.LogWarning("SessionDraft", feedback);
                }
            }
            catch (Exception ex) { DiagLogger.LogException("UI", "SessionDraft", ex); }
            // WM_ENDSESSION can precede completion of an ordinary async close.
            // Dispose synchronously: the engine's stop wait is bounded.
            Dispose();
        }

        private void RestoreDiscoveryIfPending(bool resumeDiscovery)
        {
            if (resumeDiscovery && !AppLifetime.Offline && _config.AutoAttach && !_closing && !_finished)
                _discoveryTimer.Enabled = true;
        }

        protected override async void OnFormClosing(FormClosingEventArgs e)
        {
            if (_finished) { base.OnFormClosing(e); return; }
            e.Cancel = true;
            if (_closing) return;
            bool forced = _forceExit;
            _forceExit = false;
            bool resumeDiscovery = _restoreDiscoveryOnCancel;
            _restoreDiscoveryOnCancel = false;
            if (!forced && e.CloseReason == CloseReason.UserClosing && _config.MinimizeToTrayOnClose)
            {
                RestoreDiscoveryIfPending(resumeDiscovery);
                HideToTray(!AppLifetime.Offline);
                return;
            }
            int pendingNumber;
            if (!UiContract.Integer(_numFps.Text, 1, 1000, out pendingNumber))
            {
                RestoreDiscoveryIfPending(resumeDiscovery);
                RestoreFromTray();
                _numFps.Focus();
                UpdateStatus("请输入有效整数或按 Esc 取消输入，再退出。", true, false);
                return;
            }
            CommitPendingFpsInput();
            if (_config.LaunchArgs != _txtLaunchArgs.Text.Trim())
            {
                _config.LaunchArgs = _txtLaunchArgs.Text.Trim();
                _configDirty = true;
            }
            if (!FlushPendingConfigSave())
            {
                RestoreFromTray();
                if (MessageBox.Show(this, _lblStatus.Text + "\n" + Localization.T("另存本次设置并退出？选择“否”返回编辑。"),
                    Localization.T("配置未保存"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                {
                    RestoreDiscoveryIfPending(resumeDiscovery);
                    return;
                }
                string message;
                bool preserved = _config.PreserveDraft(out message);
                MessageBox.Show(this, Localization.T(message), Localization.T("另存副本"));
                if (!preserved)
                {
                    RestoreDiscoveryIfPending(resumeDiscovery);
                    return;
                }
            }
            _closing = true;
            Enabled = false;
            _trayMenu.Enabled = false;
            bool discovering = _discoveryTimer.Enabled || resumeDiscovery;
            _discoveryTimer.Stop();
            _pollExitTimer.Stop();
            await System.Threading.Tasks.Task.Yield();
            if (_finished || IsDisposed) return;
            bool stopped = await _commands.ShutdownAsync(false);
            if (_finished || IsDisposed) return;
            if (!stopped)
            {
                _closing = false;
                Enabled = _trayMenu.Enabled = true;
                _discoveryTimer.Enabled = discovering && !AppLifetime.Offline && _config.AutoAttach;
                _pollExitTimer.Enabled = _engine.State == EngineState.MonitoringError;
                RestoreFromTray();
                return;
            }
            AppLifetime.Unlisten();
            _finished = true;
            _trayIcon.Visible = false;
            Close();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                _commands.Cancel();
                if (_discoveryTimer != null) _discoveryTimer.Dispose();
                if (_engine != null)
                {
                    _engine.StatusChanged -= OnEngineStatusChanged;
                    _engine.StatusReported -= OnEngineStatusReported;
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
