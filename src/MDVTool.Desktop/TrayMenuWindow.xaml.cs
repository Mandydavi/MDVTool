using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace MDVTool;

/// <summary>
/// 托盘右键菜单：和主界面同一套 Fluent 配色（暖白卡片 / 圆角 / 投影 / 线性图标），
/// 取代系统默认的 WinForms 灰菜单。点外部或按 Esc 自动关闭。
/// </summary>
public partial class TrayMenuWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    /// <summary>菜单项动作：show / new / pause / resume / dir / exit</summary>
    public event Action<string>? Action;

    private bool _closing;

    public TrayMenuWindow()
    {
        InitializeComponent();
        Deactivated += (_, _) => SafeClose();
        RefreshStatus();
    }

    /// <summary>
    /// 幂等关闭：关闭过程中 Deactivated 会再触发一次，直接 Close() 会抛
    /// 「在窗口关闭期间，无法将可见性设置为可见，也无法调用 Close」。
    /// </summary>
    public void SafeClose()
    {
        if (_closing) return;
        _closing = true;
        try { Close(); } catch { }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _closing = true;
        base.OnClosing(e);
    }

    private void RefreshStatus()
    {
        var host = AppHost.I;
        int active = host.ActiveCount;
        int queued = host.QueuedCount;
        double mbps = host.TotalSpeedBps / 1048576.0;

        StatusBadge.Text = active > 0 ? $"下载中 {active}" : (queued > 0 ? $"排队 {queued}" : "空闲");
        try
        {
            StatusBadge.Foreground = (Brush)FindResource(active > 0 ? "FlAccent" : "FlText2");
        }
        catch { }
        StatusLine.Text = active > 0
            ? $"当前速度 {mbps:0.0} MB/s · 等待 {queued} 个"
            : (queued > 0 ? $"队列里有 {queued} 个任务等待开始" : "没有正在进行的下载");
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            // 不占任务栏、不进 Alt+Tab（仍允许激活，这样 Esc 和「点外部关闭」才可靠）
            var hwnd = new WindowInteropHelper(this).Handle;
            int ex = GetWindowLong(hwnd, GwlExStyle);
            SetWindowLong(hwnd, GwlExStyle, ex | WsExToolWindow);
        }
        catch { }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { SafeClose(); e.Handled = true; }
    }

    /// <summary>
    /// 在托盘图标（鼠标位置）附近弹出：优先底边对齐光标并向上展开，
    /// 左右 / 上下都不超出所在屏幕的工作区。
    /// </summary>
    public void ShowNear(System.Drawing.Point cursorPx)
    {
        double scale = 1;
        try
        {
            using var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero);
            scale = g.DpiX / 96.0;
        }
        catch { }

        var screen = System.Windows.Forms.Screen.FromPoint(cursorPx);
        var wa = screen.WorkingArea;

        Loaded += (_, _) =>
        {
            double wPx = ActualWidth * scale;
            double hPx = ActualHeight * scale;

            // 默认：菜单右下角贴着光标，向上向左展开（任务栏通常在屏幕底部）
            double x = cursorPx.X - wPx;
            double y = cursorPx.Y - hPx - 8;

            if (x + wPx > wa.Right - 4) x = wa.Right - wPx - 4;
            if (x < wa.Left + 4) x = wa.Left + 4;
            if (y + hPx > wa.Bottom - 4) y = wa.Bottom - hPx - 4;
            if (y < wa.Top + 4) y = wa.Top + 4;

            Left = x / scale;
            Top = y / scale;
            Activate();
        };
        Show();
    }

    private void Fire(string key)
    {
        var act = Action;
        SafeClose();
        try { act?.Invoke(key); } catch { /* 动作失败不应再把主窗口带崩 */ }
    }

    private void Show_Click(object sender, RoutedEventArgs e) => Fire("show");
    private void New_Click(object sender, RoutedEventArgs e) => Fire("new");
    private void Pause_Click(object sender, RoutedEventArgs e) => Fire("pause");
    private void Resume_Click(object sender, RoutedEventArgs e) => Fire("resume");
    private void Dir_Click(object sender, RoutedEventArgs e) => Fire("dir");
    private void Exit_Click(object sender, RoutedEventArgs e) => Fire("exit");
}
