using System;
using System.Drawing;
using System.Windows.Forms;

namespace PetitPlanetFpsUnlocker
{
    // Framework UIA falls back to the dialog control ID for native HWND-backed controls.
    internal static class LiteAutomation
    {
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint="SetWindowLongPtrW")]
        private static extern IntPtr SetControlId(IntPtr hwnd, int index, IntPtr value);

        internal static void Identify(Control control, int id, string label)
        {
            control.AccessibleName = label;
            control.HandleCreated += delegate { SetControlId(control.Handle, -12, new IntPtr(id)); };
        }
    }

    // NumericUpDown normally clamps on focus loss before the form can inspect the text.
    internal sealed class ExactNumber : NumericUpDown
    {
        internal bool Read(out int number)
        {
            return UiContract.Integer(Text, (int)Minimum, (int)Maximum, out number);
        }
        internal bool KeepInvalidUntilLeave { get; set; }

        protected override void UpdateEditText()
        {
            // NumericUpDown.OnLostFocus otherwise parses and clamps before Leave.
            int value;
            if (KeepInvalidUntilLeave && UserEdit && !Read(out value)) return;
            base.UpdateEditText();
        }

        protected override void ValidateEditText()
        {
            int number;
            if (!Read(out number)) return;
            UserEdit = false;
            Value = number;
            UpdateEditText();
        }
        public override void UpButton() { int n; if (Read(out n)) base.UpButton(); }
        public override void DownButton() { int n; if (Read(out n)) base.DownButton(); }
    }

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
        private readonly ExactNumber width = Number(640, 32768), height = Number(480, 32768);
        private readonly ExactNumber hz = Number(2, 2000), background = Number(1, 1000);
        private readonly Label feedback = new Label { AutoSize = false, Size = new Size(460, 56), ForeColor = Color.DarkSlateBlue };

        private static ComboBox Selector() { return new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 350 }; }
        private static ExactNumber Number(int min, int max) { return new ExactNumber { Minimum = min, Maximum = max, Width = 80 }; }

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

        private readonly AppConfig ownerConfig;
        private readonly Button backup = new Button { Text = "另存草稿", Visible = false };

        internal OptionsForm(AppConfig settings, Font font, AppConfig owner = null)
        {
            ownerConfig = owner;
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
            monitors.Format += delegate(object sender, ListControlConvertEventArgs e)
            {
                var item = (MonitorTarget)e.ListItem;
                e.Value = item.Screen.DeviceName + (item.Screen.Primary ? "（主）" : " ") + item.Current;
            };
            monitors.FormattingEnabled = true;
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
            Place(new TextBox { Name = "Requirements", ReadOnly = true, BorderStyle = BorderStyle.None,
                BackColor = BackColor, Width = 460, Text = "Lite · Windows x64 · .NET Framework 4.8" }, 18, 314);
            Place(feedback, 18, 337);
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
            save.Name = "ApplyOptions";
            width.Name = "WidthInput"; height.Name = "HeightInput"; hz.Name = "RefreshInput";
            background.Name = "BackgroundFps"; lower.Name = "Lower"; custom.Name = "Custom";
            modes.Name = "WindowMode"; monitors.Name = "Monitor"; priority.Name = "Priority";
            foreach (var control in new[] { width, height, hz, background })
                control.Leave += delegate { int n; if (!control.Read(out n)) feedback.Text = "请输入范围内的整数，或取消更改。"; };
            backup.Size = save.Size;
            Place(backup, 174, 397);
            backup.Click += SaveOptions;
            save.Click += SaveOptions;
            Place(save, 280, 397);
            var cancel = new Button { Name = "CancelOptions", CausesValidation = false, Text = "取消", Size = save.Size, DialogResult = DialogResult.Cancel };
            Place(cancel, 380, 397);
            LiteAutomation.Identify(save, 3101, "保存");
            LiteAutomation.Identify(cancel, 3102, "取消");
            LiteAutomation.Identify(lower, 3103, "不可见时降低帧率");
            LiteAutomation.Identify(background, 3104, "后台帧率");
            LiteAutomation.Identify(modes, 3105, "窗口模式");
            LiteAutomation.Identify(custom, 3106, "指定尺寸和刷新率");
            LiteAutomation.Identify(width, 3107, "宽度");
            LiteAutomation.Identify(height, 3108, "高度");
            LiteAutomation.Identify(hz, 3109, "刷新率");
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
            int w, h, rate, limit;
            if (!width.Read(out w) || !height.Read(out h) || !hz.Read(out rate) || !background.Read(out limit))
            {
                feedback.Text = "请填写整数。宽 640–32768，高 480–32768，Hz 2–2000，后台帧率 1–1000。";
                return;
            }
            var error = SessionCommands.ApplyOptions(config, selected == null ? null : selected.Id,
                modes.SelectedIndex, custom.Checked, w, h, rate,
                desktop.Checked, priority.SelectedIndex-1, close.Checked, lower.Checked, limit);
            if (error != null) { feedback.Text = error; return; }
            if (sender == backup)
            {
                config.PreserveDraft(out error);
                feedback.Text = error;
                return;
            }
            if (ownerConfig != null && !ownerConfig.SaveOptions(config, out error))
            {
                feedback.Text = error + " 可继续编辑、重试或另存草稿。";
                backup.Visible = true;
                return;
            }
            DialogResult = DialogResult.OK;
        }
    }
}
