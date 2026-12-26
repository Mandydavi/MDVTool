using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace MDVTool;

public partial class DuplicateWindow : Window
{
    public DuplicateWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await ScanAsync();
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

    private async void Rescan_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    private async Task ScanAsync()
    {
        RescanBtn.IsEnabled = false;
        EmptyText.Visibility = Visibility.Collapsed;
        GroupList.ItemsSource = null;
        ScanStatus.Text = "正在扫描…";

        var dirs = new[] { App.Settings.DownloadDir, App.Settings.ModelsDir }
            .Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var progress = new Progress<string>(s => ScanStatus.Text = s);

        try
        {
            var groups = await Task.Run(() => DuplicateDetector.Scan(dirs, progress, CancellationToken.None));
            GroupList.ItemsSource = groups;
            EmptyText.Visibility = groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            long waste = groups.Sum(g => g.Size * (g.Files.Count - 1));
            ScanStatus.Text = groups.Count == 0
                ? "扫描完成：没有发现重复文件"
                : $"扫描完成：{groups.Count} 组重复，占用额外空间 {Fmt.Human(waste)}";
        }
        catch (Exception ex)
        {
            ScanStatus.Text = "扫描失败：" + ex.Message;
        }
        finally
        {
            RescanBtn.IsEnabled = true;
        }
    }
}
