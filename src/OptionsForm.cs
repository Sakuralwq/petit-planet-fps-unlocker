using System;
using System.Drawing;
using System.Windows.Forms;

namespace PetitPlanetFpsUnlocker
{
    internal sealed class OptionsForm : Form
    {
        private readonly AppConfig config;
        private readonly ComboBox monitors = Selector();
        private readonly ComboBox modes = Selector();
        private readonly ComboBox priority = Selector();
        private readonly CheckBox custom = new CheckBox { Text = "指定尺寸和刷新率", AutoSize = true };
        private readonly CheckBox desktop = new CheckBox { Text = "临时切换系统显示模式，结束管理时恢复", AutoSize = true };
        private readonly CheckBox lower = new CheckBox { Text = "游戏不可见时降至", AutoSize = true };
        private readonly CheckBox close = new CheckBox { Text = "游戏退出并完成恢复后关闭解锁器", AutoSize = true };
        private readonly NumericUpDown width = Number(640, 32768), height = Number(480, 32768);
        private readonly NumericUpDown hz = Number(2, 2000), background = Number(1, 1000);
        private readonly Label feedback = new Label { AutoSize = false, Size = new Size(460, 56), ForeColor = Color.DarkSlateBlue };

        private static ComboBox Selector() { return new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 350 }; }
        private static NumericUpDown Number(int min, int max) { return new NumericUpDown { Minimum = min, Maximum = max, Width = 80 }; }

        private void Place(Control control, int x, int y)
        {
            control.Location = new Point(x, y);
            Controls.Add(control);
        }

        private void Row(string text, ComboBox input, int y)
        {
            Place(new Label { Text = text, AutoSize = true }, 18, y + 4);
            Place(input, 120, y);
        }

        internal OptionsForm(AppConfig settings, Font font)
        {
            config = settings;
            Font = font;
            Text = "显示与自动化 · 下次启动或接管时应用";
            ClientSize = new Size(496, 450);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = MinimizeBox = false;
            foreach (var item in DisplayManager.Monitors())
            {
                monitors.Items.Add(item);
                if (item.Id == config.MonitorId || (config.MonitorId == "" && item.Screen.Primary)) monitors.SelectedItem = item;
            }
            Row("目标显示器", monitors, 18);
            modes.Items.AddRange(new object[] { "保持原样", "窗口 · 自动居中", "无边框窗口 · 自动居中", "无边框全屏", "独占全屏请求 · 仅启动时" });
            modes.SelectedIndex = (int)config.WindowMode;
            Row("窗口模式", modes, 58);
            Place(custom, 18, 102);
            Place(width, 18, 132);
            Place(new Label { Text = "×", AutoSize = true }, 105, 136);
            Place(height, 130, 132);
            Place(hz, 235, 132);
            Place(new Label { Text = "Hz", AutoSize = true }, 320, 136);
            var native = new Button { Text = "当前模式", Size = new Size(92, 29) };
            native.Click += delegate
            {
                var selected = monitors.SelectedItem as MonitorTarget;
                if (selected == null) return;
                width.Value = selected.Current.Width;
                height.Value = selected.Current.Height;
                hz.Value = Math.Max(2, selected.Current.Hz);
            };
            Place(native, 378, 131);
            Place(desktop, 18, 170);
            priority.Items.AddRange(new object[] { "低于正常", "保持原优先级", "高于正常" });
            priority.SelectedIndex = config.Priority + 1;
            Row("进程优先级", priority, 208);
            Place(lower, 18, 255);
            var tip = new ToolTip();
            tip.SetToolTip(lower, "最小化、隐藏或完全遮挡时才降帧，部分可见不降帧。");
            Disposed += delegate { tip.Dispose(); };
            Place(background, 165, 252);
            Place(new Label { Text = "FPS，重新可见时恢复目标值", AutoSize = true }, 250, 255);
            Place(close, 18, 290);
            Place(feedback, 18, 332);
            custom.Checked = config.CustomMode;
            desktop.Checked = config.ChangeDesktop;
            lower.Checked = config.ReduceBackground;
            close.Checked = config.AutoClose;
            width.Value = config.Width;
            height.Value = config.Height;
            hz.Value = config.Refresh;
            background.Value = config.BackgroundFps;
            custom.CheckedChanged += delegate { RefreshOptions(); };
            modes.SelectedIndexChanged += delegate { RefreshOptions(); };
            lower.CheckedChanged += delegate { RefreshOptions(); };
            desktop.CheckedChanged += delegate { RefreshOptions(); };
            RefreshOptions();
            var save = new Button { Text = "保存", Size = new Size(90, 32) };
            save.Click += SaveOptions;
            Place(save, 280, 397);
            var cancel = new Button { Text = "取消", Size = save.Size, DialogResult = DialogResult.Cancel };
            Place(cancel, 380, 397);
            AcceptButton = save;
            CancelButton = cancel;
        }

        private void RefreshOptions()
        {
            width.Enabled = height.Enabled = hz.Enabled = desktop.Enabled = custom.Checked;
            background.Enabled = lower.Checked;
            feedback.Text = modes.SelectedIndex == (int)WindowMode.Exclusive ?
                "仅向 Unity 请求独占模式，实际结果需在游戏中核实。接管时无法切换独占模式。" :
                "窗口会限制在目标工作区内。仅勾选系统显示模式时切换桌面分辨率和刷新率。";
        }

        private void SaveOptions(object sender, EventArgs e)
        {
            var selected = monitors.SelectedItem as MonitorTarget;
            MonitorTarget monitor = selected == null ? null : DisplayManager.Find(selected.Id);
            if (monitor == null) { feedback.Text = "显示器已断开，请重新打开设置并选择。"; return; }
            if (custom.Checked && !DisplayManager.Modes(monitor).Exists(m =>
                m.Width == width.Value && m.Height == height.Value && m.Hz == hz.Value))
            { feedback.Text = "不支持此显示模式，请检查尺寸和刷新率。"; return; }
            if (custom.Checked && !desktop.Checked && (modes.SelectedIndex == 0 || modes.SelectedIndex == 3))
            { feedback.Text = "请选择窗口或独占模式，或允许临时切换系统显示模式。"; return; }
            config.WindowMode = (WindowMode)modes.SelectedIndex;
            config.MonitorId = monitor.Id;
            config.CustomMode = custom.Checked;
            config.ChangeDesktop = custom.Checked && desktop.Checked;
            config.Width = (int)width.Value;
            config.Height = (int)height.Value;
            config.Refresh = (int)hz.Value;
            config.Priority = priority.SelectedIndex - 1;
            config.AutoClose = close.Checked;
            config.ReduceBackground = lower.Checked;
            config.BackgroundFps = (int)background.Value;
            DialogResult = DialogResult.OK;
        }
    }
}
