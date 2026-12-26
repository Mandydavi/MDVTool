using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MDVTool;

public partial class DownloadPage : UserControl
{
    private bool _ready;

    public DownloadPage()
    {
        InitializeComponent();
        _ready = true;

        AppHost.I.TasksChanged += RefreshView;
        AppHost.I.Tick += UpdateStats;

        // 双击打开任务详情；右键菜单提供 校验 / 诊断 / 优先级 / 定时
        foreach (var lb in new[] { ActiveList, QueueList, HistoryList })
        {
            lb.MouseDoubleClick += TaskList_DoubleClick;
            lb.PreviewMouseRightButtonDown += TaskList_PreviewRightClick;
            lb.ContextMenu = BuildTaskMenu();
        }

        Loaded += (_, _) => { RefreshView(); UpdateStats(); };
        Unloaded += (_, _) =>
        {
            AppHost.I.TasksChanged -= RefreshView;
            AppHost.I.Tick -= UpdateStats;
        };
    }

    // ==================================================================
    // 任务详情 / 右键菜单
    // ==================================================================
    private void TaskList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        var t = Selected().FirstOrDefault();
        if (t != null) OpenDetail(t);
    }

    private void TaskList_PreviewRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox lb) return;
        var dep = e.OriginalSource as DependencyObject;
        while (dep != null && dep is not ListBoxItem) dep = System.Windows.Media.VisualTreeHelper.GetParent(dep);
        if (dep is ListBoxItem item && !item.IsSelected)
        {
            lb.SelectedItems.Clear();
            item.IsSelected = true;
        }
    }

    private ContextMenu BuildTaskMenu()
    {
        var cm = new ContextMenu();

        MenuItem Item(string header, Action<List<DownloadTask>> act)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) =>
            {
                var list = Selected();
                if (list.Count > 0) act(list);
            };
            return mi;
        }

        cm.Items.Add(Item("任务详情与诊断…", list => OpenDetail(list[0])));
        cm.Items.Add(new Separator());
        cm.Items.Add(Item("暂停 / 继续", list =>
        {
            foreach (var t in list)
            {
                if (t.Status is TaskStatus.Downloading or TaskStatus.Connecting or TaskStatus.Racing or TaskStatus.Verifying or TaskStatus.Queued)
                    AppHost.I.PauseTask(t);
                else AppHost.I.ResumeTask(t);
            }
        }));
        cm.Items.Add(Item("设为高优先级", list => { foreach (var t in list) AppHost.I.SetPriority(t, 2); AppHost.I.Toast("已设为高优先级"); }));
        cm.Items.Add(Item("设为普通优先级", list => { foreach (var t in list) AppHost.I.SetPriority(t, 1); AppHost.I.Toast("已设为普通优先级"); }));
        cm.Items.Add(Item("设为低优先级", list => { foreach (var t in list) AppHost.I.SetPriority(t, 0); AppHost.I.Toast("已设为低优先级"); }));
        cm.Items.Add(new Separator());
        cm.Items.Add(Item("校验文件完整性", async list =>
        {
            foreach (var t in list)
            {
                if (!System.IO.File.Exists(t.DestPath)) { AppHost.I.Toast("文件尚未下载完成：" + t.FileName); continue; }
                AppHost.I.Toast("正在校验：" + t.FileName);
                var r = await AppHost.I.VerifyTaskNowAsync(t, null, System.Threading.CancellationToken.None);
                AppHost.I.Toast($"{t.FileName}：{r.StateText}");
            }
        }));
        cm.Items.Add(Item("下载诊断", async list =>
        {
            var t = list[0];
            AppHost.I.Toast("正在诊断：" + t.FileName);
            try { await AppHost.I.DiagnoseTaskAsync(t, System.Threading.CancellationToken.None); }
            catch { }
            OpenDetail(t);
        }));
        cm.Items.Add(Item("打开所在文件夹", list =>
        {
            var t = list[0];
            try
            {
                if (System.IO.File.Exists(t.DestPath))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{t.DestPath}\"") { UseShellExecute = true });
                else if (System.IO.Directory.Exists(t.Folder))
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + t.Folder + "\"") { UseShellExecute = true });
            }
            catch { AppHost.I.Toast("打开文件夹失败"); }
        }));
        cm.Items.Add(new Separator());
        cm.Items.Add(Item("从列表删除", list =>
        {
            var r = MessageBox.Show($"确定要删除选中的 {list.Count} 个任务吗？\n\n（仅从列表移除，已下载的文件不会删除）",
                "删除任务", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (r != MessageBoxResult.OK) return;
            foreach (var t in list) AppHost.I.RemoveTask(t);
        }));

        return cm;
    }

    private void OpenDetail(DownloadTask t)
    {
        var dlg = new TaskDetailDialog(t) { Owner = Window.GetWindow(this) };
        dlg.ShowDialog();
        RefreshView();
    }

    // ==================================================================
    // 刷新
    // ==================================================================
    public void RefreshView()
    {
        if (!_ready) return;

        var host = AppHost.I;
        var selected = SelectedIds();

        var active = host.ActiveTasks();
        var queued = host.QueuedTasks();
        var history = host.Tasks
            .Where(t => t.Status is TaskStatus.Completed or TaskStatus.Failed or TaskStatus.Canceled)
            .OrderByDescending(t => t.AddedAt).ToList();

        ActiveList.ItemsSource = active;
        QueueList.ItemsSource = queued;
        HistoryList.ItemsSource = history;

        ActiveEmpty.Visibility = active.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        QueueEmpty.Visibility = queued.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryEmpty.Visibility = history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        ActiveCountBadge.Text = active.Count.ToString();
        QueueCountBadge.Text = queued.Count.ToString();
        HistoryHeader.Text = $"已完成 / 异常 ({history.Count})";

        RestoreSelection(ActiveList, selected);
        RestoreSelection(QueueList, selected);
        RestoreSelection(HistoryList, selected);

        UpdateStats();
    }

    private void UpdateStats()
    {
        if (!_ready) return;
        var host = AppHost.I;
        StatActive.Text = host.ActiveCount.ToString();
        StatSpeed.Text = (host.TotalSpeedBps / 1048576.0).ToString("0.0") + " MB/s";
        StatQueued.Text = host.QueuedCount.ToString();
    }

    private HashSet<string> SelectedIds()
    {
        var set = new HashSet<string>();
        foreach (var lb in new[] { ActiveList, QueueList, HistoryList })
            foreach (var item in lb.SelectedItems)
                if (item is DownloadTask t) set.Add(t.Id);
        return set;
    }

    private static void RestoreSelection(ListBox lb, HashSet<string> ids)
    {
        if (ids.Count == 0) return;
        foreach (var item in lb.Items)
            if (item is DownloadTask t && ids.Contains(t.Id)) lb.SelectedItems.Add(t);
    }

    // ==================================================================
    // 选中项操作（快捷键 / 批量）
    // ==================================================================
    private List<DownloadTask> Selected()
    {
        var list = new List<DownloadTask>();
        foreach (var lb in new[] { ActiveList, QueueList, HistoryList })
            foreach (var item in lb.SelectedItems)
                if (item is DownloadTask t) list.Add(t);
        return list;
    }

    public void SelectAll()
    {
        ActiveList.SelectAll();
        QueueList.SelectAll();
        HistoryList.SelectAll();
    }

    public void TogglePauseSelected()
    {
        var list = Selected();
        if (list.Count == 0) return;

        foreach (var t in list)
        {
            if (t.Status is TaskStatus.Downloading or TaskStatus.Connecting or TaskStatus.Racing or TaskStatus.Verifying or TaskStatus.Queued)
                AppHost.I.PauseTask(t);
            else
                AppHost.I.ResumeTask(t);
        }
        AppHost.I.Toast("已切换 " + list.Count + " 个任务的暂停状态");
    }

    public void DeleteSelected()
    {
        var list = Selected();
        if (list.Count == 0) return;

        var r = MessageBox.Show($"确定要删除选中的 {list.Count} 个任务吗？\n\n（仅从列表移除，已下载的文件不会删除）",
            "删除任务", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (r != MessageBoxResult.OK) return;

        foreach (var t in list) AppHost.I.RemoveTask(t);
        AppHost.I.Toast("已删除 " + list.Count + " 个任务");
    }

    // ==================================================================
    // 新建下载入口
    // ==================================================================
    private FluentWindow? Host => Window.GetWindow(this) as FluentWindow;

    private void New_Click(object sender, RoutedEventArgs e) => Host?.OpenAddDialog();

    private void NewFromQuick_Click(object sender, RoutedEventArgs e)
    {
        var url = QuickUrl.Text.Trim();
        Host?.OpenAddDialog(url);
        QuickUrl.Text = "";
    }

    private void QuickUrl_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            NewFromQuick_Click(sender, e);
            e.Handled = true;
        }
    }

    private void QuickUrl_TextChanged(object sender, TextChangedEventArgs e) => UpdateQuickHint();

    private void QuickUrl_FocusChanged(object sender, RoutedEventArgs e) => UpdateQuickHint();

    // 聚焦且为空时不显示提示文字，避免光标和 placeholder 重叠
    private void UpdateQuickHint() =>
        QuickHint.Visibility = (string.IsNullOrEmpty(QuickUrl.Text) && !QuickUrl.IsKeyboardFocused)
            ? Visibility.Visible : Visibility.Collapsed;

    private void Paste_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var text = Clipboard.GetText() ?? "";
            if (!string.IsNullOrWhiteSpace(text)) QuickUrl.Text = text.Trim();
        }
        catch { AppHost.I.Toast("读取剪贴板失败"); }
    }

    // ==================================================================
    // 顶部操作
    // ==================================================================
    private void PauseAll_Click(object sender, RoutedEventArgs e)
    {
        AppHost.I.PauseAll();
        AppHost.I.Toast("已暂停全部任务");
    }

    private ContextMenu? _moreMenu;

    private ContextMenu BuildMoreMenu()
    {
        var cm = new ContextMenu();

        var miClean = new MenuItem { Header = "清理已完成任务" };
        miClean.Click += (_, _) =>
        {
            foreach (var t in AppHost.I.DoneTasks().ToList()) AppHost.I.Tasks.Remove(t);
            AppHost.I.Save();
            RefreshView();
            AppHost.I.Toast("已清理已完成任务");
        };
        cm.Items.Add(miClean);

        var miDir = new MenuItem { Header = "打开下载目录" };
        miDir.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + App.Settings.DownloadDir + "\"") { UseShellExecute = true }); }
            catch { AppHost.I.Toast("打开目录失败"); }
        };
        cm.Items.Add(miDir);

        var miDup = new MenuItem { Header = "重复文件检测…" };
        miDup.Click += (_, _) =>
        {
            var dlg = new DuplicateWindow { Owner = Window.GetWindow(this) };
            dlg.ShowDialog();
        };
        cm.Items.Add(miDup);

        var miGrab = new MenuItem { Header = "链接抓取…" };
        miGrab.Click += (_, _) =>
        {
            if (Window.GetWindow(this) is FluentWindow w) w.NavigateTo("linkgrab");
        };
        cm.Items.Add(miGrab);

        return cm;
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        _moreMenu ??= BuildMoreMenu();
        if (_moreMenu.Parent != null) { _moreMenu = BuildMoreMenu(); }
        _moreMenu.PlacementTarget = (UIElement)sender;
        _moreMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        _moreMenu.HorizontalOffset = 0;
        _moreMenu.VerticalOffset = 4;
        _moreMenu.IsOpen = true;
    }
}
