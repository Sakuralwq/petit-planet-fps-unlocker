using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace PetitPlanetFpsUnlocker;

public sealed partial class StandardWindow
{
    private Action translateWindow = delegate { };
    private Action releaseLanguage = delegate { };
    private bool settingLanguage;

    private bool labelsBound;

    private void ApplyLanguage()
    {
        // The initial Chinese labels already match XAML. On first translation,
        // capture them once, then reuse the bindings even when returning to Chinese.
        if (!labelsBound && !Localization.UsesSourceLanguage)
        {
            BindWindowLabels();
            labelsBound = true;
        }
        translateWindow();
    }

    private void BindLazyElementLanguage(FrameworkElement element)
    {
        if (element == null || !labelsBound) return;
        var visited = new HashSet<DependencyObject>();
        var before = translateWindow;
        translateWindow = delegate { };
        BindLanguage(element, visited);
        var added = translateWindow;
        translateWindow = before + added;
        added();
    }

    private void BindWindowLabels()
    {
        // Several pages are detached until the user navigates to them.
        var visited = new HashSet<DependencyObject>();
        foreach (var root in new FrameworkElement[] { Shell, PageHome, PageRate, PageGame, PageDisplay,
            PagePerf, PageLogs, PagePrefs })
            BindLanguage(root, visited);
        translateWindow += tray.BindLabels();
    }

    private void InitLanguage()
    {
        var languages = new ComboBox { Header = "语言", MinWidth = 220 };
        AutomationProperties.SetAutomationId(languages, "Language");
        foreach (string name in Localization.Names)
            languages.Items.Add(new ComboBoxItem { Content = name });
        languages.SelectedIndex = Array.IndexOf(Localization.Tags, config.MainLanguage);
        PagePrefs.Children.Insert(0, languages);
        ApplyLanguage();
        languages.SelectionChanged += (_, _) =>
        {
            if (settingLanguage || languages.SelectedIndex < 0) return;
            string tag = Localization.Tags[languages.SelectedIndex];
            if (tag == config.MainLanguage) return;
            if (!config.SaveLanguage(false, tag, null, out string error))
            {
                settingLanguage = true;
                try { languages.SelectedIndex = Array.IndexOf(Localization.Tags, config.MainLanguage); }
                finally { settingLanguage = false; }
                if (IsExternalConflict(config, error))
                {
                    failedExternalConflict = true;
                    conflict = true;
                    failure = error;
                    Draft.Visibility = (dirty || pendingRetry.HasAny) ? Visibility.Visible : Visibility.Collapsed;
                }
                Status(error, false, true);
                return;
            }
            Localization.Use(config);
            ApplyLanguage();
            RefreshMonitorLabels();
            RefreshOptionErrors();
            RefreshMultiLanguage();
            logs?.RefreshLanguage();
            UpdateSidebarLabel();
            MarkAllPagesDirty();
            if (Nav.SelectedItem is NavigationViewItem item) PageTitle.Text = item.Content.ToString();
            if (!RefreshStatusLanguage()) Render();
            if (config.LastSaveOutcome == AppConfig.SaveOutcome.CommittedCleanupFailed &&
                !string.IsNullOrEmpty(config.LastCleanupWarning))
                Status(config.LastCleanupWarning, false, true);
        };
        Closed += (_, _) =>
        {
            releaseLanguage();
            translateWindow = releaseLanguage = delegate { };
        };
    }

    private void BindText(DependencyObject node, DependencyProperty property, bool watch = false)
    {
        if (!watch && node.GetValue(property) is not string { Length: > 0 }) return;
        var update = Localization.Label(() => node.GetValue(property) as string, value => node.SetValue(property, value));
        translateWindow += update;
        if (!watch) return;
        var token = node.RegisterPropertyChangedCallback(property, (_, _) => update());
        releaseLanguage += () => node.UnregisterPropertyChangedCallback(property, token);
    }

    private bool IsDynamicRenderText(TextBlock block) =>
        block == HudStatusText || block == HudHotkeyStatus || block == MultiStatusText ||
        block == PageTitle || block == StateLine || block == Hint || block == Footnote ||
        block == SessionState || block == Limit || block == Seen || block == BackgroundLimit ||
        block == RateVisibility || block == PathState || block == DisplayInfo ||
        block == DetailText || block == HomeTargetLabel || block == HomeValue || block == TargetValue || block == Pid ||
        block == Version || block == DisplayError || block == BackgroundError ||
        block == AutomationError || block.Name == "Feedback";

    // Use logical children, never template parts, log rows or editable text.
    private void BindLanguage(DependencyObject node, HashSet<DependencyObject> visited)
    {
        if (node == null || !visited.Add(node)) return;
        if (node == MultiRowsPanel)
            return;
        BindText(node, AutomationProperties.NameProperty);
        BindText(node, AutomationProperties.HelpTextProperty);
        BindText(node, ToolTipService.ToolTipProperty);
        if (node is Panel panel)
            foreach (var child in panel.Children) BindLanguage(child, visited);
        if (node is Border border) BindLanguage(border.Child, visited);
        if (node is UserControl user) BindLanguage(user.Content, visited);
        if (node is NavigationView nav)
        {
            foreach (var item in nav.MenuItems) BindLanguage(item as DependencyObject, visited);
            foreach (var item in nav.FooterMenuItems) BindLanguage(item as DependencyObject, visited);
        }
        if (node is ContentControl control)
        {
            if (control == HudConnect || control == HudToggle || control == Launch || control == Stop) return;
            if (control.Content is string) BindText(control, ContentControl.ContentProperty, control is Button);
            else BindLanguage(control.Content as DependencyObject, visited);
        }
        if (node is InfoBar bar)
            BindLanguage(bar.ActionButton, visited);
        if (node is TextBlock block && !IsDynamicRenderText(block))
            BindText(block, TextBlock.TextProperty, !string.IsNullOrEmpty(block.Name));
        if (node is TextBox input)
        {
            BindText(input, TextBox.HeaderProperty);
            BindText(input, TextBox.PlaceholderTextProperty);
        }
        if (node is ComboBox combo)
        {
            BindText(combo, ComboBox.HeaderProperty);
            foreach (var item in combo.Items) BindLanguage(item as DependencyObject, visited);
        }
        if (node is ToggleSwitch toggle)
        {
            BindText(toggle, ToggleSwitch.OnContentProperty);
            BindText(toggle, ToggleSwitch.OffContentProperty);
            BindText(toggle, ToggleSwitch.HeaderProperty);
        }
        if (node is Expander details)
        {
            BindText(details, Expander.HeaderProperty);
            BindLanguage(details.Content as DependencyObject, visited);
        }
    }
}
