using System;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MDVTool;

public partial class UpdatePage : UserControl
{
    public UpdatePage()
    {
        InitializeComponent();
        Loaded += (_, _) => RefreshInfo();
    }

    private void RefreshInfo()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        CurVersionText.Text = "MDV Tool " + (v?.ToString(3) ?? "2.0.0");
        FeedText.Text = string.IsNullOrWhiteSpace(App.Settings.UpdateFeed) ? "未配置更新源" : App.Settings.UpdateFeed;

        bool bridge = BrowserBridge.IsRunning;
        ExtStatusText.Text = bridge
            ? "嗅探桥运行中，浏览器扩展可接管下载"
            : "嗅探桥未运行（可在 设置 → 集成 中开启）";
        ExtBadge.Text = bridge ? "运行中" : "未运行";
        try { ExtBadge.Foreground = (Brush)FindResource(bridge ? "FlSuccess" : "FlText3"); } catch { }
    }

    public async void CheckAsync()
    {
        CheckBtn.IsEnabled = false;
        UpdateStatusText.Text = "正在检查更新…";
        try
        {
            var info = await UpdateService.CheckAsync(CancellationToken.None);
            if (info == null)
            {
                LatestVersionText.Text = "已是最新";
                UpdateStatusText.Text = string.IsNullOrWhiteSpace(UpdateService.LastError)
                    ? "当前已是最新版本"
                    : UpdateService.LastError!;
                return;
            }

            LatestVersionText.Text = "v" + info.Version +
                (string.IsNullOrWhiteSpace(info.Date) ? "" : "  ·  " + info.Date);
            UpdateStatusText.Text = $"发现新版本 v{info.Version}" +
                (string.IsNullOrWhiteSpace(info.SizeText) ? "" : $"（{info.SizeText}）");

            bool signed = !string.IsNullOrEmpty(info.Signature);
            SignBadge.Text = signed ? "Ed25519 已验证" : "清单未签名";
            try { SignBadge.Foreground = (Brush)FindResource(signed ? "FlSuccess" : "FlWarning"); } catch { }

            HashBadge.Text = string.IsNullOrEmpty(info.Sha256) ? "未提供哈希" : "SHA-256 已提供，下载后校验";
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = "检查失败：" + ex.Message;
        }
        finally
        {
            CheckBtn.IsEnabled = true;
        }
    }

    private void Check_Click(object sender, RoutedEventArgs e) => CheckAsync();
}
