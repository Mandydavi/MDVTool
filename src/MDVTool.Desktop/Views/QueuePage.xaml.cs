using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MDVTool;

public partial class QueuePage : UserControl
{
    private static readonly int[] MaxOptions = { 1, 2, 3, 4, 5, 6, 8, 10 };
    private bool _loading;

    public QueuePage()
    {
        InitializeComponent();
        AppHost.I.Tick += UpdateStatus;
        Loaded += (_, _) => { LoadFromSettings(); UpdateStatus(); };
        Unloaded += (_, _) => AppHost.I.Tick -= UpdateStatus;
    }

    private void UpdateStatus()
    {
        var host = AppHost.I;
        StatActive.Text = host.ActiveCount.ToString();
        StatQueued.Text = host.QueuedCount.ToString();
        StatSpeed.Text = (host.TotalSpeedBps / 1048576.0).ToString("0.0") + " MB/s";
        QueueNow.Text = $"正在下载 {host.ActiveCount} 个 · 等待 {host.QueuedCount} 个";
        QueueCap.Text = $"并发上限 {Math.Max(1, App.Settings.MaxConcurrent)} 个";
        LimitTip.Text = App.Settings.SpeedLimitMBps > 0
            ? $"当前：限速 {App.Settings.SpeedLimitMBps:0.#} MB/s"
            : "当前：不限速";
    }

    private void LoadFromSettings()
    {
        _loading = true;
        var s = App.Settings;

        int idx = Array.IndexOf(MaxOptions, Math.Clamp(s.MaxConcurrent, 1, 10));
        MaxCombo.SelectedIndex = idx >= 0 ? idx : 1;

        UnlimitedSwitch.IsChecked = s.SpeedLimitMBps <= 0;
        LimitBox.Text = s.SpeedLimitMBps > 0 ? s.SpeedLimitMBps.ToString("0.#") : "";
        LimitBox.IsEnabled = s.SpeedLimitMBps > 0;
        LimitModeText.Text = s.SpeedLimitMBps > 0 ? "自定义" : "无限制";

        MultiSourceSwitch.IsChecked = s.TurboMultiSource;
        BoostSwitch.IsChecked = s.AdaptiveBoost;

        ConnCombo.SelectedIndex = s.AutoConnections ? 0 : s.Connections switch
        {
            4 => 1, 8 => 2, 16 => 3, 32 => 4, 64 => 5, _ => 0
        };

        _loading = false;
    }

    private void MaxCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (MaxCombo.SelectedIndex < 0) return;
        int v = MaxOptions[Math.Min(MaxCombo.SelectedIndex, MaxOptions.Length - 1)];
        App.Settings.MaxConcurrent = v;
        App.Settings.Save();
        AppHost.I.PumpQueue();
        UpdateStatus();
        AppHost.I.Toast($"同时下载任务数：{v}");
    }

    private void UnlimitedSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool unlimited = UnlimitedSwitch.IsChecked == true;
        if (unlimited)
        {
            App.Settings.SpeedLimitMBps = 0;
            LimitBox.Text = "";
            LimitBox.IsEnabled = false;
            LimitModeText.Text = "无限制";
        }
        else
        {
            double v = 10;
            if (double.TryParse(LimitBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && parsed > 0) v = parsed;
            App.Settings.SpeedLimitMBps = v;
            LimitBox.Text = v.ToString("0.#");
            LimitBox.IsEnabled = true;
            LimitModeText.Text = "自定义";
        }
        App.Settings.Save();
        UpdateStatus();
        AppHost.I.Toast(unlimited ? "已取消全局限速" : $"已启用全局限速：{App.Settings.SpeedLimitMBps:0.#} MB/s");
    }

    private void LimitBox_LostFocus(object sender, RoutedEventArgs e) => CommitLimit();

    private void LimitBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { CommitLimit(); e.Handled = true; }
    }

    private void CommitLimit()
    {
        if (UnlimitedSwitch.IsChecked == true) return;
        if (double.TryParse(LimitBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0)
        {
            App.Settings.SpeedLimitMBps = v;
            App.Settings.Save();
            UpdateStatus();
            AppHost.I.Toast($"全局限速：{v:0.#} MB/s");
        }
    }

    private void MultiSourceSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Settings.TurboMultiSource = MultiSourceSwitch.IsChecked == true;
        App.Settings.Save();
        AppHost.I.Toast(App.Settings.TurboMultiSource ? "已开启多源并发" : "已关闭多源并发");
    }

    private void BoostSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Settings.AdaptiveBoost = BoostSwitch.IsChecked == true;
        App.Settings.Save();
        AppHost.I.Toast(App.Settings.AdaptiveBoost ? "已开启慢速自动补线程" : "已关闭慢速自动补线程");
    }

    private void ConnCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var s = App.Settings;
        switch (ConnCombo.SelectedIndex)
        {
            case 0: s.AutoConnections = true; break;
            case 1: s.AutoConnections = false; s.Connections = 4; break;
            case 2: s.AutoConnections = false; s.Connections = 8; break;
            case 3: s.AutoConnections = false; s.Connections = 16; break;
            case 4: s.AutoConnections = false; s.Connections = 32; break;
            case 5: s.AutoConnections = false; s.Connections = 64; break;
        }
        s.Save();
        AppHost.I.Toast(s.AutoConnections ? "连接数：自动" : $"默认连接数：{s.Connections}");
    }
}
