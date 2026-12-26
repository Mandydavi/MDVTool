using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MDVTool;

public partial class TorrentPage : UserControl
{
    public TorrentPage()
    {
        InitializeComponent();
        AppHost.I.TasksChanged += RefreshList;
        AppHost.I.Tick += UpdateStats;
        Loaded += (_, _) => { RefreshList(); UpdateStats(); };
        Unloaded += (_, _) =>
        {
            AppHost.I.TasksChanged -= RefreshList;
            AppHost.I.Tick -= UpdateStats;
        };
    }

    private static List<DownloadTask> BtTasks() => AppHost.I.Tasks
        .Where(t => t.Url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ||
                    t.Url.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(t => t.AddedAt).ToList();

    private void RefreshList()
    {
        var list = BtTasks();
        BtList.ItemsSource = list;
        BtCount.Text = list.Count.ToString();
        BtEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateStats();
    }

    private void UpdateStats()
    {
        var list = BtTasks();
        StatCount.Text = list.Count.ToString();
        StatSize.Text = Fmt.Human(list.Sum(t => Math.Max(t.Total, t.Done)));
        StatSpeed.Text = (list.Where(AppHost.IsActive).Sum(t => t.SpeedBps) / 1048576.0).ToString("0.0") + " MB/s";
    }

    // ==================================================================
    // 任务操作
    // ==================================================================
    private void BtPause_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is DownloadTask t) AppHost.I.PauseTask(t);
    }

    private void BtResume_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is DownloadTask t) AppHost.I.ResumeTask(t);
    }

    private void BtRemove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not DownloadTask t) return;
        var r = MessageBox.Show($"确定要删除这个 BT 任务吗？\n\n{t.FileName}\n\n（仅从列表移除，已下载的文件不会删除）",
            "删除任务", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (r != MessageBoxResult.OK) return;
        AppHost.I.RemoveTask(t);
        AppHost.I.Toast("已删除 BT 任务");
    }

    // ==================================================================
    // 磁力
    // ==================================================================
    private void MagnetBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateMagnetHint();

    private void MagnetBox_FocusChanged(object sender, RoutedEventArgs e) => UpdateMagnetHint();

    private void UpdateMagnetHint() =>
        MagnetHint.Visibility = (string.IsNullOrEmpty(MagnetBox.Text) && !MagnetBox.IsKeyboardFocused)
            ? Visibility.Visible : Visibility.Collapsed;

    private void MagnetBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { AddMagnet_Click(sender, e); e.Handled = true; }
    }

    private void AddMagnet_Click(object sender, RoutedEventArgs e)
    {
        var raw = (MagnetBox.Text ?? "").Trim();
        if (!raw.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            AppHost.I.Toast("请粘贴以 magnet: 开头的磁力链接");
            return;
        }
        var task = AppHost.I.CreateTask(raw);
        AppHost.I.StartTask(task);
        MagnetBox.Text = "";
        AppHost.I.Toast("已添加磁力任务：" + task.FileName);
    }

    // ==================================================================
    // 种子文件
    // ==================================================================
    private void DropZone_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void DropZone_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            foreach (var f in files) AddTorrentFile(f);
        e.Handled = true;
    }

    private void DropZone_Click(object sender, MouseButtonEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择种子文件",
            Filter = "BitTorrent 种子 (*.torrent)|*.torrent|所有文件 (*.*)|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog() == true)
            foreach (var f in dlg.FileNames) AddTorrentFile(f);
    }

    private void AddTorrentFile(string path)
    {
        if (!path.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)) return;
        if (!File.Exists(path)) { AppHost.I.Toast("种子文件不存在"); return; }

        string name = Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(name)) name = "torrent";
        string dir = App.Settings.DownloadDir;
        try { Directory.CreateDirectory(dir); } catch { }

        var task = new DownloadTask
        {
            Url = path,
            Host = "BitTorrent",
            FileName = name,
            Folder = dir,
            DestPath = Path.Combine(dir, name)
        };
        AppHost.I.StartTask(task);
        AppHost.I.Toast("已添加种子任务：" + name);
    }
}
