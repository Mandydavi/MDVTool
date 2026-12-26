using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace MDVTool;

public partial class SettingsPage : UserControl
{
    private bool _loading;

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => { LoadFromSettings(); RefreshBridge(); };
    }

    private void LoadFromSettings()
    {
        _loading = true;
        var s = App.Settings;

        UpdateThemeCards();

        DownloadDirBox.Text = s.DownloadDir;
        ModelsDirBox.Text = s.ModelsDir;

        _extraDirs.Clear();
        foreach (var d in s.ModelScanDirs ?? new List<string>())
            if (!string.IsNullOrWhiteSpace(d) && !string.Equals(d, s.ModelsDir, StringComparison.OrdinalIgnoreCase))
                _extraDirs.Add(d);
        RefreshScanDirs();

        ConflictCombo.SelectedIndex = (s.ConflictPolicy ?? "ask").ToLowerInvariant() switch
        {
            "overwrite" => 1,
            "skip" => 2,
            "rename" => 3,
            _ => 0
        };

        VerifySwitch.IsChecked = s.AutoVerify;
        ClipSwitch.IsChecked = s.ClipboardWatch;
        CloseActionCombo.SelectedIndex = (s.CloseAction ?? "ask").ToLowerInvariant() switch
        {
            "tray" => 1,
            "exit" => 2,
            _ => 0
        };
        SniffBridgeSwitch.IsChecked = s.BrowserSniff;

        ProxyBox.Text = s.ProxyUrl ?? "";

        PerfConcurrency.Text = Math.Max(1, s.MaxConcurrent).ToString();
        PerfConnections.Text = s.AutoConnections ? "自动" : s.Connections + " 线程";

        var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        AboutVersion.Text = "MDV Tool " + (v?.ToString(3) ?? "2.0.0");

        _loading = false;
    }

    private void RefreshBridge()
    {
        bool running = BrowserBridge.IsRunning;
        BridgeStatus.Text = running ? "嗅探桥：正在监听（浏览器扩展可接管下载）" : "嗅探桥：未运行（可在下方开启后重启生效）";
        BridgeBadge.Text = running ? "运行中" : "未运行";
        try
        {
            BridgeBadge.Foreground = (System.Windows.Media.Brush)FindResource(running ? "FlSuccess" : "FlText3");
        }
        catch { }
    }

    // ==================================================================
    // 分区切换
    // ==================================================================
    private void SetNav_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (sender is RadioButton rb && rb.Tag is string key) ShowSection(key);
    }

    private void ShowSection(string key)
    {
        SecAppear.Visibility = key == "appear" ? Visibility.Visible : Visibility.Collapsed;
        SecDirs.Visibility = key == "dirs" ? Visibility.Visible : Visibility.Collapsed;
        SecBehavior.Visibility = key == "behavior" ? Visibility.Visible : Visibility.Collapsed;
        SecNetwork.Visibility = key == "network" ? Visibility.Visible : Visibility.Collapsed;
        SecPerf.Visibility = key == "perf" ? Visibility.Visible : Visibility.Collapsed;
        SecInteg.Visibility = key == "integ" ? Visibility.Visible : Visibility.Collapsed;
        SecSecurity.Visibility = key == "security" ? Visibility.Visible : Visibility.Collapsed;
        SecAbout.Visibility = key == "about" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenVerifier_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new FileVerifierDialog { Owner = Window.GetWindow(this) };
        dlg.ShowDialog();
    }

    private void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        string dir = AppContext.BaseDirectory.TrimEnd('\\');
        var r = MessageBox.Show(
            "将从这台电脑移除 MDV Tool：\n\n" +
            "· 程序文件与下载组件\n" +
            "· 桌面与开始菜单快捷方式、卸载入口\n\n" +
            "已下载的文件与模型不会动。\n\n继续吗？",
            "卸载 MDV Tool", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (r != MessageBoxResult.OK) return;

        try
        {
            string un = System.IO.Path.Combine(dir, "MDVUninstall.exe");
            if (System.IO.File.Exists(un))
            {
                // 安装版：交给专用卸载程序（带确认界面、可选是否保留设置）
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(un)
                { UseShellExecute = true, WorkingDirectory = dir });
                (Window.GetWindow(this) as FluentWindow)?.ShutdownForUninstall();
                return;
            }

            // 绿色版（没有卸载程序）：退出后由系统清理程序目录、设置与快捷方式
            string appData = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MDVTool");
            string desktop = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "MDV Tool.lnk");
            string programs = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Programs), "MDV Tool");
            string cmd = "/c ping -n 3 127.0.0.1 >nul & " +
                         "rmdir /s /q \"" + dir + "\" & " +
                         "rmdir /s /q \"" + appData + "\" & " +
                         "del /f /q \"" + desktop + "\" & " +
                         "rmdir /s /q \"" + programs + "\"";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", cmd)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
                WorkingDirectory = System.IO.Path.GetTempPath()
            });
            (Window.GetWindow(this) as FluentWindow)?.ShutdownForUninstall();
        }
        catch (Exception ex)
        {
            AppHost.I.Toast("卸载失败：" + ex.Message);
        }
    }

    // ==================================================================
    // 外观
    // ==================================================================
    private void ThemeCard_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not Border card || card.Tag is not string mode) return;
        App.Settings.ThemeMode = mode;
        App.Settings.Save();
        FluentTheme.Apply(mode);
        UpdateThemeCards();
        AppHost.I.Toast(mode switch { "light" => "已切换为浅色主题", "dark" => "已切换为深色主题", _ => "主题跟随系统" });
    }

    private void UpdateThemeCards()
    {
        var mode = (App.Settings.ThemeMode ?? "auto").ToLowerInvariant();
        var cards = new (Border Card, string Key)[]
        {
            (ThemeAutoCard, "auto"), (ThemeLightCard, "light"), (ThemeDarkCard, "dark")
        };
        foreach (var (card, key) in cards)
        {
            bool on = key == mode;
            try
            {
                card.BorderBrush = (System.Windows.Media.Brush)FindResource(on ? "FlAccent" : "FlBorder");
                card.Background = (System.Windows.Media.Brush)FindResource(on ? "FlAccentSoft" : "FlSurface");
            }
            catch { }
            card.BorderThickness = new Thickness(on ? 2 : 1);
        }
    }

    // ==================================================================
    // 下载目录
    // ==================================================================
    private void BrowseDownloadDir_Click(object sender, RoutedEventArgs e) => BrowseInto(DownloadDirBox);

    private void BrowseModelsDir_Click(object sender, RoutedEventArgs e) => BrowseInto(ModelsDirBox);

    private void BrowseInto(TextBox box)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            SelectedPath = System.IO.Directory.Exists(box.Text) ? box.Text : App.Settings.DownloadDir,
            Description = "选择目录"
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK) box.Text = dlg.SelectedPath;
    }

    private readonly List<string> _extraDirs = new();

    private void RefreshScanDirs()
    {
        ScanDirsList.ItemsSource = null;
        ScanDirsList.ItemsSource = _extraDirs.ToList();
        ScanDirsEmpty.Visibility = _extraDirs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddScanDir_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            SelectedPath = Directory.Exists(ModelsDirBox.Text) ? ModelsDirBox.Text : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Description = "选择额外扫描的模型目录（例如 E:////AI////Models）"
        };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        var dir = dlg.SelectedPath.TrimEnd('\\');
        var root = (ModelsDirBox.Text ?? "").Trim().TrimEnd('\\');
        if (string.Equals(dir, root, StringComparison.OrdinalIgnoreCase)) { AppHost.I.Toast("这个目录已经是模型根目录"); return; }
        if (_extraDirs.Any(d => string.Equals(d, dir, StringComparison.OrdinalIgnoreCase))) { AppHost.I.Toast("该目录已在列表里"); return; }
        _extraDirs.Add(dir);
        RefreshScanDirs();
        AppHost.I.Toast("已添加，点「保存目录设置」后生效");
    }

    private void RemoveScanDir_Click(object sender, RoutedEventArgs e)
    {
        if (ScanDirsList.SelectedItem is not string dir) { AppHost.I.Toast("请先在列表里选中要移除的目录"); return; }
        _extraDirs.Remove(dir);
        RefreshScanDirs();
    }

    private void SaveDirs_Click(object sender, RoutedEventArgs e)
    {
        var s = App.Settings;
        if (!string.IsNullOrWhiteSpace(DownloadDirBox.Text)) s.DownloadDir = DownloadDirBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(ModelsDirBox.Text))
        {
            s.ModelsDir = ModelsDirBox.Text.Trim();
            s.ModelScanDirs = new List<string> { s.ModelsDir };
            foreach (var d in _extraDirs)
                if (!string.Equals(d, s.ModelsDir, StringComparison.OrdinalIgnoreCase)) s.ModelScanDirs.Add(d);
        }
        s.ModelsDirConfirmed = true;
        s.Save();
        AppHost.I.Toast("目录设置已保存，正在重新扫描模型…");
        _ = AppHost.I.ScanModelsAsync();
    }

    private void DetectModelsDir_Click(object sender, RoutedEventArgs e)
    {
        var found = ComfyLocator.DetectAll();
        if (found.Count == 0)
        {
            AppHost.I.Toast("没有检测到 ComfyUI 目录，请手动选择模型目录");
            return;
        }
        ModelsDirBox.Text = found[0].ModelsDir;
        AppHost.I.Toast("已检测到：" + found[0].ModelsDir + "（点「保存目录设置」生效）");
    }

    // ==================================================================
    // 下载行为 / 集成
    // ==================================================================
    private void ConflictCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        App.Settings.ConflictPolicy = ConflictCombo.SelectedIndex switch
        {
            1 => "overwrite", 2 => "skip", 3 => "rename", _ => "ask"
        };
        App.Settings.Save();
        AppHost.I.Toast("同名文件策略已保存");
    }

    private void CloseActionCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        App.Settings.CloseAction = CloseActionCombo.SelectedIndex switch
        {
            1 => "tray", 2 => "exit", _ => "ask"
        };
        App.Settings.Save();
        AppHost.I.Toast("关闭窗口行为已保存");
    }

    private void BehaviorSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var s = App.Settings;
        s.AutoVerify = VerifySwitch.IsChecked == true;
        s.ClipboardWatch = ClipSwitch.IsChecked == true;
        s.BrowserSniff = SniffBridgeSwitch.IsChecked == true;
        s.Save();

        if (s.BrowserSniff) AppHost.I.StartBrowserBridge();
        else AppHost.I.StopBrowserBridge();
        RefreshBridge();

        AppHost.I.Toast("设置已保存");
    }

    // ==================================================================
    // 网络
    // ==================================================================
    private void SaveProxy_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.ProxyUrl = (ProxyBox.Text ?? "").Trim();
        App.Settings.Save();
        AppHost.I.Toast(string.IsNullOrEmpty(App.Settings.ProxyUrl) ? "已清除代理" : "代理已保存");
    }

    // ==================================================================
    // 其它
    // ==================================================================
    private void GoQueue_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is FluentWindow w) w.NavigateTo("queue");
    }
}
