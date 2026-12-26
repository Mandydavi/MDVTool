using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace MDVTool;

/// <summary>
/// Fluent 2.0 主窗口：44px 标题栏 + 224px 可折叠侧栏 + 页面容器 + 30px 状态栏。
/// </summary>
public partial class FluentWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _snackTimer = new() { Interval = TimeSpan.FromMilliseconds(1900) };
    private readonly DispatcherTimer _clipTimer = new() { Interval = TimeSpan.FromMilliseconds(900) };

    private bool _navCollapsed;
    private bool _syncingNav;
    private System.Windows.Forms.NotifyIcon? _tray;
    private bool _exiting;
    private bool _ready;
    private string _cur = "download";
    private FrameworkElement? _curPage;
    private bool _warmedUp;
    private string _lastClip = "";
    private bool _addDialogOpen;
    private FrameworkElement[] AllPages => new FrameworkElement[]
    {
        PageDownload, PageModels, PageSniffer, PageTorrent, PageQueue, PageSettings, PageUpdate,
        PageLinkGrab, PageSchedule, PageRules
    };

    public FluentWindow()
    {
        InitializeComponent();

        AppHost.I.EnsureLoaded();
        AppHost.I.ToastRequested += ShowSnack;
        AppHost.I.TasksChanged += UpdateStatus;
        AppHost.I.ModelsChanged += () => { UpdateStatus(); WarmUpOnce(); };
        AppHost.I.TaskCompleted += OnTaskCompleted;

        var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        StatusVersion.Text = "MDV Tool " + (v?.ToString(3) ?? "2.0.0");

        InitTray();
        AppHost.I.StartBrowserBridge();
        ShowPage("download", false);
        _ready = true;

        _timer.Tick += (_, _) => { AppHost.I.RaiseTick(); UpdateStatus(); };
        _timer.Start();
        _snackTimer.Tick += (_, _) => { _snackTimer.Stop(); Snack.Visibility = Visibility.Collapsed; };
        _clipTimer.Tick += (_, _) => ClipboardTick();
        _clipTimer.Start();

        Loaded += async (_, _) =>
        {
            UpdateStatus();
            try { await AppHost.I.EnsureEngineAsync(); } catch { }
            UpdateStatus();
            if (!App.Settings.ModelsDirConfirmed) await ConfirmModelsDirAsync();
            if (App.Settings.ScanOnStart) _ = DelayedScanAsync();
        };
    }

    /// <summary>启动时先让界面稳定下来，再在后台扫描模型目录（先展示上次缓存的结果）</summary>
    private async Task DelayedScanAsync()
    {
        await Task.Delay(1200);
        await AppHost.I.ScanModelsAsync();
    }

    /// <summary>首次启动确认模型保存位置：不同用户的 ComfyUI 路径各不相同</summary>
    private async Task ConfirmModelsDirAsync()
    {
        try
        {
            var candidates = await Task.Run(() => ComfyLocator.DetectAll());
            var dlg = new ModelsSetupDialog(candidates, App.Settings.ModelsDir) { Owner = this };
            dlg.ShowDialog();
            App.Settings.ModelsDirConfirmed = true;
            if (!string.IsNullOrWhiteSpace(dlg.ChosenDir) &&
                !string.Equals(dlg.ChosenDir, App.Settings.ModelsDir, StringComparison.OrdinalIgnoreCase))
            {
                App.Settings.ModelsDir = dlg.ChosenDir!;
                App.Settings.ModelScanDirs ??= new List<string>();
                if (!App.Settings.ModelScanDirs.Contains(dlg.ChosenDir!, StringComparer.OrdinalIgnoreCase))
                    App.Settings.ModelScanDirs.Insert(0, dlg.ChosenDir!);
            }
            App.Settings.Save();
        }
        catch
        {
            App.Settings.ModelsDirConfirmed = true;
            App.Settings.Save();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _snackTimer.Stop();
        _clipTimer.Stop();
        AppHost.I.TaskCompleted -= OnTaskCompleted;
        AppHost.I.StopBrowserBridge();
        if (_trayMenu != null)
        {
            var m = _trayMenu;
            _trayMenu = null;
            m.SafeClose();
        }
        try { _tray?.Dispose(); } catch { }
        _tray = null;
        AppHost.I.Save();
        base.OnClosed(e);
    }

    // ==================================================================
    // 完成通知 / 剪贴板监听
    // ==================================================================
    private void OnTaskCompleted(DownloadTask task)
    {
        ShowSnack("下载完成：" + task.FileName);
        try
        {
            if (!IsActive)
                _tray?.ShowBalloonTip(3000, "MDV Tool · 下载完成", task.FileName, System.Windows.Forms.ToolTipIcon.Info);
        }
        catch { }
    }

    private void ClipboardTick()
    {
        if (!App.Settings.ClipboardWatch || _addDialogOpen) return;
        if (!IsActive) return; // 只在用户正操作本程序时监听，避免在其他程序里复制链接被弹窗打扰
        string text;
        try { text = (Clipboard.GetText() ?? "").Trim(); } catch { return; }
        if (text.Length == 0 || text == _lastClip) return;
        _lastClip = text;
        if (!LooksLikeUrl(text)) return;
        if (AppHost.I.Tasks.Any(t => string.Equals(t.Url, text, StringComparison.OrdinalIgnoreCase) &&
                                     t.Status != TaskStatus.Canceled && t.Status != TaskStatus.Failed)) return;
        ShowSnack("剪贴板发现链接，已打开新建下载");
        OpenAddDialog(text);
    }

    // ==================================================================
    // 托盘：启动即有图标；关闭窗口时按设置收进托盘（下载继续）
    // ==================================================================
    private void InitTray()
    {
        try
        {
            var icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? "");
            _tray = new System.Windows.Forms.NotifyIcon
            {
                Icon = icon,
                Text = "MDV Tool",
                Visible = true
            };
            _tray.DoubleClick += (_, _) => ShowFromTray();
            _tray.MouseUp += (_, e) =>
            {
                if (e.Button == System.Windows.Forms.MouseButtons.Right)
                    Dispatcher.BeginInvoke(new Action(ShowTrayMenu));
            };
        }
        catch { /* 托盘不可用时忽略，不影响主功能 */ }
    }

    // ==================================================================
    // 托盘右键菜单：自绘 Fluent 弹层（不用系统默认灰菜单）
    // ==================================================================
    private TrayMenuWindow? _trayMenu;

    private void ShowTrayMenu()
    {
        try
        {
            if (_trayMenu != null)
            {
                var old = _trayMenu;
                _trayMenu = null;
                old.SafeClose();
            }

            var menu = new TrayMenuWindow();
            _trayMenu = menu;
            menu.Closed += (_, _) => { if (ReferenceEquals(_trayMenu, menu)) _trayMenu = null; };
            menu.Action += key =>
            {
                // 先关菜单，再在下一轮消息里执行动作（新建下载会弹模态窗，不能在菜单自己的事件里直接开）
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try { RunTrayAction(key); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine("[MDV] 托盘菜单动作失败：" + ex.Message); }
                }), System.Windows.Threading.DispatcherPriority.Background);
            };
            menu.ShowNear(System.Windows.Forms.Cursor.Position);
        }
        catch { /* 菜单弹不出时不影响托盘本身 */ }
    }

    private void RunTrayAction(string key)
    {
        switch (key)
        {
            case "show":
                ShowFromTray();
                break;
            case "new":
                ShowFromTray();
                OpenAddDialog();
                break;
            case "pause":
                AppHost.I.PauseAll();
                break;
            case "resume":
                AppHost.I.ResumeAll();
                break;
            case "dir":
                OpenDownloadDir_Click(this, new RoutedEventArgs());
                break;
            case "exit":
                ExitApp();
                break;
        }
    }

    private void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void HideToTray()
    {
        Hide();
        try
        {
            _tray?.ShowBalloonTip(2200, "MDV Tool", "已最小化到托盘，下载继续在后台进行", System.Windows.Forms.ToolTipIcon.Info);
        }
        catch { }
    }

    private void ExitApp()
    {
        _exiting = true;
        if (_trayMenu != null)
        {
            var m = _trayMenu;
            _trayMenu = null;
            m.SafeClose();
        }
        Close();
    }

    /// <summary>卸载流程用：跳过关闭确认与托盘驻留，直接退出进程</summary>
    public void ShutdownForUninstall()
    {
        _exiting = true;
        if (_trayMenu != null)
        {
            var m = _trayMenu;
            _trayMenu = null;
            m.SafeClose();
        }
        Application.Current.Shutdown();
    }

    private bool _askingClose;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_exiting) { base.OnClosing(e); return; }

        string action = (App.Settings.CloseAction ?? "ask").ToLowerInvariant();
        if (action == "tray") { e.Cancel = true; HideToTray(); return; }
        if (action == "exit") { base.OnClosing(e); return; }

        // 每次询问：弹窗让用户选「最小化到托盘 / 直接退出 / 取消」
        e.Cancel = true;
        if (_askingClose) return;
        _askingClose = true;
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                var dlg = new CloseConfirmDialog { Owner = this };
                dlg.ShowDialog();
                if (dlg.Choice == CloseChoice.Tray) HideToTray();
                else if (dlg.Choice == CloseChoice.Exit) ExitApp();
            }
            finally { _askingClose = false; }
        }));
    }

    // ==================================================================
    // 导航
    // ==================================================================
    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || _syncingNav) return;
        if (sender is RadioButton rb && rb.Tag is string key) ShowPage(key);
    }

    public void NavigateTo(string key) => ShowPage(key);

    private void ShowPage(string key, bool animate = true)
    {
        FrameworkElement page = key switch
        {
            "models" => PageModels,
            "sniffer" => PageSniffer,
            "torrent" => PageTorrent,
            "queue" => PageQueue,
            "settings" => PageSettings,
            "update" => PageUpdate,
            "linkgrab" => PageLinkGrab,
            "schedule" => PageSchedule,
            "rules" => PageRules,
            _ => PageDownload
        };
        _cur = key;

        _syncingNav = true;
        foreach (var rb in FindChildren<RadioButton>(this))
            if (rb.GroupName == "nav") rb.IsChecked = (rb.Tag as string) == key;
        _syncingNav = false;

        if (ReferenceEquals(_curPage, page)) return;

        foreach (var p in AllPages)
        {
            if (ReferenceEquals(p, page))
            {
                p.IsHitTestVisible = true;
                p.Visibility = Visibility.Visible;
            }
            else
            {
                p.BeginAnimation(OpacityProperty, null);
                p.Opacity = 1;
                p.Visibility = Visibility.Collapsed;
            }
        }
        _curPage = page;

        if (animate)
        {
            page.Opacity = 0;
            page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        }
    }

    private void ToggleNav_Click(object sender, RoutedEventArgs e)
    {
        _navCollapsed = !_navCollapsed;
        NavCol.Width = new GridLength(_navCollapsed ? 64 : 224);
        foreach (var tb in FindChildren<TextBlock>(this))
        {
            var tag = tb.Tag as string;
            if (tag is "navtext" or "navgroup")
                tb.Visibility = _navCollapsed ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    // ==================================================================
    // 窗口控制
    // ==================================================================
    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.ClickCount == 2) { ToggleMax(); return; }
        try { DragMove(); } catch { }
    }

    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object sender, RoutedEventArgs e) => ToggleMax();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleMax() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    // ==================================================================
    // 快捷键
    // ==================================================================
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);

        if (ctrl && e.Key == Key.N)
        {
            OpenAddDialog();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.V && Keyboard.FocusedElement is not TextBox)
        {
            string text = "";
            try { text = Clipboard.GetText() ?? ""; } catch { }
            text = text.Trim();
            if (LooksLikeUrl(text))
            {
                OpenAddDialog(text);
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.F5)
        {
            if (_cur == "models") _ = AppHost.I.ScanModelsAsync();
            else if (_cur == "download") PageDownload.RefreshView();
            else if (_cur == "update") PageUpdate.CheckAsync();
            AppHost.I.Toast("已刷新");
            e.Handled = true;
            return;
        }

        if (Keyboard.FocusedElement is TextBox) return;

        if (ctrl && e.Key == Key.A && _cur == "download")
        {
            PageDownload.SelectAll();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Space && _cur == "download")
        {
            PageDownload.TogglePauseSelected();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Delete && _cur == "download")
        {
            PageDownload.DeleteSelected();
            e.Handled = true;
            return;
        }
    }

    private static bool LooksLikeUrl(string s) =>
        s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        s.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
        s.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ||
        s.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase);

    // ==================================================================
    // 空闲预热：提前把各页面渲染一遍再隐藏，第一次点过去不再现建视觉树
    // ==================================================================
    private async void WarmUpOnce()
    {
        if (_warmedUp) return;
        _warmedUp = true;
        await Task.Delay(900);
        foreach (var p in AllPages)
        {
            if (ReferenceEquals(p, _curPage)) continue;
            // 预热时临时显示但不可见、不可点，避免盖住当前页面或拦截点击
            p.IsHitTestVisible = false;
            p.Opacity = 0;
            p.Visibility = Visibility.Visible;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            p.IsHitTestVisible = true;
            p.Opacity = 1;
            // 预热期间用户可能刚好切到了这一页：保持显示，不能收起
            if (ReferenceEquals(p, _curPage)) continue;
            p.Visibility = Visibility.Collapsed;
        }
    }

    // ==================================================================
    // 新建下载
    // ==================================================================
    public void OpenAddDialog(string? initialUrl = null)
    {
        if (_addDialogOpen) return;
        _addDialogOpen = true;
        try
        {
            var dlg = new AddDownloadDialog(initialUrl ?? "") { Owner = this };
            if (dlg.ShowDialog() != true) return;

            if (dlg.ResultUrls.Count > 0)
            {
                int added = 0;
                foreach (var url in dlg.ResultUrls)
                {
                    // 批量下载：模型文件按对话框里的目录（默认 models），其他文件走默认归类
                    var name = "";
                    try { name = Path.GetFileName(new Uri(url).AbsolutePath); } catch { }
                    string? dir = AppHost.IsModelFile(Uri.UnescapeDataString(name)) ? dlg.ResultDir : null;
                    var t = AppHost.I.CreateTask(url, dir);
                    AppHost.I.StartTask(t, dlg.ResultConnections);
                    added++;
                }
                ShowPage("download");
                AppHost.I.Toast($"已加入下载 {added} 个文件");
                return;
            }

            var task = AppHost.I.CreateTask(dlg.ResultUrl, dlg.ResultDir);
            AppHost.I.StartTask(task, dlg.ResultConnections);
            ShowPage("download");
            AppHost.I.Toast("已加入下载：" + task.FileName);
        }
        finally
        {
            _addDialogOpen = false;
        }
    }

    // ==================================================================
    // 状态栏 / Snackbar
    // ==================================================================
    private void UpdateStatus()
    {
        bool ready = AppHost.I.EngineReady;
        EngineText.Text = ready ? "引擎正常" : "引擎未就绪";
        try { EngineDot.Fill = (Brush)FindResource(ready ? "FlSuccess" : "FlWarning"); } catch { }

        double mbps = AppHost.I.TotalSpeedBps / 1048576.0;
        StatusSpeed.Text = $"当前速度 {mbps:0.0} MB/s";
        StatusLimit.Text = App.Settings.QuietMode
            ? $"安静模式 {Scheduler.EffectiveLimitMBps(App.Settings):0.#} MB/s"
            : App.Settings.SpeedLimitMBps > 0
                ? $"限速 {App.Settings.SpeedLimitMBps:0.#} MB/s"
                : "不限速";

        // 托盘悬停提示同步当前状态
        try
        {
            if (_tray != null)
            {
                int active = AppHost.I.ActiveCount;
                _tray.Text = active > 0
                    ? $"MDV Tool · 下载中 {active} · {mbps:0.0} MB/s"
                    : "MDV Tool · 空闲";
            }
        }
        catch { }
    }

    private void ShowSnack(string msg)
    {
        SnackText.Text = msg;
        Snack.Visibility = Visibility.Visible;
        _snackTimer.Stop();
        _snackTimer.Start();
    }

    private void OpenDownloadDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = App.Settings.DownloadDir;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
        }
        catch { AppHost.I.Toast("打开目录失败"); }
    }

    private static IEnumerable<T> FindChildren<T>(DependencyObject root) where T : DependencyObject
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var x in FindChildren<T>(c)) yield return x;
        }
    }
}
