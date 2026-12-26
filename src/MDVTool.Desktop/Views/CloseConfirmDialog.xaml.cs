using System.Windows;
using System.Windows.Input;

namespace MDVTool;

public enum CloseChoice { Cancel, Tray, Exit }

/// <summary>关闭窗口确认框：最小化到托盘 / 直接退出 / 取消。</summary>
public partial class CloseConfirmDialog : Window
{
    public CloseChoice Choice { get; private set; } = CloseChoice.Cancel;

    public CloseConfirmDialog()
    {
        InitializeComponent();
        Loaded += (_, _) => Activate();
    }

    private void Header_Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) { try { DragMove(); } catch { } }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Choice = CloseChoice.Cancel; DialogResult = false; e.Handled = true; }
        else if (e.Key == Key.Enter) { Choice = CloseChoice.Tray; DialogResult = true; e.Handled = true; }
    }

    private void Tray_Click(object sender, RoutedEventArgs e) { Choice = CloseChoice.Tray; DialogResult = true; }
    private void Exit_Click(object sender, RoutedEventArgs e) { Choice = CloseChoice.Exit; DialogResult = true; }
    private void Cancel_Click(object sender, RoutedEventArgs e) { Choice = CloseChoice.Cancel; DialogResult = false; }
}
