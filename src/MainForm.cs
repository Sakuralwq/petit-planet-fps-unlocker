using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace PetitPlanetFpsUnlocker
{
    /// <summary>
    /// Main desktop window and system tray host for configuring and launching Petit Planet.
    /// </summary>
    public sealed class MainForm : Form
    {
        private static readonly int[] PresetFpsValues = new int[] { 60, 90, 120, 144, 165, 240 };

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

        private TextBox _txtGamePath;
        private Button _btnBrowse;
        private GroupBox _grpFps;
        private TrackBar _trackFps;
        private NumericUpDown _numFps;
        private TextBox _txtLaunchArgs;
        private CheckBox _chkMinimizeOnLaunch;
        private CheckBox _chkMinimizeOnClose;
        private Button _btnLaunch;
        private Label _lblStatus;
        private Label _lblEngineInfo;

        private NotifyIcon _trayIcon;
        private ContextMenuStrip _trayMenu;
        private ToolStripMenuItem _trayStatusItem;
        private Icon _customAppIcon;
        private bool _forceExit;
        private bool _updatingFpsControls;

        public MainForm()
        {
            _config = AppConfig.Load();
            _engine = new FpsUnlockerEngine();
            _engine.TargetFps = _config.TargetFps;
            _engine.StatusChanged += OnEngineStatusChanged;
            _engine.GameExited += OnEngineGameExited;

            InitializeComponent();
            InitializeTray();
            LoadConfigToUi();
            RefreshEngineInfo();
        }

        private void InitializeComponent()
        {
            Text = "星布谷地 帧率解锁工具";
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular);
            AutoScaleMode = AutoScaleMode.Font;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(520, 412);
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
            _txtGamePath.Leave += (s, e) => ApplyGamePath(_txtGamePath.Text.Trim());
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
                Size = new Size(contentW, 118),
                ForeColor = Color.FromArgb(45, 50, 60)
            };
            Controls.Add(_grpFps);

            _trackFps = new TrackBar
            {
                Minimum = AppConfig.MinFps,
                Maximum = AppConfig.MaxFps,
                TickFrequency = 30,
                SmallChange = 5,
                LargeChange = 30,
                Location = new Point(12, 26),
                Size = new Size(contentW - 110, 40)
            };
            _trackFps.ValueChanged += (s, e) =>
            {
                if (!_updatingFpsControls)
                    SetTargetFps(_trackFps.Value);
            };
            _grpFps.Controls.Add(_trackFps);

            _numFps = new NumericUpDown
            {
                Minimum = AppConfig.MinFps,
                Maximum = AppConfig.MaxFps,
                Increment = 5,
                Location = new Point(contentW - 92, 28),
                Size = new Size(76, 26),
                TextAlign = HorizontalAlignment.Center
            };
            _numFps.ValueChanged += (s, e) =>
            {
                if (!_updatingFpsControls)
                    SetTargetFps((int)_numFps.Value);
            };
            _grpFps.Controls.Add(_numFps);

            int btnW = 68;
            int btnGap = 10;
            int px = 14;
            foreach (int preset in PresetFpsValues)
            {
                int presetVal = preset;
                var btn = new Button
                {
                    Text = presetVal + " FPS",
                    Location = new Point(px, 74),
                    Size = new Size(btnW, 28),
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.White,
                    ForeColor = Color.FromArgb(45, 50, 60),
                    Cursor = Cursors.Hand
                };
                btn.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
                btn.Click += (s, e) => SetTargetFps(presetVal);
                _grpFps.Controls.Add(btn);
                _presetButtons[presetVal] = btn;
                px += btnW + btnGap;
            }
            y += 128;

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
                _config.LaunchArgs = _txtLaunchArgs.Text.Trim();
                _config.Save();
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
                _config.MinimizeOnLaunch = _chkMinimizeOnLaunch.Checked;
                _config.Save();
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
                _config.MinimizeToTrayOnClose = _chkMinimizeOnClose.Checked;
                _config.Save();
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
                Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _btnLaunch.FlatAppearance.BorderSize = 0;
            _btnLaunch.Click += OnLaunchClick;
            Controls.Add(_btnLaunch);
            y += 50;

            // 5. Inline usage tip, live status, and engine info
            var lblTip = new Label
            {
                Text = "使用提示：请在游戏「设置 → 图像」中关闭垂直同步，并由本工具直接启动游戏。",
                Location = new Point(pad, y),
                Size = new Size(contentW, 20),
                ForeColor = ColorTextMuted,
                Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular)
            };
            Controls.Add(lblTip);
            y += 22;

            _lblStatus = new Label
            {
                Text = "状态：就绪",
                Location = new Point(pad, y),
                Size = new Size(contentW, 22),
                ForeColor = ColorPrimary
            };
            Controls.Add(_lblStatus);
            y += 24;

            _lblEngineInfo = new Label
            {
                Text = "引擎信息：等待选择游戏路径...",
                Location = new Point(pad, y),
                Size = new Size(contentW, 22),
                ForeColor = ColorTextMuted,
                Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular)
            };
            Controls.Add(_lblEngineInfo);
        }

        private void InitializeTray()
        {
            _trayMenu = new ContextMenuStrip();

            _trayStatusItem = new ToolStripMenuItem("状态：未启动") { Enabled = false };
            _trayMenu.Items.Add(_trayStatusItem);
            _trayMenu.Items.Add(new ToolStripSeparator());

            var showItem = new ToolStripMenuItem("显示主窗口", null, (s, e) => RestoreFromTray());
            showItem.Font = new Font(showItem.Font, FontStyle.Bold);
            _trayMenu.Items.Add(showItem);

            var launchItem = new ToolStripMenuItem("启动游戏并解锁", null, OnLaunchClick);
            _trayMenu.Items.Add(launchItem);

            var fpsSubMenu = new ToolStripMenuItem("快捷切换帧率");
            foreach (int preset in PresetFpsValues)
            {
                int val = preset;
                fpsSubMenu.DropDownItems.Add(val + " FPS", null, (s, e) => SetTargetFps(val));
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
            _txtGamePath.Text = _config.GamePath;
            _txtLaunchArgs.Text = _config.LaunchArgs;
            _chkMinimizeOnLaunch.Checked = _config.MinimizeOnLaunch;
            _chkMinimizeOnClose.Checked = _config.MinimizeToTrayOnClose;
            SetTargetFps(_config.TargetFps, save: false);
            UpdateAppIconFromGame();
        }

        private void ApplyGamePath(string path)
        {
            _txtGamePath.Text = path;
            _config.GamePath = path;
            _config.Save();
            RefreshEngineInfo();
            UpdateAppIconFromGame();
        }

        private void UpdateAppIconFromGame()
        {
            try
            {
                if (!string.IsNullOrEmpty(_config.GamePath) && File.Exists(_config.GamePath))
                {
                    Icon extracted = Icon.ExtractAssociatedIcon(_config.GamePath);
                    if (extracted != null)
                    {
                        Icon oldIcon = _customAppIcon;
                        _customAppIcon = extracted;
                        Icon = extracted;
                        if (_trayIcon != null)
                            _trayIcon.Icon = extracted;
                        if (oldIcon != null)
                            oldIcon.Dispose();
                    }
                }
            }
            catch
            {
                // Keep default application icon if extraction fails
            }
        }

        private void SetTargetFps(int fps, bool save = true)
        {
            fps = Math.Max(AppConfig.MinFps, Math.Min(AppConfig.MaxFps, fps));
            _updatingFpsControls = true;
            try
            {
                _trackFps.Value = fps;
                _numFps.Value = fps;
            }
            finally
            {
                _updatingFpsControls = false;
            }

            _grpFps.Text = string.Format("目标帧率设置（当前：{0} FPS，游戏运行中可实时调整）", fps);
            HighlightActivePresetButton(fps);

            _engine.TargetFps = fps;
            _config.TargetFps = fps;
            if (save)
                _config.Save();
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

        private void RefreshEngineInfo()
        {
            string gamePath = _txtGamePath.Text.Trim();
            if (string.IsNullOrEmpty(gamePath))
            {
                _lblEngineInfo.Text = "引擎信息：首次使用请点击右上角「浏览...」选择 PetitPlanet.exe";
                _lblEngineInfo.ForeColor = ColorWarning;
                return;
            }

            if (!File.Exists(gamePath))
            {
                _lblEngineInfo.Text = "引擎信息：指定路径不存在，请重新选择 PetitPlanet.exe";
                _lblEngineInfo.ForeColor = ColorWarning;
                return;
            }

            string unityDll = Path.Combine(Path.GetDirectoryName(gamePath), "UnityPlayer.dll");
            uint rva;
            string ver;
            string err;
            if (FpsUnlockerEngine.ResolveFpsRva(unityDll, out rva, out ver, out err))
            {
                _lblEngineInfo.Text = string.Format("引擎信息：Unity {0} | 特征码已就绪 (RVA: 0x{1:X})", ver, rva);
                _lblEngineInfo.ForeColor = ColorSuccess;
            }
            else
            {
                _lblEngineInfo.Text = "引擎信息：" + err;
                _lblEngineInfo.ForeColor = ColorError;
            }
        }

        private bool PromptSelectGameExe()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "选择《星布谷地》主程序 PetitPlanet.exe";
                dlg.Filter = "游戏主程序 (PetitPlanet.exe)|PetitPlanet.exe|可执行文件 (*.exe)|*.exe";

                if (!string.IsNullOrEmpty(_txtGamePath.Text))
                {
                    string dir = Path.GetDirectoryName(_txtGamePath.Text);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                        dlg.InitialDirectory = dir;
                }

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

        private void OnLaunchClick(object sender, EventArgs e)
        {
            if (_engine.IsRunning)
            {
                RestoreFromTray();
                MessageBox.Show(this, "游戏已经在运行中，直接拖动滑块或点击预设按钮即可实时修改目标帧率。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string path = _txtGamePath.Text.Trim();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                RestoreFromTray();
                if (!PromptSelectGameExe())
                    return;
            }

            _config.GamePath = _txtGamePath.Text.Trim();
            _config.LaunchArgs = _txtLaunchArgs.Text.Trim();
            _config.Save();

            string err;
            if (!_engine.StartGameAndUnlock(_config.GamePath, _config.LaunchArgs, out err))
            {
                UpdateStatus("错误：" + err, true);
                MessageBox.Show(this, err, "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            _btnLaunch.Enabled = false;
            _btnLaunch.Text = "游戏运行中（可随时调整上方帧率）";
            _btnLaunch.BackColor = ColorRunning;

            if (_config.MinimizeOnLaunch)
                HideToTray(showBalloon: true);
        }

        private void OnEngineStatusChanged(string message, bool isError)
        {
            if (IsDisposed)
                return;

            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(() => UpdateStatus(message, isError))); }
                catch { }
            }
            else
            {
                UpdateStatus(message, isError);
            }
        }

        private void OnEngineGameExited()
        {
            if (IsDisposed)
                return;

            Action resetUi = () =>
            {
                _btnLaunch.Enabled = true;
                _btnLaunch.Text = "启动《星布谷地》并解锁帧率";
                _btnLaunch.BackColor = ColorPrimary;
            };

            if (InvokeRequired)
            {
                try { BeginInvoke(resetUi); }
                catch { }
            }
            else
            {
                resetUi();
            }
        }

        private void UpdateStatus(string message, bool isError)
        {
            _lblStatus.Text = "状态：" + message;
            _lblStatus.ForeColor = isError ? ColorError : ColorSuccess;

            if (_trayStatusItem != null)
                _trayStatusItem.Text = "状态：" + message;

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

            _config.Save();
            _engine.Dispose();

            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }

            if (_customAppIcon != null)
            {
                _customAppIcon.Dispose();
                _customAppIcon = null;
            }

            base.OnFormClosing(e);
        }
    }
}
