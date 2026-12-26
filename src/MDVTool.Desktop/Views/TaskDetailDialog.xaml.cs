using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace MDVTool;

public partial class TaskDetailDialog : Window
{
    private readonly DownloadTask _task;

    public TaskDetailDialog(DownloadTask task)
    {
        InitializeComponent();
        _task = task;
        LoadInfo();
    }

    private void Header_Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) { try { DragMove(); } catch { } }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private Brush Res(string key) => (Brush)FindResource(key);

    private void LoadInfo()
    {
        var t = _task;
        FileIcon.Kind = Badge.Icon(t.FileName);
        NameText.Text = t.FileName;
        UrlText.Text = string.IsNullOrWhiteSpace(t.Url) ? "本地文件（无下载来源）" : t.Url;

        StatusBadge.Text = t.StatusText;
        StatusBadge.Foreground = t.StatusBrush;

        SizeText.Text = t.Total > 0
            ? $"{Fmt.Human(t.Done)} / {Fmt.Human(t.Total)} · {t.Pct:0}%"
            : Fmt.Human(t.Done);
        PathText.Text = string.IsNullOrWhiteSpace(t.DestPath) ? "—" : t.DestPath;

        PriorityCombo.SelectedIndex = Math.Clamp(t.Priority, 0, 2);
        ScheduleBox.Text = t.ScheduledAt?.ToString("HH:mm") ?? "";
        ExpectedHashBox.Text = t.ExpectedHash ?? "";

        VerifyBadge.Text = t.VerifyText;
        VerifyBadge.Foreground = t.VerifyBrush;
        if (t.VerifyState != VerifyState.NotChecked)
            VerifyMessageText.Text = t.VerifyMessage;
        else
            VerifyMessageText.Text = "支持 SHA-256 / SHA-1 / MD5；留空期望哈希时会自动查找同目录的 .sha256 / .sha1 / .md5 校验文件";

        if (!string.IsNullOrWhiteSpace(t.ActualHash))
        {
            HashResultBox.Text = $"{(string.IsNullOrWhiteSpace(t.HashAlgo) ? "哈希" : t.HashAlgo)}: {t.ActualHash}";
            HashResultBox.Visibility = Visibility.Visible;
            CopyHashBtn.Visibility = Visibility.Visible;
        }
        else
        {
            HashResultBox.Visibility = Visibility.Collapsed;
            CopyHashBtn.Visibility = Visibility.Collapsed;
        }

        RuleText.Text = string.IsNullOrWhiteSpace(t.RuleSummary) ? "尚未触发自动化规则" : t.RuleSummary;
        TaskMessageText.Text = string.IsNullOrWhiteSpace(t.Message) ? "" : "最近消息：" + t.Message;

        if (t.Diagnostic != null) RenderDiag(t.Diagnostic);
    }

    // ==================================================================
    // 优先级 / 定时开始
    // ==================================================================
    private void ApplyPlan_Click(object sender, RoutedEventArgs e)
    {
        int p = Math.Max(0, PriorityCombo.SelectedIndex);
        AppHost.I.SetPriority(_task, p);

        var text = (ScheduleBox.Text ?? "").Trim();
        DateTime? at = null;
        if (text.Length > 0)
        {
            if (!Scheduler.TryParseHm(text, out var hm))
            {
                PlanHint.Text = "定时格式不对，请用 HH:mm（例如 02:00）";
                return;
            }
            at = DateTime.Today + hm;
            if (at <= DateTime.Now) at = at.Value.AddDays(1);
            ScheduleBox.Text = at.Value.ToString("HH:mm");
        }

        AppHost.I.SetScheduledAt(_task, at);
        PlanHint.Text = at == null
            ? $"已设为立即开始 · 优先级 {Scheduler.PriorityText(p)}"
            : $"已设为 {at:M/d HH:mm} 开始 · 优先级 {Scheduler.PriorityText(p)}（排队中的任务会按新优先级重排）";
        AppHost.I.Toast("任务计划已更新");
    }

    // ==================================================================
    // 完整性校验
    // ==================================================================
    private async void Verify_Click(object sender, RoutedEventArgs e)
    {
        var input = (ExpectedHashBox.Text ?? "").Trim();
        _task.ExpectedHash = input;
        if (!string.IsNullOrWhiteSpace(input) && Checksum.ParseHash(input).Hash.Length == 0)
        {
            VerifyMessageText.Text = "期望哈希格式不对：需要 32 位（MD5）/ 40 位（SHA-1）/ 64 位（SHA-256）十六进制";
            return;
        }

        if (!File.Exists(_task.DestPath))
        {
            VerifyMessageText.Text = "文件还不存在，下载完成后才能校验";
            return;
        }

        VerifyProgress.Text = "正在校验…";
        bool done = false;
        try
        {
            var res = await AppHost.I.VerifyTaskNowAsync(_task, p =>
            {
                _ = Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!done && p < 100) VerifyProgress.Text = $"正在校验… {p:0}%";
                }));
            }, CancellationToken.None);
            done = true;

            VerifyBadge.Text = res.StateText;
            VerifyBadge.Foreground = res.State switch
            {
                VerifyState.Verified => Res("FlSuccess"),
                VerifyState.Mismatch => Res("FlDanger"),
                _ => Res("FlWarning")
            };
            VerifyMessageText.Text = res.Message;
            VerifyProgress.Text = res.Source.Length > 0 ? $"校验依据：{res.Source}" : "";

            if (!string.IsNullOrWhiteSpace(res.Actual))
            {
                HashResultBox.Text = $"{res.Algo}: {res.Actual}";
                HashResultBox.Visibility = Visibility.Visible;
                CopyHashBtn.Visibility = Visibility.Visible;
            }
            AppHost.I.Toast("校验完成：" + res.StateText);
        }
        catch (Exception ex)
        {
            VerifyProgress.Text = "校验失败：" + ex.Message;
        }
    }

    private void CopyHash_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_task.ActualHash)) Clipboard.SetText(_task.ActualHash);
            AppHost.I.Toast("已复制哈希值");
        }
        catch { }
    }

    // ==================================================================
    // 下载诊断
    // ==================================================================
    private async void Diagnose_Click(object sender, RoutedEventArgs e)
    {
        DiagBtn.IsEnabled = false;
        DiagEmpty.Visibility = Visibility.Visible;
        DiagEmpty.Text = "正在探测源站…";
        try
        {
            var report = await AppHost.I.DiagnoseTaskAsync(_task, CancellationToken.None);
            RenderDiag(report);
        }
        catch (Exception ex)
        {
            DiagEmpty.Text = "诊断失败：" + ex.Message;
        }
        finally
        {
            DiagBtn.IsEnabled = true;
        }
    }

    private void RenderDiag(DiagnosticReport r)
    {
        DiagEmpty.Visibility = Visibility.Collapsed;
        DiagPanel.Visibility = Visibility.Visible;

        DiagBottleneck.Text = "发现瓶颈：" + r.BottleneckTitle;
        DiagBottleneck.Foreground = r.Bottleneck switch
        {
            "ok" => Res("FlSuccess"),
            "slow-server" or "no-range" or "too-many-conns" or "rate-limited" => Res("FlWarning"),
            _ => Res("FlDanger")
        };
        DiagSummary.Text = r.Summary;
        DiagAdvice.Text = string.IsNullOrWhiteSpace(r.Advice) ? "" : "诊断建议：" + r.Advice;
        DiagSpeed.Text = r.CurrentSpeed;
        DiagStatus.Text = r.ServerStatus;
        DiagRange.Text = r.RangeText;
        DiagServer.Text = r.ServerText;
        DiagSize.Text = r.SizeText;
        DiagConns.Text = r.ConnectionsText;
        DiagDetails.Text = string.Join("\n", r.Details);
    }

    private void CopyReport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_task.Diagnostic == null) { AppHost.I.Toast("还没有诊断报告，先点「开始诊断」"); return; }
            Clipboard.SetText(_task.Diagnostic.ToText());
            AppHost.I.Toast("诊断报告已复制到剪贴板");
        }
        catch { }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_task.DestPath) && File.Exists(_task.DestPath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_task.DestPath}\"") { UseShellExecute = true });
            else
            {
                var dir = Path.GetDirectoryName(_task.DestPath) ?? App.Settings.DownloadDir;
                if (Directory.Exists(dir)) Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
            }
        }
        catch { AppHost.I.Toast("打开文件夹失败"); }
    }
}
