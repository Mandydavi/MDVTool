using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MDVTool;

public partial class SchedulePage : UserControl
{
    private bool _loading;

    public SchedulePage()
    {
        InitializeComponent();
        AppHost.I.Tick += UpdateStatus;
        AppHost.I.TasksChanged += RefreshTasks;
        Loaded += (_, _) => { LoadFromSettings(); UpdateStatus(); RefreshTasks(); };
        Unloaded += (_, _) =>
        {
            AppHost.I.Tick -= UpdateStatus;
            AppHost.I.TasksChanged -= RefreshTasks;
        };
    }

    private void LoadFromSettings()
    {
        _loading = true;
        var s = App.Settings;
        WindowSwitch.IsChecked = s.DownloadWindowEnabled;
        WindowStartBox.Text = s.WindowStart;
        WindowEndBox.Text = s.WindowEnd;
        AutoResumeSwitch.IsChecked = s.AutoResumeOnStart;
        QuietSwitch.IsChecked = s.QuietMode;
        QuietLimitBox.Text = (s.QuietLimitMBps > 0 ? s.QuietLimitMBps : 2).ToString("0.#");
        AfterDoneCombo.SelectedIndex = (s.AfterAllDone ?? "none").ToLowerInvariant() switch
        {
            "shutdown" => 1,
            "sleep" => 2,
            _ => 0
        };
        _loading = false;
    }

    private void UpdateStatus()
    {
        var s = App.Settings;
        var now = DateTime.Now;
        if (!s.DownloadWindowEnabled)
        {
            WindowStatusText.Text = "未启用：任务随时可以开始";
        }
        else if (Scheduler.InWindow(s, now))
        {
            WindowStatusText.Text = $"当前在下载时间窗口内（{Scheduler.WindowText(s)}），排队任务会正常启动";
        }
        else
        {
            var next = Scheduler.NextWindowStart(s, now);
            WindowStatusText.Text = next == null
                ? "时间格式无效，请在下方修正"
                : $"当前在窗口外（{Scheduler.WindowText(s)}），下一个窗口 {next.Value:M/d HH:mm} 开始";
        }

        double eff = Scheduler.EffectiveLimitMBps(s);
        QuietStatusText.Text = s.QuietMode
            ? $"安静模式开启：当前总带宽上限 {eff:0.#} MB/s"
            : (s.SpeedLimitMBps > 0 ? $"安静模式关闭：当前全局限速 {s.SpeedLimitMBps:0.#} MB/s" : "安静模式关闭：当前不限速");

        AfterDoneHint.Text = (s.AfterAllDone ?? "none").ToLowerInvariant() switch
        {
            "shutdown" => "队列全部完成后将执行 shutdown /s /t 60",
            "sleep" => "队列全部完成后将让系统进入睡眠",
            _ => "完成后不执行任何操作"
        };
    }

    private void RefreshTasks()
    {
        var list = AppHost.I.Tasks
            .Where(t => t.Status == TaskStatus.Queued || t.ScheduledAt != null)
            .OrderByDescending(t => t.Priority)
            .ThenBy(t => t.ScheduledAt ?? DateTime.MaxValue)
            .ToList();
        TaskList.ItemsSource = list;
        TaskEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void WindowSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Settings.DownloadWindowEnabled = WindowSwitch.IsChecked == true;
        App.Settings.Save();
        AppHost.I.PumpQueue();
        UpdateStatus();
        AppHost.I.Toast(App.Settings.DownloadWindowEnabled ? "已启用下载时间窗口" : "已关闭下载时间窗口");
    }

    private void SaveWindow_Click(object sender, RoutedEventArgs e)
    {
        var a = (WindowStartBox.Text ?? "").Trim();
        var b = (WindowEndBox.Text ?? "").Trim();
        if (!Scheduler.TryParseHm(a, out _) || !Scheduler.TryParseHm(b, out _))
        {
            AppHost.I.Toast("时间格式不对，请用 HH:mm，例如 02:00");
            return;
        }
        App.Settings.WindowStart = a;
        App.Settings.WindowEnd = b;
        App.Settings.Save();
        AppHost.I.PumpQueue();
        UpdateStatus();
        AppHost.I.Toast("下载时间窗口已保存：" + Scheduler.WindowText(App.Settings));
    }

    private void AfterDoneCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        App.Settings.AfterAllDone = AfterDoneCombo.SelectedIndex switch
        {
            1 => "shutdown",
            2 => "sleep",
            _ => "none"
        };
        App.Settings.Save();
        UpdateStatus();
        AppHost.I.Toast("全部完成后动作已保存");
    }

    private void AutoResumeSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Settings.AutoResumeOnStart = AutoResumeSwitch.IsChecked == true;
        App.Settings.Save();
        AppHost.I.Toast(App.Settings.AutoResumeOnStart ? "已开启启动时自动续传" : "已关闭启动时自动续传");
    }

    private void QuietSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Settings.QuietMode = QuietSwitch.IsChecked == true;
        App.Settings.Save();
        UpdateStatus();
        AppHost.I.Toast(App.Settings.QuietMode ? "已开启安静模式" : "已关闭安静模式");
    }

    private void QuietLimit_LostFocus(object sender, RoutedEventArgs e) => CommitQuiet();

    private void QuietLimit_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { CommitQuiet(); e.Handled = true; }
    }

    private void CommitQuiet()
    {
        if (_loading) return;
        if (!double.TryParse(QuietLimitBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v <= 0)
        {
            AppHost.I.Toast("安静模式限速需要是大于 0 的数字");
            QuietLimitBox.Text = App.Settings.QuietLimitMBps.ToString("0.#");
            return;
        }
        App.Settings.QuietLimitMBps = v;
        App.Settings.Save();
        UpdateStatus();
        AppHost.I.Toast($"安静模式限速：{v:0.#} MB/s");
    }

    private void ClearSchedule_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not DownloadTask t) return;
        AppHost.I.SetScheduledAt(t, null);
        AppHost.I.Toast("已取消定时：" + t.FileName);
    }
}
